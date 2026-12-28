using Microsoft.IdentityModel.Tokens;
using MSLX.Daemon.Utils.ConfigUtils;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using MSLX.SDK.Models;
using MSLX.SDK.Models.Node;
using System.Security.Cryptography;
using MSLX.Daemon.Services.NodeServices;

namespace MSLX.Daemon.Utils;

public static class JwtUtils
{
    public const int NodeProtocolVersion = 1;

    // 独立的签名密钥
    private static byte[] NodeSigningKey(SlaveNodeConfig node) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(IConfigBase.JwtSecret),
            Encoding.UTF8.GetBytes($"MSLX.Node.v2:{node.NodeId}:{node.CommsKey}"));

    public static string GenerateNodeToken(UserInfo user, SlaveNodeConfig node, ClaimsPrincipal parent, string? scope = null)
    {
        var isApiKey = parent.Identity?.AuthenticationType == "ApiKey";
        // 降权token相关处理
        var lifetime = scope switch { "media" => TimeSpan.FromDays(1), "download" => TimeSpan.FromHours(2), _ => TimeSpan.FromMinutes(10) };
        var expiry = DateTime.UtcNow.Add(lifetime);
        if (!isApiKey)
            expiry = new[] { expiry, DateTimeOffset.FromUnixTimeSeconds(long.Parse(parent.FindFirst("exp")!.Value)).UtcDateTime }.Min();
        var claims = new List<Claim>
        {
            new("UserId", user.Id), new("NodeId", node.NodeId),
            new("TokenVersion", user.TokenVersion.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        if (isApiKey) claims.AddRange(NodeCallerAuthorization.CreateNodeClaims(parent, user, node.NodeId));
        else claims.Add(new("ParentJti", parent.FindFirst(JwtRegisteredClaimNames.Jti)!.Value));
        if (!string.IsNullOrEmpty(scope)) claims.Add(new("Scope", scope));
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims), Expires = expiry,
            Audience = node.NodeId,
            SigningCredentials = new(new SymmetricSecurityKey(NodeSigningKey(node)), SecurityAlgorithms.HmacSha256)
        }));
    }

    public static ClaimsPrincipal? ValidateNodeToken(string token, SlaveNodeConfig node)
    {
        try
        {
            var principal = new JwtSecurityTokenHandler().ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(NodeSigningKey(node)),
                ValidateIssuer = false, ValidateAudience = true, ValidAudience = node.NodeId,
                ValidateLifetime = true, ClockSkew = TimeSpan.Zero,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256]
            }, out _);
            return principal.FindFirst("NodeId")?.Value == node.NodeId ? principal : null;
        }
        catch { return null; }
    }

    // 生成 Token
    public static string GenerateToken(UserInfo user)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(IConfigBase.JwtSecret);

        var claims = new List<Claim>
            {
                new Claim("UserId", user.Id),
                new Claim(ClaimTypes.Name, user.Username),
                new Claim(ClaimTypes.Role, user.Role),
                new Claim("TokenVersion", user.TokenVersion.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
            };

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddDays(1),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };

        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    // 生成 Scoped 降权 Token (如 download, media)
    public static string GenerateScopedToken(UserInfo user, string scope, TimeSpan? lifetime = null, string? parentJti = null)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(IConfigBase.JwtSecret);

        var claims = new List<Claim>
        {
            new Claim("UserId", user.Id),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role),
            new Claim("Scope", scope),
            new Claim("TokenVersion", user.TokenVersion.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        if (!string.IsNullOrEmpty(parentJti))
        {
            claims.Add(new Claim("ParentJti", parentJti));
        }

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.Add(lifetime ?? TimeSpan.FromDays(1)),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };

        var token = tokenHandler.CreateToken(tokenDescriptor);
        return tokenHandler.WriteToken(token);
    }

    // 验证 Token
    public static ClaimsPrincipal? ValidateToken(string token)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(IConfigBase.JwtSecret);
        try
        {
            var principal = tokenHandler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidateIssuer = false,
                ValidateAudience = false,
                ClockSkew = TimeSpan.Zero // 立即过期，不留缓冲时间
            }, out SecurityToken validatedToken);

            return principal;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 验证令牌是否因登出被注销，或因修改密码/权限等事件版本过期
    /// </summary>
    public static string? GetTokenRejectionReason(ClaimsPrincipal principal, UserInfo user)
    {
        if (!NodeCallerAuthorization.IsCurrentNodeGrant(principal, user))
            return T("APIKey 或节点访问权限已失效，请重新获取节点凭据");
        var jti = principal.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti)?.Value;
        var parentJti = principal.FindFirst("ParentJti")?.Value;
        var tokenVersionStr = principal.FindFirst("TokenVersion")?.Value;

        if (!string.IsNullOrEmpty(jti) && user.RevokedTokens != null && user.RevokedTokens.TryGetValue(jti, out var exp) && exp > DateTime.UtcNow)
        {
            return T("登录状态已失效，请重新登录");
        }

        if (!string.IsNullOrEmpty(parentJti) && user.RevokedTokens != null && user.RevokedTokens.TryGetValue(parentJti, out var parentExp) && parentExp > DateTime.UtcNow)
        {
            return T("登录状态已失效，请重新登录");
        }

        if (int.TryParse(tokenVersionStr, out int tokenVersion) && tokenVersion == user.TokenVersion)
        {
            return null; // 有效
        }

        return T("登录状态已失效，请重新登录");
    }

    // 验证token合法性但过期的情况
    public static bool IsTokenExpiredButTrusted(string token)
    {
        try
        {
            var tokenHandler = new JwtSecurityTokenHandler();

            // 格式检查
            if (!tokenHandler.CanReadToken(token)) return false;

            var key = Encoding.ASCII.GetBytes(IConfigBase.JwtSecret);

            var validationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(key),
                ValidateIssuer = false,
                ValidateAudience = false,

                // 不让系统自动验证时间
                ValidateLifetime = false,
                ClockSkew = TimeSpan.Zero
            };

            // 验证签名
            tokenHandler.ValidateToken(token, validationParameters, out SecurityToken validatedToken);

            // 手动检查是否过期
            if (validatedToken.ValidTo < DateTime.UtcNow)
            {
                return true;
            }

            return false; // 签名对且没过期？这咋可能哇！
        }
        catch
        {
            return false; // 来找茬的！
        }
    }
}
