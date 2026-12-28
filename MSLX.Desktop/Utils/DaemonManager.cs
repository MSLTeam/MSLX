using Avalonia;
using Avalonia.Controls;
using MSLX.Desktop.Models;
using MSLX.Desktop.Utils.API;
using Newtonsoft.Json.Linq;
using SukiUI.Dialogs;
using SukiUI.Toasts;
using System;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MSLX.Desktop.Utils
{
    /// <summary>
    /// Daemon程序管理器，负责解压、安装和启动Daemon程序
    /// </summary>
    public static class DaemonManager
    {
        private static Process? DaemonProcess { get; set; }

        /// <summary>
        /// Daemon日志输出事件，每收到一行日志触发一次
        /// </summary>
        public static event Action<string>? DaemonLogReceived;

        private const string DaemonReadyMarker = "MSLX 守护进程服务已就绪";
        private const string HomebrewFormulaName = "mslx-daemon";

        /// <summary>
        /// 验证DaemonApiKey
        /// </summary>
        /// <returns>Success：true代表成功，false代表失败或已取消</returns>
        public static Task<(bool Success, string Message)> VerifyDaemonApiKey()
        {
            return VerifyDaemonApiKey(showFeedback: true);
        }

        private static async Task<(bool Success, string Message)> VerifyDaemonApiKey(bool showFeedback)
        {
            CancellationTokenSource cts = new CancellationTokenSource();
            if (showFeedback)
            {
                // 关闭先前对话框并显示验证中对话框
                DialogService.DialogManager.DismissDialog();
                DialogService.DialogManager.CreateDialog()
                    .WithTitle(T("验证中..."))
                    .WithContent(T("请稍候，正在验证Daemon API Key的有效性。"))
                    .WithActionButton(T("取消"), _ =>
                    {
                        cts.Cancel();
                    }, true, "Standard")
                    .TryShow();
            }

            try
            {
                var (isSuccess, msg, data) = await DaemonAPIService.VerifyDaemonApiKey(cts.Token);
                string clientName = data?["clientName"]?.Value<string>() ?? "Unknown";
                string version = data?["version"]?.Value<string>() ?? "Unknown";
                string serverTime = data?["serverTime"]?.Value<string>() ?? "Unknown";
                string targetFrontendVersion = data?["targetFrontendVersion"]?["desktop"]?.Value<string>() ?? "0.0.0";
                Version targetVersion = Version.Parse(targetFrontendVersion);

                if (showFeedback)
                {
                    DialogService.DialogManager.DismissDialog();
                }

                if (isSuccess)
                {
                    // 截取前三位版本号进行比较
                    Version targetVersionTrimmed = new Version(targetVersion.Major, targetVersion.Minor, targetVersion.Build);
                    Version currentVersionTrimmed = new(ConfigStore.Version.Major, ConfigStore.Version.Minor, ConfigStore.Version.Build);

                    // 比较版本号
                    if (showFeedback && currentVersionTrimmed != targetVersionTrimmed)
                    {
                        DialogService.ToastManager.CreateToast()
                            .OfType(Avalonia.Controls.Notifications.NotificationType.Warning)
                            .WithTitle(T("与守护程序的兼容性警告"))
                            .WithContent(T("您的版本号({0})与守护程序要求的版本号({1})不一致，可能会出现兼容性问题！", currentVersionTrimmed, targetVersionTrimmed))
                            .Dismiss().After(TimeSpan.FromSeconds(10))
                            .Queue();
                    }

                    // 验证成功
                    if (showFeedback)
                    {
                        DialogService.ToastManager.CreateToast()
                            .WithTitle(msg)
                            .WithContent(new TextBlock
                            {
                                Text = $"Client Name: {clientName}\nVersion: {version}\nServer Time: {serverTime}",
                            })
                            .WithActionButton(T("关闭"), _ => { }, true)
                            .Dismiss().After(TimeSpan.FromSeconds(5))
                            .Queue();
                    }

                    // ConfigStore.DaemonVersion = Version.Parse(version.Contains('-') ? version.Substring(0, version.IndexOf('-')) : version);
                    ConfigStore.DaemonVersion = Version.Parse(version.Split('-')[0]);
                    Debug.WriteLine(ConfigStore.DaemonVersion);
                    return (true, T("连接成功！"));
                }
                else
                {
                    // 验证失败，提示用户并让其重新输入
                    // API Key无效
                    ConfigStore.DaemonApiKey = string.Empty;
                    return (false, T("API Key无效"));
                }
            }
            catch (OperationCanceledException)
            {
                ConfigStore.DaemonApiKey = string.Empty;
                ConfigStore.DaemonAddress = string.Empty;
                if (showFeedback)
                {
                    DialogService.DialogManager.DismissDialog();
                }

                return (false, T("验证已取消"));
            }
            catch (Exception ex)
            {
                ConfigStore.DaemonApiKey = string.Empty;
                ConfigStore.DaemonAddress = string.Empty;
                if (showFeedback)
                {
                    DialogService.ToastManager.CreateToast()
                        .OfType(Avalonia.Controls.Notifications.NotificationType.Error)
                        .WithTitle(T("出现异常"))
                        .WithContent(ex.Message)
                        .Dismiss().After(TimeSpan.FromSeconds(5))
                        .Queue();
                }

                return (false, T("请检查MSLX守护进程端连接地址是否有效！{0}", ex.Message));
            }
        }

        /// <summary>
        /// 解压并启动Daemon程序
        /// </summary>
        /// <param name="archiveFilePath">下载的压缩包路径（支持.zip和.tar.gz格式）</param>
        /// <returns>是否成功启动</returns>
        public static async Task<(bool Success, string Message)> UnzipAndStartDaemon(string archiveFilePath)
        {
            try
            {
                // 验证文件是否存在
                if (!File.Exists(archiveFilePath))
                {
                    return (false, T("压缩包文件不存在！"));
                }

                // 获取解压目标路径
                string daemonPath = ConfigService.GetAppDataPath();

                // 确保目标目录存在
                if (!Directory.Exists(daemonPath))
                {
                    Directory.CreateDirectory(daemonPath);
                }

                // 覆盖前先停止正在运行的旧 Daemon（包括上次会话残留的进程），否则可执行文件被占用无法解压
                if (DaemonProcess == null || DaemonProcess.HasExited)
                {
                    DaemonProcess = FindBundledDaemonProcess(Path.Combine(daemonPath, GetDaemonExecutableName()));
                }
                await StopRunningDaemon();

                // 根据文件扩展名选择解压方式
                string fileExtension = Path.GetExtension(archiveFilePath).ToLowerInvariant();
                string fileName = Path.GetFileName(archiveFilePath).ToLowerInvariant();

                if (fileExtension == ".zip")
                {
                    // 解压zip格式
                    await ZipFile.ExtractToDirectoryAsync(archiveFilePath, daemonPath, overwriteFiles: true);
                }                
                else if (fileName.EndsWith(".tar.gz") || fileName.EndsWith(".tgz"))
                {
                    // 解压tar.gz格式
                    await ExtractTarGzAsync(archiveFilePath, daemonPath);
                }

                // 查找并启动Daemon可执行文件
                var (started, message) = await StartDaemon(daemonPath);

                // 清理下载的压缩包
                try
                {
                    File.Delete(archiveFilePath);
                }
                catch { }

                return (started, message);
            }
            catch (Exception ex)
            {
                return (false, T("解压或启动Daemon失败: {0}", ex.Message));
            }
        }

        /// <summary>
        /// 解压tar.gz格式文件
        /// </summary>
        /// <param name="tarGzPath">tar.gz文件路径</param>
        /// <param name="destinationPath">解压目标目录</param>
        private static async Task ExtractTarGzAsync(string tarGzPath, string destinationPath)
        {
            await using FileStream fileStream = File.OpenRead(tarGzPath);
            await using GZipStream gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(gzipStream, destinationPath, overwriteFiles: true);
        }

        /// <summary>
        /// 获取 macOS .app 包内的 Daemon 可执行文件路径。
        /// </summary>
        public static string? GetBundledDaemonPath()
        {
            return PlatformHelper.IsMacAppBundle()
                ? Path.Combine(AppContext.BaseDirectory, "MSLX-Daemon")
                : null;
        }

        /// <summary>
        /// 启动并连接 macOS .app 包内置的 Daemon。
        /// </summary>
        public static async Task<(bool Success, string Message)> StartAndConnectBundledDaemon()
        {
            string? executablePath = GetBundledDaemonPath();
            if (string.IsNullOrEmpty(executablePath))
            {
                return (false, T("当前程序未运行在 macOS .app 包内。"));
            }

            if (!File.Exists(executablePath))
            {
                return (false, T("未找到内置 Daemon：{0}", executablePath));
            }

            var stopHomebrewResult = await StopHomebrewDaemonServices();
            if (!stopHomebrewResult.Success)
            {
                return stopHomebrewResult;
            }

            if (DaemonProcess == null || DaemonProcess.HasExited)
            {
                DaemonProcess = FindBundledDaemonProcess(executablePath);
                if (DaemonProcess == null)
                {
                    var startResult = await StartDaemon(AppContext.BaseDirectory);
                    if (!startResult.Success)
                    {
                        return startResult;
                    }
                }
            }

            string lastMessage = T("尚未读取到内置 Daemon 的连接信息。");
            for (int attempt = 0; attempt < 20; attempt++)
            {
                ConfigStore.DaemonAddress = ConfigService.GetLocalDaemonAddress();
                ConfigService.GetDaemonApiKey();

                if (!string.IsNullOrWhiteSpace(ConfigStore.DaemonApiKey))
                {
                    var verifyResult = await VerifyDaemonApiKey(showFeedback: false);
                    if (verifyResult.Success)
                    {
                        ConfigService.Config.WriteConfigKey("DaemonAddress", ConfigStore.DaemonAddress);
                        ConfigService.Config.WriteConfigKey("DaemonApiKey", ConfigStore.DaemonApiKey);
                        ConfigService.Config.WriteConfigKey("AutoRunDaemon", true);
                        return (true, T("内置 Daemon 已启动并连接成功。"));
                    }

                    lastMessage = verifyResult.Message;
                }

                await Task.Delay(500);
            }

            return (false, T("无法连接内置 Daemon：{0}", lastMessage));
        }

        /// <summary>
        /// 停止当前机器上由 Homebrew 管理的 MSLX-Daemon 服务，避免占用内置 Daemon 的端口。
        /// </summary>
        private static async Task<(bool Success, string Message)> StopHomebrewDaemonServices()
        {
            if (!PlatformHelper.IsMacAppBundle())
            {
                return (true, string.Empty);
            }

            string[] brewPaths =
            [
                "/opt/homebrew/bin/brew",
                "/usr/local/bin/brew"
            ];

            foreach (string brewPath in brewPaths.Where(IsUsableHomebrewExecutable))
            {
                var listResult = await RunHomebrewCommand(brewPath, "services", "list");
                if (!listResult.Success)
                {
                    return (false, T("无法检查 Homebrew 服务：{0}", listResult.Message));
                }

                string[]? serviceColumns = listResult.StandardOutput
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    .FirstOrDefault(columns => columns.Length > 0 &&
                                               columns[0].Equals(HomebrewFormulaName, StringComparison.OrdinalIgnoreCase));

                if (serviceColumns == null ||
                    (serviceColumns.Length > 1 &&
                     (serviceColumns[1].Equals("none", StringComparison.OrdinalIgnoreCase) ||
                      serviceColumns[1].Equals("stopped", StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                DaemonLogReceived?.Invoke(T("[Desktop] 正在停止 Homebrew 服务：{0} services stop {1}", brewPath, HomebrewFormulaName));
                var stopResult = await RunHomebrewCommand(
                    brewPath,
                    "services",
                    "stop",
                    HomebrewFormulaName);

                if (!stopResult.Success)
                {
                    return (false, T("停止 Homebrew MSLX-Daemon 服务失败：{0}", stopResult.Message));
                }

                DaemonLogReceived?.Invoke(T("[Desktop] Homebrew MSLX-Daemon 服务已停止。"));
            }

            return (true, string.Empty);
        }

        private static bool IsUsableHomebrewExecutable(string brewPath)
        {
            if (!OperatingSystem.IsMacOS())
            {
                return false;
            }

            try
            {
                if (!File.Exists(brewPath))
                {
                    return false;
                }

                // File.Exists 对断开的符号链接仍可能返回 true，需要确认最终目标真实存在。
                FileSystemInfo? resolvedTarget = File.ResolveLinkTarget(brewPath, returnFinalTarget: true);
                string executablePath = resolvedTarget?.FullName ?? brewPath;
                if (!File.Exists(executablePath))
                {
                    return false;
                }

                UnixFileMode mode = File.GetUnixFileMode(executablePath);
                const UnixFileMode executeModes =
                    UnixFileMode.UserExecute |
                    UnixFileMode.GroupExecute |
                    UnixFileMode.OtherExecute;
                return (mode & executeModes) != 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                return false;
            }
        }

        private static async Task<(bool Success, string Message, string StandardOutput)> RunHomebrewCommand(
            string brewPath,
            params string[] arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = brewPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                startInfo.Environment["HOMEBREW_NO_AUTO_UPDATE"] = "1";

                foreach (string argument in arguments)
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo);
                if (process == null)
                {
                    return (false, T("无法启动命令：{0}", brewPath), string.Empty);
                }

                Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                Task<string> errorTask = process.StandardError.ReadToEndAsync();
                Task exitTask = process.WaitForExitAsync();

                if (await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(30))) != exitTask)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                    return (false, T("命令执行超时。"), await outputTask);
                }

                string standardOutput = await outputTask;
                string standardError = await errorTask;
                if (process.ExitCode != 0)
                {
                    string errorMessage = string.IsNullOrWhiteSpace(standardError)
                        ? standardOutput.Trim()
                        : standardError.Trim();
                    return (false, $"{brewPath} {string.Join(' ', arguments)}：{errorMessage}", standardOutput);
                }

                return (true, string.Empty, standardOutput);
            }
            catch (Exception ex)
            {
                return (false, ex.Message, string.Empty);
            }
        }

        /// <summary>
        /// 启动Daemon程序
        /// </summary>
        /// <param name="daemonPath">Daemon程序所在目录</param>
        /// <returns>是否成功启动</returns>
        public static async Task<(bool Success, string Message)> StartDaemon(string daemonPath)
        {
            try
            {
                // 确保目标目录存在
                if (!Directory.Exists(daemonPath))
                {
                    Directory.CreateDirectory(daemonPath);
                }

                // 根据操作系统确定可执行文件名
                string executableName = GetDaemonExecutableName();

                // 查找可执行文件
                string executablePath = FindExecutable(daemonPath, executableName);

                if (string.IsNullOrEmpty(executablePath))
                {
                    Debug.WriteLine($"[DaemonManager] 未找到Daemon可执行文件: {executableName}, 搜索目录: {daemonPath}");
                    return (false, T("未找到Daemon可执行文件: {0}", executableName));
                }

                Debug.WriteLine($"[DaemonManager] 找到Daemon可执行文件: {executablePath}");

                bool isBundledDaemon = GetBundledDaemonPath() is { } bundledPath &&
                                       PathsEqual(executablePath, bundledPath);

                // Bundle 内的执行权限由打包流程设置，运行时不修改已签名应用。
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                    (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !isBundledDaemon))
                {
                    await SetExecutablePermission(executablePath);
                }

                // 启动进程
                var processStartInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    Arguments="/nobrowser true",
                    WorkingDirectory = Path.GetDirectoryName(executablePath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                if (GetDaemonConsoleEncoding() is { } consoleEncoding)
                {
                    processStartInfo.StandardOutputEncoding = consoleEncoding;
                    processStartInfo.StandardErrorEncoding = consoleEncoding;
                }

                if (isBundledDaemon)
                {
                    processStartInfo.Environment["MSLX_EMBEDDED_DAEMON"] = "true";
                    processStartInfo.Environment["MSLX_DESKTOP_PID"] = Environment.ProcessId.ToString();
                }

                DaemonProcess = Process.Start(processStartInfo);

                if (DaemonProcess == null)
                {
                    Debug.WriteLine("[DaemonManager] Process.Start 返回 null");
                    return (false, T("无法启动Daemon进程"));
                }

                Debug.WriteLine($"[DaemonManager] Daemon进程已启动, PID: {DaemonProcess.Id}");

                // 异步读取stdout和stderr，等待Daemon就绪信号
                var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var processRef = DaemonProcess;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (!processRef.HasExited)
                        {
                            string? line = await processRef.StandardOutput.ReadLineAsync();
                            if (line == null) break;
                            Debug.WriteLine($"[DaemonManager][stdout] {line}");
                            DaemonLogReceived?.Invoke(line);
                            if (line.Contains(DaemonReadyMarker))
                            {
                                readyTcs.TrySetResult(true);
                            }
                        }
                        // 进程退出后继续读取剩余输出
                        while (true)
                        {
                            string? line = await processRef.StandardOutput.ReadLineAsync();
                            if (line == null) break;
                            DaemonLogReceived?.Invoke(line);
                            if (line.Contains(DaemonReadyMarker))
                            {
                                readyTcs.TrySetResult(true);
                            }
                        }
                    }
                    catch { }
                });

                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (!processRef.HasExited)
                        {
                            string? line = await processRef.StandardError.ReadLineAsync();
                            if (line == null) break;
                            Debug.WriteLine($"[DaemonManager][stderr] {line}");
                            DaemonLogReceived?.Invoke(line);
                        }
                        while (true)
                        {
                            string? line = await processRef.StandardError.ReadLineAsync();
                            if (line == null) break;
                            DaemonLogReceived?.Invoke(line);
                        }
                    }
                    catch { }
                });

                // 等待就绪信号或进程退出（超时30秒）
                var exitTask = Task.Run(() => { processRef.WaitForExit(); return processRef.ExitCode; });
                var completedTask = await Task.WhenAny(readyTcs.Task, exitTask, Task.Delay(30000));

                if (completedTask == readyTcs.Task && readyTcs.Task.Result)
                {
                    Debug.WriteLine("[DaemonManager] 检测到Daemon就绪信号");
                    return (true, T("Daemon启动成功"));
                }

                if (processRef.HasExited)
                {
                    Debug.WriteLine($"[DaemonManager] Daemon进程已退出, ExitCode: {processRef.ExitCode}");
                    return (false, T("Daemon进程启动后立即退出，退出代码: {0}", processRef.ExitCode));
                }

                Debug.WriteLine("[DaemonManager] Daemon启动超时，未检测到就绪信号");
                // 结束未就绪的进程，避免其残留占用端口和文件，导致重试时无法覆盖解压
                await StopRunningDaemon();
                return (false, T("Daemon启动超时（30秒内未检测到就绪信号）"));
            }
            catch (Exception ex)
            {
                return (false, T("启动Daemon失败: {0}", ex.Message));
            }
        }

        /// <summary>
        /// 停止正在运行的Daemon进程
        /// </summary>
        public static async Task StopRunningDaemon()
        {
            try
            {
                Process? process = DaemonProcess;
                if (process == null || process.HasExited)
                {
                    DaemonProcess = null;
                    return;
                }

                await ProcessHelper.SendCtrlC(process);

                // 优先让 Daemon 进行正常清理，超时后再结束由 Desktop 管理的进程。
                Task exitTask = process.WaitForExitAsync();
                if (await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(3))) != exitTask &&
                    !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }

                DaemonProcess = null;
            }
            catch
            {
                Debug.WriteLine("Close DaemonProcess Failed!");
            }
        }

        /// <summary>
        /// 获取Daemon可执行文件名
        /// </summary>
        private static string GetDaemonExecutableName()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return "MSLX-Daemon.exe";
            }
            else
            {
                return "MSLX-Daemon";
            }
        }

        public static async Task<bool> GetKeyAndLinkDaemon(bool isGetKey = true, bool showDialog = true)
        {
            if (isGetKey)
            {
                // 加载配置文件，尝试自动获取Daemon API Key
                ConfigService.GetDaemonApiKey();
                await Task.Delay(500);
            }
            string errInfo= string.Empty;
            if (!string.IsNullOrEmpty(ConfigStore.DaemonApiKey))
            {
                if (showDialog)
                {
                    var addressBox = new TextBox
                    {
                        Text = ConfigStore.DaemonAddress,
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    var apiKeyBox = new TextBox
                    {
                        Text = ConfigStore.DaemonApiKey,
                    };
                    var dialogContent = new StackPanel
                    {
                        Children =
                    {
                        new TextBlock
                        {
                            Text=T("将使用以下信息链接守护程序："),
                            Margin=new Thickness(0,0,0,10)
                        },
                        new TextBlock
                        {
                            Text=T("地址："),
                            Margin=new Thickness(0,0,0,5)
                        },
                        addressBox,
                        new TextBlock
                        {
                            Text=$"API Key：",
                            Margin=new Thickness(0,0,0,5)
                        },
                        apiKeyBox
                    }
                    };
                    var dialogBuilder = DialogService.DialogManager.CreateDialog()
                        .OfType(Avalonia.Controls.Notifications.NotificationType.Information)
                        .WithTitle(T("链接守护程序"))
                        .WithContent(dialogContent);
                    dialogBuilder.Completion = new TaskCompletionSource<bool>();
                    dialogBuilder.WithActionButton(T("确认并链接"), dialog =>
                    {
                        dialogBuilder.Completion.TrySetResult(true);
                    }, true);

                    dialogBuilder.WithActionButton(T("取消"), dialog =>
                    {
                        dialogBuilder.Completion.TrySetResult(false);
                    }, true, "Standard");
                    var dialog = await dialogBuilder.TryShowAsync();
                    if (!dialog)
                    {
                        return false;
                    }
                    ConfigStore.DaemonAddress = addressBox.Text;
                    ConfigStore.DaemonApiKey = apiKeyBox.Text;
                }

                // 验证
                var (isSuccess, err) = await DaemonManager.VerifyDaemonApiKey();
                if (isSuccess)
                {
                    _ = UpdateService.UpdateDaemonApp(false);
                    return true;
                }
                else
                {
                    errInfo = err;
                }
            }
            else
            {
                errInfo = T("未获取到Daemon API Key！");
            }

            DialogService.DialogManager.DismissDialog();
            // 未获取到密钥或验证失败
            var dialogBuilder1 = DialogService.DialogManager.CreateDialog()
                .OfType(Avalonia.Controls.Notifications.NotificationType.Error)
                .WithTitle(T("验证失败！"))
                .WithContent(T("验证失败：{0}\n请重试！", errInfo));
            dialogBuilder1.Completion = new TaskCompletionSource<bool>();
            dialogBuilder1.WithActionButton(T("重试"), dialog =>
            {
                dialogBuilder1.Completion.TrySetResult(true);
            }, true);

            dialogBuilder1.WithActionButton(T("取消"), dialog =>
            {
                dialogBuilder1.Completion.TrySetResult(false);
            }, true);
            var dialog1 = await dialogBuilder1.TryShowAsync();
            if (dialog1)
            {
                return await GetKeyAndLinkDaemon();
            }

            return false;
        }

        /// <summary>
        /// 获取Daemon标准输出所用的编码。
        /// Windows 下 Daemon 运行在 Desktop 创建的隐藏控制台中，按系统 OEM 代码页（如中文系统的 GBK）输出，
        /// 而 Desktop 作为 GUI 程序默认按 UTF-8 解码，会导致中文乱码并无法识别就绪信号。
        /// </summary>
        private static Encoding? GetDaemonConsoleEncoding()
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding((int)GetOEMCP());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        /// <summary>
        /// 获取Daemon进程名（不含扩展名）
        /// </summary>
        private static string GetDaemonProcessName()
        {
            return "MSLX-Daemon";
        }

        public static Process? FindDaemonProcess()
        {
            var processes = Process.GetProcessesByName(GetDaemonProcessName());
            return processes?.FirstOrDefault();
        }

        /// <summary>
        /// 查找由当前 .app 包提供的 Daemon，避免误用 Homebrew 或其他目录中的同名进程。
        /// </summary>
        private static Process? FindBundledDaemonProcess(string executablePath)
        {
            foreach (Process process in Process.GetProcessesByName(GetDaemonProcessName()))
            {
                try
                {
                    if (PathsEqual(process.MainModule?.FileName, executablePath))
                    {
                        return process;
                    }
                }
                catch
                {
                    // 无法读取其他进程路径时忽略该进程。
                }

                process.Dispose();
            }

            return null;
        }

        private static bool PathsEqual(string? left, string? right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            {
                return false;
            }

            try
            {
                return string.Equals(
                    Path.GetFullPath(left),
                    Path.GetFullPath(right),
                    StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        /// <summary>
        /// 在目录中查找可执行文件
        /// </summary>
        private static string FindExecutable(string directory, string executableName)
        {
            try
            {
                string directPath = Path.Combine(directory, executableName);
                if (File.Exists(directPath))
                {
                    return directPath;
                }
                else
                    return string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// 为文件设置可执行权限（Linux/macOS）
        /// </summary>
        private static async Task SetExecutablePermission(string filePath)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                try
                {
                    var process = new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = "chmod",
                            Arguments = $"+x \"{filePath}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }
                    };
                    process.Start();
                    await process.WaitForExitAsync();
                }
                catch
                {
                    // 权限设置失败，忽略错误
                }
            }
        }

        /// <summary>
        /// 检查Daemon是否正在运行
        /// </summary>
        public static bool IsDaemonRunning()
        {
            try
            {
                string processName = GetDaemonProcessName();
                var processes = Process.GetProcessesByName(processName);
                return processes.Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
