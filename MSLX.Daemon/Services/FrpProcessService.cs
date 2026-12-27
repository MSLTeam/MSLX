using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Formats.Tar;
using System.Text;
using Downloader;
using Microsoft.AspNetCore.SignalR;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Interfaces;
using MSLX.SDK.IServices;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Services;

public class FrpProcessService : IFrpProcessService
{
    private readonly ILogger<IFrpProcessService> _logger;
    private readonly IHubContext<FrpConsoleHub> _hubContext; 
    private readonly IHostApplicationLifetime _appLifetime; 
    private readonly IMSLXEvents _events;

    // 用户http请求的httpclient
    private static readonly HttpClient _apiClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    public class FrpContext
    {
        public Process? Process { get; set; }
        public ConcurrentQueue<string> Logs { get; set; } = new();
        public bool IsInitializing { get; set; } = false; // 初始化中
        public bool UsingDefaultClient { get; set; } = false; // 是否使用内置默认Frpc
    }

    private readonly ConcurrentDictionary<int, FrpContext> _activeProcesses = new();
    private const int MaxLogLines = 200;
    private const string FrpcVersionConfigKey = "frpcVersion";
    private const string LegacyDefaultFrpcVersion = "0.69";
    private readonly SemaphoreSlim _frpcUpdateLock = new(1, 1);
    private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    
    private readonly string _frpcExecutablePath;
    private readonly string _toolsDir;

    public FrpProcessService(ILogger<IFrpProcessService> logger, IHubContext<FrpConsoleHub> hubContext, IHostApplicationLifetime appLifetime, IMSLXEvents events)
    {
        _logger = logger;
        _hubContext = hubContext;
        _appLifetime = appLifetime;
        _events = events;
        
        string baseDir = IConfigBase.GetAppDataPath();
        string exeName = PlatFormServices.GetOs() == "Windows" ? "frpc.exe" : "frpc";
        
        _toolsDir = Path.Combine(baseDir, "Tools");
        _frpcExecutablePath = Path.Combine(_toolsDir, exeName);

        // 生命周期事件（启动/退出）
        _appLifetime.ApplicationStopping.Register(StopAllFrp);
        _appLifetime.ApplicationStarted.Register(OnAppStarted);
    }

    public bool IsFrpRunning(int id)
    {
        if (_activeProcesses.TryGetValue(id, out var context))
        {
            // 初始化=运行中
            if (context.IsInitializing) return true;

            if (context.Process != null && !context.Process.HasExited)
            {
                return true;
            }
            // 只有确实退出了才移除
            _activeProcesses.TryRemove(id, out _);
        }
        return false;
    }

    /// <summary>
    /// 启动 FRP 进程 (非阻塞模式)
    /// </summary>
    public (bool success, string message) StartFrp(int id)
    {
        if (IsFrpRunning(id)) return (false, T("该隧道已经在运行中或正在启动中"));
        
        var frpConfig = IConfigBase.FrpList.GetFrpConfig(id);
        if (frpConfig == null) return (false, T("找不到指定的配置"));

        // 占位
        var context = new FrpContext { IsInitializing = true };
        _activeProcesses[id] = context;

        // 后台任务启动Frpc
        _ = Task.Run(async () => await InternalStartProcessAsync(id, context, frpConfig));

        // 返回数据
        string? clientPath = frpConfig["ClientPath"]?.ToString();
        string configFolder = Path.Combine(IConfigBase.GetAppDataPath(), "Configs", "Frpc", id.ToString());
        string exeName = PlatFormServices.GetOs() == "Windows" ? "frpc.exe" : "frpc";
        string localFolderClient = Path.Combine(configFolder, exeName);

        bool hasExecutable = (!string.IsNullOrWhiteSpace(clientPath) && File.Exists(clientPath)) 
            || File.Exists(localFolderClient) 
            || File.Exists(_frpcExecutablePath);

        if (!hasExecutable)
        {
            return (true, T("核心文件缺失，正在后台自动下载并启动，请留意日志窗口..."));
        }
        return (true, T("正在启动隧道..."));
    }
    
