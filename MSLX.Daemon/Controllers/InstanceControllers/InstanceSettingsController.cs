using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;
using MSLX.SDK.Models.Tasks;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/instance/settings")]
[ApiController]
public class InstanceSettingsController : ControllerBase
{
    private readonly IInstanceLifecycleService _lifecycleService;
    private readonly IBackgroundTaskQueue<UpdateServerTask> _updateQueue;
    private readonly BackgroundTaskManager _taskManager;
    private readonly UploadSessionService _uploadSessions;
    private readonly InstanceStateStore _stateStore;

    public InstanceSettingsController(
        IInstanceLifecycleService lifecycleService,
        IBackgroundTaskQueue<UpdateServerTask> updateQueue,
        BackgroundTaskManager taskManager,
        UploadSessionService uploadSessions,
        InstanceStateStore stateStore)
    {
        _lifecycleService = lifecycleService;
        _updateQueue = updateQueue;
        _taskManager = taskManager;
        _uploadSessions = uploadSessions;
        _stateStore = stateStore;
    }

    [HttpGet("general/{id}")]
    public IActionResult GetGeneralSettings(uint id)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            McServerInfo.ServerInfo serverInfo =
                IConfigBase.ServerList.GetServer(id) ?? throw new Exception(T("未找到服务端实例配置"));
            serverInfo.ConsoleSlashMode ??= "auto";
            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("获取成功"),
                Data = serverInfo
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = e.Message,
            });
        }
    }

    [HttpPost("general/{id}")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Update([FromRoute] uint id, [FromBody] UpdateServerRequest request)
    {
        // 校验ID
        if (id != request.ID) return BadRequest(new ApiResponse<object>
        {
            Code = 400,
            Message = T("路由ID与请求体ID不一致"),
        });
        // if (!ModelState.IsValid) return BadRequest(ModelState);
        if (_stateStore.GetRestoreBlockReason(id) is { } blocked)
            return Conflict(new ApiResponse<object> { Code = 409, Message = blocked });

        var server = IConfigBase.ServerList.GetServer(id);
        if (server == null) return NotFound(T("服务器不存在"));

        var userId = User?.FindFirst("UserId")?.Value ?? "";
        if (!string.IsNullOrWhiteSpace(request.CoreFileKey) && !_uploadSessions.IsOwned(request.CoreFileKey, userId))
        {
            return BadRequest(new ApiResponse<object> { Code = 403, Message = T("上传会话不存在、已过期或无权访问") });
        }

        try
        {
            var probe = new McServerInfo.ServerInfo
            {
                ID = (int)id,
                Name = request.Name,
                Base = request.Base,
                Java = request.Java,
                Core = request.Core,
                BackupPath = request.BackupPath
            };
            if (BackupArchive.FindSharedBackupInstance(probe, IConfigBase.ServerList.GetServerList()) is { } shared)
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = T("备份目录与实例 \"{0}\" (#{1}) 冲突，请为每个实例指定独立的备份目录", shared.Name, shared.ID)
                });
            }
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("备份目录配置无效: {0}", ex.Message) });
        }

        // 是否存在耗时操作
        bool needDownloadCore = !string.IsNullOrEmpty(request.CoreUrl) || !string.IsNullOrEmpty(request.CoreFileKey);
        bool needDownloadJava = IsJavaNeedDownload(request.Java);
        // 如果用户把neoforge/forge安装包传了进来 需要自动执行安装
        bool needInstallForge = (request.Core.Contains("forge") || request.Core.Contains("neoforge")) &&
                                (server.Core != request.Core || needDownloadCore) && request.Core.Contains(".jar") && !request.Core.Contains("arclight");

        // 判断是否需要进入后台队列
        bool needsBackgroundProcessing = needDownloadCore || needDownloadJava || needInstallForge;

        if (needsBackgroundProcessing)
        {
            if (_lifecycleService.IsServerRunning(id))
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = T("涉及修改运行核心内容，请先关闭服务器再操作！"),
                });
            }
            
            var (bgTask, _) = _taskManager.CreateTask(
                userId, 
                id, 
                MSLX.SDK.Models.Files.TaskType.UpdateServer, 
                Msg("更新实例 {0}", server.Name),
                request.Core ?? server.Core
            );

            // 丢后台
            await _updateQueue.QueueTaskAsync(new UpdateServerTask 
            { 
                Language = CurrentLanguage,
                Request = request,
                BackgroundTaskId = bgTask.Id,
                UserId = userId
            });
            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("更新任务已提交，正在后台处理..."),
                Data = new { needListen = true } 
            });
        }
        else
        {
            // 直接保存参数
            
            server.Name = request.Name;
            server.MinM = request.MinM ?? server.MinM;
            server.MaxM = request.MaxM ?? server.MaxM;
            server.Args = request.Args ?? "";
            server.Java = request.Java;
            server.Core = request.Core;
            server.Base = request.Base;
            server.ForceExitDelay = request.ForceExitDelay;
            server.BackupDelay = request.BackupDelay;
            server.BackupMaxCount = request.BackupMaxCount;
            server.BackupPath = request.BackupPath;
            server.StopCommand = request.StopCommand;
            server.MonitorPlayers = request.MonitorPlayers;
            server.YggdrasilApiAddr = request.YggdrasilApiAddr;
            server.RunOnStartup = request.RunOnStartup;
            server.AllowOriginASCIIColors = request.AllowOriginASCIIColors;
            server.EnablePty = request.EnablePty;
            server.AutoRestart = request.AutoRestart;
            server.IgnoreEula = request.IgnoreEula;
            server.ForceJvmUTF8 = request.ForceJvmUTF8;
            server.ForceAutoRestart = request.ForceAutoRestart;
            server.InputEncoding = request.InputEncoding;
            server.OutputEncoding = request.OutputEncoding;
            server.FileEncoding = request.FileEncoding;
            server.ExpireTime = request.ExpireTime;
            server.BindFrpId = request.BindFrpId;
            server.RconMode = request.RconMode;
            server.ConsoleSlashMode = request.ConsoleSlashMode ?? server.ConsoleSlashMode;
            // docker的一堆配置
            server.DockerImage = request.DockerImage;
            server.DockerWorkingDir = request.DockerWorkingDir;
            server.DockerVolumes = request.DockerVolumes;
            server.DockerEnvVars = request.DockerEnvVars;
            server.DockerNetworkMode = request.DockerNetworkMode;
            server.DockerNetworkAlias = request.DockerNetworkAlias;
            server.DockerPorts = request.DockerPorts;
            server.DockerCpuPercentage = request.DockerCpuPercentage;
            server.DockerCpuCores = request.DockerCpuCores;
            server.DockerMaxMemoryMb = request.DockerMaxMemoryMb;
            server.DockerMaxSwapMb = request.DockerMaxSwapMb;
            server.DockerMaxStorage = request.DockerMaxStorage;
            server.DockerUploadRate = request.DockerUploadRate;
            server.DockerDownloadRate = request.DockerDownloadRate;
            server.DockerExtraArgs = request.DockerExtraArgs;
            server.DockerExtraHosts = request.DockerExtraHosts;
            try
            {
                server.ServerPropertiesPath = ServerPropertiesPathUtils.NormalizeRelativePath(request.ServerPropertiesPath);
                server.PluginsPath = ServerPropertiesPathUtils.NormalizeRelativePath(request.PluginsPath, "plugins", T("插件目录路径必须是实例目录内的相对路径"));
                server.ModsPath = ServerPropertiesPathUtils.NormalizeRelativePath(request.ModsPath, "mods", T("模组目录路径必须是实例目录内的相对路径"));
                server.WorldPath = ServerPropertiesPathUtils.NormalizeRelativePath(request.WorldPath, "world", T("地图目录路径必须是实例目录内的相对路径"));
                server.RegionPath = ServerPropertiesPathUtils.NormalizeRelativePath(request.RegionPath, "region", T("Region 目录路径必须是地图目录内的相对路径"));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = ex.Message,
                });
            }

            lock (_stateStore.GetOperationLock(id))
            {
                if (_stateStore.GetRestoreBlockReason(id) is { } restoreBlock)
                    return Conflict(new ApiResponse<object> { Code = 409, Message = restoreBlock });
                if (!IConfigBase.ServerList.UpdateServer(server, request.Tags))
                    return NotFound(ApiResponseService.NotFound());
            }

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("配置更新成功！"),
                Data = new { needListen = false }
            });
        }
    }


    // 下崽吗～
    private bool IsJavaNeedDownload(string javaConfig)
    {
        // 不是MSLX协议的 就不管了 写错了自己的问题嗷
        if (string.IsNullOrEmpty(javaConfig) || !javaConfig.StartsWith("MSLX://Java/"))
            return false;

        // 解析版本
        string version = javaConfig.Replace("MSLX://Java/", "");
        string javaBaseDir = Path.Combine(IConfigBase.GetAppDataPath(), "Tools", "Java");
        string javaExec = PlatFormServices.GetOs() == "Windows" ? "java.exe" : "java";

        // 检查文件是否存在
        string fullPath = Path.Combine(javaBaseDir, version, "bin", javaExec);

        // 如果文件已存在，就不需要下载
        return !System.IO.File.Exists(fullPath);
    }
}
