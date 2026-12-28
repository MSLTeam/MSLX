using System.IO.Compression;
using MSLX.Daemon.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Services.DeployServerService;

internal static class ServerPackArchive
{
    internal const string MetadataFileName = "mslx-pack-metadata.json";

    internal static string NormalizePath(string path)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..].TrimStart('/');

        return path;
    }

    internal static string GetRootPrefix(IEnumerable<string> paths)
    {
        var root = paths.FirstOrDefault(path => path.Length > 0);
        int separator = root?.IndexOf('/') ?? -1;
        if (separator <= 0) return "";

        var folder = root![..separator];
        if (folder is "." or ".." || folder.Contains(':') ||
            folder.Equals("libraries", StringComparison.OrdinalIgnoreCase))
            return "";

        var prefix = root[..(separator + 1)];
        return paths.All(path => path.Length == 0 || path.StartsWith(prefix, StringComparison.Ordinal))
            ? prefix
            : "";
    }

    internal static JObject Inspect(ZipArchive archive, bool isWindows)
    {
        var entries = archive.Entries
            .Select(entry => (Entry: entry, Path: NormalizePath(entry.FullName)))
            .ToArray();
        var root = GetRootPrefix(entries.Select(entry => entry.Path));
        var paths = entries
            .Where(entry => entry.Path.Length > root.Length && !entry.Path.EndsWith('/'))
            .Select(entry => entry.Path[root.Length..])
            .ToHashSet(StringComparer.Ordinal);

        var jars = paths
            .Where(path => !path.Contains('/') && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var argsByDirectory = new Dictionary<string, string>(StringComparer.Ordinal);
        var preferredArgsName = ServerDeploymentService.ForgeArgsFileName(isWindows);
        foreach (var path in paths)
        {
            var directory = ServerDeploymentService.GetForgeArgsDirectory(path);
            if (directory == null) continue;
            if (!argsByDirectory.ContainsKey(directory) ||
                path.EndsWith('/' + preferredArgsName, StringComparison.OrdinalIgnoreCase))
                argsByDirectory[directory] = "@" + path;
        }
        jars.AddRange(argsByDirectory.Values);

        var metadataEntry = entries.LastOrDefault(entry =>
            entry.Path.Equals(root + MetadataFileName, StringComparison.OrdinalIgnoreCase)).Entry;
        var metadata = ReadMetadata(metadataEntry);
        if (metadata?["config"] is JObject config)
        {
            var core = (config.GetValue("core", StringComparison.OrdinalIgnoreCase) as JValue)?.Value as string;
            var availableCore = MatchMetadataCore(core, paths, argsByDirectory);
            if (availableCore != null)
            {
                config["core"] = availableCore;
                if (!jars.Contains(availableCore)) jars.Add(availableCore);
            }
        }

        string[] scriptPriority = ["start", "run", "launch", "server"];
        var scripts = paths
            .Where(path => !path.Contains('/') &&
                          (path.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(path =>
            {
                int index = Array.IndexOf(scriptPriority, Path.GetFileNameWithoutExtension(path).ToLowerInvariant());
                return index >= 0 ? index : scriptPriority.Length;
            });

        return new JObject
        {
            ["count"] = jars.Count,
            ["jars"] = JToken.FromObject(jars),
            ["scripts"] = JToken.FromObject(scripts),
            ["detectedRoot"] = root,
            ["metadata"] = metadata,
            ["format"] = "zip"
        };
    }

    private static JObject? ReadMetadata(ZipArchiveEntry? entry)
    {
        if (entry == null) return null;

        using var reader = new StreamReader(entry.Open());
        using var json = new JsonTextReader(reader);
        try
        {
            return JObject.Load(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? MatchMetadataCore(string? core, HashSet<string> paths, Dictionary<string, string> argsByDirectory)
    {
        if (string.IsNullOrWhiteSpace(core)) return null;

        try
        {
            var path = ServerPropertiesPathUtils.NormalizeRelativePath(core, "", Msg("服务端包核心路径无效"));
            if (path.StartsWith('@'))
            {
                var directory = ServerDeploymentService.GetForgeArgsDirectory(path[1..]);
                return directory != null && argsByDirectory.TryGetValue(directory, out var args) ? args : null;
            }

            return path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && paths.Contains(path) ? path : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
