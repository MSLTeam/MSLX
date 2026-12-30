using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Files;
using MSLX.SDK.Models.Tasks;

namespace MSLX.Daemon.Services.DeployServerService;

public class ServerCreationService : BackgroundService
{
    private readonly ILogger<ServerCreationService> _logger;
    private readonly IBackgroundTaskQueue<CreateServerTask> _taskQueue;
    private readonly IHubContext<CreationProgressHub> _hubContext;
    private readonly IMemoryCache _memoryCache;
    private readonly ServerDeploymentService _deploymentService;
    private readonly CreationTaskTracker _taskTracker;
    private readonly BackgroundTaskManager _taskManager;
    private readonly UploadSessionService _uploadSessions;

    public ServerCreationService(
        ILogger<ServerCreationService> logger,
        IBackgroundTaskQueue<CreateServerTask> taskQueue,
        IHubContext<CreationProgressHub> hubContext,
        IMemoryCache memoryCache,
        ServerDeploymentService deploymentService,
        CreationTaskTracker taskTracker,
        BackgroundTaskManager taskManager,
        UploadSessionService uploadSessions)
    {
        _logger = logger;
        _taskQueue = taskQueue;
        _hubContext = hubContext;
        _memoryCache = memoryCache;
        _deploymentService = deploymentService;
        _taskTracker = taskTracker;
        _taskManager = taskManager;
        _uploadSessions = uploadSessions;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[MSLX-Service] 服务器创建后台服务已启动。");

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // 获取任务
                var task = await _taskQueue.DequeueTaskAsync(stoppingToken);
                using var language = SDK.Localization.MessageCatalog.UseLanguage(task.Language);

                // 为该任务创建独立的 CancellationTokenSource
                using var taskCts = _taskTracker.Register(task.ServerId);
                var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, taskCts.Token);

