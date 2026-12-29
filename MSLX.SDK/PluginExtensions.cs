using Microsoft.AspNetCore.Builder;
using MSLX.SDK.Attributes;

namespace MSLX.SDK;

public static class PluginExtensions
{
    public static Interfaces.IPluginConfigBridge Config(this IPlugin plugin)
    {
        return MSLX.Config.GetPluginConfig(plugin.Id);
    }

    /// <summary>
    /// 获取当前插件程序集对应的国际化词典目录（按 Assembly 弱引用缓存，不影响插件卸载）。
    /// </summary>
    public static Localization.MessageCatalog I18n(this IPlugin plugin, string defaultLanguage = Localization.MessageCatalog.DefaultLanguage)
    {
        return MSLX.I18n.ForAssembly(plugin.GetType().Assembly, defaultLanguage);
    }

    /// <summary>
    /// 为 Minimal API 路由端点声明所允许的降权 Token 权限范围（Scope）
    /// </summary>
    public static TBuilder AllowTokenScope<TBuilder>(this TBuilder builder, params string[] allowedScopes)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpointBuilder =>
        {
            endpointBuilder.Metadata.Add(new AllowTokenScopeAttribute(allowedScopes));
        });
        return builder;
    }
}