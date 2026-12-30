using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Frp;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Controllers.FrpControllers;

[ApiController]
[Route("api/frp/autostart")]
[Authorize(Roles = "admin")]
public class FrpAutoStartController : ControllerBase
{
    private const string ConfigKey = "frpAutoStartList";
    private const string TagsConfigKey = "frpAutoStartTags";

    [HttpGet]
    public IActionResult GetFrpAutoStartList()
    {
        var configValue = IConfigBase.Config.ReadConfigKey(ConfigKey);
        var list = configValue?.ToObject<List<int>>() ?? [];
        var tagsValue = IConfigBase.Config.ReadConfigKey(TagsConfigKey);
        var tags = tagsValue?.ToObject<List<string>>() ?? [];

        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("获取成功"),
            Data = new
            {
                frpIds = list,
                tags = tags
            }
        });
    }

    [HttpPost]
    public IActionResult UpdateFrpAutoStartList([FromBody] UpdateFrpAutoStartRequest req)
    {
        try
        {
            // 去重并过滤无效 ID
            var validIds = (req.FrpIds ?? [])
                .Distinct()
                .Where(id => IConfigBase.FrpList.IsFrpIdValid(id))
                .ToList();

            var validTags = (req.Tags ?? [])
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .Distinct()
                .ToList();

            IConfigBase.Config.WriteConfigKey(ConfigKey, JArray.FromObject(validIds));
            IConfigBase.Config.WriteConfigKey(TagsConfigKey, JArray.FromObject(validTags));

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("修改成功，已保存 {0} 个有效配置", validIds.Count),
                Data = new
                {
                    frpIds = validIds,
                    tags = validTags
                }
            });
        }
        catch (Exception ex)
        {
            return Ok(new ApiResponse<object>
            {
                Code = 500,
                Message = T("保存配置失败: {0}", ex.Message),
                Data = null
            });
        }
    }
}