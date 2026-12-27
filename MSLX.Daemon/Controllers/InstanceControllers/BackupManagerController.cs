using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services.InstanceServices;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Events;
using MSLX.SDK.Interfaces;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/instance/backups")]
[ApiController]
public class BackupManagerController : ControllerBase
{
    private readonly IMSLXEvents _events;
    private readonly InstanceBackupOperations _operations;
    private readonly InstanceStateStore _state;

    public BackupManagerController(IMSLXEvents events, InstanceBackupOperations operations, InstanceStateStore state)
    {
        _events = events;
        _operations = operations;
        _state = state;
    }
    #region 辅助方法封装
    private List<object> GetBackupListFromPath(string backupDir)
    {
        if (!Directory.Exists(backupDir)) return new List<object>();

        var dirInfo = new DirectoryInfo(backupDir);
        var files = dirInfo.GetFiles(BackupArchive.FilePattern);

        return files.Select(file =>
        {
            long len = file.Length;
            string formattedSize = len switch
            {
                >= 1073741824 => $"{len / 1024.0 / 1024.0 / 1024.0:F2} GB",
                >= 1048576 => $"{len / 1024.0 / 1024.0:F2} MB",
                >= 1024 => $"{len / 1024.0:F2} KB",
                _ => $"{len} Bytes"
            };

            return new
            {
                FileName = file.Name,
                FileSize = file.Length,
                FileSizeStr = formattedSize,
                CreateTime = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                Timestamp = new DateTimeOffset(file.LastWriteTime).ToUnixTimeSeconds()
            };
        })
        .OrderByDescending(x => x.Timestamp)
        .Cast<object>()
        .ToList();
    }

    private string GetCoreName(string core)
    {
        core = core?.ToLower() ?? "";
        if (core.Contains("neoforge")) return "neoforge";
        if (core.Contains("forge")) return "forge";
        if (core == "none") return "custom";
        return core;
    }
    #endregion

    // 特定实例的备份列表
    [HttpGet("{id}")]
    public IActionResult GetInstanceBackups(uint id)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            var server = IConfigBase.ServerList.GetServer(id) ?? throw new Exception(T("找不到指定的服务器实例"));
            string backupDir = BackupArchive.GetDirectory(server);
            var backups = GetBackupListFromPath(backupDir);

            return Ok(new ApiResponse<object> { Code = 200, Message = T("获取成功"), Data = backups });
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = ex.Message });
        }
    }

    // 所有实例的备份列表
    [HttpGet("all")]
    public IActionResult GetAllBackups()
    {
        try
        {
            var userId = User?.FindFirst("UserId")?.Value ?? "";
            var currentUser = IConfigBase.UserList.GetUserById(userId);
            
            if (currentUser == null) 
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("用户不存在或登录已过期") });

            bool isAdmin = currentUser.Role == "admin";
            
            var allowedServerIds = new HashSet<uint>();
            if (!isAdmin && currentUser.Resources != null)
            {
                foreach (var res in currentUser.Resources)
                {
                    if (res.StartsWith("server:") && uint.TryParse(res.Substring(7), out uint resId))
                    {
                        allowedServerIds.Add(resId);
                    }
                }
            }

            // 获取所有服务器列表
            var servers = IConfigBase.ServerList.GetServerList();

            //过滤并格式化返回结果
            var result = servers
                .Where(server => isAdmin || allowedServerIds.Contains((uint)server.ID))
                .Select(server => new
                {
                    Id = server.ID,
                    Name = server.Name,
                    Core = GetCoreName(server.Core), 
                    BackupPath = BackupArchive.GetDirectory(server),
                    Backups = GetBackupListFromPath(BackupArchive.GetDirectory(server))
                }).ToList();

            return Ok(new ApiResponse<object> { Code = 200, Message = T("获取成功"), Data = result });
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("获取列表失败: {0}", ex.Message) });
        }
    }

    [HttpPost("{id}/operations")]
    public IActionResult StartBackupOperation(uint id, [FromBody] BackupOperationRequest request)
    {
        string userId = User?.FindFirst("UserId")?.Value ?? "";
        if (!IConfigBase.UserList.HasResourcePermission(userId, "server", (int)id) ||
            IConfigBase.ServerList.GetServer(id) is not { } server)
            return NotFound(ApiResponseService.NotFound());

        if (request.Action is not ("verify" or "extract" or "restore") ||
            (request.Action == "restore" && request.StopMode is not ("manual" or "auto")))
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("备份操作或停服方式无效") });

        try
        {
            string path = BackupArchive.GetPath(server, request.FileName);
            if (!System.IO.File.Exists(path))
                return NotFound(new ApiResponse<object> { Code = 404, Message = T("备份文件不存在或已被删除") });

            string? taskId = _operations.Queue(server, path, request, userId);
            if (taskId == null)
                return Conflict(new ApiResponse<object>
                {
                    Code = 409,
                    Message = _state.GetRestoreBlockReason(id) ?? T("实例正在备份或重启，请稍后重试")
                });

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("任务已提交"),
                Data = new { TaskId = taskId }
            });
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = ex.Message });
        }
    }

    [HttpPost("delete")]
    public IActionResult DeleteBackup([FromBody] DeleteBackupRequest request)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)request.Id))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            McServerInfo.ServerInfo server =
                IConfigBase.ServerList.GetServer(request.Id) ?? throw new Exception(T("找不到指定的服务器实例"));

            string fullPath = BackupArchive.GetPath(server, request.FileName);
            lock (BackupArchive.CatalogLock)
            {
                if (!System.IO.File.Exists(fullPath))
                    return NotFound(new ApiResponse<object> { Code = 404, Message = T("未找到指定的备份文件") });

                System.IO.File.Delete(fullPath);
            }

            _events.PublishBackupDeleted(new BackupDeletedEventArgs
            {
                InstanceId = request.Id,
                BackupFilePath = fullPath,
                BackupFileName = request.FileName,
                IsAutoRoll = false,
                Timestamp = DateTime.Now
            });

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("备份文件删除成功"),
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = T("删除失败: {0}", ex.Message),
                Data = null
            });
        }
    }

    [HttpGet("download")]
    public IActionResult DownloadBackup([FromQuery] uint id, [FromQuery] string fileName)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = T("文件名不能为空"),
                Data = null
            });
        }

        try
        {
            McServerInfo.ServerInfo server =
                IConfigBase.ServerList.GetServer(id) ?? throw new Exception(T("找不到指定的服务器实例"));

            string fullPath = BackupArchive.GetPath(server, fileName);

            if (!System.IO.File.Exists(fullPath))
            {
                return NotFound(new ApiResponse<object>
                {
                    Code = 404,
                    Message = T("文件不存在或已被删除"),
                    Data = null
                });
            }

            // 返回文件流
            var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return File(fileStream, "application/octet-stream", fileName);
        }
        catch (Exception ex)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = T("下载失败: {0}", ex.Message),
                Data = null
            });
        }
    }
}




