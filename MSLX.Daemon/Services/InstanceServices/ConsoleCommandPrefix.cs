using System.Text.RegularExpressions;
using MSLX.Daemon.Utils;
using MSLX.SDK.Models;

namespace MSLX.Daemon.Services.InstanceServices;

internal sealed partial class ConsoleCommandPrefix
{
    private readonly bool _pocketMine;
    private int _remaining;
    private volatile bool _strip;

    internal ConsoleCommandPrefix(McServerInfo.ServerInfo server)
    {
        if (server.Java is "none" or "docker-custom")
        {
            var parts = CommandLineUtils.SplitCommandLineArgs(server.Args);
            if (parts.Length < 2 || !Php().IsMatch(parts[0]) ||
                !PocketMineFile().IsMatch(parts[1])) return;
            _pocketMine = true;
        }
        else if (server.Core?.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) != true) return;

        // 仅看本次启动的前段输出，不从聊天、命令回显或旧日志推断核心。
        _remaining = 128;
    }

    internal void ObserveStartup(string line)
    {
        if (_remaining <= 0) return;
        _remaining--;
        if (line.Length > 1024) return;
        var text = Colors().Replace(line, "").Trim();
        if (text.StartsWith("[") && text.Contains("]: Done (", StringComparison.Ordinal))
        {
            _remaining = 0;
            return;
        }
        if (_pocketMine)
            _strip = PocketMineBanner().IsMatch(text);
        else if (text.Contains("[bootstrap] Loading ", StringComparison.Ordinal))
        {
            _strip = PaperBanner().IsMatch(text);
            _remaining = 0;
        }
        else
            _strip = NukkitBanner().IsMatch(text);
        if (_strip) _remaining = 0;
    }

    internal string Prepare(string command, string? mode, string? rconMode)
    {
        bool strip = mode switch
        {
            "strip" => true,
            null or "auto" => _strip && rconMode is null or "" or "off" or "mc",
            _ => false
        };
        return strip ? CommandPrefix().Replace(command, "") : command;
    }

    [GeneratedRegex(@"(?:^|[\\/])php(?:\.exe)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Php();

    [GeneratedRegex(@"(?:^|[\\/])PocketMine-MP\.phar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PocketMineFile();

    [GeneratedRegex(@"\x1b\[[0-9;]*[mK]|§[0-9a-fk-or]")]
    private static partial Regex Colors();

    [GeneratedRegex(@"^(?:\[\d\d:\d\d:\d\d(?: INFO\]|\] \[ServerMain/INFO\]): )?\[bootstrap\] Loading Paper (1\.21\.[45])-\S+ (?:\([^)]+\) )?for Minecraft \1$")]
    private static partial Regex PaperBanner();

    [GeneratedRegex(@"^(?:\d\d:\d\d:\d\d \[INFO\s*\] )?(?:This server is running Nukkit version git-\S+|此服务器正在运行 Nukkit git-\S+ 版本|此伺服器正在運作 Nukkit git-\S+ 版本) .* \(API [\d.]+\)$")]
    private static partial Regex NukkitBanner();

    [GeneratedRegex(@"^(?:\[\d\d:\d\d:\d\d(?:\.\d+)?\] \[Server thread/INFO\]: )?(?:This server is running PocketMine-MP version |此服务器正在运行 PocketMine-MP 版本 )\d+\.\d+\.\d+\S*$")]
    private static partial Regex PocketMineBanner();

    // 仅移除命令名前的单个斜杠；保留 //wand、路径、参数和原始换行。
    [GeneratedRegex(@"(?:\A|(?<=[\r\n]))[ \t]*/(?=(?:[\w.-]+:)?(?:[\w-]+|\?)(?:[ \t\r\n]|\z))")]
    private static partial Regex CommandPrefix();
}
