using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Frp;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Controllers.FrpControllers;

[ApiController]
[Route("api/frp")]
[Authorize(Roles = "admin")]
public class CreateFrpController : ControllerBase
{
    private readonly IFrpProcessService _frpService;
    public CreateFrpController(IFrpProcessService frpService)
    {
        _frpService = frpService;
    }
    
    [HttpPost("add")]
    public IActionResult CreateTunnel([FromBody] CreateFrpRequest request)
    {
        bool suc = IConfigBase.FrpList.CreateFrpConfig(request.name, request.provider, request.format,
            request.config, request.clientPath, request.tags);
        var response = new ApiResponse<JObject>
        {
            Code = suc ? 200 : 500,
            Message = suc ? T("隧道 {0} 成功添加！", request.name) : T("隧道创建失败！"),
        };

        return Ok(response);
    }

    [HttpPost("update")]
    public IActionResult UpdateTunnel([FromBody] UpdateFrpRequest request)
    {
        bool suc = IConfigBase.FrpList.UpdateFrpMetadata(request.id, request.name, request.tags);
        var response = new ApiResponse<object>
        {
            Code = suc ? 200 : 400,
            Message = suc ? T("隧道更新成功！") : T("更新失败或隧道不存在！"),
        };
        return suc ? Ok(response) : BadRequest(response);
    }

    [HttpPost("delete")]
    public IActionResult DeleteTunnel([FromBody] DeleteFrpRequest request)
    {
        bool running = _frpService.IsFrpRunning(request.id);
        if (running)
        {
            return BadRequest(new ApiResponse<JObject>
            {
                Code = 400,
                Message = T("请先停止该隧道！")
            });
        }

        bool suc = IConfigBase.FrpList.DeleteFrpConfig(request.id);

        // 清除自启动列表ID
        if (suc)
        {
            try
            {
                string autoStartKey = "frpAutoStartList";

                var currentConfig = IConfigBase.Config.ReadConfigKey(autoStartKey);
                var list = currentConfig?.ToObject<List<int>>() ?? new List<int>();

                if (list.Contains(request.id))
                {
                    list.Remove(request.id);
                    IConfigBase.Config.WriteConfigKey(autoStartKey, JArray.FromObject(list));
                }
            }
            catch
            {
                // 忽略！
            }
        }

        var response = new ApiResponse<JObject>
        {
            Code = suc ? 200 : 400,
            Message = suc ? T("隧道 {0} 删除成功！", request.id) : T("删除失败！"),
        };
        return suc ? Ok(response) : BadRequest(response);
    }
}