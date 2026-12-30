using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MSLX.SDK.Models;
using MSLX.Daemon.Services;

namespace MSLX.Daemon.Controllers.AuthControllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IMemoryCache _cache;
    private readonly AccountSecurityService _security;

    // 登录错误次数限制
    private const int MaxErrorLimit = 10;                
    private readonly TimeSpan ErrorCountWindow = TimeSpan.FromMinutes(5);
    private readonly TimeSpan BanDuration = TimeSpan.FromMinutes(60);
    private readonly TimeSpan BrowserLaunchTokenLifetime = TimeSpan.FromSeconds(60);
    
    public AuthController(IMemoryCache cache, AccountSecurityService security)
    {
        _cache = cache;
        _security = security;
    }

    /// <summary>
    /// 为 Desktop 创建一次性浏览器登录令牌。
    /// </summary>
    [HttpPost("browser-launch")]
    [Authorize(Roles = "admin")]
    public IActionResult CreateBrowserLaunchToken()
    {
        var userId = User.FindFirst("UserId")?.Value;
        var user = string.IsNullOrWhiteSpace(userId)
            ? null
            : IConfigBase.UserList.GetUserById(userId);

        if (user == null)
        {
            return Unauthorized(new ApiResponse<object>
            {
                Code = 401,
                Message = T("无法确定当前管理用户。")
            });
        }

        string launchToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        string webToken = JwtUtils.GenerateToken(user);

        _cache.Set(
            $"BROWSER_LAUNCH_{launchToken}",
            new BrowserLaunchSession(webToken, CurrentLanguage),
            new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = BrowserLaunchTokenLifetime,
                Size = 1
            });

        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("浏览器登录令牌创建成功"),
            Data = new
            {
                token = launchToken,
                expiresIn = (int)BrowserLaunchTokenLifetime.TotalSeconds
            }
        });
    }

    private sealed record BrowserLaunchSession(string WebToken, string Language);

    /// <summary>
    /// 消费一次性浏览器登录令牌，并初始化 Web Panel 的登录状态。
    /// </summary>
    [HttpGet("browser-launch")]
    [AllowAnonymous]
    public IActionResult ConsumeBrowserLaunchToken([FromQuery] string? token)
    {
        if (string.IsNullOrWhiteSpace(token) ||
            !_cache.TryGetValue($"BROWSER_LAUNCH_{token}", out BrowserLaunchSession? session) ||
            string.IsNullOrWhiteSpace(session?.WebToken))
        {
            return Content(
                $"<!doctype html><meta charset=\"utf-8\"><title>{T("登录链接已失效")}</title><p>{T("登录链接已失效，请从 MSLX Desktop 重新打开控制台。")}</p>",
                "text/html; charset=utf-8");
        }

        // 令牌只能使用一次，避免复制链接后重复登录。
        _cache.Remove($"BROWSER_LAUNCH_{token}");

        using var language = MSLX.SDK.Localization.MessageCatalog.UseLanguage(session.Language);
        string serializedWebToken = JsonSerializer.Serialize(session.WebToken);
        string html = $"""
            <!doctype html>
            <html lang="{CurrentLanguage}">
            <head><meta charset="utf-8"><title>{T("正在打开 MSLX 控制台")}</title></head>
            <body>
            <p>{T("正在完成登录，请稍候...")}</p>
            <script>
            localStorage.removeItem('user');
            localStorage.setItem('mslx-web-token', {serializedWebToken});
            localStorage.setItem('mslx-base-url', window.location.origin);
            window.location.replace('/');
            </script>
            </body>
            </html>
            """;

        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpPost("login")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [AllowAnonymous] 
    public IActionResult Login([FromBody] LoginRequest request)
    {
        var remoteIp = HttpContext.Connection.RemoteIpAddress;
        var clientIp = remoteIp?.ToString() ?? "127.0.0.1";
        bool isLocalIp = remoteIp != null && IPAddress.IsLoopback(remoteIp);

        string banKey = $"BAN_{clientIp}";
        string countKey = $"ERR_COUNT_{clientIp}";

        // 拦截
        if (!isLocalIp && _cache.TryGetValue(banKey, out _))
        {
            return StatusCode(403, new ApiResponse<object>
            {
                Code = 403, 
                Message = T("您的 IP 已被暂时封禁，请于 {0} 分钟后再试。", BanDuration.TotalMinutes)
            });
        }

        // 登录流程
        var user = IConfigBase.UserList.GetUserByUsername(request.Username);
        if (user != null && AccountSecurityService.PasswordMatches(user, request.Password))
        {
            try
            {
                if (AccountSecurityService.HasTotp(user))
                {
                    if (string.IsNullOrWhiteSpace(request.TwoFactorCode))
                        return Ok(new ApiResponse<object> { Code = 200, Message = T("请输入二步验证码"), Data = new { requiresTwoFactor = true } });
                    user = _security.VerifyLogin(user, request.TwoFactorCode);
                }
                var data = AccountSecurityService.CompleteLogin(user);
                _cache.Remove("ACCOUNT_" + user.Id);
                if (!isLocalIp) _cache.Remove(countKey);
                return Ok(new ApiResponse<object> { Code = 200, Message = T("登录成功"), Data = data });
            }
            catch (AccountSecurityException e)
            {
                return StatusCode(e.Status, new ApiResponse<object> { Code = e.Status, Message = e.Message });
            }
            catch (CryptographicException)
            {
                return StatusCode(503, new ApiResponse<object> { Code = 503, Message = T("无法读取二步验证密钥，请检查 DataProtection-Keys 备份或联系管理员重置") });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return StatusCode(500, new ApiResponse<object> { Code = 500, Message = T("登录状态保存失败，请稍后重试") });
            }
            catch (InvalidOperationException)
            {
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("用户不存在或已被删除") });
            }
        }

        // 登录失败计数
        if (!isLocalIp)
        {
            _cache.TryGetValue(countKey, out int currentCount);
            currentCount++;

            if (currentCount >= MaxErrorLimit)
            {
                // banip
                _cache.Set(banKey, true, BanDuration);
                _cache.Remove(countKey);
                
                return StatusCode(403, new ApiResponse<object>
                {
                    Code = 403,
                    Message = T("密码错误次数过多，您的 IP 已被封禁 {0} 分钟。", BanDuration.TotalMinutes)
                });
            }
            _cache.Set(countKey, currentCount, ErrorCountWindow); // 还没到封禁次数 仅累加
        }
        
        return StatusCode(401, new ApiResponse<object>
        {
            Code = 401,
            Message = T("用户名或密码错误")
        });
    }

    /// <summary>
    /// 获取专用下载凭据（有效期 2 小时）
    /// </summary>
    [HttpPost("download-token")]
    [Authorize]
    public IActionResult GetDownloadToken()
    {
        var userId = User.FindFirst("UserId")?.Value;
        var user = string.IsNullOrWhiteSpace(userId) ? null : IConfigBase.UserList.GetUserById(userId);
        if (user == null)
        {
            if (userId == "system-admin")
            {
                user = new UserInfo
                {
                    Id = "system-admin",
                    Username = "MSLX Manager",
                    Role = "admin",
                    TokenVersion = 1
                };
            }
            else
            {
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("用户不存在或已被删除") });
            }
        }

        var parentJti = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
        var parentExpStr = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Exp)?.Value;
        var lifetime = TimeSpan.FromHours(2);
        if (long.TryParse(parentExpStr, out var parentExpSeconds))
        {
            var parentExpUtc = DateTimeOffset.FromUnixTimeSeconds(parentExpSeconds).UtcDateTime;
            var remaining = parentExpUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("登录状态已失效") });
            }
            if (remaining < lifetime)
            {
                lifetime = remaining;
            }
        }

        string token = JwtUtils.GenerateScopedToken(user, "download", lifetime, parentJti);
        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("获取下载凭据成功"),
            Data = new { token, expiresIn = (int)lifetime.TotalSeconds }
        });
    }

    /// <summary>
    /// 获取专用媒体资源凭据（有效期与登录会话剩余时间一致）
    /// </summary>
    [HttpGet("media-token")]
    [Authorize]
    public IActionResult GetMediaToken()
    {
        var userId = User.FindFirst("UserId")?.Value;
        var user = string.IsNullOrWhiteSpace(userId) ? null : IConfigBase.UserList.GetUserById(userId);
        if (user == null)
        {
            if (userId == "system-admin")
            {
                user = new UserInfo
                {
                    Id = "system-admin",
                    Username = "MSLX Manager",
                    Role = "admin",
                    TokenVersion = 1
                };
            }
            else
            {
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("用户不存在或已被删除") });
            }
        }

        var parentJti = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
        var parentExpStr = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Exp)?.Value;
        var lifetime = TimeSpan.FromDays(1);
        if (long.TryParse(parentExpStr, out var parentExpSeconds))
        {
            var parentExpUtc = DateTimeOffset.FromUnixTimeSeconds(parentExpSeconds).UtcDateTime;
            var remaining = parentExpUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return Unauthorized(new ApiResponse<object> { Code = 401, Message = T("登录状态已失效") });
            }
            lifetime = remaining;
        }

        string token = JwtUtils.GenerateScopedToken(user, "media", lifetime, parentJti);
        return Ok(new ApiResponse<object>
        {
            Code = 200,
            Message = T("获取媒体凭据成功"),
            Data = new { token, expiresIn = (int)lifetime.TotalSeconds }
        });
    }
}
