using Microsoft.Extensions.DependencyInjection;

namespace MSLX.SDK;

/// <summary>重载 Daemon 自带 HTTPS 监听使用的证书。</summary>
public static class SslCertificates
{
    /// <summary>供兼容旧版 SDK 的插件通过依赖注入查找 <c>Func&lt;string, bool&gt;</c> 服务。</summary>
    public const string ReloadServiceKey = "MSLX.SDK.SslCertificates.TryReload";

    /// <summary>
    /// 从磁盘读取证书和私钥。仅当两者匹配且证书的 SHA-256 指纹与参数一致时更新缓存。
    /// </summary>
    /// <returns><see langword="true"/> 表示证书已生效，<see langword="false"/> 表示加载失败，
    /// <see langword="null"/> 表示宿主未提供重载服务。</returns>
    public static bool? TryReload(IServiceProvider services, string expectedSha256Fingerprint)
    {
        var reload = (services as IKeyedServiceProvider)?
            .GetKeyedService(typeof(Func<string, bool>), ReloadServiceKey) as Func<string, bool>;
        return reload?.Invoke(expectedSha256Fingerprint);
    }
}
