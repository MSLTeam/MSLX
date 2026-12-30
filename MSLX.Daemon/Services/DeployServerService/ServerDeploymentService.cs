using CliWrap;
using CliWrap.EventStream;
using Downloader;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.Daemon.Utils.McdrConfig;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Files;
using MSLX.SDK.Models.Instance;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MSLX.Daemon.Services.DeployServerService;

/// <summary>
/// 核心部署服务：负责下载、解压、文件移动、Forge安装等具体子操作
/// </summary>
public class ServerDeploymentService
{
    private readonly ILogger<ServerDeploymentService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private static readonly Regex ForgeArgsPathPattern = new(
        @"^(libraries/net/(?:minecraftforge/forge|neoforged/(?:neoforge|forge))/[a-z0-9_.+\-]+)/(?:win|unix)_args\.txt\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // mrpack 安装的下载器配置
    private readonly ParallelDownloader _mrpackDownloader =
        new ParallelDownloader(maxSimultaneousFiles: 8, maxTryAgainOnFailure: 2,
            inactivityTimeoutSeconds: 30); // 源站 8并发
    private readonly ParallelDownloader _mrpackMirrorDownloader =
        new ParallelDownloader(maxSimultaneousFiles: 4, maxTryAgainOnFailure: 2,
            inactivityTimeoutSeconds: 30); // 镜像站 4并发

    // 定义进度回调委托
    public delegate Task ReportProgress(TaskText message, double? progress, bool isError = false, Exception? ex = null);

    public ServerDeploymentService(ILogger<ServerDeploymentService> logger, IServiceScopeFactory scopeFactory)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    /// <summary>
    /// 远程下载压缩包
    /// </summary>
    public async Task<string> DownloadPackageAsync(string serverId, string packageFileUrl, string packageFileSha256,
        ReportProgress report, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(packageFileUrl)) return string.Empty;
        try
        {
            string packageFileKey = Guid.NewGuid().ToString("N");
            string savePath = Path.Combine(IConfigBase.GetAppDataPath(), "Temp", "Uploads", packageFileKey + ".tmp");
            
            string? mirrorUrl = MSLX.Daemon.Utils.DownloadMirrorHelper.GetMirrorUrl(packageFileUrl);
            bool success = false;
            
            if (mirrorUrl != null)
            {
                success = await DownloadAndValidateAsync(mirrorUrl, savePath, Msg("服务端压缩包 (镜像)"), packageFileSha256, report, ct);
                if (!success)
                {
                    if (File.Exists(savePath))
                    {
                        try { File.Delete(savePath); } catch { }
                    }
                }
            }

            if (!success && !ct.IsCancellationRequested)
            {
                success = await DownloadAndValidateAsync(packageFileUrl, savePath, Msg("服务端压缩包 (官方)"), packageFileSha256, report, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (!success) throw Msg("服务端压缩文件下载失败！").AsException();
            return packageFileKey;
        }
        catch (Exception ex)
        {
            await report(TaskText.FromException(ex), -1, true, ex);
            throw;
        }
    }

    /// <summary>
    /// 处理整合包解压与目录调整
    /// </summary>
    public async Task DeployPackageAsync(string serverId, string? packageFileKey, string? packageLocalPath,
    string targetDir, ReportProgress report, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(packageFileKey) && string.IsNullOrEmpty(packageLocalPath)) return;

        string sourceFilePath = !string.IsNullOrEmpty(packageLocalPath)
            ? packageLocalPath
            : Path.Combine(IConfigBase.GetAppDataPath(), "Temp", "Uploads", packageFileKey + ".tmp");

        if (!File.Exists(sourceFilePath))
        {
            await report(Msg("压缩包文件不存在或已过期！"), -1, true);
            return;
        }

        try
        {
            _logger.LogInformation("开始解压整合包: {Path}", sourceFilePath);
            await report(Msg("准备解压服务端整合包..."), 1);

            // 判断是否mr包，分流处理
            using (var probeArchive = ZipFile.Open(sourceFilePath, ZipArchiveMode.Read, Encoding.UTF8))
            {
                if (IsMrpackArchive(probeArchive))
                {
                    await DeployMrpackAsync(sourceFilePath, targetDir, report, ct);
                    return;
                }
            }

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Encoding gbkEncoding = Encoding.GetEncoding("GBK");

            using (var archive = ZipFile.Open(sourceFilePath, ZipArchiveMode.Read, gbkEncoding))
            {
                string fullTargetDir = FileUtils.NormalizeDirectoryPath(targetDir);

                var entries = archive.Entries
                    .Select(entry => (Entry: entry, Path: ServerPackArchive.NormalizePath(entry.FullName)))
                    .ToArray();
                var rootPrefix = ServerPackArchive.GetRootPrefix(entries.Select(entry => entry.Path));
                int totalCount = entries.Count(entry => entry.Path.Length > rootPrefix.Length && !entry.Path.EndsWith('/'));
                int extractedCount = 0;
                int lastReportedProgress = -1;

                int minExtractProgress = 1;
                int maxExtractProgress = 90;

                foreach (var (entry, path) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (path.Length <= rootPrefix.Length) continue;
                    string entryPath = path[rootPrefix.Length..];
                    if (string.IsNullOrWhiteSpace(entryPath)) continue;

                    if (!FileUtils.TryResolveExtractPath(fullTargetDir, entryPath, null, out string destinationPath, out var failureReason))
                    {
                        if (failureReason == ExtractPathFailureReason.PathTraversal ||
                            failureReason == ExtractPathFailureReason.ForbiddenByPolicy)
                        {
                            throw Msg("检测到非法解压路径 (Zip Slip 攻击拦截): {0}", entry.FullName).AsException(text => new IOException(text));
                        }
                        continue;
                    }

                    if (entryPath.EndsWith('/'))
                    {
                        if (!Directory.Exists(destinationPath)) Directory.CreateDirectory(destinationPath);
                        continue;
                    }

                    // 创建父级文件夹
                    string? parentDir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    // 写入文件
                    entry.ExtractToFile(destinationPath, overwrite: true);
                    extractedCount++;

                    // 计算当前解压进度
                    if (totalCount > 0)
                    {
                        int currentProgress = minExtractProgress + (int)((double)extractedCount / totalCount * (maxExtractProgress - minExtractProgress));

                        if (currentProgress != lastReportedProgress && currentProgress <= maxExtractProgress)
                        {
                            lastReportedProgress = currentProgress;
                            await report(Msg("正在解压文件 ({0}/{1})...", extractedCount, totalCount), currentProgress);
                        }
                    }
                }
            }

            await report(Msg("整合包解压与部署完成。"), 99);
        }
        catch (Exception ex)
        {
            await report(Msg("解压整合包失败: {0}", TaskText.FromException(ex)), -1, true, ex);
            throw;
        }
        finally
        {
            if (string.IsNullOrEmpty(packageLocalPath))
            {
                try
                {
                    File.Delete(sourceFilePath);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// 判断压缩包是否为 Modrinth mrpack
    /// </summary>
    public static bool IsMrpackArchive(ZipArchive archive) =>
        archive.GetEntry("modrinth.index.json") != null;

    /// <summary>
    /// 提供一些mrpack内元数据
    /// </summary>
    public JObject? InspectMrpackArchive(ZipArchive archive)
    {
        if (!IsMrpackArchive(archive)) return null;

        var indexEntry = archive.GetEntry("modrinth.index.json")!;
        JObject index;
        using (var reader = new StreamReader(indexEntry.Open(), Encoding.UTF8))
        {
            index = JObject.Parse(reader.ReadToEnd());
        }

        var overridesJars = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) &&
                        e.FullName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase) &&
                        e.FullName.Substring("overrides/".Length).IndexOf('/') < 0 &&
                        e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.FullName.Substring("overrides/".Length).Replace('\\', '/'));

        var serverOverridesJars = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name) &&
                        e.FullName.StartsWith("server-overrides/", StringComparison.OrdinalIgnoreCase) &&
                        e.FullName.Substring("server-overrides/".Length).IndexOf('/') < 0 &&
                        e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.FullName.Substring("server-overrides/".Length).Replace('\\', '/'));

        var jars = overridesJars.Concat(serverOverridesJars).Distinct().ToList();

        var metadata = new JObject
        {
            ["formatVersion"] = index["formatVersion"],
            ["name"] = index["name"],
            ["versionId"] = index["versionId"],
            ["versionNumber"] = index["versionNumber"],
            ["dependencies"] = index["dependencies"]
        };

        return new JObject
        {
            ["count"] = jars.Count,
            ["jars"] = JArray.FromObject(jars),
            ["detectedRoot"] = string.Empty,
            ["metadata"] = metadata,
            ["format"] = "mrpack"
        };
    }

