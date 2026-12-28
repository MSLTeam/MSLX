using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Services;
using MSLX.SDK.Models.Files;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;

namespace MSLX.Daemon.Controllers.FilesControllers;

[ApiController]
[Route("api/files")]
public class OfflineDownloadController : ControllerBase
{
    private readonly IMemoryCache _cache;
    private readonly BackgroundTaskManager _taskManager;

    public OfflineDownloadController(IMemoryCache memoryCache, BackgroundTaskManager taskManager)
    {
        _cache = memoryCache;
        _taskManager = taskManager;
    }

    // 提交离线下载任务
    [HttpPost("instance/{id}/download")]
    public IActionResult StartDownload(uint id, [FromBody] OfflineDownloadRequest request)
    {
        // 用户权限验证
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());

        var server = IConfigBase.ServerList.GetServer(id);
        if (server == null) return NotFound(new ApiResponse<object> { Code = 404, Message = T("实例不存在") });

        if (string.IsNullOrWhiteSpace(request.Url))
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("下载地址不能为空") });

        // 离线下载开关验证
        var role = User?.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
        bool allowNormalUser = (bool?)IConfigBase.Config.ReadConfig()["allowNormalUserOfflineDownload"] ?? false;
        if (role != "admin" && !allowNormalUser)
        {
            return StatusCode(403, new ApiResponse<object> { Code = 403, Message = T("管理员已禁用普通用户的离线下载功能") });
        }

        var userId = User?.FindFirst("UserId")?.Value ?? "";
        TaskText dlFileName = request.FileName is { } name ? name : Msg("未命名文件");
        var (task, ct) = _taskManager.CreateTask(userId, id, TaskType.Download, Msg("下载: {0}", dlFileName), dlFileName);
        string taskId = task.Id;

        // 初始化状态
        UpdateStatus($"Task_Download_{taskId}", "pending", 0, Msg("任务已排队，准备开始下载..."));

        // 下崽
        _ = Task.Run(() => PerformDownloadTask(id, request, taskId, ct), ct);

        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("离线下载任务已提交"),
            Data = new { TaskId = taskId }
        });
    }

    // 查询下载进度
    [HttpGet("task/download/{taskId}")]
    public IActionResult GetDownloadStatus(string taskId)
    {
        if (_cache.TryGetValue($"Task_Download_{taskId}", out TaskStatusResponse? status))
        {
            return Ok(new ApiResponse<TaskStatusResponse>
            {
                Code = 200,
                Data = status
            });
        }

        return NotFound(new ApiResponse<object> { Code = 404, Message = T("任务不存在或已过期") });
    }

    // 下崽
    private async Task PerformDownloadTask(uint instanceId, OfflineDownloadRequest request, string taskId, CancellationToken ct)
    {
        try
        {
            var server = IConfigBase.ServerList.GetServer(instanceId);
            if (server == null) throw Msg("实例不存在").AsException();

            UpdateStatus2(taskId, $"Task_Download_{taskId}", "processing", 0, Msg("正在解析下载地址..."));

            string fileName = request.FileName;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                try
                {
                    var uri = new Uri(request.Url);
                    fileName = Path.GetFileName(uri.LocalPath);
                }
                catch
                {
                }

                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = $"download_{DateTimeOffset.Now.ToUnixTimeSeconds()}.tmp";
                }
            }

            string relativeDir = request.Path ?? "";
            string targetRelativePath = Path.Combine(relativeDir, fileName);

            var checkTarget = FileUtils.GetSafePath(server.Base, targetRelativePath);
            if (!checkTarget.IsSafe) throw Msg("非法的保存路径").AsException();

            string savePath = checkTarget.FullPath;

            var downloader = new ParallelDownloader(maxSimultaneousFiles: 1);
            
            string originalUrl = request.Url;
            string? mirrorUrl = MSLX.Daemon.Utils.DownloadMirrorHelper.GetMirrorUrl(originalUrl);
            
            bool success = false;
            TaskText errorMessage = string.Empty;

            if (mirrorUrl != null)
            {
                UpdateStatus2(taskId, $"Task_Download_{taskId}", "processing", 0, Msg("正在使用镜像源加速下载..."));
                (success, errorMessage) = await downloader.DownloadTaskFileAsync(
                    url: mirrorUrl,
                    savePath: savePath,
                    onProgress: (progress, speed) =>
                    {
                        UpdateStatus2(taskId, $"Task_Download_{taskId}", "processing", (int)progress, Msg("[镜像加速] 下载中... 速度: {0}", speed));
                    },
                    progressIntervalMs: 1000,
                    cancellationToken: ct,
                    strictSsrfCheck: true
                );

                if (!success)
                {
                    UpdateStatus2(taskId, $"Task_Download_{taskId}", "processing", 0, Msg("镜像源失败，回退官方源..."));
                    if (System.IO.File.Exists(savePath))
                    {
                        try { System.IO.File.Delete(savePath); } catch { }
                    }
                }
            }

            if (!success)
            {
                (success, errorMessage) = await downloader.DownloadTaskFileAsync(
                    url: originalUrl,
                    savePath: savePath,
                    onProgress: (progress, speed) =>
                    {
                        UpdateStatus2(taskId, $"Task_Download_{taskId}", "processing", (int)progress, Msg("下载中... 速度: {0}", speed));
                    },
                    progressIntervalMs: 1000,
                    cancellationToken: ct,
                    strictSsrfCheck: true
                );
            }

            if (success)
            {
                UpdateStatus2(taskId, $"Task_Download_{taskId}", "success", 100, Msg("下载完成"));
            }
            else
            {
                if (System.IO.File.Exists(savePath))
                {
                    try
                    {
                        System.IO.File.Delete(savePath);
                    }
                    catch
                    {
                    }
                }

                UpdateStatus2(taskId, $"Task_Download_{taskId}", "error", 0, Msg("下载失败: {0}", errorMessage));
            }
        }
        catch (Exception ex)
        {
            UpdateStatus2(taskId, $"Task_Download_{taskId}", "error", 0, Msg("任务执行异常: {0}", TaskText.FromException(ex)));
        }
    }

    private void UpdateStatus(string key, string status, int progress, TaskText msg)
    {
        _cache.Set(key, new TaskStatusResponse
        {
            Status = status,
            Progress = progress,
            MessageText = msg
        }, TimeSpan.FromMinutes(30));
    }

    private void UpdateStatus2(string taskId, string cacheKey, string status, int progress, TaskText msg)
    {
        UpdateStatus(cacheKey, status, progress, msg);
        if (status == "success") _taskManager.SetSuccess(taskId, msg);
        else if (status == "error") _taskManager.SetFailed(taskId, msg);
        else _taskManager.UpdateProgress(taskId, progress, msg, TaskState.Running);
    }
}
