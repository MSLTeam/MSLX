using MSLX.SDK.Models;

namespace MSLX.Daemon.Utils;

public static class ServerPropertiesPathUtils
{
    public const string DefaultServerPropertiesPath = "server.properties";
    private static TaskText InvalidPath => Msg("server.properties 路径必须是实例目录内的相对路径");
    public static string InvalidPathMessage => InvalidPath.ToString();

    public static string NormalizeRelativePath(string? path)
    {
        return NormalizeRelativePath(path, DefaultServerPropertiesPath, InvalidPath);
    }

    public static string NormalizeRelativePath(string? path, string defaultPath, string invalidPathMessage)
        => NormalizeRelativePath(path, defaultPath, (TaskText)invalidPathMessage);

    internal static string NormalizeRelativePath(string? path, string defaultPath, TaskText invalidPathMessage)
    {
        var value = string.IsNullOrWhiteSpace(path)
            ? defaultPath
            : path.Trim().Replace('\\', '/');

        if (Path.IsPathRooted(value) || IsWindowsAbsolutePath(value))
        {
            throw invalidPathMessage.AsException(message => new ArgumentException(message));
        }

        var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return defaultPath;
        }

        var invalidFileNameChars = Path.GetInvalidFileNameChars();
        if (segments.Any(segment => segment is "." or ".." || segment.IndexOfAny(invalidFileNameChars) >= 0))
        {
            throw invalidPathMessage.AsException(message => new ArgumentException(message));
        }

        return string.Join('/', segments);
    }

    private static bool IsWindowsAbsolutePath(string path)
    {
        return path.Length >= 3 &&
               char.IsLetter(path[0]) &&
               path[1] == ':' &&
               path[2] == '/';
    }

    public static string ResolveFullPath(McServerInfo.ServerInfo server)
    {
        var relativePath = NormalizeRelativePath(server.ServerPropertiesPath);
        var check = FileUtils.GetSafePath(server.Base, relativePath);

        if (!check.IsSafe)
        {
            throw InvalidPath.AsException(message => new ArgumentException(message));
        }

        return check.FullPath;
    }

    /// <summary>
    /// 解析 eula.txt 的完整路径。eula.txt 始终与 server.properties 位于同一目录，
    /// 以兼容 MCDR 等将真实服务端放入子目录(如 server/)的布局。
    /// 路径非法时回退到实例根目录。
    /// </summary>
    public static string ResolveEulaPath(McServerInfo.ServerInfo server)
    {
        try
        {
            var relativePath = NormalizeRelativePath(server.ServerPropertiesPath);
            var relativeDir = Path.GetDirectoryName(relativePath.Replace('/', Path.DirectorySeparatorChar));
            var eulaRelative = string.IsNullOrEmpty(relativeDir)
                ? "eula.txt"
                : Path.Combine(relativeDir, "eula.txt");

            var check = FileUtils.GetSafePath(server.Base, eulaRelative);
            if (check.IsSafe)
            {
                return check.FullPath;
            }
        }
        catch (ArgumentException)
        {
            // 路径非法，回退到实例根目录
        }

        return Path.Combine(server.Base, "eula.txt");
    }

    /// <summary>
    /// 解析真实服务端工作目录相对实例根目录的路径（来自 ServerPropertiesPath 的父目录）。
    /// 例如 "server/server.properties" -> "server"，"server.properties" -> ""。
    /// 路径非法时返回空字符串。
    /// </summary>
    public static string ResolveServerDirectoryRelative(McServerInfo.ServerInfo server)
    {
        try
        {
            var relativePath = NormalizeRelativePath(server.ServerPropertiesPath);
            var lastSlash = relativePath.LastIndexOf('/');
            return lastSlash > 0 ? relativePath[..lastSlash] : string.Empty;
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 解析真实服务端工作目录的完整安全路径。路径非法或实例目录不存在时回退到 server.Base。
    /// </summary>
    public static string ResolveServerDirectory(McServerInfo.ServerInfo server)
    {
        var relativeDir = ResolveServerDirectoryRelative(server);
        if (string.IsNullOrEmpty(relativeDir))
        {
            return server.Base;
        }

        var check = FileUtils.GetSafePath(server.Base, relativeDir);
        return check.IsSafe ? check.FullPath : server.Base;
    }
}