    /// <summary>
    /// 部署mrpack
    /// </summary>
    private async Task DeployMrpackAsync(string sourceFilePath, string targetDir, ReportProgress report,
        CancellationToken ct)
    {
        string stagingDir = Path.Combine(targetDir, $".mslx-mrpack-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            using var archive = ZipFile.Open(sourceFilePath, ZipArchiveMode.Read, Encoding.UTF8);
            var indexEntry = archive.GetEntry("modrinth.index.json")
                              ?? throw Msg("mrpack 缺少 modrinth.index.json").AsException(text => new InvalidDataException(text));
            JObject index;
            using (var reader = new StreamReader(indexEntry.Open(), Encoding.UTF8))
            {
                index = JObject.Parse(reader.ReadToEnd());
            }

            var files = (index["files"] as JArray) ?? throw Msg("mrpack 索引缺少 files").AsException(text => new InvalidDataException(text));
            var downloadableFiles = files.Where(item =>
                    !string.Equals(item["env"]?["server"]?.ToString(), "unsupported",
                        StringComparison.OrdinalIgnoreCase))
                .ToList();
            
            var overrides = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && 
                e.FullName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase)).ToList();
            var serverOverrides = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name) && 
                e.FullName.StartsWith("server-overrides/", StringComparison.OrdinalIgnoreCase)).ToList();
            var overrideEntries = overrides.Concat(serverOverrides).ToList();
            int downloadTotal = downloadableFiles.Count;
            int downloadCompleted = 0;
            var downloadProgress = new double[downloadTotal];
            var downloadedFlags = new bool[downloadTotal];
            var downloadErrors = new Exception?[downloadTotal];
            object downloadProgressLock = new();
            var downloadReportSemaphore = new SemaphoreSlim(1, 1);
            double lastReportedDownloadProgress = 0;

            async Task ReportDownloadProgressAsync(TaskText message, double progress, bool allowEqual = false)
            {
                await downloadReportSemaphore.WaitAsync();
                try
                {
                    if (progress < lastReportedDownloadProgress ||
                        (!allowEqual && progress == lastReportedDownloadProgress)) return;
                    lastReportedDownloadProgress = progress;
                    await report(message, progress);
                }
                catch
                {
                    // 单个下载进度通知失败不中断下载任务
                }
                finally
                {
                    downloadReportSemaphore.Release();
                }
            }

            await report(
                Msg("正在安装 mrpack 服务端文件（最多 10 轮镜像源/官方源交错下载，共 {0} 个，覆盖提取 {1} 个）...", downloadTotal, overrideEntries.Count),
                0);

            List<string> GetMrpackDownloadUrls(JToken file) =>
                (file["downloads"] as JArray)?.Values<string>()
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .Select(url => url!)
                    .ToList() ?? new List<string>();

            string? GetMrpackMirrorUrl(string url)
            {
                const string cdnPrefix = "https://cdn.modrinth.com/data/";
                if (!url.StartsWith(cdnPrefix, StringComparison.OrdinalIgnoreCase)) return null;
                return "https://v2.mirrors.mslmc.cn/resources/modrinth/" + url[cdnPrefix.Length..];
            }

            async Task<bool> DownloadMrpackFileAsync(JToken file, int fileIndex,
                IReadOnlyList<string> urls, ParallelDownloader downloader,
                int sourceAttemptIndex, CancellationToken phaseCt)
            {
                phaseCt.ThrowIfCancellationRequested();
                string relativePath = file["path"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(relativePath))
                    throw Msg("mrpack 文件条目缺少 path").AsException(text => new InvalidDataException(text));

                var (safe, destination, message) = FileUtils.GetSafePath(stagingDir, relativePath);
                if (!safe) throw new IOException(message);

                if (urls.Count == 0) throw Msg("mrpack 文件无可用下载地址: {0}", relativePath).AsException(text => new InvalidDataException(text));

                string? expectedHash = file["hashes"]?["sha512"]?.ToString();
                HashAlgorithmName algorithm = HashAlgorithmName.SHA512;
                if (string.IsNullOrWhiteSpace(expectedHash))
                {
                    expectedHash = file["hashes"]?["sha1"]?.ToString();
                    algorithm = HashAlgorithmName.SHA1;
                }

                if (string.IsNullOrWhiteSpace(expectedHash))
                    throw Msg("mrpack 文件缺少 sha512/sha1 校验值: {0}", relativePath).AsException(text => new InvalidDataException(text));

                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                string url = urls[sourceAttemptIndex % urls.Count];
                Exception? lastError = null;
                bool downloaded = false;
                phaseCt.ThrowIfCancellationRequested();
                try
                {
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(phaseCt, timeoutCts.Token);

                    int? parallelCountOverride = null;
                    bool? parallelDownloadOverride = null;
                    long fileSize = file["fileSize"]?.Value<long>() ?? 0;
                    if (fileSize > 0 && fileSize <= 3L * 1024 * 1024)
                    {
                        parallelCountOverride = 1;
                        parallelDownloadOverride = false;
                    }
                    else if (fileSize > 3L * 1024 * 1024 && fileSize < 15L * 1024 * 1024)
                    {
                        parallelCountOverride = 2;
                        parallelDownloadOverride = true;
                    }
                    else if (fileSize >= 15L * 1024 * 1024)
                    {
                        parallelCountOverride = 3;
                        parallelDownloadOverride = true;
                    }

                    var result = await downloader.DownloadTaskFileAsync(
                        url,
                        destination,
                        (percentage, speed) =>
                        {
                            double aggregateProgress;
                            lock (downloadProgressLock)
                            {
                                downloadProgress[fileIndex] = Math.Max(downloadProgress[fileIndex],
                                    Math.Clamp(percentage, 0, 100) / 100.0);
                                aggregateProgress = downloadProgress.Sum();
                            }

                            double progress = GetMrpackDownloadProgress(aggregateProgress, downloadTotal);
                            int completedFiles = Volatile.Read(ref downloadCompleted);
                            
                            TaskText sizeStr = Msg("未知大小");
                            long fs = file["fileSize"]?.Value<long>() ?? 0;
                            if (fs > 0)
                            {
                                double downBytes = fs * (percentage / 100.0);
                                string[] sizes = { "B", "KB", "MB", "GB" };
                                int order = 0;
                                double totalLen = fs;
                                double downLen = downBytes;
                                while (totalLen >= 1024 && order < sizes.Length - 1)
                                {
                                    order++;
                                    totalLen /= 1024;
                                    downLen /= 1024;
                                }
                                sizeStr = $"{downLen:0.##}/{totalLen:0.##} {sizes[order]}";
                            }

                            _ = ReportDownloadProgressAsync(
                                TaskText.Format("[{0}/{1}] {2} ({3}) {4}% ({5})", completedFiles, downloadTotal,
                                    relativePath, sizeStr, Math.Round(percentage, 2), speed), progress);
                        },
                        cancellationToken: linkedCts.Token,
                        parallelCountOverride: parallelCountOverride,
                        parallelDownloadOverride: parallelDownloadOverride);
                    if (!result.Success)
                    {
                        phaseCt.ThrowIfCancellationRequested();
                        lastError = result.ErrorMessage.AsException(text => new IOException(text));
                        try { File.Delete(destination); } catch { }
                    }
                    else
                    {
                        downloaded = await FileUtils.ValidateFileHashAsync(destination, expectedHash, algorithm);
                        if (!downloaded)
                        {
                            lastError = Msg("文件校验失败: {0}", relativePath).AsException(text => new InvalidDataException(text));
                            try { File.Delete(destination); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    phaseCt.ThrowIfCancellationRequested();
                    lastError = ex;
                    try { File.Delete(destination); } catch { }
                }

                phaseCt.ThrowIfCancellationRequested();
                if (!downloaded)
                {
                    lock (downloadProgressLock)
                    {
                        downloadProgress[fileIndex] = 0;
                        downloadErrors[fileIndex] = lastError;
                    }
                    return false;
                }

                lock (downloadProgressLock)
                {
                    downloadProgress[fileIndex] = 1;
                    downloadedFlags[fileIndex] = true;
                    downloadErrors[fileIndex] = null;
                }

                int current = Interlocked.Increment(ref downloadCompleted);
                await ReportDownloadProgressAsync(Msg("已下载 mrpack 文件（已完成文件 {0}/{1}）", current, downloadTotal),
                    GetMrpackDownloadProgress(current, downloadTotal), true);
                return true;
            }

            const int maxDownloadRounds = 10;
            for (int round = 1; round <= maxDownloadRounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                bool useMirror = round % 2 == 1;
                var sourceName = useMirror ? Msg("镜像源") : Msg("官方源");
                var roundCandidates = downloadableFiles
                    .Select((file, index) =>
                    {
                        var officialUrls = GetMrpackDownloadUrls(file);
                        var urls = useMirror
                            ? officialUrls.Select(GetMrpackMirrorUrl)
                                .Where(url => !string.IsNullOrWhiteSpace(url))
                                .Select(url => url!)
                                .ToList()
                            : officialUrls;
                        return (file, index, urls);
                    })
                    .Where(item => !downloadedFlags[item.index] && item.urls.Count > 0)
                    .ToList();

                int remainingBeforeRound = downloadTotal - Volatile.Read(ref downloadCompleted);
                if (remainingBeforeRound == 0) break;

                await report(
                    Msg("mrpack 下载第 {0}/{1} 轮：{2}，待补漏 {3} 个，本轮可尝试 {4} 个...", round, maxDownloadRounds, sourceName, remainingBeforeRound, roundCandidates.Count),
                    null);

                int sourceAttemptIndex = (round - 1) / 2;
                ParallelDownloader roundDownloader = useMirror
                    ? _mrpackMirrorDownloader
                    : _mrpackDownloader;
                await Task.WhenAll(roundCandidates.Select(item =>
                    DownloadMrpackFileAsync(item.file, item.index, item.urls,
                        roundDownloader, sourceAttemptIndex, ct)));

                int remainingAfterRound = downloadTotal - Volatile.Read(ref downloadCompleted);
                if (remainingAfterRound == 0) break;

                if (round < maxDownloadRounds)
                {
                    var nextSource = useMirror ? Msg("官方源") : Msg("镜像源");
                    await report(
                        Msg("mrpack 第 {0}/{1} 轮完成，剩余 {2} 个文件，等待 3 秒后切换到{3}...", round, maxDownloadRounds, remainingAfterRound, nextSource),
                        null);
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                }
            }

            var failedFiles = downloadableFiles
                .Select((file, index) => (file, index))
                .Where(item => !downloadedFlags[item.index])
                .ToList();
            if (failedFiles.Count > 0)
            {
                var firstFailed = failedFiles[0];
                TaskText relativePath = firstFailed.file["path"]?.ToString() ?? Msg("未知文件");
                throw Msg("mrpack 经过 {0} 轮镜像源/官方源交错下载后仍有 {1} 个文件失败，首个失败文件: {2}", maxDownloadRounds, failedFiles.Count, relativePath)
                    .AsException(text => new InvalidDataException(text, downloadErrors[firstFailed.index]));
            }

            await ReportDownloadProgressAsync(Msg("索引文件下载完成，开始提取覆盖文件 ({0} 个)...", overrideEntries.Count),
                85.0, true);

            int extracted = 0;
            DateTime lastReportExtract = DateTime.MinValue;
            foreach (var entry in overrideEntries)
            {
                ct.ThrowIfCancellationRequested();
                string relativePath = entry.FullName.StartsWith("server-overrides/", StringComparison.OrdinalIgnoreCase)
                    ? entry.FullName.Substring("server-overrides/".Length)
                    : entry.FullName.Substring("overrides/".Length);
                relativePath = relativePath.Replace('\\', '/');

                var (safe, destination, message) = FileUtils.GetSafePath(stagingDir, relativePath);
                if (!safe) throw new IOException(message);
                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(destination, true);
                extracted++;

                if ((DateTime.UtcNow - lastReportExtract).TotalMilliseconds >= 500 || extracted == overrideEntries.Count)
                {
                    lastReportExtract = DateTime.UtcNow;
                    await report(Msg("正在提取覆盖文件 [{0}/{1}]", extracted, overrideEntries.Count),
                        GetMrpackProcessingProgress(extracted, overrideEntries.Count, 85.0, 7.45));
                }
            }

            string[] filesToMove = Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories);
            await report(Msg("正在写入 mrpack 服务端文件 (0/{0})...", filesToMove.Length), 92.45);
            int moved = 0;
            DateTime lastReportMove = DateTime.MinValue;
            foreach (string file in filesToMove)
            {
                ct.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(stagingDir, file);
                var (safe, destination, message) = FileUtils.GetSafePath(targetDir, relative);
                if (!safe) throw new IOException(message);
                string? parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Move(file, destination, true);
                moved++;
                
                if ((DateTime.UtcNow - lastReportMove).TotalMilliseconds >= 500 || moved == filesToMove.Length)
                {
                    lastReportMove = DateTime.UtcNow;
                    await report(Msg("正在写入文件 [{0}/{1}]", moved, filesToMove.Length),
                        GetMrpackProcessingProgress(moved, filesToMove.Length, 92.45, 7.45));
                }
            }

            // 处理 missing_mods_checker.json 补全模组
            string missingModsConfig = Path.Combine(targetDir, "config", "missing_mods_checker.json");
            if (!File.Exists(missingModsConfig)) missingModsConfig = Path.Combine(targetDir, "overrides", "config", "missing_mods_checker.json");
            
            if (File.Exists(missingModsConfig))
            {
                try
                {
                    await report(Msg("检测到 missing_mods_checker.json，正在补全缺失的独占模组..."), 99.9);
                    var missingModsContent = await File.ReadAllTextAsync(missingModsConfig, ct);
                    var missingModsArray = JArray.Parse(missingModsContent);
                    int missingCount = missingModsArray.Count;
                    int missingCompleted = 0;
                    
                    var missingDownloadTasks = missingModsArray.Select(async missingMod =>
                    {
                        try
                        {
                            string url = missingMod["url"]?.ToString() ?? "";
                            string pattern = missingMod["pattern"]?.ToString() ?? "";
                            string destFolder = missingMod["destination"]?.ToString() ?? "mods";
                            
                            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(pattern)) return;
                            
                            var parts = url.TrimEnd('/').Split('/');
                            if (parts.Length > 0 && int.TryParse(parts.Last(), out int fileId))
                            {
                                string strFileId = fileId.ToString();
                                if (strFileId.Length >= 4)
                                {
                                    string part1 = strFileId.Substring(0, strFileId.Length - 3);
                                    string part2 = strFileId.Substring(strFileId.Length - 3);
                                    string officialUrl = $"https://edge.forgecdn.net/files/{part1}/{part2}/{pattern}";
                                    string mirrorUrl = $"https://v2.mirrors.mslmc.cn/resources/curseforge/{part1}/{part2}/{pattern}";
                                    
                                    string relativeDest = Path.Combine(destFolder, pattern);
                                    var (safe, destPath, msg) = FileUtils.GetSafePath(targetDir, relativeDest);
                                    if (!safe)
                                    {
                                        _logger.LogWarning("补全模组路径不安全，已跳过: {RelativeDest}", relativeDest);
                                        return;
                                    }
                                    
                                    if (File.Exists(destPath)) return;
                                    
                                    string? parentDir = Path.GetDirectoryName(destPath);
                                    if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);
                                    
                                    bool downloaded = false;
                                    int maxRounds = 10;
                                    for (int round = 1; round <= maxRounds; round++)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        bool useMirror = (round % 2 == 1);
                                        string downloadUrl = useMirror ? mirrorUrl : officialUrl;
                                        ParallelDownloader currentDownloader = useMirror ? _mrpackMirrorDownloader : _mrpackDownloader;
                                        
                                        int capturedCompleted = Volatile.Read(ref missingCompleted);
                                        var result = await currentDownloader.DownloadFileAsync(
                                            downloadUrl, destPath, (percentage, speed) =>
                                            {
                                                string progressMsg = $"[{capturedCompleted}/{missingCount}] {pattern} {Math.Round(percentage, 2)}% ({speed})";
                                                _ = report(progressMsg, 99.9);
                                            }, 1000, ct);
                                            
                                        if (result.Success)
                                        {
                                            downloaded = true;
                                            break;
                                        }
                                        
                                        await Task.Delay(TimeSpan.FromSeconds(2), ct);
                                    }
                                    
                                    if (!downloaded)
                                    {
                                        throw Msg("尝试 {0} 轮下载后仍然失败", maxRounds).AsException();
                                    }
                                    
                                    int completed = Interlocked.Increment(ref missingCompleted);
                                    await report(Msg("补全模组 ({0}/{1}): {2}", completed, missingCount, pattern), 99.9);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "补全缺失模组失败: {Pattern}", missingMod["pattern"]?.ToString());
                        }
                    });
                    
                    await Task.WhenAll(missingDownloadTasks);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "处理 missing_mods_checker.json 失败");
                }
            }

            await report(Msg("mrpack 服务端包安装完成。"), 99.9);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清理 mrpack 临时目录失败: {Path}", stagingDir);
            }
        }
    }

    private static double GetMrpackDownloadProgress(double completed, int total)
    {
        if (total <= 0) return 85.0;
        return Math.Min(85.0, Math.Clamp(completed, 0, total) * 85.0 / total);
    }

    private static double GetMrpackProcessingProgress(int completed, int total, double start, double range)
    {
        if (total <= 0) return Math.Min(99.9, start + range);
        return Math.Min(99.9, start + Math.Clamp(completed, 0, total) * range / total);
    }

    /// <summary>
    /// 基岩版服务端权限处理
    /// </summary>
    public async Task ChmodBedrockServerAsync(string serverId, string targetDir, ReportProgress report)
    {
        try
        {
            if (PlatFormServices.GetOs() != "Linux") return;
            string binPath = Path.Combine(targetDir, "bedrock_server");

            if (File.Exists(binPath))
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "chmod",
                    Arguments = $"+x \"{binPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };

                using var process = System.Diagnostics.Process.Start(psi);
                if (process != null)
                {
                    await process.WaitForExitAsync();
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// 处理 Java 环境
    /// </summary>
    public async Task EnsureJavaAsync(string serverId, string javaConfig, ReportProgress report, CancellationToken? ct)
    {
        if (string.IsNullOrEmpty(javaConfig) || !javaConfig.Contains("MSLX://Java/")) return;

        string javaVersion = javaConfig.Replace("MSLX://Java/", "");
        string javaBaseDir = Path.Combine(IConfigBase.GetAppDataPath(), "Tools", "Java");
        string finalJavaDir = Path.Combine(javaBaseDir, javaVersion);
        string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";
        string javaPath = Path.Combine(finalJavaDir, "bin", javaExec);

        if (File.Exists(javaPath))
        {
            await report(Msg("Java {0} 已存在，无需下载。", javaVersion), 0);
            return;
        }

        // 需要下载
        await report(Msg("正在获取 Java {0} 下载信息...", javaVersion), 0);

        // 调用API获取下载地址
        var response = await MSLApi.GetAsync($"/download/jdk/{javaVersion}",
            new Dictionary<string, string>
            {
                { "arch", PlatFormServices.GetOsArch().Replace("amd64", "x64") },
                { "os", PlatFormServices.GetOs().ToLower().Replace("os", "") }
            });

        if (!response.IsSuccessStatusCode)
        {
            await report(Msg("获取 Java 信息失败: {0}", response.ResponseException), -1, true);
            throw new Exception("Java download info fetch failed");
        }

        JObject downloadInfo = JObject.Parse(response.Content);
        string? url = downloadInfo["data"]?["url"]?.ToString();
        string? sha256 = downloadInfo["data"]?["sha256"]?.ToString();
        string fileName = $"{javaVersion}{ResolveJavaArchiveExtension(url, PlatFormServices.GetOs())}";
        string savePath = Path.Combine(javaBaseDir, fileName);

        Directory.CreateDirectory(javaBaseDir);

        // 下载
        bool success = await DownloadAndValidateAsync(url, savePath, $"Java {javaVersion}", sha256, report, ct);
        ct?.ThrowIfCancellationRequested();
        if (!success) throw new Exception("Java download failed");

        // 解压
        try
        {
            await report(Msg("正在配置 Java {0} 环境...", javaVersion), 99.99);
            await ExtractJavaSmartAsync(savePath, javaVersion, javaBaseDir);
            await report(Msg("Java {0} 部署成功！", javaVersion), 99.9);
        }
        catch (Exception ex)
        {
            await report(Msg("Java 解压失败: {0}", TaskText.FromException(ex)), -1, true, ex);
            throw;
        }
    }

    /// <summary>
    /// 处理 Docker 运行镜像的检测与拉取
    /// </summary>
    public async Task PullImageIfNeededAsync(string serverId, string realImageName, ReportProgress report)
    {
        if (string.IsNullOrWhiteSpace(realImageName)) return;

        await report(Msg("正在检测本地是否存在镜像 [{0}]...", realImageName.Replace("docker.mslmc.cn/xiaoyululu/", "")), 0);

        bool imageExists = false;
        try
        {
            var checkResult = await Cli.Wrap("docker")
                .WithArguments(new[] { "inspect", "--type=image", realImageName })
                .WithValidation(CliWrap.CommandResultValidation.None)
                .ExecuteAsync();

            imageExists = checkResult.ExitCode == 0;
        }
        catch (Exception)
        {
            await report(Msg("未检测到本地 Docker 守护进程，请确保宿主机已正确安装并拉起 Docker 服务！"), -1, true);
            throw new Exception("Docker daemon not running");
        }

        if (imageExists)
        {
            await report(Msg("Docker 镜像 [{0}] 本地已存在，跳过拉取流。", realImageName.Replace("docker.mslmc.cn/xiaoyululu/", "")), 0);
            return;
        }

        await report(Msg("本地未发现镜像，开始从 Registry 仓库拉取 [{0}]...", realImageName.Replace("docker.mslmc.cn/xiaoyululu/", "")), 5);

        try
        {
            var cmd = CliWrap.Cli.Wrap("docker")
                .WithArguments(new[] { "pull", realImageName })
                .WithValidation(CliWrap.CommandResultValidation.None);

            await foreach (var cmdEvent in cmd.ListenAsync())
            {
                if (cmdEvent is CliWrap.EventStream.StandardOutputCommandEvent outEvent)
                {
                    var output = outEvent.Text?.Trim();
                    if (string.IsNullOrWhiteSpace(output)) continue;

                    if (output.Contains("Pulling from"))
                    {
                        await report(Msg("正在初始化镜像层级下载链..."), 15);
                    }
                    else if (output.Contains("Extracting"))
                    {
                        await report(Msg("正在解压并校验镜像层... {0}", FormatDockerLine(output)), 70);
                    }
                    else if (output.Contains("Download complete"))
                    {
                        await report(Msg("镜像分层数据下载完成..."), 85);
                    }
                    else if (output.Contains("Status: Downloaded newer image") || output.Contains("Image is up to date"))
                    {
                        await report(Msg("全量镜像下载成功！"), 95);
                    }
                    else
                    {
                        string clipLog = output.Length > 35 ? output.Substring(0, 35) + "..." : output;
                        await report($"[Docker] {clipLog}", 40);
                    }
                }
                else if (cmdEvent is CliWrap.EventStream.StandardErrorCommandEvent errEvent)
                {
                    if (!string.IsNullOrWhiteSpace(errEvent.Text))
                    {
                        _logger.LogWarning("[Docker-Pull-Error] {Err}", errEvent.Text);
                    }
                }
            }

            await report(Msg("Docker 镜像 [{0}] 部署成功！", realImageName.Replace("docker.mslmc.cn/xiaoyululu/", "")), 99);
        }
        catch (Exception ex)
        {
            await report(Msg("Docker 镜像拉取失败：{0}。请检查代理网络或 Registry 仓库配置。", TaskText.FromException(ex)), -1, true, ex);
            throw;
        }
    }

    private static TaskText FormatDockerLine(string line)
    {
        try
        {
            return line.Length > 20 ? line.Substring(0, 20) : line;
        }
        catch { return Msg("处理中..."); }
    }

    /// <summary>
    /// 部署核心文件 (支持用户上传 或 远程下载)
    /// </summary>
    public async Task DeployCoreAsync(string serverId, string baseDir, string coreName, string? userUploadKey,
        string? downloadUrl, string? sha256, ReportProgress report, CancellationToken? ct)
    {
        await MSLApi.RefreshDownloadDomainAsync();
        string destPath = Path.Combine(baseDir, coreName);
        Directory.CreateDirectory(baseDir);

        // 用户上传
        if (!string.IsNullOrEmpty(userUploadKey))
        {
            string tempFilePath = Path.Combine(IConfigBase.GetAppDataPath(), "Temp", "Uploads", userUploadKey + ".tmp");
            if (File.Exists(tempFilePath))
            {
                try
                {
                    File.Move(tempFilePath, destPath, true);
                    await report(Msg("用户核心文件部署完成。"), 99.9);
                    return;
                }
                catch (Exception ex)
                {
                    await report(Msg("部署用户文件失败: {0}", TaskText.FromException(ex)), -1, true, ex);
                    throw;
                }
            }
            else
            {
                await report(Msg("上传的核心文件已过期！"), -1, true);
                throw new FileNotFoundException("User uploaded core not found");
            }
        }

        // 下载核心
        if (!string.IsNullOrEmpty(downloadUrl))
        {
            bool success = await DownloadAndValidateAsync(downloadUrl, destPath, Msg("服务端核心"), sha256, report, ct);
            ct?.ThrowIfCancellationRequested();
            if (!success) throw new Exception("Core download failed");
            await report(Msg("核心下载完成。"), 99.9);
        }

        // 自动处理原版服务端依赖
        try
        {
            string targetCoreName = string.Empty;
            string targetVersion = string.Empty;

            if (coreName.Contains("-"))
            {
                string[] parts = coreName.Split('-');

                targetCoreName = parts[0];
                targetVersion = parts[^1].Replace(".jar", string.Empty);
            }

            if (!string.IsNullOrEmpty(targetCoreName) && !string.IsNullOrEmpty(targetVersion))
            {
                switch (targetCoreName.ToLower())
                {
                    case "vanilla":
                        await DownloadVanilla(Path.Combine(baseDir, ".fabric", "server"), $"{targetVersion}-server.jar",
                            targetVersion, report, ct);
                        break;
                    case "paper":
                    case "leaves":
                    case "folia":
                    case "purpur":
                    case "leaf":
                        await DownloadVanilla(Path.Combine(baseDir, "cache"), $"mojang_{targetVersion}.jar",
                            targetVersion, report, ct);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            await report(Msg("处理原版服务端依赖失败: {0}", TaskText.FromException(ex)), 0);
            // 不需要抛出异常 这不影响正常安装
        }
    }

    /// 处理原版服务端的安装方法
    private async Task DownloadVanilla(string path, string filename, string version, ReportProgress report, CancellationToken? ct)
    {
        await report(Msg("正在下载原版服务端作为依赖···"), 0);
        HttpService.HttpResponse downResponse = await MSLApi.GetAsync("/download/server/vanilla/" + version, null);
        if (downResponse.IsSuccessStatusCode)
        {
            JObject downContext = JObject.Parse(downResponse.Content!);
            string downUrl = downContext["data"]?["url"]?.ToString() ?? string.Empty;
            string sha256Exp = downContext["data"]?["sha256"]?.ToString() ?? string.Empty;

            bool success = await DownloadAndValidateAsync(downUrl, Path.Combine(path, filename), Msg("{0} 原版服务端", version),
                sha256Exp, report, ct);
            ct?.ThrowIfCancellationRequested();
            if (!success) throw Msg("下载原版服务端依赖失败").AsException();
            await report(Msg("原版服务端依赖下载成功。"), 99.9);
        }
        else
        {
            throw Msg("获取Vanilla端下载信息失败！").AsException();
        }
    }

    /// <summary>
    /// 安装 NeoForge/Forge
    /// 返回值: 如果安装成功并需要修改启动命令，返回新的启动参数(args)；否则返回 null
    /// </summary>
    public async Task<string?> InstallForgeIfNeededAsync(string serverId, string baseDir, string coreName,
        string javaConfig, ReportProgress report, string dockerImagePath = "MSLX://DockerImage/Java/25")
    {
        try
        {
            bool useWindowsArgs = UseWindowsForgeArgs(OperatingSystem.IsWindows(), javaConfig);
            string? launchCore = ResolveForgeArgs(baseDir, coreName, useWindowsArgs);
            if (launchCore != null)
                return launchCore == coreName ? null : launchCore;

            if (!IsForgeInstaller(baseDir, coreName)) return null;

            _logger.LogInformation("开始 NeoForge/Forge 安装流程...");
            await report(Msg("准备运行 NeoForge/Forge 安装程序..."), 0);

            using var scope = _scopeFactory.CreateScope();
            var installer = scope.ServiceProvider.GetRequiredService<NeoForgeInstallerService>();

            // 桥接日志
            EventHandler<NeoForgeInstallerService.InstallLogEventArgs> logHandler = async (s, e) =>
            {
                await report(e.MessageText, e.Progress);
            };
            installer.OnLog += logHandler;

            // 解析真实的 Java 路径
            string javaPath = javaConfig;
            if (javaConfig.Contains("MSLX://Java/"))
            {
                string version = javaConfig.Replace("MSLX://Java/", "");
                javaPath = Path.Combine(IConfigBase.GetAppDataPath(), "Tools", "Java", version, "bin",
                    PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java");
            }

            (bool success, string? mcVersion) = await installer.InstallNeoForge(baseDir, coreName, javaPath, dockerImagePath);
            installer.OnLog -= logHandler;

            if (success)
            {
                await report(Msg("NeoForge/Forge 安装程序执行完毕！"), 99);

                // 新版本Neoforge/Forge启动参数
                string runScript = Path.Combine(baseDir, useWindowsArgs ? "run.bat" : "run.sh");
                string launchArgs = ExtractNeoForgeArgsPath(runScript) ?? string.Empty;
                if (!string.IsNullOrEmpty(launchArgs))
                {
                    return ResolveForgeArgs(baseDir, launchArgs, useWindowsArgs) ?? launchArgs;
                }

                // 旧版本
                string legacyJar = FindLegacyForgeJar(baseDir, mcVersion, coreName);

                if (!string.IsNullOrEmpty(legacyJar))
                {
                    return legacyJar;
                }

                throw Msg("安装成功，但无法找到启动参数文件(run.bat)或旧版启动核心(forge-xxx.jar)！").AsException();
            }
            else
            {
                throw Msg("NeoForge 安装器返回失败状态。").AsException();
            }
        }
        catch (Exception ex)
        {
            await report(Msg("Forge 安装失败: {0}", TaskText.FromException(ex)), -1, true, ex);
            throw;
        }
    }

    internal static bool IsForgeInstaller(string baseDir, string core)
    {
        var fileName = Path.GetFileName(core);
        if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) ||
            !fileName.Contains("forge", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("arclight", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            using var jar = ZipFile.OpenRead(Path.Combine(baseDir, core));
            var profileEntry = jar.GetEntry("install_profile.json");
            if (profileEntry == null && !fileName.Contains("-installer", StringComparison.OrdinalIgnoreCase))
                return false;

            if (profileEntry != null)
            {
                using var reader = new StreamReader(profileEntry.Open());
                using var json = new JsonTextReader(reader);
                var profile = JObject.Load(json);
                if ((HasVersion(profile) && profile["processors"] is JArray) ||
                    (profile["install"] is JObject install && HasVersion(install) && profile["versionInfo"] is JObject))
                    return true;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            throw Msg("Forge / NeoForge JAR 无效：{0}", core).AsException(text => new InvalidDataException(text, ex));
        }

        throw Msg("Forge / NeoForge 安装包缺少有效的 install_profile.json：{0}", core).AsException(text => new InvalidDataException(text));

        static bool HasVersion(JObject profile) =>
            profile["minecraft"] is JValue { Type: JTokenType.String, Value: string version } &&
            !string.IsNullOrWhiteSpace(version);
    }

    internal static string? GetForgeArgsDirectory(string path)
    {
        var match = ForgeArgsPathPattern.Match(path);
        if (!match.Success) return null;

        var directory = match.Groups[1].Value;
        return directory.EndsWith("/.", StringComparison.Ordinal) || directory.EndsWith("/..", StringComparison.Ordinal)
            ? null
            : directory;
    }

    internal static string ForgeArgsFileName(bool isWindows) => isWindows ? "win_args.txt" : "unix_args.txt";

    internal static bool UseWindowsForgeArgs(bool isWindowsHost, string javaConfig) =>
        isWindowsHost &&
        !javaConfig.Equals("docker-java", StringComparison.OrdinalIgnoreCase) &&
        !javaConfig.Equals("docker-custom", StringComparison.OrdinalIgnoreCase);

    internal static string? ResolveForgeArgs(string baseDir, string core, bool useWindowsArgs)
    {
        if (!core.StartsWith('@')) return null;

        var selectedPath = core[1..].Replace('\\', '/');
        var directory = GetForgeArgsDirectory(selectedPath);
        if (directory == null) return null;

        var fileName = ForgeArgsFileName(useWindowsArgs);
        if (selectedPath.EndsWith('/' + fileName, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(baseDir, selectedPath)))
            return "@" + selectedPath;

        var path = $"{directory}/{fileName}";
        if (!File.Exists(Path.Combine(baseDir, path)))
            throw Msg("找不到当前运行环境所需的 Forge / NeoForge 启动参数文件：{0}", path).AsException(text => new FileNotFoundException(text, path));

        return "@" + path;
    }

    /// <summary>
    /// 部署 MCDReforged 实例：创建 server/ 布局、(可选)安装 MCDR、部署真实核心到 server/、生成 config.yml。
    /// </summary>
    public async Task DeployMcdrAsync(string serverId, McServerInfo.ServerInfo server, CreateServerRequest request,
        ReportProgress report, CancellationToken ct)
    {
        await report(Msg("正在部署 MCDReforged 实例..."), 5);

        string baseDir = server.Base;
        string serverDir = Path.Combine(baseDir, "server");
        Directory.CreateDirectory(serverDir);
        Directory.CreateDirectory(Path.Combine(baseDir, "plugins")); // MCDR 插件目录(与 server/plugins 不同)

        bool isDocker = "docker-custom".Equals(request.java, StringComparison.OrdinalIgnoreCase);

        if (isDocker)
        {
            await report(Msg("检测到 Docker 部署模式，使用容器内置 Python 及 MCDR 环境。"), 10);
        }
        else
        {
            // 验证python环境
            string python = string.IsNullOrWhiteSpace(request.mcdrPython) ? "python" : request.mcdrPython.Trim();
            var (pyOk, pyVer) = await TryGetPythonVersionAsync(python);
            if (pyOk)
            {
                await report(Msg("检测到 Python: {0}", pyVer), 10);
            }
            else
            {
                await report(
                    Msg("⚠ 未能运行 Python ({0})，请确认已安装 Python 3.8+ 且可通过该命令调用。实例仍会创建，你可稍后修复后再启动。", python),
                    10);
            }

            // 安装/更新mcdr
            if (request.mcdrInstall && pyOk)
            {
                await report(Msg("正在通过 pip 安装/更新 MCDReforged(耗时较长，请耐心等待)..."), 15);
                string pipArgs = "-m pip install -U mcdreforged";
                if (!string.IsNullOrWhiteSpace(request.mcdrPipMirror))
                {
                    pipArgs += $" -i {request.mcdrPipMirror.Trim()}";
                }
                if (!OperatingSystem.IsWindows())
                {
                    pipArgs += " --break-system-packages";
                }

                var (pipOk, _) = await RunCommandAsync(python, pipArgs, baseDir, report, "pip", 600000);
                await report(pipOk ? Msg("MCDReforged 安装完成。") : Msg("⚠ MCDReforged 自动安装失败，请稍后手动执行 pip install mcdreforged。"), 30);
            }
        }

        // java
        await EnsureJavaAsync(serverId, request.java ?? "", report, ct);

        // 服务器核心
        if (!string.IsNullOrEmpty(request.packageUrl))
        {
            string tmpKey = await DownloadPackageAsync(serverId, request.packageUrl, request.packageSha256, report, ct);
            await DeployPackageAsync(serverId, tmpKey, null, serverDir, report, ct);
            await ChmodBedrockServerAsync(serverId, serverDir, report);
        }

        if (!string.IsNullOrEmpty(request.packageFileKey) || !string.IsNullOrEmpty(request.packageLocalPath))
        {
            await DeployPackageAsync(serverId, request.packageFileKey, request.packageLocalPath, serverDir, report, ct);
        }

        if (!string.IsNullOrEmpty(request.core) && request.core != "none")
        {
            await DeployCoreAsync(serverId, serverDir, request.core, request.coreFileKey, request.coreUrl,
                request.coreSha256, report, ct);
        }

        // 启动指令
        string coreForCommand = (string.IsNullOrWhiteSpace(request.core) || request.core == "none")
            ? "server.jar"
            : request.core;

        // Forge/NeoForge 安装(在 server/ 内)
        string? forgeArgs = await InstallForgeIfNeededAsync(serverId, serverDir, request.core ?? "", request.java ?? "",
            report, server.DockerImage);
        if (!string.IsNullOrEmpty(forgeArgs))
        {
            coreForCommand = forgeArgs;
        }

        // mcdr config
        string javaToken = ResolveJavaExecPath(request.java);
        string handler = string.IsNullOrWhiteSpace(request.mcdrHandler)
            ? McdrConfigGenerator.InferHandler(request.core)
            : request.mcdrHandler.Trim();
        string startCommand =
            McdrConfigGenerator.BuildStartCommand(javaToken, request.minM, request.maxM, request.args, coreForCommand);

        var configOptions = new McdrConfigOptions
        {
            WorkingDirectory = "server",
            StartCommand = startCommand,
            Handler = handler,
            Encoding = "utf8",
            Decoding = "utf8",
            AdvancedConsole = false, // MSLX 重定向了 stdio，必须关闭
            PluginPipInstallExtraArgs = string.IsNullOrWhiteSpace(request.mcdrPipMirror)
                ? null
                : $"-i {request.mcdrPipMirror.Trim()}"
        };

        await File.WriteAllTextAsync(Path.Combine(baseDir, "config.yml"), McdrConfigGenerator.Generate(configOptions));

        string permPath = Path.Combine(baseDir, "permission.yml");
        if (!File.Exists(permPath))
        {
            await File.WriteAllTextAsync(permPath, McdrConfigGenerator.GenerateDefaultPermission());
        }

        await report(Msg("MCDR 配置已生成 (handler: {0})。", handler), 95);
    }

    /// <summary>
    /// 将 MSLX 的 Java 配置解析为可执行文件路径。
    /// </summary>
    private string ResolveJavaExecPath(string? javaConfig)
    {
        if (string.IsNullOrWhiteSpace(javaConfig) || javaConfig is "java" or "none" or "docker-java" or "docker-custom")
            return "java";

        if (javaConfig.StartsWith("MSLX://Java/"))
        {
            string version = javaConfig.Replace("MSLX://Java/", "");
            return Path.Combine(IConfigBase.GetAppDataPath(), "Tools", "Java", version, "bin",
                PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java");
        }

        return javaConfig;
    }

    /// <summary>
    /// 运行 {python} --version 检测 Python 是否可用。
    /// </summary>
    private async Task<(bool ok, string version)> TryGetPythonVersionAsync(string python)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = python,
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return (false, string.Empty);

            string so = await p.StandardOutput.ReadToEndAsync();
            string se = await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();

            return (p.ExitCode == 0, (so + se).Trim());
        }
        catch
        {
            return (false, string.Empty);
        }
    }

    /// <summary>
    /// 运行外部命令并将输出到进度回调。
    /// </summary>
    private async Task<(bool ok, string output)> RunCommandAsync(string fileName, string arguments, string? workingDir,
        ReportProgress report, string label, int timeoutMs = 600000)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDir ?? string.Empty,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";

            using var proc = new System.Diagnostics.Process { StartInfo = psi };
            DateTime last = DateTime.MinValue;

            void OnData(string? line)
            {
                if (line == null) return;
                lock (sb) sb.AppendLine(line);
                if ((DateTime.UtcNow - last).TotalMilliseconds > 400)
                {
                    last = DateTime.UtcNow;
                    _ = report($"[{label}] {line}", null);
                }
            }

            proc.OutputDataReceived += (_, e) => OnData(e.Data);
            proc.ErrorDataReceived += (_, e) => OnData(e.Data);

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(true); } catch { }
                return (false, sb.ToString());
            }

            return (proc.ExitCode == 0, sb.ToString());
        }
        catch (Exception ex)
        {
            return (false, sb.ToString() + "\n" + ex.Message);
        }
    }

    // 辅助方法
    public async Task<bool> DownloadAndValidateAsync(string? url, string savePath, TaskText itemName, string? sha256,
        ReportProgress report, CancellationToken? ct, HashAlgorithmName? hashAlgorithm = null)
    {
        if (string.IsNullOrEmpty(url)) return false;

        int threadCount = ParallelDownloader.GetConfiguredThreadCount();
        var downloadOpt = new DownloadConfiguration()
        {
            ChunkCount = threadCount,
            ParallelCount = threadCount,
            ParallelDownload = true,
            MaxTryAgainOnFailure = 5,
            RequestConfiguration =
                {
                    UserAgent = $"MSLX/{PlatFormServices.GetFormattedVersion()} Downloader/{ParallelDownloader.GetDownloaderVersion()} (.NET/{Environment.Version})"
                }
        };
        var downloader = new DownloadService(downloadOpt);

        var tcs = new TaskCompletionSource<bool>();
        DateTime lastReport = DateTime.MinValue;

        // 注册取消回调：当 CancellationToken 被触发时立即取消下载，无需等待进度事件
        using var cancellationReg = ct?.Register(() =>
        {
            _ = downloader.CancelTaskAsync();
            tcs.TrySetResult(false);
        });

        downloader.DownloadProgressChanged += async (s, e) =>
        {
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 1000)
            {
                lastReport = DateTime.UtcNow;
                await report(
                    Msg("下载 {0} 中... {1}% ({2}/s)", itemName, Math.Round(e.ProgressPercentage, 2), ConvertBytesToReadable(e.AverageBytesPerSecondSpeed)),
                    e.ProgressPercentage == 100 ? 99.9 : e.ProgressPercentage);
            }
        };

        downloader.DownloadFileCompleted += async (s, e) =>
        {
            if (e.Cancelled || e.Error != null)
            {
                TaskText errorMsg;
                switch(e.Error)
                {
                    case null:
                        errorMsg = Msg("{0} 下载失败: 未知错误", itemName);
                        break;
                    case TaskCanceledException _:
                    case OperationCanceledException _:
                        errorMsg = Msg("{0} 下载失败: 网络连接中断或超时，请检查网络后重试", itemName);
                        if(ct?.IsCancellationRequested == true)
                        {
                            errorMsg = Msg("{0} 下载已取消。", itemName);
                        }
                        break;
                    default:
                        errorMsg = Msg("{0} 下载失败: {1}", itemName, e.Error.Message);
                        break;
                }
                await report(errorMsg, -1, true, e.Error);
                tcs.TrySetResult(false);
            }
            else
            {
                if (!string.IsNullOrEmpty(sha256) &&
                    !await FileUtils.ValidateFileHashAsync(savePath, sha256, hashAlgorithm ?? HashAlgorithmName.SHA256))
                {
                    await report(Msg("{0} 校验失败！", itemName), -1, true);
                    try
                    {
                        File.Delete(savePath);
                    }
                    catch
                    {
                    }

                    tcs.TrySetResult(false);
                }
                else
                {
                    tcs.TrySetResult(true);
                }
            }
        };

        await downloader.DownloadFileTaskAsync(url, savePath);
        return await tcs.Task;
    }

    private string ConvertBytesToReadable(double bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        while (bytes >= 1024 && order < sizes.Length - 1)
        {
            order++;
            bytes = bytes / 1024;
        }

        return $"{bytes:0.##} {sizes[order]}";
    }

    /// <summary>
    /// 根据下载 URL 后缀解析 Java 压缩包扩展名，无法识别时回退到当前系统的默认格式
    /// </summary>
    public static string ResolveJavaArchiveExtension(string? downloadUrl, string os)
    {
        if (!string.IsNullOrWhiteSpace(downloadUrl))
        {
            string path = Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri)
                ? uri.AbsolutePath
                : downloadUrl;

            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return ".zip";
            }

            if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase))
            {
                return ".tar.gz";
            }
        }

        return os == "Windows" ? ".zip" : ".tar.gz";
    }

    public async Task ExtractJavaSmartAsync(string archivePath, string version, string baseDir)
    {
        string finalDestDir = Path.Combine(baseDir, version);
        string tempExtractPath = Path.Combine(Path.GetTempPath(), $"MSLX_Java_{Guid.NewGuid()}");

        try
        {
            Directory.CreateDirectory(tempExtractPath);

            // 优先通过文件头魔数判断格式，避免扩展名与实际包格式不一致
            byte[] header = new byte[2];
            int headerRead;
            using (var headerStream = File.OpenRead(archivePath))
            {
                headerRead = headerStream.Read(header, 0, 2);
            }

            bool isZipMagic = headerRead == 2 && header[0] == 0x50 && header[1] == 0x4B;
            bool isGzipMagic = headerRead == 2 && header[0] == 0x1F && header[1] == 0x8B;
            bool isZip = isZipMagic || (!isGzipMagic && archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            bool isGzipTar = isGzipMagic || (!isZipMagic &&
                (archivePath.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
                 archivePath.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)));

            // 解压逻辑
            if (isZip)
            {
                ZipFile.ExtractToDirectory(archivePath, tempExtractPath, overwriteFiles: true);
            }
            else if (isGzipTar)
            {
                using var fs = File.OpenRead(archivePath);
                using var gzip = new GZipStream(fs, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gzip, tempExtractPath, true);
            }
            else
            {
                throw Msg("不支持的 Java 压缩包格式: {0}", Path.GetFileName(archivePath)).AsException(text => new NotSupportedException(text));
            }

            // 寻找 JavaHome
            string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";
            string? validJavaHome = Directory.GetFiles(tempExtractPath, javaExec, SearchOption.AllDirectories)
                .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "bin",
                    StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Length)
                .Select(f => Directory.GetParent(Path.GetDirectoryName(f)!)?.FullName)
                .FirstOrDefault();

            if (string.IsNullOrEmpty(validJavaHome))
                throw Msg("无法在压缩包中定位到包含 {0} 的 bin 目录。", javaExec).AsException(text => new DirectoryNotFoundException(text));

            if (Directory.Exists(finalDestDir))
            {
                RemoveReadOnlyAttributes(finalDestDir);
                Directory.Delete(finalDestDir, true);
            }

            Directory.CreateDirectory(finalDestDir);

            RemoveReadOnlyAttributes(validJavaHome);

            // 复制目录结构
            foreach (string dirPath in Directory.GetDirectories(validJavaHome, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(dirPath.Replace(validJavaHome, finalDestDir));
            }

            // 复制文件
            foreach (string newPath in Directory.GetFiles(validJavaHome, "*.*", SearchOption.AllDirectories))
            {
                File.Copy(newPath, newPath.Replace(validJavaHome, finalDestDir), true);
            }

            // Unix 权限处理（.zip 解压后可能丢失可执行权限）
            if (PlatFormServices.GetOs() != "Windows")
            {
                try
                {
                    foreach (string relDir in new[] { "bin", Path.Combine("jre", "bin") })
                    {
                        string binPath = Path.Combine(finalDestDir, relDir);
                        if (Directory.Exists(binPath))
                        {
                            System.Diagnostics.Process.Start("chmod", $"-R +x \"{binPath}\"")?.WaitForExit();
                        }
                    }

                    foreach (string relHelper in new[] { Path.Combine("lib", "jspawnhelper"), Path.Combine("jre", "lib", "jspawnhelper") })
                    {
                        string helperPath = Path.Combine(finalDestDir, relHelper);
                        if (File.Exists(helperPath))
                        {
                            System.Diagnostics.Process.Start("chmod", $"+x \"{helperPath}\"")?.WaitForExit();
                        }
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            // 清理临时文件
            try
            {
                // 临时文件夹也要去只读，不然删不掉
                RemoveReadOnlyAttributes(tempExtractPath);
                Directory.Delete(tempExtractPath, true);
            }
            catch
            {
            }

            try
            {
                File.Delete(archivePath);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// 递归移除文件夹及文件的“只读”属性
    /// 解决 Linux/Docker 环境下 classes.jsa 无法被删除或覆盖的问题
    /// </summary>
    private void RemoveReadOnlyAttributes(string directoryPath)
    {
        if (!Directory.Exists(directoryPath)) return;

        var dirInfo = new DirectoryInfo(directoryPath);

        // 去掉文件夹本身的只读属性
        if ((dirInfo.Attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
        {
            dirInfo.Attributes &= ~FileAttributes.ReadOnly;
        }

        // 递归去掉所有文件的只读属性
        foreach (var file in dirInfo.GetFiles("*", SearchOption.AllDirectories))
        {
            if (file.IsReadOnly)
            {
                file.IsReadOnly = false;
            }
        }
    }

    public static string? ExtractNeoForgeArgsPath(string batFilePath)
    {
        if (string.IsNullOrEmpty(batFilePath) || !File.Exists(batFilePath)) return null;
        try
        {
            string batFileContent = File.ReadAllText(batFilePath);
            Match match = Regex.Match(batFileContent, @"java\s+@user_jvm_args\.txt\s+(@\S+)");
            return match.Success ? match.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 寻找旧版 Forge 的启动核心 Jar 
    /// </summary>
    /// <param name="dirPath">服务器根目录 (_base)</param>
    /// <param name="mcVer">游戏版本，如 1.12.2 (用于过滤)</param>
    /// <param name="installerName">安装包文件名 (用于排除)</param>
    /// <returns>相对路径文件名 或 null</returns>
    public static string? FindLegacyForgeJar(string dirPath, string mcVer, string installerName)
    {
        try
        {
            DirectoryInfo directoryInfo = new DirectoryInfo(dirPath);
            if (!directoryInfo.Exists) return null;

            FileInfo[] files = directoryInfo.GetFiles();

            bool IsCandidate(FileInfo f)
            {
                return f.Name.Contains(mcVer) &&
                       f.Name.EndsWith(".jar") &&
                       f.Name.Contains("forge", StringComparison.OrdinalIgnoreCase) &&
                       f.Name != installerName &&
                       !f.Name.Contains("installer") &&
                       !f.Name.Contains("shim") && // 新版 shim
                       !f.Name.Contains("server");
            }

            foreach (FileInfo file in files)
            {
                if (IsCandidate(file) && !file.Name.Contains("universal"))
                {
                    return file.FullName.Replace(dirPath + Path.DirectorySeparatorChar, "")
                        .Replace(dirPath + "\\", ""); // 返回相对路径
                }
            }

            foreach (FileInfo file in files)
            {
                if (IsCandidate(file))
                {
                    return file.FullName.Replace(dirPath + Path.DirectorySeparatorChar, "").Replace(dirPath + "\\", "");
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }
}
