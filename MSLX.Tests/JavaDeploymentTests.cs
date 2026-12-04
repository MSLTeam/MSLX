using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.Daemon.Utils;

namespace MSLX.Tests;

public class JavaDeploymentTests
{
    [Theory]
    [InlineData("https://file-ovo.mslmc.cn/servers/jdk/jdk-8-mac-aarch64-e4e33046-zulu8.98.0.201-ca-jdk8.0.514-macosx_aarch64.zip", "MacOS", ".zip")]
    [InlineData("https://file-ovo.mslmc.cn/servers/jdk/jdk-8-mac-aarch64.zip?token=abc", "MacOS", ".zip")]
    [InlineData("https://file-ovo.mslmc.cn/servers/jdk/jdk-8-mac-x64-a398d407-OpenJDK8U-jdk_x64_mac_hotspot_8u514b01.tar.gz", "MacOS", ".tar.gz")]
    [InlineData("https://example.com/jdk-8-linux.tgz", "Linux", ".tar.gz")]
    [InlineData("https://example.com/jdk-download-without-ext", "MacOS", ".tar.gz")]
    [InlineData("https://example.com/jdk-download-without-ext", "Windows", ".zip")]
    [InlineData(null, "MacOS", ".tar.gz")]
    [InlineData(null, "Windows", ".zip")]
    public void ResolveJavaArchiveExtension_UsesUrlExtensionWithOsFallback(string? url, string os, string expected)
    {
        Assert.Equal(expected, ServerDeploymentService.ResolveJavaArchiveExtension(url, os));
    }

    [Fact]
    public async Task ExtractJavaSmartAsync_ExtractsMacArm64ZipAndPrefersJdkRootOverJre()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"mslx-jdk-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string archivePath = Path.Combine(tempRoot, "8.zip");
        string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";

        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                // Intentionally place jre/bin/java before Contents/Home/bin/java to mirror Zulu macOS zip layout
                var jreJava = archive.CreateEntry($"zulu8/Contents/Home/jre/bin/{javaExec}");
                using (var w = new StreamWriter(jreJava.Open(), Encoding.UTF8))
                {
                    await w.WriteAsync("jre-java");
                }

                var jspawn = archive.CreateEntry("zulu8/Contents/Home/jre/lib/jspawnhelper");
                using (var w = new StreamWriter(jspawn.Open(), Encoding.UTF8))
                {
                    await w.WriteAsync("helper");
                }

                var tools = archive.CreateEntry("zulu8/Contents/Home/lib/tools.jar");
                using (var w = new StreamWriter(tools.Open(), Encoding.UTF8))
                {
                    await w.WriteAsync("tools");
                }

                var jdkJava = archive.CreateEntry($"zulu8/Contents/Home/bin/{javaExec}");
                using (var w = new StreamWriter(jdkJava.Open(), Encoding.UTF8))
                {
                    await w.WriteAsync("jdk-java");
                }
            }

            var service = new ServerDeploymentService(NullLogger<ServerDeploymentService>.Instance, null!);
            await service.ExtractJavaSmartAsync(archivePath, "8", tempRoot);

            string deployedRoot = Path.Combine(tempRoot, "8");
            Assert.True(File.Exists(Path.Combine(deployedRoot, "bin", javaExec)));
            Assert.True(File.Exists(Path.Combine(deployedRoot, "lib", "tools.jar")));
            Assert.True(File.Exists(Path.Combine(deployedRoot, "jre", "bin", javaExec)));
            Assert.False(File.Exists(archivePath));

            if (!OperatingSystem.IsWindows())
            {
                var binMode = File.GetUnixFileMode(Path.Combine(deployedRoot, "bin", javaExec));
                var jreBinMode = File.GetUnixFileMode(Path.Combine(deployedRoot, "jre", "bin", javaExec));
                var helperMode = File.GetUnixFileMode(Path.Combine(deployedRoot, "jre", "lib", "jspawnhelper"));
                Assert.True(binMode.HasFlag(UnixFileMode.UserExecute));
                Assert.True(jreBinMode.HasFlag(UnixFileMode.UserExecute));
                Assert.True(helperMode.HasFlag(UnixFileMode.UserExecute));
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public async Task ExtractJavaSmartAsync_DetectsZipByMagicEvenWithTarGzExtension()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"mslx-jdk-magic-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string archivePath = Path.Combine(tempRoot, "8.tar.gz");
        string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";

        try
        {
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry($"jdk8/bin/{javaExec}");
                using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                await w.WriteAsync("jdk-java");
            }

            var service = new ServerDeploymentService(NullLogger<ServerDeploymentService>.Instance, null!);
            await service.ExtractJavaSmartAsync(archivePath, "8", tempRoot);

            Assert.True(File.Exists(Path.Combine(tempRoot, "8", "bin", javaExec)));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [Fact]
    public async Task ExtractJavaSmartAsync_ExtractsTarGzArchive()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"mslx-jdk-targz-test-{Guid.NewGuid():N}");
        string srcDir = Path.Combine(tempRoot, "src", "jdk-17", "Contents", "Home", "bin");
        Directory.CreateDirectory(srcDir);
        string archivePath = Path.Combine(tempRoot, "17.tar.gz");
        string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";
        await File.WriteAllTextAsync(Path.Combine(srcDir, javaExec), "jdk17");

        try
        {
            await using (var fs = File.Create(archivePath))
            await using (var gzip = new GZipStream(fs, CompressionMode.Compress))
            {
                await TarFile.CreateFromDirectoryAsync(Path.Combine(tempRoot, "src"), gzip, includeBaseDirectory: false);
            }

            var service = new ServerDeploymentService(NullLogger<ServerDeploymentService>.Instance, null!);
            await service.ExtractJavaSmartAsync(archivePath, "17", tempRoot);

            Assert.True(File.Exists(Path.Combine(tempRoot, "17", "bin", javaExec)));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }
}
