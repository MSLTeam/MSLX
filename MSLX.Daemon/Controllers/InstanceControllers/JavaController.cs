using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services;
using MSLX.SDK.IServices;
using MSLX.SDK.Models;
using Newtonsoft.Json.Linq;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/java")]
[ApiController]
public class JavaController : ControllerBase
{
    private readonly IJavaScannerService _javaScanner;

    public JavaController(IJavaScannerService javaScanner)
    {
        _javaScanner = javaScanner;
    }

    [HttpGet("list")]
    public async Task<IActionResult> GetJavaList([FromQuery] bool refresh = false)
    {
        var javaList = await _javaScanner.ScanJavaAsync(refresh);
        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = refresh ? T("刷新成功") : T("获取成功"),
            Data = javaList
        });
    }
}