                // 处理业务逻辑
                try
                {
                    await ProcessCreation(task, linkedCts.Token);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "处理任务失败: {ServerId}", task?.ServerId);
                    await UpdateStatusAsync(task.ServerId, Msg("创建流程异常中断: {0}", TaskText.FromException(ex)), -1, true, ex, task.BackgroundTaskId);
                }
                finally
                {
                    _taskTracker.Unregister(task.ServerId);
                    linkedCts.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[MSLX-Service] 收到停止信号，后台服务正在停止...");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "[MSLX-Service] 后台服务发生致命错误。");
        }
    }

    private async Task ProcessCreation(CreateServerTask task, CancellationToken ct)
    {
        string serverIdStr = task.ServerId;
        int serverId = int.Parse(task.ServerId);
        var request = task.Request;
        string bgTaskId = task.BackgroundTaskId;

        if ((!string.IsNullOrWhiteSpace(request.coreFileKey) && !_uploadSessions.IsOwned(request.coreFileKey, task.UserId)) ||
            (!string.IsNullOrWhiteSpace(request.packageFileKey) && !_uploadSessions.IsOwned(request.packageFileKey, task.UserId)))
        {
            throw Msg("上传会话不存在、已过期或无权访问").AsException(text => new UnauthorizedAccessException(text));
        }

        _logger.LogInformation("开始处理任务: ServerId {ServerId}", serverId);

        // 部署器有时会先报告具体原因，再抛出通用异常。
        TaskText? reportedError = null;
        ServerDeploymentService.ReportProgress progressReporter = async (msg, prog, isErr, ex) =>
        {
            reportedError = isErr || ex != null ? msg : null;
            await UpdateStatusAsync(serverIdStr, msg, prog, isErr, ex, bgTaskId);
        };

        // 初始化基本信息
        var server = new McServerInfo.ServerInfo
        {
            ID = serverId,
            Name = request.name,
            Base = request.path ?? Path.Combine(IConfigBase.GetAppDataPath(), "Servers", serverIdStr),
            Java = request.java ?? "java",
            Core = request.core,
            MinM = request.minM,
            MaxM = request.maxM,
            Args = request.args ?? "",
            IgnoreEula = request.ignoreEula,
            InputEncoding = "utf-8",
            StopCommand = request.java == "none" ? ((request.args ?? "").Contains("bedrock_server") ? "stop" : "^c") : "stop",
            MonitorPlayers = request.java != "none",
            OutputEncoding = (PlatFormServices.GetOs() == "Windows" && (!request.java?.Contains("docker") ?? false)) ? "gbk" : "utf-8",
            FileEncoding = (PlatFormServices.GetOs() == "Windows" && (!request.java?.Contains("docker") ?? false)) ? "gbk" : "utf-8",
            DockerImage = request.DockerImage ?? "MSLX://DockerImage/Java/25",
            DockerPorts = request.DockerPorts,
            DockerNetworkMode = request.DockerPorts == "0" ? "host" : "bridge"
        };

        // MCDReforged 模式
        if (request.mcdr)
        {
            if (!"docker-custom".Equals(request.java, StringComparison.OrdinalIgnoreCase))
            {
                server.Java = "none";
            }
            server.Core = "none";
            server.Args = BuildMcdrLaunchCommand(request.mcdrPython);
            server.StopCommand = "stop";
            server.MonitorPlayers = true;
            server.IgnoreEula = false;
            server.InputEncoding = "utf-8";
            server.OutputEncoding = "utf-8";
            server.FileEncoding = "utf-8";
            server.ServerPropertiesPath = "server/server.properties";
            server.PluginsPath = "server/plugins";
            server.ModsPath = "server/mods";
            server.WorldPath = "server/world";
            server.RegionPath = "region";
        }

        if (!IConfigBase.ServerList.CreateServer(server))
        {
            _logger.LogWarning("实例 ID {ServerId} 已存在，创建已中止。", serverId);
            if (!string.IsNullOrEmpty(bgTaskId))
                _taskManager.SetFailed(bgTaskId, Msg("实例 ID {0} 已存在，创建已中止。", serverId));
            return;
        }

        // 清理已创建的服务器配置和目录
        void CleanupFailedDeployment()
        {
            // 仅当用户在取消部署对话框中明确勾选了“清理文件”时，才清理实例目录
            bool shouldCleanupFiles = _taskTracker.ShouldCleanupFiles(serverIdStr);
            
            try
            {
                IConfigBase.ServerList.DeleteServer((uint)serverId, false);
            }
            catch (Exception cleanupEx)
            {
                _logger.LogWarning(cleanupEx, "清理时删除服务器配置失败: {ServerId}", serverId);
            }

            if (shouldCleanupFiles && Directory.Exists(server.Base))
            {
                try
                {
                    // Windows 系统尝试移动到回收站，其他系统直接删除
                    if (OperatingSystem.IsWindows())
                    {
                        FileUtils.MoveToRecycleBin(server.Base);
                    }
                    else
                    {
                        Directory.Delete(server.Base, true);
                    }
                    _logger.LogInformation("用户已同意清理实例文件，已删除目录: {Path}", server.Base);
                }
                catch (Exception cleanupEx)
                {
                    _logger.LogWarning(cleanupEx, "清理时删除目录失败: {Path}", server.Base);
                }
            }
            else
            {
                _logger.LogInformation("保留实例文件，跳过目录清理: {Path}", server.Base);
            }
        }

        try
        {
            await progressReporter(Msg("创建任务已开始，正在初始化..."), 0);
            Directory.CreateDirectory(server.Base);
            _logger.LogInformation("服务器 {ServerId} 基础目录已配置。", serverId);

            // 处理docker镜像
            bool isDockerMode = "docker-java".Equals(server.Java, StringComparison.OrdinalIgnoreCase) ||
                                "docker-custom".Equals(server.Java, StringComparison.OrdinalIgnoreCase);

            if (isDockerMode && !string.IsNullOrWhiteSpace(server.DockerImage))
            {
                string realImageName = server.DockerImage;
                if (server.DockerImage.StartsWith("MSLX://DockerImage/Java/", StringComparison.OrdinalIgnoreCase))
                {
                    var tag = server.DockerImage.Replace("MSLX://DockerImage/Java/", "").Trim();
                    realImageName = $"docker.mslmc.cn/xiaoyululu/mslx-runtime:java{tag}";
                }

                await progressReporter(Msg("正在检测并下载镜像 [{0}]，请耐心等待...", realImageName.Replace("docker.mslmc.cn/xiaoyululu/", "")), 10);

                await _deploymentService.PullImageIfNeededAsync(serverIdStr, realImageName, progressReporter);
                ct.ThrowIfCancellationRequested();
                await _deploymentService.PullImageIfNeededAsync(serverIdStr, "docker.mslmc.cn/xiaoyululu/mslx-runtime:network-tool", progressReporter);

                _logger.LogInformation("服务器 {ServerId} 底层 Docker 运行镜像已成功拉取就绪。", serverId);
            }

            ct.ThrowIfCancellationRequested();

            // MCDR 模式走独立部署流程
            if (request.mcdr)
            {
                await _deploymentService.DeployMcdrAsync(serverIdStr, server, request, progressReporter, ct);
                if (!string.IsNullOrWhiteSpace(request.packageFileKey)) _uploadSessions.Remove(request.packageFileKey);
                if (!string.IsNullOrWhiteSpace(request.coreFileKey)) _uploadSessions.Remove(request.coreFileKey);
                await progressReporter(Msg("服务器创建成功！"), 100);
                return;
            }

            // 远程下载整合包
            if (!string.IsNullOrEmpty(request.packageUrl))
            {
                string tempPackageFileKey = await _deploymentService.DownloadPackageAsync(serverIdStr, request.packageUrl, request.packageSha256, progressReporter, ct);
                ct.ThrowIfCancellationRequested();
                await _deploymentService.DeployPackageAsync(serverIdStr, tempPackageFileKey, null, server.Base, progressReporter, ct);
                await _deploymentService.ChmodBedrockServerAsync(serverIdStr, server.Base, progressReporter);
            }

            ct.ThrowIfCancellationRequested();

            // 部署整合包
            if (!string.IsNullOrEmpty(request.packageFileKey) || !string.IsNullOrEmpty(request.packageLocalPath))
            {
                await _deploymentService.DeployPackageAsync(serverIdStr, request.packageFileKey, request.packageLocalPath, server.Base, progressReporter, ct);
                if (!string.IsNullOrWhiteSpace(request.packageFileKey)) _uploadSessions.Remove(request.packageFileKey);
            }

            ct.ThrowIfCancellationRequested();

            // 部署 Java
            await _deploymentService.EnsureJavaAsync(serverIdStr, request.java, progressReporter, ct);

            ct.ThrowIfCancellationRequested();

            // 部署核心
            await _deploymentService.DeployCoreAsync(
                serverIdStr,
                server.Base,
                server.Core,
                request.coreFileKey,
                request.coreUrl,
                request.coreSha256,
                progressReporter,
                ct
            );
            if (!string.IsNullOrWhiteSpace(request.coreFileKey)) _uploadSessions.Remove(request.coreFileKey);

            ct.ThrowIfCancellationRequested();

            // 安装 NeoForge
            string? newLaunchArgs = await _deploymentService.InstallForgeIfNeededAsync(
                serverIdStr,
                server.Base,
                server.Core,
                server.Java,
                progressReporter,
                server.DockerImage
            );

            ct.ThrowIfCancellationRequested();

            // 更新启动参数
            if (!string.IsNullOrEmpty(newLaunchArgs))
            {
                server.Core = newLaunchArgs;
                IConfigBase.ServerList.UpdateServer(server);
                _logger.LogInformation("已更新 Forge 启动参数: {Args}", newLaunchArgs);
            }

            await progressReporter(Msg("服务器创建成功！"), 100);
        }
        catch (TaskCanceledException ex)
        {
            // TaskCanceledException 来自 Downloader 库的网络层（连接中断/超时），不是用户取消
            _logger.LogWarning(ex, "下载过程中连接中断: ServerId {ServerId}", serverId);
            CleanupFailedDeployment();
            if (!string.IsNullOrEmpty(bgTaskId)) _taskManager.SetFailed(bgTaskId, Msg("下载过程中连接中断"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 仅当 ct 确实被触发时才是用户主动取消
            _logger.LogInformation("任务已取消，正在清理: ServerId {ServerId}", serverId);
            CleanupFailedDeployment();
            await UpdateStatusAsync(serverIdStr, Msg("部署任务已被用户取消。"), -1, true, null, bgTaskId);
            if (!string.IsNullOrEmpty(bgTaskId)) _taskManager.UpdateProgress(bgTaskId, 100, Msg("部署任务已被用户取消。"), TaskState.Canceled);
        }
        catch (OperationCanceledException ex)
        {
            // ct 未被触发但出现了 OperationCanceledException → 网络层中断通过 report() 传播
            _logger.LogWarning(ex, "下载过程中连接中断: ServerId {ServerId}", serverId);
            CleanupFailedDeployment();
            if (!string.IsNullOrEmpty(bgTaskId)) _taskManager.SetFailed(bgTaskId, Msg("下载过程中连接中断"));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "部署失败，正在清理: ServerId {ServerId}", serverId);
            CleanupFailedDeployment();
            if (!string.IsNullOrEmpty(bgTaskId)) _taskManager.SetFailed(bgTaskId, reportedError ?? TaskText.FromException(ex));
        }
    }

    /// <summary>
    /// 构建 MCDR 启动命令(交给自定义模式的 cmd/bash 包装执行)。
    /// </summary>
    private static string BuildMcdrLaunchCommand(string? python)
    {
        string py = string.IsNullOrWhiteSpace(python) ? "python" : python.Trim();
        if (py.Contains(' ') && !py.StartsWith('"'))
        {
            py = $"\"{py}\"";
        }

        return $"{py} -m mcdreforged start";
    }

    /// <summary>
    /// 状态更新：处理SignalR和缓存
    /// </summary>
    private async Task UpdateStatusAsync(string serverId, TaskText message, double? progress, bool isError = false, Exception? exception = null, string bgTaskId = "")
    {
        var text = message.ToString();
        if (isError || exception != null)
            _logger.LogError(exception, "[{ServerId}] Error: {Message}", serverId, text);
        else
            _logger.LogInformation("[{ServerId}] Status: {Message} ({Progress}%)", serverId, text, progress);

        var status = new CacheableStatus { MessageText = message, Progress = progress ?? 0 };
        _memoryCache.Set(serverId, status, TimeSpan.FromMinutes(10));
        await TaskProgress.SendAsync(_hubContext.Clients, serverId, message,
            (group, localized) => group.SendAsync("StatusUpdate", serverId, localized, progress));

        if (!string.IsNullOrEmpty(bgTaskId))
        {
            if (isError || exception != null)
            {
                _taskManager.SetFailed(bgTaskId, message);
            }
            else if (progress >= 100)
            {
                _taskManager.SetSuccess(bgTaskId, message);
            }
            else
            {
                _taskManager.UpdateProgress(bgTaskId, (int)Math.Max(0, progress ?? 0), message);
            }
        }
    }
}