    // 下载启动Frpc
    private async Task InternalStartProcessAsync(int id, FrpContext context, JObject frpConfig)
    {
        try
        {
            // 配置文件
            string configType = frpConfig["ConfigType"]?.ToString() ?? "ini";
            string configFolder = Path.Combine(IConfigBase.GetAppDataPath(), "Configs", "Frpc", id.ToString());
            string configFilePath = Path.Combine(configFolder, $"frpc.{configType}");
        
            if (!File.Exists(configFilePath))
            {
                RecordLog(id, context, $">>> [MSLX-FrpcService] 配置文件不存在: {configFilePath}");
                _activeProcesses.TryRemove(id, out _);
                return;
            }

            // frpc解析：自定义路径 -> 隧道专属目录下的frpc -> 默认frpc
            string? customClient = frpConfig["ClientPath"]?.ToString();
            string exeName = PlatFormServices.GetOs() == "Windows" ? "frpc.exe" : "frpc";
            string localFolderClient = Path.Combine(configFolder, exeName);

            string targetExecutable = _frpcExecutablePath;
            bool isCustom = false;

            if (!string.IsNullOrWhiteSpace(customClient))
            {
                if (File.Exists(customClient))
                {
                    targetExecutable = customClient;
                    isCustom = true;
                    RecordLog(id, context, $">>> [MSLX-FrpcService] 使用自定义 Frpc 客户端: {targetExecutable}");
                }
                else
                {
                    RecordLog(id, context, $">>> [MSLX-FrpcService] 错误：指定的自定义 Frpc 客户端不存在: {customClient}");
                    _activeProcesses.TryRemove(id, out _);
                    return;
                }
            }
            else if (File.Exists(localFolderClient))
            {
                targetExecutable = localFolderClient;
                isCustom = true;
                RecordLog(id, context, $">>> [MSLX-FrpcService] 发现隧道专属 Frpc 客户端: {targetExecutable}");
            }

            if (!isCustom)
            {
                context.UsingDefaultClient = true;
                bool ready = await EnsureFrpcReadyAsync(id, context);
                if (!ready)
                {
                    RecordLog(id, context, ">>> [MSLX-FrpcService] 核心文件下载失败，启动终止。");
                    _activeProcesses.TryRemove(id, out _); // 移除占位
                    return;
                }
            }

            // 给个运行权限
            ExecutePermission.GrantExecutePermission(targetExecutable);

            // 开始启动！
            var startInfo = new ProcessStartInfo
            {
                FileName = targetExecutable,
                Arguments = $"-c \"{configFilePath}\"",
                RedirectStandardOutput = true, 
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var process = new Process { StartInfo = startInfo };
            
            // 绑定事件
            process.OutputDataReceived += (sender, e) => RecordLog(id, context, e.Data);
            process.ErrorDataReceived += (sender, e) => RecordLog(id, context, e.Data);
            
            string tunnelName = frpConfig["Name"]?.ToString() ?? id.ToString();
            string? serviceName = frpConfig["Service"]?.ToString();

            _events.PublishFrpStarting(new MSLX.SDK.Events.FrpStartingEventArgs
            {
                TunnelId = id,
                TunnelName = tunnelName,
                Service = serviceName,
                ConfigType = configType,
                Config = frpConfig
            });

            RecordLog(id, context, "[MSLX] 正在启动 Frpc 进程...");

            // 启动
            if (process.Start())
            {
                ProcessTracker.Track(process, true);
                context.Process = process;
                context.IsInitializing = false; // 初始化完成
                
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                process.EnableRaisingEvents = true;
                process.Exited += (s, ev) =>
                {
                    int exitCode = -1;
                    try { exitCode = process.ExitCode; } catch { }
                    _events.PublishFrpStopped(new MSLX.SDK.Events.FrpStoppedEventArgs
                    {
                        TunnelId = id,
                        TunnelName = tunnelName,
                        ExitCode = exitCode
                    });
                };
                
                _events.PublishFrpStarted(new MSLX.SDK.Events.FrpStartedEventArgs
                {
                    TunnelId = id,
                    TunnelName = tunnelName,
                    ProcessId = process.Id
                });

                _logger.LogInformation($"FRP 隧道 [{id}] 启动成功，PID: {process.Id}");
            }
            else
            {
                RecordLog(id, context, ">>> [MSLX-FrpcService] 进程启动失败！");
                _activeProcesses.TryRemove(id, out _);
            }
        }
        catch (Exception ex)
        {
            RecordLog(id, context, $">>> [MSLX-FrpcService] 启动流程发生未捕获异常: {ex.Message}");
            _logger.LogError(ex, $"FRP 隧道 [{id}] 启动异常");
            _activeProcesses.TryRemove(id, out _);
        }
    }

    private bool IsDefaultFrpcInUse(int excludeId)
    {
        return _activeProcesses.Any(kvp =>
            kvp.Key != excludeId &&
            kvp.Value.UsingDefaultClient &&
            kvp.Value.Process != null &&
            !kvp.Value.Process.HasExited);
    }

    private async Task<bool> EnsureFrpcReadyAsync(int id, FrpContext context)
    {
        await _frpcUpdateLock.WaitAsync();
        try
        {
            bool hasLocalFile = File.Exists(_frpcExecutablePath);
            if (!hasLocalFile)
            {
                RecordLog(id, context, ">>> [MSLX-FrpcService] 检测到 Frpc 核心文件缺失，准备开始自动下载...");
                bool downloadSuccess = await DownloadFrpcAsync(id, context, hasLocalFile: false);
                if (downloadSuccess)
                {
                    _lastUpdateCheckUtc = DateTime.UtcNow;
                    RecordLog(id, context, ">>> [MSLX-FrpcService] 核心文件准备就绪，正在启动...");
                }
                return downloadSuccess;
            }

            if (IsDefaultFrpcInUse(id))
            {
                RecordLog(id, context, ">>> [MSLX-FrpcService] 检测到已有隧道正在运行内置 Frpc，跳过本次更新检查。");
                return true;
            }

            if (DateTime.UtcNow - _lastUpdateCheckUtc < TimeSpan.FromSeconds(10))
            {
                return true;
            }

            _lastUpdateCheckUtc = DateTime.UtcNow;
            await DownloadFrpcAsync(id, context, hasLocalFile: true);
            return true;
        }
        finally
        {
            _frpcUpdateLock.Release();
        }
    }

    // 这里实现下载/更新Frpc逻辑
    private async Task<bool> DownloadFrpcAsync(int id, FrpContext context, bool hasLocalFile)
    {
        string? tempFileName = null;
        string localVersion = IConfigBase.Config.ReadConfigKey(FrpcVersionConfigKey)?.ToString()?.Trim() ?? "";
        if (hasLocalFile && string.IsNullOrEmpty(localVersion))
        {
            localVersion = LegacyDefaultFrpcVersion;
        }

        try
        {
            string os = PlatFormServices.GetOs();
            string arch = PlatFormServices.GetOsArch();

            // 不知道为什么还要兼容一下win7
            bool isWin7 = false;
            if (os == "Windows")
            {
                // 内核6.1
                var winVer = Environment.OSVersion.Version;
                if (winVer.Major == 6 && winVer.Minor == 1)
                {
                    isWin7 = true;
                }
            }

            RecordLog(id, context, hasLocalFile
                ? $">>> [MSLX-FrpcService] 正在检查 Frpc 更新 (当前版本: {localVersion})..."
                : $">>> [MSLX-FrpcService] 正在获取版本信息 (System: {os}, Arch: {arch}{(isWin7 ? ", Win7 Legacy" : "")})...");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(hasLocalFile ? 5 : 30));
            var jsonStr = await _apiClient.GetStringAsync("https://user.mslmc.net/api/frp/download", cts.Token);
            var apiResp = JObject.Parse(jsonStr);

            // 获取 cli 列表数组
            var cliList = apiResp["data"]?["cli"]?.ToObject<JArray>();
            if (cliList == null || !cliList.Any())
            {
                RecordLog(id, context, hasLocalFile
                    ? $">>> [MSLX-FrpcService] 检查更新失败：API 返回的版本列表为空，将使用本地版本 ({localVersion}) 启动。"
                    : ">>> [MSLX-FrpcService] 错误：API 返回的版本列表为空。");
                return hasLocalFile;
            }

            JToken? targetNode = null;

            if (isWin7)
            {
                if (!hasLocalFile)
                {
                    RecordLog(id, context, ">>> [MSLX-FrpcService] 检测到 Windows 7 系统，正在查找 Frpc 兼容版本 (0.51.2)...");
                    RecordLog(id, context, ">>> [MSLX-FrpcService] 此系统已经过时，建议你您升级到 Windows 10或者更高版本使用～");
                }
                // 查找0.51.2版本
                targetNode = cliList.FirstOrDefault(x => x["version"]?.ToString() == "0.51.2");

                if (targetNode == null)
                {
                    RecordLog(id, context, hasLocalFile
                        ? $">>> [MSLX-FrpcService] 未找到 0.51.2 兼容版本，将使用本地版本 ({localVersion}) 启动。"
                        : ">>> [MSLX-FrpcService] 警告：未找到 0.51.2 兼容版本，启动取消！");
                    return hasLocalFile;
                }
            }
            else
            {
                // 读取第一个 是最新版
                targetNode = cliList.First();
            }

            // 根据系统和架构获取下载节点
            var downloadNode = targetNode?["download"]?[os]?[arch];

            if (downloadNode == null)
            {
                RecordLog(id, context, hasLocalFile
                    ? $">>> [MSLX-FrpcService] 在版本 {targetNode?["version"]} 中未找到适配当前系统的下载项，将使用本地版本 ({localVersion}) 启动。"
                    : $">>> [MSLX-FrpcService] 错误：在版本 {targetNode?["version"]} 中未找到适配当前系统的下载项。");
                return hasLocalFile;
            }

            string downloadUrl = downloadNode["url"]?.ToString() ?? "";
            string version = targetNode?["version"]?.ToString()?.Trim() ?? "Unknown";

            if (string.IsNullOrEmpty(downloadUrl)) return hasLocalFile;

            if (hasLocalFile && string.Equals(localVersion, version, StringComparison.OrdinalIgnoreCase))
            {
                RecordLog(id, context, $">>> [MSLX-FrpcService] 当前 Frpc 已是最新版本 (Ver: {localVersion})。");
                return true;
            }

            RecordLog(id, context, hasLocalFile
                ? $">>> [MSLX-FrpcService] 发现新版本 Frpc ({localVersion} -> {version})，准备自动更新..."
                : $">>> [MSLX-FrpcService] 获取成功 (Ver: {version})，准备下载...");

            // 临时文件名
            tempFileName = Path.Combine(_toolsDir, $"frpc_temp_{Guid.NewGuid()}");
            if (downloadUrl.Contains(".zip")) tempFileName += ".zip";
            else if (downloadUrl.Contains(".tar.gz")) tempFileName += ".tar.gz";

            if (!Directory.Exists(_toolsDir)) Directory.CreateDirectory(_toolsDir);

            // 配置下载器
            var downloadOpt = new DownloadConfiguration { ChunkCount = 8, ParallelDownload = true };
            var downloader = new DownloadService(downloadOpt);

            DateTime lastReportTime = DateTime.MinValue;
            const int throttleMs = 1000; // 推送延迟

            downloader.DownloadProgressChanged += async (s, e) =>
            {
                if ((DateTime.UtcNow - lastReportTime).TotalMilliseconds > throttleMs)
                {
                    lastReportTime = DateTime.UtcNow;
                    double percent = Math.Round(e.ProgressPercentage, 1);
                    // 推送日志
                    await _hubContext.Clients.Group(id.ToString()).SendAsync("ReceiveLog", $">>> [MSLX-FrpcService] 下载 Frpc 核心中... {percent}% ({ConvertBytes(e.ReceivedBytesSize)}/{ConvertBytes(e.TotalBytesToReceive)})");
                }
            };

            bool isDownloadSuccess = false;
            string downloadError = "";

            downloader.DownloadFileCompleted += (s, e) =>
            {
                if (e.Cancelled) downloadError = T("下载被取消");
                else if (e.Error != null) downloadError = e.Error.Message;
                else isDownloadSuccess = true;
            };

            // 开始下载
            await downloader.DownloadFileTaskAsync(downloadUrl, tempFileName);

            if (!isDownloadSuccess)
            {
                RecordLog(id, context, hasLocalFile
                    ? $">>> [MSLX-FrpcService] 更新下载失败 ({downloadError})，将回退使用本地版本 ({localVersion}) 启动。"
                    : $">>> [MSLX-FrpcService] 下载失败: {downloadError}");
                return hasLocalFile;
            }

            RecordLog(id, context, ">>> [MSLX-FrpcService] 下载完成，正在解压...");

            bool extractSuccess = ExtractCoreFile(tempFileName, _toolsDir, os);

            if (extractSuccess)
            {
                IConfigBase.Config.WriteConfigKey(FrpcVersionConfigKey, version);
                RecordLog(id, context, $">>> [MSLX-FrpcService] Frpc 核心文件{(hasLocalFile ? "更新" : "安装")}成功 (Ver: {version})！");
                return true;
            }
            else
            {
                RecordLog(id, context, hasLocalFile
                    ? $">>> [MSLX-FrpcService] Frpc 更新解压失败，将回退使用本地版本 ({localVersion}) 启动。"
                    : ">>> [MSLX-FrpcService] Frpc 安装失败：未在压缩包中找到核心文件。");
                return hasLocalFile;
            }
        }
        catch (Exception ex)
        {
            RecordLog(id, context, hasLocalFile
                ? $">>> [MSLX-FrpcService] 检查/更新 Frpc 异常 ({ex.Message})，将回退使用本地版本 ({localVersion}) 启动。"
                : $">>> [MSLX-FrpcService] 自动下载流程异常: {ex.Message}");
            return hasLocalFile;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempFileName))
            {
                try { if (File.Exists(tempFileName)) File.Delete(tempFileName); } catch { }
            }
        }
    }

    /// <summary>
    /// 解压逻辑：支持 Zip 和 Tar.gz
    /// </summary>
    private bool ExtractCoreFile(string archivePath, string destDir, string os)
    {
        string targetFileName = os == "Windows" ? "frpc.exe" : "frpc";
        string destPath = Path.Combine(destDir, targetFileName);
        string tempDestPath = destPath + $".{Guid.NewGuid():N}.tmp";
        bool found = false;

        try
        {
            using var fs = File.OpenRead(archivePath);

            if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                foreach (var entry in archive.Entries)
                {
                    if (entry.Name.Equals(targetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(tempDestPath, overwrite: true);
                        found = true;
                        break;
                    }
                }
            }
            else 
            {
                // Linux/Mac Tar.gz
                using var gzip = new GZipStream(fs, CompressionMode.Decompress);
                using var tar = new TarReader(gzip);
                
                TarEntry? entry;
                while ((entry = tar.GetNextEntry()) != null)
                {
                    if (entry.DataStream == null) continue;
                    string entryName = Path.GetFileName(entry.Name); // Flatten path
                    if (entryName.Equals(targetFileName, StringComparison.Ordinal))
                    {
                        entry.ExtractToFile(tempDestPath, overwrite: true);
                        found = true;
                        break;
                    }
                }
            }

            if (found)
            {
                File.Move(tempDestPath, destPath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "解压核心文件时出错");
            found = false;
        }
        finally
        {
            try { if (File.Exists(tempDestPath)) File.Delete(tempDestPath); } catch { }
        }
        return found;
    }

    public bool StopFrp(int id)
    {
        if (_activeProcesses.TryRemove(id, out var context))
        {
            var frpConfig = IConfigBase.FrpList.GetFrpConfig(id);
            string tunnelName = frpConfig?["Name"]?.ToString() ?? id.ToString();
            _events.PublishFrpStopping(new MSLX.SDK.Events.FrpStoppingEventArgs
            {
                TunnelId = id,
                TunnelName = tunnelName
            });

            try
            {
                if (context.Process != null && !context.Process.HasExited)
                {
                    context.Process.Kill(true); 
                    context.Process.WaitForExit(1000); 
                }
                RecordLog(id, context, "[MSLX] Frpc进程已经退出...");
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "停止进程时出错");
            }
        }
        return false;
    }

    public List<string> GetLogs(int id)
    {
        if (_activeProcesses.TryGetValue(id, out var context))
        {
            return context.Logs.ToList();
        }
        return new List<string>();
    }

    private void StopAllFrp()
    {
        if (_activeProcesses.IsEmpty) return;
        foreach (var kvp in _activeProcesses)
        {
            try
            {
                var context = kvp.Value;
                if (context.Process != null && !context.Process.HasExited) context.Process.Kill(true);
            }
            catch { }
        }
        _activeProcesses.Clear();
    }

    private void OnAppStarted()
    {
        Task.Run(async () =>
        {
            try
            {
                //await Task.Delay(500);

                _logger.LogInformation("[AutoStart] 正在检查 FRP 隧道自启动配置...");

                var configToken = IConfigBase.Config.ReadConfigKey("frpAutoStartList");
                var autoStartIds = configToken?.ToObject<List<int>>() ?? new List<int>();

                var tagsToken = IConfigBase.Config.ReadConfigKey("frpAutoStartTags");
                var autoStartTags = tagsToken?.ToObject<List<string>>() ?? new List<string>();

                var tunnelsToStart = new HashSet<int>(autoStartIds.Where(id => IConfigBase.FrpList.IsFrpIdValid(id)));

                if (autoStartTags.Count > 0)
                {
                    var tagSet = new HashSet<string>(autoStartTags, StringComparer.OrdinalIgnoreCase);
                    var allTunnels = IConfigBase.FrpList.GetFrpList();
                    foreach (var item in allTunnels)
                    {
                        int id = item["ID"]?.Value<int>() ?? 0;
                        if (id <= 0 || !IConfigBase.FrpList.IsFrpIdValid(id)) continue;

                        var rawTags = item["Tags"];
                        List<string> tunnelTags = rawTags switch
                        {
                            JArray arr => arr.Select(t => t.ToString()).ToList(),
                            JValue val when val.Value is string str => str.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                            _ => new List<string>()
                        };

                        if (tunnelTags.Any(t => tagSet.Contains(t)))
                        {
                            tunnelsToStart.Add(id);
                        }
                    }
                }

                if (tunnelsToStart.Count == 0) return;

                int count = 0;
                foreach (var id in tunnelsToStart)
                {
                    _logger.LogInformation($"[AutoStart] 正在启动 FRP 隧道 [{id}]...");

                    var (success, msg) = StartFrp(id);

                    if (success)
                    {
                        count++;
                        await Task.Delay(1000);
                    }
                    else
                    {
                        _logger.LogWarning($"[AutoStart] 隧道 [{id}] 启动失败: {msg}");
                    }
                }

                if (count > 0)
                    _logger.LogInformation($"[AutoStart] FRP 自启动流程完成，共启动 {count} 个隧道。");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AutoStart] FRP 自启动流程发生异常");
            }
        });
    }

    private void RecordLog(int frpId, FrpContext context, string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return;
        
        context.Logs.Enqueue(data);
        while (context.Logs.Count > MaxLogLines) context.Logs.TryDequeue(out _);
        _hubContext.Clients.Group(frpId.ToString()).SendAsync("ReceiveLog", data);

        _events.PublishFrpLogReceived(new MSLX.SDK.Events.FrpLogEventArgs
        {
            TunnelId = frpId,
            LogLine = data
        });
    }
    
    private string ConvertBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / 1024.0 / 1024.0:F1} MB";
    }

    /*
    private void GrantExecutePermission(string filePath)
    {
        string os = PlatFormServices.GetOs();
        if (os == "Windows") return;
        try
        {
            var info = new ProcessStartInfo { FileName = "chmod", Arguments = $"+x \"{filePath}\"", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var proc = Process.Start(info);
            proc?.WaitForExit();
        }
        catch { }
    }
    */
}