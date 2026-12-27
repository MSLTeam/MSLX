using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Controllers.InstanceControllers;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.SDK.IServices;
using MSLX.SDK.Localization;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;
using Newtonsoft.Json.Linq;

namespace MSLX.Tests;

public sealed class ServerPackTests : IDisposable
{
    private const string ShimCore = "forge-1.21.1-52.1.0-shim.jar";
    private const string ForgeLibraries = "libraries/net/minecraftforge/forge/1.21.1-52.1.0";
    private const string ModernProfile = """{"spec":1,"minecraft":"1.21.1","processors":[]}""";
    private const string LegacyProfile = """{"install":{"minecraft":"1.7.10"},"versionInfo":{}}""";
    private readonly string _root = Directory.CreateTempSubdirectory("mslx-server-pack-").FullName;
    private readonly ServerDeploymentService _deployment = new(NullLogger<ServerDeploymentService>.Instance, null!);

    public ServerPackTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Theory]
    [InlineData("forge-1.21.1.jar", ModernProfile)]
    [InlineData("neoforge-21.1.172-installer.jar", ModernProfile)]
    [InlineData("forge-1.7.10-installer.jar", LegacyProfile)]
    public void InstallerIsIdentifiedFromProfile(string file, string profile)
    {
        using (var jar = ZipFile.Open(Path.Combine(_root, file), ZipArchiveMode.Create))
            WriteEntry(jar, "install_profile.json", profile);

        Assert.True(ServerDeploymentService.IsForgeInstaller(_root, file));
    }

    [Theory]
    [InlineData("forge-1.12.2-14.23.5.2859.jar")]
    [InlineData("forge-1.21.1-arclight.jar")]
    public async Task RunnableJarKeepsExistingInstallation(string core)
    {
        using (var jar = ZipFile.Open(Path.Combine(_root, core), ZipArchiveMode.Create))
            jar.CreateEntry("META-INF/MANIFEST.MF");
        SeedInstallationFiles(_root);

        Assert.Null(await _deployment.InstallForgeIfNeededAsync("1", _root, core, "java", Report));
        AssertInstallationFiles(_root);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not valid JSON")]
    [InlineData("""{"minecraft":"1.21.1"}""")]
    [InlineData("")]
    public async Task InvalidInstallerFailsBeforeCleanup(string? profile)
    {
        const string core = "forge-1.21.1-installer.jar";
        var path = Path.Combine(_root, core);
        if (profile == null)
        {
            File.WriteAllText(path, "not a JAR");
        }
        else
        {
            using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
            if (profile.Length != 0) WriteEntry(jar, "install_profile.json", profile);
            else jar.CreateEntry("META-INF/MANIFEST.MF");
        }
        SeedInstallationFiles(_root);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => _deployment.InstallForgeIfNeededAsync("1", _root, core, "java", Report));
        Assert.Contains(core, exception.Message);
        AssertInstallationFiles(_root);
    }

    [Theory]
    [InlineData("libraries/net/neoforged/forge/1.20.1-47.1.106", false)]
    [InlineData("libraries/net/neoforged/neoforge/21.1.172", true)]
    public async Task InspectionAndExtractionAgreeOnLoaderPaths(string loader, bool wrap)
    {
        var path = Path.Combine(_root, "pack.zip");
        var prefix = wrap ? "Wrapper\\" : "./";
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var fileName in new[] { "win_args.txt", "unix_args.txt" })
            {
                var entryPath = $"{loader}/{fileName}";
                WriteEntry(zip, prefix + (wrap ? entryPath.Replace('/', '\\') : entryPath), fileName);
            }
            if (wrap)
            {
                WriteEntry(zip, prefix + ServerPackArchive.MetadataFileName, """{"config":{"core":"stale.jar"}}""");
                WriteEntry(zip, prefix + ServerPackArchive.MetadataFileName, $$$"""{"config":{"core":"@{{{loader}}}/win_args.txt"}}""");
            }
        }

        using (var zip = ZipFile.OpenRead(path))
        {
            var windows = ServerPackArchive.Inspect(zip, isWindows: true);
            var unix = ServerPackArchive.Inspect(zip, isWindows: false);
            Assert.Equal(wrap ? "Wrapper/" : "", unix["detectedRoot"]!.Value<string>());
            Assert.Equal(new[] { $"@{loader}/win_args.txt" }, windows["jars"]!.ToObject<string[]>());
            Assert.Equal(new[] { $"@{loader}/unix_args.txt" }, unix["jars"]!.ToObject<string[]>());
            if (wrap) Assert.Equal($"@{loader}/unix_args.txt", unix["metadata"]!["config"]!["core"]!.Value<string>());
        }

        var target = Path.Combine(_root, "import");
        await _deployment.DeployPackageAsync("1", null, path, target, Report, TestContext.Current.CancellationToken);
        foreach (var (isWindows, java, expected) in new[]
                 {
                     (true, "java", "win_args.txt"),
                     (false, "java", "unix_args.txt"),
                     (true, "docker-java", "unix_args.txt")
                 })
        {
            bool useWindowsArgs = ServerDeploymentService.UseWindowsForgeArgs(isWindows, java);
            Assert.Equal($"@{loader}/{expected}",
                ServerDeploymentService.ResolveForgeArgs(target, $"@{loader}/win_args.txt", useWindowsArgs));
        }

        File.Delete(Path.Combine(target, loader, "unix_args.txt"));
        var error = Assert.Throws<FileNotFoundException>(
            () => ServerDeploymentService.ResolveForgeArgs(target, $"@{loader}/win_args.txt", useWindowsArgs: false));
        Assert.Contains($"{loader}/unix_args.txt", error.Message);
    }

    [Fact]
    public async Task ForgeShimSurvivesExportImportAndReExportWithInstallerPresent()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        using (var shim = ZipFile.Open(Path.Combine(source, ShimCore), ZipArchiveMode.Create))
            shim.CreateEntry("META-INF/MANIFEST.MF");
        using (var installer = ZipFile.Open(Path.Combine(source, "forge-1.21.1-installer.jar"), ZipArchiveMode.Create))
            WriteEntry(installer, "install_profile.json", ModernProfile);
        SeedInstallationFiles(source);
        File.WriteAllText(Path.Combine(source, ServerPackArchive.MetadataFileName), """{"config":{"java":"17","core":"old.jar"}}""");

        var server = new McServerInfo.ServerInfo { Name = "Forge", Base = source, Core = ShimCore, Java = "MSLX://Java/21" };
        var exporter = new InstanceExportController(null!, new JavaScannerStub(), null!);
        var firstPath = Path.Combine(_root, "first.zip");
        await exporter.WritePackAsync(server, new(), firstPath, (_, _) => { }, TestContext.Current.CancellationToken);
        AssertExport(firstPath, ShimCore, "21");

        server.Base = Path.Combine(_root, "reimport");
        await _deployment.DeployPackageAsync("1", null, firstPath, server.Base, Report, TestContext.Current.CancellationToken);
        Assert.Null(await _deployment.InstallForgeIfNeededAsync("1", server.Base, ShimCore, server.Java, Report));
        AssertInstallationFiles(server.Base);

        var secondPath = Path.Combine(_root, "second.zip");
        await exporter.WritePackAsync(server, new(), secondPath, (_, _) => { }, TestContext.Current.CancellationToken);
        AssertExport(secondPath, ShimCore, "21");
    }

    [Theory]
    [InlineData("docker-java", "MSLX://DockerImage/Java/21", "21")]
    [InlineData("docker-java", "docker.mslmc.cn/xiaoyululu/mslx-runtime:java21", "21")]
    [InlineData("/jdk/bin/java", "", "8")]
    [InlineData("docker-custom", "example/image:2026", null)]
    public async Task ExportRecordsKnownJavaMajorWithoutGuessing(string java, string dockerImage, string? expected)
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "server.jar"), "server");
        var server = new McServerInfo.ServerInfo { Name = "Server", Base = source, Core = "server.jar", Java = java, DockerImage = dockerImage };
        var exporter = new InstanceExportController(null!, new JavaScannerStub(), null!);
        var path = Path.Combine(_root, "export.zip");
        await exporter.WritePackAsync(server, new(), path, (_, _) => { }, TestContext.Current.CancellationToken);

        AssertExport(path, "server.jar", expected);
    }

    private static void AssertExport(string path, string core, string? java)
    {
        using var zip = ZipFile.OpenRead(path);
        Assert.Single(zip.Entries, entry => entry.FullName == ServerPackArchive.MetadataFileName);
        var data = ServerPackArchive.Inspect(zip, isWindows: false);
        Assert.Contains(core, data["jars"]!.ToObject<string[]>()!);
        Assert.Equal(core, data["metadata"]!["config"]!["core"]!.Value<string>());
        Assert.Equal(java, data["metadata"]!["config"]!["java"]!.Value<string>());
    }

    private static void SeedInstallationFiles(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, ForgeLibraries));
        File.WriteAllText(Path.Combine(root, ForgeLibraries, "unix_args.txt"), "unix");
        File.WriteAllText(Path.Combine(root, "run.sh"), "shell");
        File.WriteAllText(Path.Combine(root, "run.bat"), "batch");
    }

    private static void AssertInstallationFiles(string root)
    {
        Assert.Equal("unix", File.ReadAllText(Path.Combine(root, ForgeLibraries, "unix_args.txt")));
        Assert.Equal("shell", File.ReadAllText(Path.Combine(root, "run.sh")));
        Assert.Equal("batch", File.ReadAllText(Path.Combine(root, "run.bat")));
    }

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open());
        writer.Write(content);
    }

    private static Task Report(TaskText message, double? progress, bool isError, Exception? error) => Task.CompletedTask;

    private sealed class JavaScannerStub : IJavaScannerService
    {
        public Task<List<JavaInfo>> ScanJavaAsync(bool forceRefresh = false) =>
            Task.FromResult(new List<JavaInfo> { new() { Path = "/jdk/bin/java", Version = "1.8.0_492" } });
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
