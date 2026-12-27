using Microsoft.AspNetCore.Mvc;
using MSLX.Daemon.Utils;
using MSLX.Daemon.Utils.ConfigUtils;
using MSLX.SDK.Models;
using MSLX.Daemon.Services;

namespace MSLX.Daemon.Controllers.AuthControllers;

[ApiController]
[Route("api/user")]
public class UserController : ControllerBase
{
    /// <summary>
    /// 获取当前用户信息
    /// </summary>
    [HttpGet("me")]
    public IActionResult GetSelfInfo()
    {
        var userId = User.FindFirst("UserId")?.Value;
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var user = IConfigBase.UserList.GetUserById(userId);
        if (user == null) return NotFound(new ApiResponse<object> { Code = 404, Message = T("用户不存在") });
        
        var dto = new UserDto
        {
            Security = AccountSecurityService.Summary(user),
            Id = user.Id,
            Username = user.Username,
            Name = user.Name,
            Avatar = user.Avatar,
            Role = user.Role,
            ApiKey = user.ApiKey,
            LastLoginTime = user.LastLoginTime,
            Resources = user.Resources,
            OpenMSLID = user.OAuthMSLOpenID ?? "0"
        };

        return Ok(new ApiResponse<UserDto> { Code = 200, Message = "success", Data = dto });
    }

    /// <summary>
    /// 修改当前用户信息
    /// </summary>
    [HttpPost("me/update")]
    public IActionResult UpdateSelfInfo([FromBody] UpdateSelfRequest request)
    {
        var userId = User.FindFirst("UserId")?.Value;
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var user = IConfigBase.UserList.GetUserById(userId);
        if (user == null) return NotFound(new ApiResponse<object> { Code = 404, Message = T("用户不存在") });

        // 基本信息
        if (request.Name != null) user.Name = request.Name;
        if (request.Avatar != null) user.Avatar = request.Avatar;
        if (!string.IsNullOrWhiteSpace(request.Username) && request.Username != user.Username)
        {
            if (user.Role != "admin" && !((bool?)IConfigBase.Config.ReadConfig()["allowNormalUserChangeUserName"] ?? true))
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = T("管理员已禁止普通用户修改用户名")
                });
            }
        }

        // 查重逻辑
        if (!string.IsNullOrWhiteSpace(request.Username) && request.Username != user.Username)
        {
            var existingUser = IConfigBase.UserList.GetUserByUsername(request.Username);
            if (existingUser != null)
            {
                return BadRequest(new ApiResponse<object> { Code = 400, Message = T("该用户名已被占用") });
            }
            user.Username = request.Username;
        }

        // 更新密码
        if (!string.IsNullOrEmpty(request.Password))
        {
            if (string.IsNullOrEmpty(request.OldPassword))
            {
                return BadRequest(new ApiResponse<object> { Code = 400, Message = T("修改密码必须提供旧密码") });
            }

            if (string.IsNullOrEmpty(user.PasswordHash) || !BCrypt.Net.BCrypt.Verify(request.OldPassword, user.PasswordHash))
            {
                return BadRequest(new ApiResponse<object> { Code = 400, Message = T("旧密码不正确或当前尚未设置密码") });
            }

            // 长度校验
            if (request.Password.Length < 8 || request.Password.Length > 32)
            {
                return BadRequest(new ApiResponse<object> { Code = 400, Message = T("密码长度必须在 8-32 位之间") });
            }

            // 复杂度校验：大小写字母、数字、特殊字符 (4选3)
            int score = 0;
            if (request.Password.Any(char.IsUpper)) score++; // 包含大写字母
            if (request.Password.Any(char.IsLower)) score++; // 包含小写字母
            if (request.Password.Any(char.IsDigit)) score++; // 包含数字
            if (request.Password.Any(ch => !char.IsLetterOrDigit(ch))) score++; // 包含特殊字符

            if (score < 3)
            {
                return BadRequest(new ApiResponse<object>
                {
                    Code = 400,
                    Message = T("密码复杂度不足：大写字母、小写字母、数字、特殊字符中至少包含三种")
                });
            }

            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
            user.TokenVersion++; // 修改密码后使得旧的全部 Token 失效
        }

        // 重置 ApiKey
        if (request.ResetApiKey)
        {
            user.ApiKey = StringServices.GenerateRandomString(32);
        }

        // 保存到文件
        if (IConfigBase.UserList.UpdateUser(user))
        {
            return Ok(new ApiResponse<object> { Code = 200, Message = T("更新成功") });
        }
        else
        {
            return StatusCode(500, new ApiResponse<object> { Code = 500, Message = T("保存失败") });
        }
    }

    /// <summary>
    /// 退出登录
    /// </summary>
    [HttpPost("logout")]
    public IActionResult Logout()
    {
        var userId = User.FindFirst("UserId")?.Value;
        if (string.IsNullOrEmpty(userId)) return Unauthorized();

        var user = IConfigBase.UserList.GetUserById(userId);
        if (user == null) return NotFound(new ApiResponse<object> { Code = 404, Message = T("用户不存在") });

        var jti = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
        var expStr = User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Exp)?.Value;

        if (!string.IsNullOrEmpty(jti) && long.TryParse(expStr, out long expSeconds))
        {
            var expTime = DateTimeOffset.FromUnixTimeSeconds(expSeconds).UtcDateTime;
            
            // 加入黑名单（至少保留 24 小时）
            var maxChildLife = DateTime.UtcNow.AddHours(24);
            user.RevokedTokens[jti] = expTime > maxChildLife ? expTime : maxChildLife;

            // 清理已过期的 token
            var now = DateTime.UtcNow;
            var expiredKeys = user.RevokedTokens.Where(kvp => kvp.Value <= now).Select(kvp => kvp.Key).ToList();
            foreach (var key in expiredKeys)
            {
                user.RevokedTokens.Remove(key);
            }

            IConfigBase.UserList.UpdateUser(user);
        }

        return Ok(new ApiResponse<object> { Code = 200, Message = T("已成功退出登录") });
    }
}