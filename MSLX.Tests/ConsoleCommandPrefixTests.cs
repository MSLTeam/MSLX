using MSLX.Daemon.Services.InstanceServices;
using MSLX.SDK.Models;

namespace MSLX.Tests;

public class ConsoleCommandPrefixTests
{
    private const string Paper = "[12:34:56 INFO]: [bootstrap] Loading Paper 1.21.4-232-ver/1.21.4@abc123 (2025-03-01T00:00:00Z) for Minecraft 1.21.4";
    private const string Nukkit = "12:34:56 [INFO ] This server is running Nukkit version git-abcdef \"\" (API 1.1.0)";
    private const string PocketMine = "[12:34:56.123] [Server thread/INFO]: This server is running PocketMine-MP version 5.44.4";

    private static ConsoleCommandPrefix Create(string java = "java", string core = "server.jar", string? args = null) =>
        new(new McServerInfo.ServerInfo { Name = "Paper", Base = ".", Java = java, Core = core, Args = args });

    [Theory]
    [InlineData(Paper)]
    [InlineData("[12:34:56] [ServerMain/INFO]: [bootstrap] Loading Paper 1.21.4-232 for Minecraft 1.21.4")]
    [InlineData("\x1b[32m[12:34:56 INFO]: [bootstrap] Loading Paper 1.21.5-42 for Minecraft 1.21.5\x1b[0m")]
    [InlineData(Nukkit)]
    [InlineData("12:34:56 [INFO ] 此服务器正在运行 Nukkit §egit-abc§f 版本 \"\" (API 1.1.0)")]
    public void AutoRequiresStartupIdentity(string banner)
    {
        var prefix = Create();
        Assert.Equal("/help", prefix.Prepare("/help", null, "off"));
        prefix.ObserveStartup(banner);
        Assert.Equal("help", prefix.Prepare("/help", null, "off"));
        Assert.Equal("help", prefix.Prepare("/help", "auto", "mc"));
        Assert.Equal("/help", prefix.Prepare("/help", "auto", "25575:custom"));
        Assert.Equal("/help", prefix.Prepare("/help", "preserve", "off"));
        Assert.Equal("/help", prefix.Prepare("/help", "unknown", "off"));
    }

    [Theory]
    [InlineData("[12:34:56 INFO]: [bootstrap] Loading Paper 1.21.8-30 for Minecraft 1.21.8")]
    [InlineData("[12:34:56 INFO]: [bootstrap] Loading Paper 1.21.40-1 for Minecraft 1.21.40")]
    [InlineData("[12:34:56 INFO]: [bootstrap] Loading Purpur 1.21.4-123 for Minecraft 1.21.4")]
    [InlineData("12:34:56 [INFO ] This server is running PowerNukkitX version git-123 \"\" (API 1.1.0)")]
    [InlineData("[12:34:56 INFO]: <player> " + Paper)]
    [InlineData("Unknown command. Type \"/help\" for help.")]
    [InlineData("Done (4.2s)! For help, type \"help\"")]
    public void MisleadingFileNameOrOutputDoesNotEnableCompatibility(string line)
    {
        var prefix = Create(core: "paper-1.21.4.jar");
        prefix.ObserveStartup(line);
        Assert.Equal("/help", prefix.Prepare("/help", "auto", "off"));
    }

    [Fact]
    public void ServerReadyEndsDetectionAndRestartDoesNotReuseTheOldDecision()
    {
        var old = Create();
        old.ObserveStartup(Paper);
        var current = Create();
        current.ObserveStartup("[12:34:56 INFO]: Done (2.4s)! For help, type \"help\"");
        current.ObserveStartup(Paper);
        Assert.Equal("help", old.Prepare("/help", null, null));
        Assert.Equal("/help", current.Prepare("/help", null, null));
    }

    [Fact]
    public void CustomLaunchersAreNotClassifiedFromOutputAlone()
    {
        foreach (var args in new[] { "python -m mcdreforged", "php other.phar", "./bedrock_server", "echo PocketMine-MP.phar" })
        {
            var custom = Create("none", "none", args);
            foreach (var banner in new[] { PocketMine, Nukkit, Paper }) custom.ObserveStartup(banner);
            Assert.Equal("/help", custom.Prepare("/help", "auto", "off"));
        }
        var pocketMine = Create("docker-custom", "none", "php /server/PocketMine-MP.phar --no-wizard");
        Assert.Equal("/help", pocketMine.Prepare("/help", "auto", null));
        pocketMine.ObserveStartup(PocketMine);
        Assert.Equal("help", pocketMine.Prepare("/help", "auto", null));
    }

    [Theory]
    [InlineData("/say  /help //wand", "say  /help //wand")]
    [InlineData("/minecraft:help 2", "minecraft:help 2")]
    [InlineData("/?", "?")]
    [InlineData("  /help\r\n//wand\n/say /foo\rhelp", "help\r\n//wand\nsay /foo\rhelp")]
    [InlineData("//wand", "//wand")]
    [InlineData("///set stone", "///set stone")]
    [InlineData("/usr/bin/java -version", "/usr/bin/java -version")]
    [InlineData("/test.jar", "/test.jar")]
    [InlineData("/", "/")]
    [InlineData("/ help", "/ help")]
    [InlineData("say /help", "say /help")]
    public void OnlySingleCommandPrefixesAreRemoved(string input, string expected)
    {
        var prefix = Create();
        Assert.Equal(input, prefix.Prepare(input, "auto", null));
        Assert.Equal(expected, prefix.Prepare(input, "strip", null));
        prefix.ObserveStartup(Paper);
        Assert.Equal(expected, prefix.Prepare(input, "auto", "off"));
        Assert.Equal(input, prefix.Prepare(input, "preserve", "off"));
    }
}
