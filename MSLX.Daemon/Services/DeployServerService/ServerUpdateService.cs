using Downloader;
using Microsoft.AspNetCore.SignalR;
using MSLX.Daemon.Hubs;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Services.DeployServerService;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models.Tasks;

namespace MSLX.Daemon.Services.DeployServerService;

public class ServerUpdateService : BackgroundService
{
    private readonly ILogger<ServerUpdateService> _logger;
    private readonly IBackgroundTaskQueue<UpdateServerTask> _taskQueue;
    private readonly IHubContext<UpdateProgressHub> _hubContext;
    private readonly ServerDeploymentService _deployer; 
    private readonly BackgroundTaskManager _taskManager;
    private readonly UploadSessionService _uploadSessions;
    private readonly InstanceStateStore _stateStore;

    public ServerUpdateService(
        ILogger<ServerUpdateService> logger,
        IBackgroundTaskQueue<UpdateServerTask> taskQueue,
        IHubContext<UpdateProgressHub> hubContext,
        ServerDeploymentService deployer,
        BackgroundTaskManager taskManager,
        UploadSessionService uploadSessions,
        InstanceStateStore stateStore)
    {
        _logger = logger;
        _taskQueue = taskQueue;
        _hubContext = hubContext;
        _deployer = deployer;
        _taskManager = taskManager;
        _uploadSessions = uploadSessions;
        _stateStore = stateStore;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("[MSLX-Service] 服务器更新后台服务已启动。");

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // 获取任务
                var task = await _taskQueue.DequeueTaskAsync(stoppingToken);
                using var language = SDK.Localization.MessageCatalog.UseLanguage(task.Language);

                // 执行业务逻辑
                try
                {
                    await ProcessUpdate(task);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "更新任务异常: {ServerId}", task?.ServerId);

                    if (task != null)
                    {
                        if (!string.IsNullOrEmpty(task.BackgroundTaskId))
                        {
                            _taskManager.SetFailed(task.BackgroundTaskId, TaskText.FromException(ex));
                        }

                        await TaskProgress.SendAsync(_hubContext.Clients, task.ServerId, Msg("系统内部错误"),
                            (group, text) => group.SendAsync("UpdateStatus", text, -1, true));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[MSLX-Service] 服务器更新服务已停止（正常退出）。");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "[MSLX-Service] 服务器更新服务发生致命错误。");
        }
    }

