using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Services;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.IServices;
using Newtonsoft.Json.Linq;
using MSLX.SDK.Models;

namespace MSLX.Daemon.Controllers.InstanceControllers;

[Route("api/instance")]
[ApiController]
public class InstanceInfoController : ControllerBase
{
    private readonly IInstanceLifecycleService _lifecycleService;
    ILogger<InstanceInfoController> _logger;
    public InstanceInfoController(IInstanceLifecycleService lifecycleService, ILogger<InstanceInfoController> logger)
    {
        _lifecycleService = lifecycleService;
        _logger = logger;
    }
    
[HttpGet("list")]
    public IActionResult GetInstanceList()
    {
        var userId = User?.FindFirst("UserId")?.Value ?? "";
        var currentUser = IConfigBase.UserList.GetUserById(userId);
        
        if (currentUser == null) 
            return Unauthorized(new ApiResponse<object> { Code = 401, Message = "用户不存在或登录已过期" });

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

        ServerListConfig config = IConfigBase.ServerList;
        var serverList = config.ReadServerList();
        
        var resultList = serverList
            .Where(item => 
            {
                uint id = item["ID"]?.Value<uint>() ?? 0;
                return isAdmin || allowedServerIds.Contains(id);
            })
            .Select(item => 
            {
                uint id = item["ID"]?.Value<uint>() ?? 0;
                var (serverStatus, serverStatusText) = _lifecycleService.GetServerStatus(id);
                string icon = "default";

                if ((item["Core"]?.Value<string>() ?? "").Contains("neoforge"))
                {
                    icon = "neoforge";
                }
                else if ((item["Core"]?.Value<string>() ?? "").Contains("forge"))
                {
                    icon = "forge";
                }
                else if ((item["Core"]?.Value<string>() ?? "") == "none")
                {
                    icon = "custom";
                }
                
                try
                {
                    var baseDir = item["Base"]?.Value<string>();
                    if (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
                    {
                        var iconServer = new McServerInfo.ServerInfo
                        {
                            Name = string.Empty,
                            Base = baseDir,
                            Java = string.Empty,
                            Core = string.Empty,
                            ServerPropertiesPath = item["ServerPropertiesPath"]?.Value<string>() ?? ServerPropertiesPathUtils.DefaultServerPropertiesPath
                        };
                        if (ResolveServerIconPath(iconServer) != null)
                        {
                            icon = "server-icon";
                        }
                    }
                }
                catch { }

                return new 
                {
                    id,
                    name = item["Name"]?.Value<string>(),
                    tags = item["Tags"] as JArray ?? new JArray(),
                    basePath = item["Base"]?.Value<string>(),
                    java = item["Java"]?.Value<string>(),
                    core = item["Core"]?.Value<string>(),
                    icon,
                    status = serverStatus,
                    statusText = serverStatusText,
                    expireTime = item["ExpireTime"]?.Value<DateTime?>()?.ToString("yyyy-MM-dd HH:mm:ss"),
                    extra = new
                    {
                        onlinePlayers = _lifecycleService.GetOnlinePlayers(id).Count,
                    }
                };
            })
            .OrderByDescending(x => x.id)
            .ToList();
        
        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = "获取成功",
            Data = resultList
        });
    }

    [HttpGet("info")]
    public IActionResult GetInstanceInfo(uint id)
    {
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            McServerInfo.ServerInfo server =
                IConfigBase.ServerList.GetServer(id) ?? throw new Exception("找不到指定的服务器");
            var (serverStatus, serverStatusText) = _lifecycleService.GetServerStatus(id);
            var mcConfig = BuildMcConfig(server);

            return Ok(new ApiResponse<object>
            {
                Code = 200,
                Message = "获取成功",
                Data = new
                {
                    id = server.ID,
                    name = server.Name,
                    basePath = server.Base,
                    java = server.Java,
                    args = server.Args,
                    minM = server.MinM,
                    maxM = server.MaxM,
                    core = server.Core,
                    enablePty = server.EnablePty,
                    status = serverStatus,
                    statusText = serverStatusText,
                    uptime = _lifecycleService.GetServerUptime(id),
                    monitorPlayers = server.MonitorPlayers,
                    onlinePlayers = _lifecycleService.GetOnlinePlayers(id).Count,
                    mcConfig
                }
            });
        }catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>
            {
                Code = 400,
                Message = e.Message
            });
        }
    }

    private object BuildMcConfig(McServerInfo.ServerInfo server)
    {
        var serverPropertiesRelativePath = ServerPropertiesPathUtils.NormalizeRelativePath(server.ServerPropertiesPath);
        var serverPropertiesPath = ServerPropertiesPathUtils.ResolveFullPath(server);

        if (!System.IO.File.Exists(serverPropertiesPath))
        {
            return BuildUnknownMcConfig(serverPropertiesRelativePath, false);
        }

        try
        {
            dynamic config = ServerPropertiesLoader.Load(serverPropertiesPath, FileUtils.GetFileEncodingByString(server.FileEncoding));
            string difficulty = "未知";
            switch (config.difficulty)
            {
                case "easy":
                    difficulty = "简单";
                    break;
                case "normal":
                    difficulty = "普通";
                    break;
                case "hard":
                    difficulty = "困难";
                    break;
                case "peaceful":
                    difficulty = "和平";
                    break;
                default:
                    difficulty = "未知";
                    break;
            }
            string gamemode = "未知";
            switch (config.gamemode)
            {
                case "survival":
                    gamemode = "生存";
                    break;
                case "creative":
                    gamemode = "创造";
                    break;
                case "adventure":
                    gamemode = "冒险";
                    break;
                case "spectator":
                    gamemode = "旁观";
                    break;
                default:
                    gamemode = "未知";
                    break;
            }

            return new
            {
                difficulty,
                gamemode,
                levelName = config.level_name,
                serverPort = config.server_port,
                onlineMode = config.online_mode,
                serverPropertiesPath = serverPropertiesRelativePath,
                serverPropertiesExists = true,
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取 server.properties 失败");
            return BuildUnknownMcConfig(serverPropertiesRelativePath, true);
        }
    }

    private object BuildUnknownMcConfig(string serverPropertiesPath, bool exists)
    {
        return new
        {
            difficulty = "未知",
            gamemode = "未知",
            levelName = "未知",
            serverPort = "未知",
            onlineMode = "未知",
            serverPropertiesPath,
            serverPropertiesExists = exists,
        };
    }
    
    [HttpGet("icon/{id}.png")]
    public IActionResult GetInstanceIcon(uint id)
    { 
        if (!IConfigBase.UserList.HasResourcePermission(User?.FindFirst("UserId")?.Value ?? "", "server", (int)id))
            return NotFound(ApiResponseService.NotFound());
        try
        {
            McServerInfo.ServerInfo server =
                IConfigBase.ServerList.GetServer(id) ?? throw new Exception("找不到指定的服务器");
            string? iconPath = ResolveServerIconPath(server);
            if (iconPath == null)
            {
                return NotFound(new ApiResponse<object>()
                {
                    Code = 404,
                    Message = "该服务器没有图标"
                });
            }
            Response.Headers.Append("Cache-Control", "public, max-age=3600");
            return PhysicalFile(iconPath, "image/png");
        }
        catch (Exception e)
        {
            return BadRequest(new ApiResponse<object>()
            {
                Code = 400,
                Message = e.Message
            });
        }
    }

    private static string? ResolveServerIconPath(McServerInfo.ServerInfo server)
    {
        string dirIcon = Path.Combine(ServerPropertiesPathUtils.ResolveServerDirectory(server), "server-icon.png");
        if (System.IO.File.Exists(dirIcon)) return dirIcon;

        string rootIcon = Path.Combine(server.Base, "server-icon.png");
        return System.IO.File.Exists(rootIcon) ? rootIcon : null;
    }
}
