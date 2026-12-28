using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Instance;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[ApiController]
[Route("api/instance/tasks")]
public class CronTaskController : ControllerBase
{
    private readonly ILogger<CronTaskController> _logger;

    public CronTaskController(ILogger<CronTaskController> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 获取所有定时任务
    /// </summary>
    [HttpGet("list")]
    public IActionResult GetAllTasks()
    {
        try
        {
            var userId = User?.FindFirst("UserId")?.Value ?? "";
            var currentUser = IConfigBase.UserList.GetUserById(userId);
            if (currentUser == null) return Unauthorized();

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

            // 过滤任务
            var tasks = IConfigBase.TaskList.GetTaskList()
                .Where(t => isAdmin || allowedServerIds.Contains(t.InstanceId))
                .ToList();

            return Ok(new ApiResponse<List<ScheduleTask>>
            {
                Code = 200,
                Message = T("获取成功"),
                Data = tasks
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = e.Message });
        }
    }

    /// <summary>
    /// 获取指定服务器实例的任务
    /// </summary>
    [HttpGet("list/{instanceId}")]
    public IActionResult GetTasksByInstance(uint instanceId)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server",
                (int)instanceId))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            var tasks = IConfigBase.TaskList.GetTasksByInstanceId(instanceId);
            return Ok(new ApiResponse<List<ScheduleTask>>
            {
                Code = 200,
                Message = T("获取成功"),
                Data = tasks
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = e.Message
            });
        }
    }

    /// <summary>
    /// 创建新任务
    /// </summary>
    [HttpPost("create")]
    public IActionResult CreateTask([FromBody] CreateTaskRequest request)
    {
        var userId = User?.FindFirst("UserId")?.Value ?? "";
        if (!IConfigBase.UserList.HasResourcePermission(userId, "server",
                (int)request.InstanceId))
            return NotFound(ApiResponseService.NotFound());
            
        if (request.Type.ToLower() == "shell")
        {
            var currentUser = IConfigBase.UserList.GetUserById(userId);
            if (currentUser?.Role != "admin")
            {
                return BadRequest(new ApiResponse<object> { Code = 403, Message = T("仅管理员可创建 shell 类型的计划任务") });
            }
        }
        
        try
        {
            var newTask = new ScheduleTask
            {
                InstanceId = request.InstanceId,
                Name = request.Name,
                Cron = request.Cron,
                Type = request.Type,
                Payload = request.Payload,
                Enable = request.Enable,
                RunWhenOffline = request.RunWhenOffline,
                LastRunTime = null
            };

            // 保存
            bool success = IConfigBase.TaskList.CreateTask(newTask);
            if (!success)
            {
                throw new Exception(T("创建任务失败，可能是 ID 冲突"));
            }

            return Ok(new ApiResponse<string>
            {
                Code = 200,
                Message = T("任务创建成功"),
                Data = newTask.ID
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = e.Message
            });
        }
    }

    /// <summary>
    /// 更新任务
    /// </summary>
    [HttpPost("update")]
    public IActionResult UpdateTask([FromBody] UpdateTaskRequest request)
    {
        var userId = User?.FindFirst("UserId")?.Value ?? "";
        if (!IConfigBase.UserList.HasResourcePermission(userId, "server",
                (int)request.InstanceId))
            return NotFound(ApiResponseService.NotFound());
            
        if (request.Type.ToLower() == "shell")
        {
            var currentUser = IConfigBase.UserList.GetUserById(userId);
            if (currentUser?.Role != "admin")
            {
                return BadRequest(new ApiResponse<object> { Code = 403, Message = T("仅管理员可更新为 shell 类型的计划任务") });
            }
        }
        
        try
        {
            // 检查任务是否存在
            var existingTask = IConfigBase.TaskList.GetTask(request.ID);
            if (existingTask == null)
            {
                throw new Exception(T("未找到指定的任务"));
            }


            // 更新字段
            existingTask.Name = request.Name;
            existingTask.InstanceId = request.InstanceId;
            existingTask.Cron = request.Cron;
            existingTask.Type = request.Type;
            existingTask.Payload = request.Payload;
            existingTask.Enable = request.Enable;
            existingTask.RunWhenOffline = request.RunWhenOffline;

            // 保存
            bool success = IConfigBase.TaskList.UpdateTask(existingTask);
            if (!success)
            {
                throw new Exception(T("更新任务失败"));
            }

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("任务更新成功")
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = e.Message
            });
        }
    }

    /// <summary>
    /// 删除任务
    /// </summary>
    [HttpPost("delete/{id}")]
    public IActionResult DeleteTask(string id)
    {
        var existingTask = IConfigBase.TaskList.GetTask(id);
        if (existingTask == null)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = T("删除失败，未找到指定 ID 的任务") });
        }

        // 鉴权
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)existingTask.InstanceId))
        {
            return NotFound(ApiResponseService.NotFound());
        }

        try
        {
            bool success = IConfigBase.TaskList.DeleteTask(id);
            if (!success)
            {
                throw new Exception(T("删除过程中发生错误"));
            }

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = T("任务已删除")
            });
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object> { Code = 400, Message = e.Message });
        }
    }
}