    private async Task ProcessUpdate(UpdateServerTask task)
    {
        var req = task.Request;
        string sid = task.ServerId;
        string bgTaskId = task.BackgroundTaskId;

        if (!string.IsNullOrWhiteSpace(req.CoreFileKey) && !_uploadSessions.IsOwned(req.CoreFileKey, task.UserId))
        {
            throw Msg("上传会话不存在、已过期或无权访问").AsException(text => new UnauthorizedAccessException(text));
        }

        // 定义回调
        ServerDeploymentService.ReportProgress report = async (msg, progress, isErr, ex) =>
        {
             await TaskProgress.SendAsync(_hubContext.Clients, sid, msg,
                 (group, text) => group.SendAsync("UpdateStatus", text, progress, isErr));
             if (isErr && ex != null) _logger.LogError(ex, "{Message}", msg.ToString());

             if (!string.IsNullOrEmpty(bgTaskId))
             {
                 if (isErr || ex != null)
                 {
                     _taskManager.SetFailed(bgTaskId, msg);
                 }
                 else if (progress >= 100)
                 {
                     _taskManager.SetSuccess(bgTaskId, msg);
                 }
                 else
                 {
                     _taskManager.UpdateProgress(bgTaskId, (int)Math.Max(0, progress ?? 0), msg);
                 }
             }
        };

        TaskText? reportedError = null;
        ServerDeploymentService.ReportProgress reportDeployment = (msg, progress, isErr, ex) =>
        {
            reportedError = isErr || ex != null ? msg : null;
            return report(msg, progress >= 100 ? 99 : progress, isErr, ex);
        };

        await report(Msg("正在准备更新..."), 0);

        uint id = (uint)req.ID;
        if (!_stateStore.TryBeginWorldOperation(id, restoring: false))
        {
            await report(_stateStore.GetRestoreBlockMessage(id) ?? Msg("实例正在处理存档，请稍后重试"), -1, true);
            return;
        }

        try 
        {
            var server = IConfigBase.ServerList.GetServer((uint)req.ID);
            if (server == null) 
            {
                await report(Msg("找不到服务器配置"), -1, true);
                return;
            }

            // 更新基础配置
            server.Name = req.Name;
            server.MinM = req.MinM ?? server.MinM;
            server.MaxM = req.MaxM ?? server.MaxM;
            server.Args = req.Args ?? "";
            // server.Java = req.Java;
            server.Core = req.Core;
            server.Base = req.Base;
            server.ForceExitDelay = req.ForceExitDelay;
            server.BackupDelay = req.BackupDelay;
            server.BackupMaxCount = req.BackupMaxCount;
            server.BackupPath = req.BackupPath;
            server.StopCommand = req.StopCommand;
            server.MonitorPlayers = req.MonitorPlayers;
            server.AllowOriginASCIIColors = req.AllowOriginASCIIColors;
            server.EnablePty = req.EnablePty;
            server.YggdrasilApiAddr = req.YggdrasilApiAddr;
            server.RunOnStartup = req.RunOnStartup;
            server.AutoRestart = req.AutoRestart;
            server.IgnoreEula = req.IgnoreEula;
            server.ForceJvmUTF8 = req.ForceJvmUTF8;
            server.InputEncoding = req.InputEncoding;
            server.OutputEncoding = req.OutputEncoding;
            server.FileEncoding = req.FileEncoding;
            server.ExpireTime = req.ExpireTime;
            server.BindFrpId = req.BindFrpId;
            server.RconMode = req.RconMode;
            server.ConsoleSlashMode = req.ConsoleSlashMode ?? server.ConsoleSlashMode;
            // docker的一堆配置
            server.DockerImage = req.DockerImage;
            server.DockerWorkingDir = req.DockerWorkingDir;
            server.DockerVolumes = req.DockerVolumes;
            server.DockerEnvVars = req.DockerEnvVars;
            server.DockerNetworkMode = req.DockerNetworkMode;
            server.DockerNetworkAlias = req.DockerNetworkAlias;
            server.DockerPorts = req.DockerPorts;
            server.DockerCpuPercentage = req.DockerCpuPercentage;
            server.DockerCpuCores = req.DockerCpuCores;
            server.DockerMaxMemoryMb = req.DockerMaxMemoryMb;
            server.DockerMaxSwapMb = req.DockerMaxSwapMb;
            server.DockerMaxStorage = req.DockerMaxStorage;
            server.DockerUploadRate = req.DockerUploadRate;
            server.DockerDownloadRate = req.DockerDownloadRate;
            server.DockerExtraArgs = req.DockerExtraArgs;
            server.DockerExtraHosts = req.DockerExtraHosts;
            try
            {
                server.ServerPropertiesPath = ServerPropertiesPathUtils.NormalizeRelativePath(req.ServerPropertiesPath);
                server.PluginsPath = ServerPropertiesPathUtils.NormalizeRelativePath(req.PluginsPath, "plugins", Msg("插件目录路径必须是实例目录内的相对路径"));
                server.ModsPath = ServerPropertiesPathUtils.NormalizeRelativePath(req.ModsPath, "mods", Msg("模组目录路径必须是实例目录内的相对路径"));
                server.WorldPath = ServerPropertiesPathUtils.NormalizeRelativePath(req.WorldPath, "world", Msg("地图目录路径必须是实例目录内的相对路径"));
                server.RegionPath = ServerPropertiesPathUtils.NormalizeRelativePath(req.RegionPath, "region", Msg("Region 目录路径必须是地图目录内的相对路径"));
            }
            catch (ArgumentException ex)
            {
                await report(Msg("路径配置无效: {0}", TaskText.FromException(ex)), -1, true);
                return;
            }

            try
            {
                if (BackupArchive.FindSharedBackupInstance(server, IConfigBase.ServerList.GetServerList()) is { } shared)
                {
                    await report(Msg("备份目录与实例 \"{0}\" (#{1}) 冲突，请为每个实例指定独立的备份目录", shared.Name, shared.ID), -1, true);
                    return;
                }
            }
            catch (ArgumentException ex)
            {
                await report(Msg("备份目录配置无效: {0}", TaskText.FromException(ex)), -1, true);
                return;
            }

            IConfigBase.ServerList.UpdateServer(server);

            // 检查 Java
            if (!string.IsNullOrEmpty(req.Java))
            {
                await _deployer.EnsureJavaAsync(sid, req.Java, reportDeployment, null);
                server.Java = req.Java; // 下载成功后再保存路径
            }

            // 检查 Core
            if (!string.IsNullOrEmpty(req.CoreUrl) || !string.IsNullOrEmpty(req.CoreFileKey))
            {
                string coreName = server.Core;
                
                await _deployer.DeployCoreAsync(sid, server.Base, coreName, req.CoreFileKey, req.CoreUrl, req.CoreSha256, reportDeployment, null);
                if (!string.IsNullOrWhiteSpace(req.CoreFileKey)) _uploadSessions.Remove(req.CoreFileKey);
            }

            // NeoForge 安装
            if ((server.Core.Contains("forge") || server.Core.Contains("neoforge")) && server.Core.Contains(".jar") && !server.Core.Contains("arclight"))
            {
               string? newArgs = await _deployer.InstallForgeIfNeededAsync(sid, server.Base, server.Core, server.Java, reportDeployment, server.DockerImage);
               if(newArgs != null) server.Core = newArgs;
            }

            // 保存最终配置
            if (!IConfigBase.ServerList.UpdateServer(server, req.Tags))
            {
                await report(Msg("找不到服务器配置"), -1, true);
                return;
            }
            
            await report(Msg("更新完成！"), 100);
        }
        catch (Exception ex)
        {
            if (reportedError == null) await report(TaskText.FromException(ex), -1, true, ex);
        }
        finally
        {
            _stateStore.EndWorldOperation(id);
        }
    }
}
