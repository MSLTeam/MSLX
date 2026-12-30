using System.Buffers;
using System.IO.Compression;
using System.Text;
using ICSharpCode.SharpZipLib.Checksum;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;

namespace MSLX.Daemon.Services.InstanceServices;

internal static class BackupArchive
{
    internal const string FilePattern = "mslx-backup_*.zip";
    internal static object CatalogLock { get; } = new();

    internal static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static string GetDirectory(McServerInfo.ServerInfo server) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(server.BackupPath switch
        {
            "MSLX://Backup/Data" => Path.Combine(IConfigBase.GetAppDataPath(), "Backups", $"Backups_{server.Name}_{server.ID}"),
            null or "" or "MSLX://Backup/Instance" => Path.Combine(server.Base, "mslx-backups"),
            _ => server.BackupPath
        }));

    internal static McServerInfo.ServerInfo? FindSharedBackupInstance(
        McServerInfo.ServerInfo server, IEnumerable<McServerInfo.ServerInfo> allServers)
    {
        string targetDir = GetDirectory(server);
        foreach (var other in allServers)
        {
            if (other.ID == server.ID) continue;
            try
            {
                if (string.Equals(GetDirectory(other), targetDir, PathComparison))
                    return other;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    internal static string GetPath(McServerInfo.ServerInfo server, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !name.StartsWith("mslx-backup_", StringComparison.OrdinalIgnoreCase) ||
            !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw Msg("备份文件名无效").AsException(text => new ArgumentException(text));

        var directory = GetDirectory(server);
        var path = Path.Combine(directory, name);
        EnsureNoLinks(IsWithin(server.Base, path) ? server.Base : directory, path);
        return path;
    }

    internal static bool IsWithin(string parent, string path)
    {
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return path.Equals(parent, PathComparison) ||
               path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
                   PathComparison);
    }

    internal static void EnsureNoLinks(string root, string path)
    {
        // First establish containment with the host's path semantics.
        string relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw Msg("路径超出允许的目录").AsException(text => new IOException(text));

        Check(root);
        if (relative == ".") return;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            root = Path.Combine(root, segment);
            Check(root);
        }

        static void Check(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw Msg("备份或存档路径包含链接: {0}", path).AsException(text => new IOException(text));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static async Task ProcessAsync(string path, string? destination, CancellationToken ct,
        Action<int>? progress = null, Func<IReadOnlyList<(string Name, bool Directory)>, string>? selectDestination = null)
    {
        ct.ThrowIfCancellationRequested();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entries = new List<(ZipArchiveEntry Entry, string Name, bool Directory)>();
        var names = new Dictionary<string, (string Name, bool Directory, bool Explicit)>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith('/');
            if (directory) name = name[..^1];
            var segments = name.Split('/');
            if (segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                    segment.EndsWith('.') || segment.EndsWith(' ') ||
                    segment.Any(character => char.IsControl(character) || "<>:|\"?*".Contains(character)) ||
                    IsDeviceName(segment)) ||
                (entry.ExternalAttributes & ((int)FileAttributes.ReparsePoint)) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                entry.IsEncrypted || (directory && entry.Length != 0))
                throw Msg("ZIP 包含不支持的条目: {0}", entry.FullName).AsException(text => new InvalidDataException(text));

            string key = "";
            for (int index = 0; index < segments.Length; index++)
            {
                key += (index == 0 ? "" : "/") + segments[index];
                bool isEntry = index == segments.Length - 1;
                bool isDirectory = !isEntry || directory;
                string normalizedKey = key.Normalize(NormalizationForm.FormC);
                if (names.TryGetValue(normalizedKey, out var previous) &&
                    (previous.Name != key || !previous.Directory || !isDirectory || (isEntry && previous.Explicit)))
                    throw Msg("ZIP 内存在重复或冲突的路径: {0}", entry.FullName).AsException(text => new InvalidDataException(text));
                if (isEntry || !names.ContainsKey(normalizedKey))
                    names[normalizedKey] = (key, isDirectory, isEntry);
            }

            entries.Add((entry, name, directory));
        }

        if (!entries.Any(item => !item.Directory))
            throw Msg("ZIP 中没有存档文件").AsException(text => new InvalidDataException(text));

        if (selectDestination != null)
        {
            var roots = names.Values.Where(item => !item.Name.Contains('/'))
                .Select(item => (item.Name, item.Directory)).ToList();
            destination = selectDestination(roots);
        }

        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int lastPercent = -1;
            for (int index = 0; index < entries.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var (entry, name, directory) = entries[index];
                string? target = destination == null ? null : Path.Combine(destination, name);
                if (target != null) EnsureNoLinks(destination!, target);
                if (directory)
                {
                    if (target != null) Directory.CreateDirectory(target);
                }
                else
                {
                    if (target != null) Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var output = target == null ? null :
                        new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var input = entry.Open();
                    var crc = new Crc32();
                    long length = 0;
                    int count;
                    while ((count = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
                    {
                        length += count;
                        if (length > entry.Length) throw InvalidEntry(name);
                        crc.Update(new ArraySegment<byte>(buffer, 0, count));
                        if (output != null) await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                    if (length != entry.Length || crc.Value != entry.Crc32) throw InvalidEntry(name);
                }

                int percent = (int)((index + 1L) * 100 / entries.Count);
                if (percent != lastPercent) progress?.Invoke(percent);
                lastPercent = percent;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static bool HasBedrockExecutable(string directory) =>
        File.Exists(Path.Combine(directory, "bedrock_server")) ||
        File.Exists(Path.Combine(directory, "bedrock_server.exe"));

    internal static string[] GetWorldDirectories(string candidate) =>
        [candidate, candidate + "_nether", candidate + "_the_end"];

    internal static List<string> GetWorldCandidates(
        McServerInfo.ServerInfo server,
        string serverDir,
        bool isBedrock,
        bool forRestore = false,
        ILogger? logger = null)
    {
        var candidates = new List<string>();
        var comparison = PathComparison;

        void AddCandidate(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!candidates.Any(existing => string.Equals(existing, full, comparison)))
            {
                candidates.Add(full);
            }
        }

        if (!isBedrock)
        {
            try
            {
                var serverPropertiesPath = ServerPropertiesPathUtils.ResolveFullPath(server);
                var levelName = TryReadLevelName(server, serverPropertiesPath, logger);
                if (!string.IsNullOrEmpty(levelName))
                {
                    var check = FileUtils.GetSafePath(serverDir, levelName);
                    if (check.IsSafe) AddCandidate(check.FullPath);
                    if (forRestore) return candidates;
                }
            }
            catch (ArgumentException ex) when (!forRestore)
            {
                logger?.LogWarning(ex, "解析 server.properties 路径失败，备份将尝试回退路径");
            }
        }
        else
        {
            AddCandidate(Path.Combine(serverDir, "worlds"));
        }

        // 实例配置的世界路径（如 MCDR 默认 "server/world" 或自定义 "saves/world"）
        try
        {
            string defaultWorld = isBedrock ? "worlds" : "world";
            string configuredWorldRel = ServerPropertiesPathUtils.NormalizeRelativePath(
                server.WorldPath, defaultWorld, Msg("地图目录路径无效"));
            var check = FileUtils.GetSafePath(server.Base, configuredWorldRel);
            if (check.IsSafe) AddCandidate(check.FullPath);
        }
        catch (ArgumentException ex)
        {
            logger?.LogWarning(ex, "解析实例 WorldPath 失败，备份将尝试回退路径");
        }

        AddCandidate(Path.Combine(serverDir, isBedrock ? "worlds" : "world"));

        // 兼容未配置 server/ 子路径的旧版或手动导入 MCDR 实例
        string normalizedBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(server.Base));
        string normalizedServerDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(serverDir));
        if (string.Equals(normalizedBase, normalizedServerDir, comparison) &&
            (server.Args ?? string.Empty).Contains("mcdreforged", StringComparison.OrdinalIgnoreCase))
        {
            string mcdrServerDir = Path.Combine(server.Base, "server");
            if (Directory.Exists(mcdrServerDir))
            {
                if (!isBedrock)
                {
                    var levelName = TryReadLevelName(server, Path.Combine(mcdrServerDir, "server.properties"), logger);
                    if (!string.IsNullOrEmpty(levelName))
                    {
                        var check = FileUtils.GetSafePath(mcdrServerDir, levelName);
                        if (check.IsSafe) AddCandidate(check.FullPath);
                        if (forRestore) return check.IsSafe ? [check.FullPath] : [];
                    }
                }
                AddCandidate(Path.Combine(mcdrServerDir, isBedrock ? "worlds" : "world"));
            }
        }

        return candidates;
    }

    internal static string? TryReadLevelName(McServerInfo.ServerInfo server, string propertiesPath, ILogger? logger = null)
    {
        if (!File.Exists(propertiesPath)) return null;
        try
        {
            dynamic config = ServerPropertiesLoader.Load(propertiesPath, FileUtils.GetFileEncodingByString(server.FileEncoding));
            string? levelName = config.level_name;
            if (!string.IsNullOrWhiteSpace(levelName)) return levelName.Trim();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "读取 server.properties 的 level-name 失败: {Path}", propertiesPath);
        }
        return null;
    }

    private static InvalidDataException InvalidEntry(string name) =>
        Msg("ZIP 条目的长度或 CRC32 校验失败: {0}", name).AsException(text => new InvalidDataException(text));

    private static bool IsDeviceName(string segment)
    {
        string name = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" ||
               (name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) &&
                "123456789¹²³".Contains(name[3]));
    }
}
