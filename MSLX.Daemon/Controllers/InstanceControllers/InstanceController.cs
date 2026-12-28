using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services;
using MSLX.Daemon.Utils;
using System.Threading.Tasks;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.IServices;
using MSLX.SDK.Models.Instance;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/instance")]
[ApiController]
public class InstanceController : ControllerBase
{
    private readonly IInstanceLifecycleService _lifecycleService;
    private readonly IInstanceConsoleService _consoleService;
    private readonly IInstanceBackupService _backupService;

    public InstanceController(IInstanceLifecycleService lifecycleService, IInstanceConsoleService consoleService, IInstanceBackupService backupService)
    {
        _lifecycleService = lifecycleService;
        _consoleService = consoleService;
        _backupService = backupService;
    }

    [HttpPost("action")]
    public async Task<IActionResult> StartInstance([FromBody] ServerActionRequest request)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)request.ID))
            return NotFound(ApiResponseService.NotFound());
        string requestAction = request.Action;
        string requestQuery = string.Empty;
        string[] parts = requestAction.Split('?'); // get query
        requestAction = parts[0];
        if (parts.Length > 1)
        {
            requestQuery = parts[1];
        }

        switch (requestAction)
        {
            case "start":
                var (result, msg) = _lifecycleService.StartServer(request.ID!.Value);

                return result
                    ? Ok(ApiResponseService.Success(msg))
                    : Ok(ApiResponseService.Error(T("服务器开启失败：{0}", msg)));
            case "stop":
                bool suc = _lifecycleService.StopServer(request.ID!.Value);
                return suc
                    ? Ok(ApiResponseService.Success(T("已发送停止服务器指令")))
                    : Ok(ApiResponseService.Error(T("服务器停止失败")));
            case "restart":
                var (restartSuccess, restartMsg) = await _lifecycleService.RestartServer(request.ID!.Value);
                return restartSuccess
                    ? Ok(ApiResponseService.Success(restartMsg))
                    : Ok(ApiResponseService.Error(T("服务器重启失败：{0}", restartMsg)));
            case "forceExit":
                bool sucFE = _lifecycleService.ForceKillServer(request.ID!.Value);
                return sucFE
                    ? Ok(ApiResponseService.Success(T("已发送强制结束进程指令")))
                    : Ok(ApiResponseService.Error(T("实例强制结束失败")));
            case "agreeEula":
                bool isAgree = bool.Parse(requestQuery);
                bool ageula = await _lifecycleService.AgreeEULA(request.ID!.Value, isAgree);
                return ageula
                    ? Ok(ApiResponseService.Success(T("执行成功")))
                    : Ok(ApiResponseService.Error(T("执行失败")));
            case "backup":
                var userId = User?.FindFirst("UserId")?.Value ?? "";
                bool backup = _backupService.StartBackupServer(request.ID!.Value, userId);
                return backup
                    ? Ok(ApiResponseService.Success(T("已开始备份···")))
                    : Ok(ApiResponseService.Error(T("服务器可能不在运行，启动备份失败！")));
            default:
                // 按道理模型拦截了 这里走不到的
                return Ok(ApiResponseService.Error(T("无效的操作")));
        }
    }
}