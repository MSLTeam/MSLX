using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using Newtonsoft.Json.Linq;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using MSLX.SDK.Models;
using MSLX.SDK.IServices;

namespace MSLX.Daemon.Controllers;

[ApiController]
public class AppInfoController : ControllerBase
{
    private readonly IHubContext<DaemonUpdateHub> _updateHubContext;
    private readonly IHostApplicationLifetime _appLifetime;
    private readonly IInstanceLifecycleService _lifecycleService;

    // 构造函数注入
    public AppInfoController(
        IHubContext<DaemonUpdateHub> updateHubContext,
        IHostApplicationLifetime appLifetime,
        IInstanceLifecycleService lifecycleService)
    {
        _updateHubContext = updateHubContext;
        _appLifetime = appLifetime;
        _lifecycleService = lifecycleService;
    }

    [HttpGet("api/status")]
    public IActionResult GetStatus()
    {
        // 获取中间件截取的用户名
        var currentUserId = User.FindFirst("UserId")?.Value;

        string displayName = T("未登录用户");
        string displayAvatar = "https://www.mslmc.cn/logo.png";
        var roles = new List<string>();

        if (!string.IsNullOrEmpty(currentUserId))
        {
            var userInfo = IConfigBase.UserList.GetUserById(currentUserId);
            if (userInfo != null)
            {
                displayName = !string.IsNullOrEmpty(userInfo.Name) ? userInfo.Name : userInfo.Username;
                displayAvatar = userInfo.Avatar;

                // 处理权限
                if (string.Equals(userInfo.Role, "admin", StringComparison.OrdinalIgnoreCase))
                {
                    roles.Add("all");
                }
                else
                {
                    roles.Add("user");
                }
            }

            string osType;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                osType = "Windows";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                osType = "Linux";
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                osType = "macOS";
            }
            else
            {
                osType = RuntimeInformation.OSDescription;
            }

            string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";

            var systemInfo = new JObject
            {
                ["netVersion"] = RuntimeInformation.FrameworkDescription,
                ["osType"] = osType,
                ["osVersion"] = RuntimeInformation.OSDescription,
                ["osArchitecture"] = RuntimeInformation.OSArchitecture.ToString(),
                ["hostname"] = Environment.MachineName,
                ["docker"] = IsRunningInContainer(),
            };

            var statusData = new JObject
            {
                ["clientName"] = "MSLX Daemon",
                ["version"] = PlatFormServices.GetFormattedVersion(),
                ["id"] = currentUserId,
                ["user"] = displayName,
                ["username"] = userInfo?.Username ?? "mslx",
                ["avatar"] = displayAvatar,
                ["roles"] = JToken.FromObject(roles),
                ["userIp"] = clientIp,
                ["serverTime"] = DateTime.Now,
                ["targetFrontendVersion"] = new JObject
                {
                    ["desktop"] = PlatFormServices.GetAssemblyMetadata("TargetDesktopVersion"),
                    ["panel"] = PlatFormServices.GetAssemblyMetadata("TargetPanelVersion")
                },
                ["systemInfo"] = systemInfo
            };

            var response = new ApiResponse<JObject>
            {
                Code = 200,
                Message = T("MSLX Daemon 状态正常"),
                Data = statusData
            };
            return Ok(response);
        }
        else
        {
            return BadRequest(new ApiResponse<object>()
            {
                Code = 400,
                Message = T("用户信息错误"),
            });
        }
    }

    [HttpGet("api/update/info")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> GetUpdateInfoAsync()
    {
        try
        {
            var localVerObj = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version("0.0.0.0");
            if (IsEmbeddedDaemon())
            {
                return Ok(new ApiResponse<object>()
                {
                    Code = 200,
                    Message = T("内置守护进程由应用更新机制统一管理。"),
                    Data = new
                    {
                        needUpdate = false,
                        currentVersion = localVerObj.ToString(),
                        latestVersion = localVerObj.ToString(),
                        status = "managed",
                        environment = "desktop-bundle",
                        log = (string?)null,
                    }
                });
            }

            bool isFnOS = Environment.GetEnvironmentVariable("IS_FNOS_APP") == "true";
            var inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER");

            HttpService.HttpResponse res = await MSLApi.GetAsync("/software/update?software=MSLX", null);

            if (res.IsSuccessStatusCode)
            {
                JObject remoteJObj = JObject.Parse(res.Content ?? "{}");
                string remoteVerStr = remoteJObj["data"]?["daemonLatestVersion"]?.ToString() ?? "0.0.0";
                if (!Version.TryParse(remoteVerStr, out Version remoteVerObj))
                {
                    remoteVerObj = new Version("0.0.0.0");
                }

                Version normalizedLocal = NormalizeVersion(localVerObj);
                Version normalizedRemote = NormalizeVersion(remoteVerObj);

                bool needUpdate = normalizedRemote > normalizedLocal;
                string status = "release";
                string environment;
                if (inContainer != null && inContainer.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    environment = "docker";
                }
                else if (PlatFormServices.IsHomebrewInstallation())
                {
                    environment = "homebrew";
                }
                else
                {
                    environment = "native";
                }

                if (needUpdate)
                {
                    status = "outdated";
                }
                else if (normalizedLocal > normalizedRemote)
                {
                    status = "beta";
                }

                // fnos 屏蔽更新
                if (isFnOS)
                {
                    needUpdate = false;
                    status = "managed";
                    environment = "fnos";
                }
                var responseData = new
                {
                    needUpdate,
                    currentVersion = localVerObj.ToString(),
                    latestVersion = remoteVerStr,
                    status,
                    environment,
                    log = remoteJObj["data"]?["log"]?.ToString(),
                };

                return Ok(new ApiResponse<object>()
                {
                    Code = 200,
                    Message = T("获取更新信息成功"),
                    Data = responseData
                });
            }
            else
            {
                return BadRequest(new ApiResponse<object>()
                {
                    Code = 500,
                    Message = T("获取更新信息失败: {0}", res.StatusCode),
                });
            }
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object>()
            {
                Code = 400,
                Message = T("获取更新信息失败: {0}", ex.Message),
            });
        }
    }

    // 辅助方法：版本归一化
    private Version NormalizeVersion(Version v)
    {
        return new Version(
            v.Major < 0 ? 0 : v.Major,
            v.Minor < 0 ? 0 : v.Minor,
            v.Build < 0 ? 0 : v.Build,
            v.Revision < 0 ? 0 : v.Revision
        );
    }

    [HttpGet("api/update/download")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> GetUpdateDownloadLinkAsync()
    {
        try
        {
            if (IsEmbeddedDaemon())
            {
                return BadRequest(new ApiResponse<object>()
                {
                    Code = 400,
                    Message = T("内置守护进程由应用更新机制统一管理，不能单独下载更新。"),
                });
            }

            HttpService.HttpResponse res = await MSLApi.GetAsync(
                $"/download/update?software=MSLX&system={PlatFormServices.GetOs().Replace("MacOS", "macOS")}&arch={PlatFormServices.GetOsArch().Replace("amd64", "x64")}",
                null);
            if (res.IsSuccessStatusCode)
            {
                JObject remoteJObj = JObject.Parse(res.Content ?? "{}");
                return Ok(new ApiResponse<object>()
                {
                    Code = 200,
                    Message = T("获取更新下载链接成功"),
                    Data = new
                    {
                        web = remoteJObj["data"]?["web"]?.ToString() ?? "",
                        file = remoteJObj["data"]?["file"]?.ToString() ?? ""
                    }
                });
            }
            else
            {
                return BadRequest(new ApiResponse<object>()
                {
                    Code = 400,
                    Message = T("获取更新下载链接失败: {0}", res.StatusCode),
                });
            }
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object>()
            {
                Code = 400,
                Message = T("获取更新下载链接失败: {0}", ex.Message),
            });
        }
    }

    #region 更新自身程序

    /// <summary>
    /// 检测是否在 Docker 容器内
    /// </summary>
    private static bool IsRunningInContainer()
    {
        var inContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER");
        return inContainer != null && inContainer.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 检测当前守护进程是否由 macOS .app 内置启动。
    /// </summary>
    private static bool IsEmbeddedDaemon()
    {
        return string.Equals(
            Environment.GetEnvironmentVariable("MSLX_EMBEDDED_DAEMON"),
            "true",
            StringComparison.OrdinalIgnoreCase);
    }

    [HttpPost("api/update")]
    [Authorize(Roles = "admin")]
    public IActionResult PostUpdate([FromQuery] bool autoRestart = true)
    {
        if (IsEmbeddedDaemon())
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = T("内置守护进程由应用更新机制统一管理，不能单独更新。"),
            });
        }

        // 环境预检
        if (IsRunningInContainer())
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = T("守护进程运行在虚拟容器内，无法通过此方式更新，请使用 Docker Pull 命令更新镜像！"),
                Data = new { reason = "container" }
            });
        }

        /*
        // 运行状态预检
        if (_lifecycleService.HasRunningServers())
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = "无法更新：当前有服务器实例正在运行！\n请先停止所有服务器实例后再尝试更新。",
            });
        } */

        bool isHomebrewInstallation = PlatFormServices.IsHomebrewInstallation();

        // 启动后台更新任务
        _ = Task.Run(async () => await PerformUpdateProcessAsync(autoRestart, isHomebrewInstallation));

        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("更新请求已接收，后台正在执行下载与安装，请留意更新进度通知。"),
        });
    }

    /// <summary>
    /// 后台执行完整的更新流程
    /// </summary>
    private async Task PerformUpdateProcessAsync(bool autoRestart, bool isHomebrewInstallation)
    {
        try
        {
            if (isHomebrewInstallation)
            {
                await PerformHomebrewUpdateProcessAsync();
                return;
            }

            await SendUpdateProgressAsync(0, "0 KB/s", "downloading", Msg("正在获取版本信息..."));

            // 获取系统信息
            string osParam = PlatFormServices.GetOs().Replace("MacOS", "macOS");
            string archParam = PlatFormServices.GetOsArch().Replace("amd64", "x64");

            // 获取下载直链
            HttpService.HttpResponse res =
                await MSLApi.GetAsync($"/download/update?software=MSLX&system={osParam}&arch={archParam}", null);

            if (!res.IsSuccessStatusCode)
                throw Msg("获取下载地址失败: {0}", res.StatusCode).AsException();

            JObject remoteJObj = JObject.Parse(res.Content ?? "{}");
            string downloadUrl = remoteJObj["data"]?["file"]?.ToString() ?? string.Empty;

            if (string.IsNullOrEmpty(downloadUrl))
                throw Msg("更新服务器返回的下载地址为空").AsException();

            // 准备路径
            bool isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            string archiveExt = isWindows ? ".zip" : ".tar.gz";
            string archivePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"update_package{archiveExt}");

            // 定义解压后的新文件临时名称
            string currentExeName = Path.GetFileName(Process.GetCurrentProcess().MainModule?.FileName);
            string newFileTempName = currentExeName + ".new";
            string newFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, newFileTempName);

            // 清理残留
            if (System.IO.File.Exists(archivePath)) System.IO.File.Delete(archivePath);
            if (System.IO.File.Exists(newFilePath)) System.IO.File.Delete(newFilePath);

            // 下载
            var downloader = new ParallelDownloader(parallelCount: 1);
            var (success, errorMsg) = await downloader.DownloadTaskFileAsync(downloadUrl, archivePath,
                async (progress, speed) =>
                {
                    await SendUpdateProgressAsync(Math.Round(progress, 2), speed, "downloading", Msg("正在下载更新包..."));
                }
            );

            if (!success) throw Msg("下载失败: {0}", errorMsg).AsException();

            //解压
            await SendUpdateProgressAsync(100, "0 KB/s", "extracting", Msg("下载完成，正在解压核心文件..."));
            // 启动更新脚本并自动重启
            await ExtractCoreFile(archivePath, newFilePath, isWindows);

            if (autoRestart)
            {
                await StopInstancesForUpdateAsync(100);

                await SendUpdateProgressAsync(100, "0 KB/s", "preparing", Msg("准备重启守护进程..."));
                await StartUpdateScriptAndExitAsync(newFileTempName, isWindows);
            }
            else
            {
                // 不自动重启，只通知前端更新完成
                await SendUpdateProgressAsync(100, "0 KB/s", "completed", Msg("更新文件准备完成，等待重启..."));

                // 发送更新完成通知
                await TaskProgress.SendAsync(_updateHubContext.Clients, DaemonUpdateHub.UpdateGroupId,
                    Msg("更新文件已准备完成，请手动重启守护进程以应用更新。"),
                    (group, message) => group.SendAsync("UpdateCompleted", new
                    {
                        newFilePath = newFileTempName,
                        message,
                        autoRestart = false
                    }));
            }
        }
        catch (Exception ex)
        {
            await TaskProgress.SendAsync(_updateHubContext.Clients, DaemonUpdateHub.UpdateGroupId,
                MSLX.SDK.Localization.TaskText.FromException(ex),
                (group, message) => group.SendAsync("UpdateFailed", message));
            Console.WriteLine($"更新失败: {ex}");
        }
    }

    /// <summary>
    /// 通过 Homebrew 更新守护进程并重启服务
    /// </summary>
    private async Task PerformHomebrewUpdateProcessAsync()
    {
        string? brewPath = PlatFormServices.GetHomebrewBrewPath(RuntimeInformation.ProcessArchitecture);
        if (string.IsNullOrEmpty(brewPath) || !System.IO.File.Exists(brewPath))
        {
            throw Msg("未找到当前架构对应的 Homebrew 可执行文件。").AsException(text => new FileNotFoundException(text, brewPath));
        }

        await SendUpdateProgressAsync(0, "0 KB/s", "updating_tap", Msg("正在更新 Homebrew 软件源信息..."));

        // 先更新软件源信息，确保后续升级使用最新的 Formula 元数据。
        var updateResult = await RunProcessAsync(brewPath, "update");
        EnsureHomebrewCommandSucceeded("brew update", updateResult);

        // 信任当前 Formula，避免因为 Tap 未受信任而导致升级失败。
        var trustResult = await RunProcessAsync(
            brewPath,
            "trust",
            "--formula",
            "mslteam/tap/mslx-daemon");
        EnsureHomebrewCommandSucceeded(
            "brew trust --formula mslteam/tap/mslx-daemon",
            trustResult);

        await SendUpdateProgressAsync(25, "0 KB/s", "upgrading", Msg("正在通过 Homebrew 更新 MSLX-Daemon..."));

        var upgradeResult = await RunProcessAsync(
            brewPath,
            "upgrade",
            "mslteam/tap/mslx-daemon");
        EnsureHomebrewCommandSucceeded(
            "brew upgrade mslteam/tap/mslx-daemon",
            upgradeResult);

        await StopInstancesForUpdateAsync(90);

        await SendUpdateProgressAsync(100, "0 KB/s", "restarting", Msg("Homebrew 更新完成，正在重启服务..."));
        await Task.Delay(1000);

        // Homebrew service 配置启用了 keep_alive。终止当前进程后，由 launchd 自动拉起新版本。
        using Process? killProcess = Process.Start(
            CreateProcessStartInfo("/bin/kill", "-TERM", Environment.ProcessId.ToString()));
        if (killProcess == null)
        {
            throw Msg("无法重启服务。请手动执行 brew services restart mslx-daemon").AsException();
        }
    }

    private static void EnsureHomebrewCommandSucceeded(
        string command,
        (int ExitCode, string StandardOutput, string StandardError) result)
    {
        if (result.ExitCode == 0) return;

        string errorMessage = string.IsNullOrWhiteSpace(result.StandardError)
            ? result.StandardOutput
            : result.StandardError;
        throw Msg("{0} 执行失败（退出代码 {1}）：{2}", command, result.ExitCode, errorMessage.Trim()).AsException();
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunProcessAsync(
        string fileName,
        params string[] arguments)
    {
        var startInfo = CreateProcessStartInfo(fileName, arguments);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw Msg("无法启动命令：{0}", fileName).AsException();
        }

        Task<string> standardOutputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync();
        return (process.ExitCode, await standardOutputTask, await standardErrorTask);
    }

    private static ProcessStartInfo CreateProcessStartInfo(string fileName, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(fileName) ?? Path.GetTempPath()
        };

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>
    /// 解压核心文件
    /// </summary>
    private async Task ExtractCoreFile(string archivePath, string destinationPath, bool isWindows)
    {
        if (isWindows)
        {
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                                e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            ?? archive.Entries.FirstOrDefault();

                if (entry == null) throw Msg("更新包为空或格式错误").AsException();

                await entry.ExtractToFileAsync(destinationPath, overwrite: true);
            }
        }
        else
        {
            // 处理 Tar.gz
            using (FileStream fs = System.IO.File.OpenRead(archivePath))
            using (GZipStream gzipStream = new GZipStream(fs, CompressionMode.Decompress))
            {
                System.Formats.Tar.TarReader reader = new System.Formats.Tar.TarReader(gzipStream);
                System.Formats.Tar.TarEntry entry;
                while ((entry = reader.GetNextEntry()) != null)
                {
                    if (entry.EntryType == System.Formats.Tar.TarEntryType.Directory) continue;
                    await entry.ExtractToFileAsync(destinationPath, overwrite: true);
                    break;
                }
            }
        }

        System.IO.File.Delete(archivePath);
    }

    /// <summary>
    /// 生成更新脚本，运行脚本，并关闭当前应用
    /// </summary>
    private async Task StartUpdateScriptAndExitAsync(string newFileTempName, bool isWindows)
    {
        string appPath = AppDomain.CurrentDomain.BaseDirectory;
        string scriptPath;

        var currentProcess = Process.GetCurrentProcess();
        string currentModuleFileName = currentProcess.MainModule?.FileName;
        string currentExeName = Path.GetFileName(currentModuleFileName);

        bool isDotnetDll = currentModuleFileName != null && currentModuleFileName.EndsWith(".dll");
        bool isMacOS = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

        if (isWindows)
        {
            // === Windows 逻辑 ===
            await SendUpdateProgressAsync(100, "0 KB/s", "restarting", Msg("解压完成，即将重启应用..."));
            await Task.Delay(2000);

            scriptPath = Path.Combine(appPath, "update_script.bat");
            string startCommand = isDotnetDll
                ? $"start \"\" \"dotnet\" \"{currentExeName}\""
                : $"start \"\" \"{currentExeName}\"";

            string batchContent = $@"
@echo off
cd /d ""{appPath}""
timeout /t 3 /nobreak > NUL
echo Installing update...
move /Y ""{newFileTempName}"" ""{currentExeName}""
if %errorlevel% neq 0 exit /b %errorlevel%
REM Clear Env
set ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=
set DOTNET_MODIFIABLE_ASSEMBLIES=
set ASPNETCORE_ENVIRONMENT=Production
{startCommand}
del ""%~f0"" & exit
";
            System.IO.File.WriteAllText(scriptPath, batchContent, System.Text.Encoding.Default);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = appPath
            });
        }
        else if (isMacOS)
        {
            // === macOS 逻辑 ===
            await SendUpdateProgressAsync(100, "0 KB/s", "permission_check", Msg("正在请求终端控制权限，请在服务端确认..."));

            scriptPath = Path.Combine(appPath, "update_script.sh");
            string executionCmd = isDotnetDll
                ? $"dotnet ./{Path.GetFileName(currentModuleFileName)}"
                : $"./{currentExeName}";

            // Shell 脚本
            string shellContent = $@"
#!/bin/bash
# 切换到脚本所在目录
cd ""$(dirname ""$0"")""

echo ""----------------------------------------""
echo ""[MSLX] 自动更新程序已启动""
echo ""----------------------------------------""
echo ""正在等待旧进程退出...""
sleep 3

echo ""正在覆盖文件...""
mv -f ./{newFileTempName} ./{currentExeName}
chmod +x ./{currentExeName}

# 清除环境
export ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=
export DOTNET_MODIFIABLE_ASSEMBLIES=
export ASPNETCORE_ENVIRONMENT=Production

echo ""正在启动新版本...""
# 直接运行
{executionCmd}

# 运行结束后删除脚本
rm -- ""$0""
";
            shellContent = shellContent.Replace("\r\n", "\n");
            System.IO.File.WriteAllText(scriptPath, shellContent);

            Process.Start("/bin/chmod", $"+x \"{scriptPath}\"").WaitForExit();

            // 生成 AppleScript 临时文件
            string appleScriptPath = Path.Combine(appPath, "update_launcher.scpt");
            string appleScriptContent = $@"
tell application ""Terminal""
    do script ""'{scriptPath}'""
    activate
end tell
";
            System.IO.File.WriteAllText(appleScriptPath, appleScriptContent);

            try
            {
                // 执行 osascript (阻塞等待用户授权)
                var osaProc = Process.Start(new ProcessStartInfo
                {
                    FileName = "/usr/bin/osascript",
                    Arguments = $"\"{appleScriptPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                // 等待权限确认完成
                osaProc?.WaitForExit();

                // 权限确认完毕，发送重启信号
                await SendUpdateProgressAsync(100, "0 KB/s", "restarting", Msg("权限已确认，正在重启..."));
                await Task.Delay(2000);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Update] 唤起终端失败: {ex.Message}");
            }
            finally
            {
                try
                {
                    System.IO.File.Delete(appleScriptPath);
                }
                catch
                {
                }
            }
        }
        else
        {
            // === Linux 逻辑 ===
            await SendUpdateProgressAsync(100, "0 KB/s", "restarting", Msg("解压完成，即将重启应用..."));
            await Task.Delay(2000);

            scriptPath = Path.Combine(appPath, "update_script.sh");
            string executionCmd = isDotnetDll
                ? $"dotnet ./{Path.GetFileName(currentModuleFileName)}"
                : $"./{currentExeName}";

            string serviceName = "mslx";

            string shellContent = $@"#!/bin/bash
cd ""$(dirname ""$0"")""
sleep 3

# 覆盖文件（User=root，无权限问题）
mv -f ./{newFileTempName} ./{currentExeName}
chmod +x ./{currentExeName}

SERVICE_NAME=""{serviceName}""

# 检测 system 级 systemd 服务
if command -v systemctl >/dev/null 2>&1 && systemctl is-enabled ""$SERVICE_NAME"" >/dev/null 2>&1; then
    echo ""[Update] Systemd service detected. File replaced, exiting.""
    echo ""[Update] Systemd (Restart=always) will auto-restart with new binary after RestartSec=10.""
    rm -- ""$0""
    exit 0
fi

# 无 systemd 服务，直接 nohup 拉起
echo ""[Update] No Systemd service detected, starting via nohup...""
nohup env ASPNETCORE_HOSTINGSTARTUPASSEMBLIES= DOTNET_MODIFIABLE_ASSEMBLIES= ASPNETCORE_ENVIRONMENT=Production {executionCmd} < /dev/null > ./mslx_update.log 2>&1 &

rm -- ""$0""
";
            shellContent = shellContent.Replace("\r\n", "\n");
            System.IO.File.WriteAllText(scriptPath, shellContent);

            Process.Start("/bin/chmod", $"+x \"{scriptPath}\"").WaitForExit();

            Process.Start(new ProcessStartInfo
            {
                FileName = "/bin/bash",
                Arguments = $"-c \"setsid /bin/bash '{scriptPath}' &\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = appPath
            });
        }

        Thread.Sleep(500);
        _appLifetime.StopApplication();
    }

    internal Task StopInstancesForUpdateAsync(double progress) =>
        _lifecycleService.StopAllServersAsync(ids =>
        {
            var instances = ids.Select(id =>
            {
                var name = IConfigBase.ServerList.GetServer(id)?.Name;
                return string.IsNullOrWhiteSpace(name) ? $"#{id}" : $"{name} (#{id})";
            });
            return SendUpdateProgressAsync(progress, "0 KB/s", "preparing",
                Msg("正在关闭 {0} 个实例（{1}）", ids.Count, TaskText.Join(Msg("、"), instances)));
        });

    private Task SendUpdateProgressAsync(double progress, object speed, string stage, TaskText message) =>
        TaskProgress.SendAsync(_updateHubContext.Clients, DaemonUpdateHub.UpdateGroupId, message,
            (group, status) => group.SendAsync("UpdateProgress", new
            {
                progress,
                speed,
                stage,
                status
            }));

    #endregion

    [HttpGet("api/ping")]
    [AllowAnonymous]
    public IActionResult Ping()
    {
        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = "pong"
        });
    }
}
