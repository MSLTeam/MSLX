using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Utils.ConfigUtils;
using Newtonsoft.Json.Linq;
using MSLX.Daemon.Services;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Utils.BackgroundTasks;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;
using MSLX.SDK.Models.Tasks;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[ApiController]
[Route("api/instance")]
[Authorize(Roles = "admin")]
public class CreateInstanceController : ControllerBase
{
    private readonly IBackgroundTaskQueue<CreateServerTask> _taskQueue;
    private readonly IInstanceLifecycleService _lifecycleService;
    private readonly CreationTaskTracker _taskTracker;
    private readonly BackgroundTaskManager _taskManager;
    private readonly UploadSessionService _uploadSessions;
    private readonly InstanceStateStore _stateStore;

    public CreateInstanceController(
        IBackgroundTaskQueue<CreateServerTask> taskQueue, 
        IInstanceLifecycleService lifecycleService, 
        CreationTaskTracker taskTracker,
        BackgroundTaskManager taskManager,
        UploadSessionService uploadSessions,
        InstanceStateStore stateStore)
    {
        _taskQueue = taskQueue;
        _lifecycleService = lifecycleService;
        _taskTracker = taskTracker;
        _taskManager = taskManager;
        _uploadSessions = uploadSessions;
        _stateStore = stateStore;
    }

    [HttpPost("createServer")]
    public async Task<IActionResult> CreateServer([FromBody] CreateServerRequest request)
    {
        var userId = User?.FindFirst("UserId")?.Value ?? "";

        if ((!string.IsNullOrWhiteSpace(request.coreFileKey) && !_uploadSessions.IsOwned(request.coreFileKey, userId)) ||
            (!string.IsNullOrWhiteSpace(request.packageFileKey) && !_uploadSessions.IsOwned(request.packageFileKey, userId)))
        {
            return BadRequest(new ApiResponse<object> { Code = 403, Message = T("上传会话不存在、已过期或无权访问") });
        }

        var serverId = IConfigBase.ServerList.GenerateServerId();

        // 创建全局后台任务
        var (bgTask, _) = _taskManager.CreateTask(
            userId, 
            serverId, 
            MSLX.SDK.Models.Files.TaskType.CreateServer, 
            Msg("创建实例 {0}", request.name),
            request.core ?? request.name
        );

        // 创建一个任务对象
        var task = new CreateServerTask
        {
            Language = CurrentLanguage,
            ServerId = serverId.ToString(), 
            Request = request,
            BackgroundTaskId = bgTask.Id,
            UserId = userId
        };
        
        await _taskQueue.QueueTaskAsync(task); // 添加任务到后台队列
        
        var response = new ApiResponse<JObject>
        {
            Code = 200,
            Message = T("创建任务已提交"),
            Data = new JObject
            {
                ["serverId"] = serverId
            }
        };

        return Ok(response);
    }
    
    [HttpPost("delete")]
    public IActionResult DeleteServer([FromBody] DeleteServerRequest request)
    {
        bool suc;
        lock (_stateStore.GetOperationLock(request.Id))
        {
            if (_stateStore.GetRestoreBlockReason(request.Id) is { } blocked)
                return Conflict(new ApiResponse<object> { Code = 409, Message = blocked });
            if (_lifecycleService.IsServerRunning(request.Id))
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = T("服务器实例正在运行，请先停止再删除！"),
                });
            }
            suc = IConfigBase.ServerList.DeleteServer(request.Id, request.DeleteFiles ?? false);
        }
        var response = new ApiResponse<object>
        {
            Code = suc ? 200 : 400,
            Message = suc ? T("服务器实例 {0} 删除成功！", request.Id) : T("服务器实例 {0} 删除失败！", request.Id),
        };

        return suc ? Ok(response) : BadRequest(response);
    }

    [HttpPost("cancelCreation")]
    public IActionResult CancelCreation([FromBody] CancelCreationRequest request)
    {
        bool cancelled = _taskTracker.TryCancel(request.ServerId, request.CleanupFiles);

        var response = new ApiResponse<object>
        {
            Code = cancelled ? 200 : 404,
            Message = cancelled ? T("取消信号已发送") : T("未找到正在执行的创建任务 (ServerId: {0})", request.ServerId)
        };

        return cancelled ? Ok(response) : BadRequest(response);
    }
}
