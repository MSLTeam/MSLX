using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.Daemon.Services;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Plugins;
using MSLX.Daemon.Services.PluginsService;

namespace MSLX.Daemon.Controllers.PluginsController;

[ApiController]
[Route("api/plugins")]
public class PluginManagerController : ControllerBase
{
    private readonly IMemoryCache _cache;
    private readonly ILogger<PluginManagerController> _logger;
    private readonly PluginPackageService _packages;
    private readonly UploadSessionService _uploadSessions;
    private static readonly ParallelDownloader _downloader = new ParallelDownloader();

    public PluginManagerController(IMemoryCache cache, ILogger<PluginManagerController> logger, PluginPackageService packages, UploadSessionService uploadSessions)
    {
        _cache = cache;
        _logger = logger;
        _packages = packages;
        _uploadSessions = uploadSessions;
    }

    #region 插件本地上传与热重载

    [HttpPost("upload")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> UploadLocalPlugin([FromBody] UploadPluginRequest request)
    {
        if (!Guid.TryParseExact(request.FileId, "N", out _))
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("文件 ID 无效") });
        if (!_uploadSessions.IsOwned(request.FileId, User))
            return BadRequest(new ApiResponse<object> { Code = 403, Message = T("上传会话不存在、已过期或无权访问") });
        var tempPath = Path.Combine(IConfigBase.GetAppDataPath(), "Temp", "Uploads", request.FileId + ".tmp");
        if (!System.IO.File.Exists(tempPath)) return NotFound(new ApiResponse<object> { Code = 404, Message = T("未找到已上传的临时文件") });
        try
        {
            var result = await _packages.InstallAsync(tempPath, request, HttpContext.RequestAborted);
            return Ok(new ApiResponse<object> { Code = 200, Message = result.Enabled ? T("插件已安装并加载") : T("插件已安装，保持禁用状态"), Data = result });
        }
        catch (SyncConflictException ex) { return Conflict(new ApiResponse<object> { Code = 409, Message = ex.Message }); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "插件安装失败");
            return BadRequest(new ApiResponse<object> { Code = 400, Message = ex.Message });
        }
        finally
        {
            if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
            _uploadSessions.Remove(request.FileId);
        }
    }

    #endregion

    #region 插件安装(下载)

    // 提交下载
    [HttpPost("install")]
    [Authorize(Roles = "admin")]
    public IActionResult StartInstallPlugin([FromBody] InstallPluginRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DownloadUrl) || string.IsNullOrWhiteSpace(request.FileName))
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("下载地址和文件名不能为空") });
        }

        var safeFileName = Path.GetFileName(request.FileName);

        var pluginsPath = Path.Combine(IConfigBase.GetAppDataPath(), "Plugins");
        var filePath = Path.Combine(pluginsPath, safeFileName);

        if (System.IO.File.Exists(filePath) && !request.Overwrite)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("插件 {0} 已存在，请勿重复安装！", safeFileName) });
        }

        // 任务ID
        string taskId = Guid.NewGuid().ToString("N");
        string cacheKey = $"Task_PluginInstall_{taskId}";

        UpdateStatus(cacheKey, "pending", 0, Msg("准备开始下载插件..."));

        _ = Task.Run(() => PerformDownloadTask(request, safeFileName, cacheKey));

        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("插件下载任务已提交"),
            Data = new { TaskId = taskId }
        });
    }

    // 查进度
    [HttpGet("task/install/{taskId}")]
    [Authorize(Roles = "admin")]
    public IActionResult GetInstallStatus(string taskId)
    {
        if (_cache.TryGetValue($"Task_PluginInstall_{taskId}", out TaskStatusResponse? status))
        {
            return Ok(new ApiResponse<TaskStatusResponse>
            {
                Code = 200,
                Data = status
            });
        }
        return NotFound(new ApiResponse<object> { Code = 404, Message = T("任务不存在或已过期") });
    }

    private async Task PerformDownloadTask(InstallPluginRequest request, string fileName, string cacheKey)
    {
        var staging = Path.Combine(IConfigBase.GetAppDataPath(), "Temp", "PluginDownloads", Guid.NewGuid().ToString("N") + ".dll");
        Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
        try
        {
            UpdateStatus(cacheKey, "processing", 0, Msg("正在连接下载源..."));
            var result = await _downloader.DownloadTaskFileAsync(request.DownloadUrl, staging,
                onProgress: (progress, speed) => UpdateStatus(cacheKey, "processing", (int)progress, Msg("正在下载: {0}", speed)), progressIntervalMs: 500);
            if (!result.Success) throw Msg("下载失败: {0}", result.ErrorMessage).AsException(message => new IOException(message));
            await PluginPackageService.ValidateDownloadedPackageAsync(staging, request.Sha256);
            var installed = await _packages.InstallAsync(staging, new UploadPluginRequest
            {
                FileName = fileName.EndsWith(".new", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName,
                Overwrite = request.Overwrite
            }, CancellationToken.None);
            UpdateStatus(cacheKey, "success", 100, installed.Enabled ? Msg("插件已安装并加载") : Msg("插件已安装，保持禁用状态"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "插件下载或安装失败");
            UpdateStatus(cacheKey, "error", 0, TaskText.FromException(ex));
        }
        finally { if (System.IO.File.Exists(staging)) System.IO.File.Delete(staging); }
    }

    private void UpdateStatus(string key, string status, int progress, TaskText msg)
    {
        _cache.Set(key, new TaskStatusResponse
        {
            Status = status,
            Progress = progress,
            MessageText = msg
        }, TimeSpan.FromMinutes(30)); // 缓存30分钟
    }

    #endregion
}
