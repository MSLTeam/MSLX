using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using MSLX.SDK.Localization;

namespace MSLX.Daemon.Middleware;

public sealed class RequestLanguageMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var language = SelectLanguage(context);
        using var scope = MessageCatalog.UseLanguage(language);
        context.Response.Headers.ContentLanguage = language;
        context.Response.Headers.AppendCommaSeparatedValues("Vary", LanguageHeader);
        await next(context);
    }

    private static string SelectLanguage(HttpContext context)
    {
        // 旧面板依赖中文提示判断业务流程，不能用浏览器自动发送的 Accept-Language 判断它支持翻译。
        var requested = context.Request.Headers[LanguageHeader];
        // 浏览器的 WebSocket 握手不能设置自定义请求头，仅 Hub 接受查询参数。
        if (context.GetEndpoint()?.Metadata.GetMetadata<HubMetadata>() != null &&
            context.Request.Query.TryGetValue("lang", out var query))
            requested = query;

        if (requested.Count != 1 || requested[0] is not { Length: > 0 and <= 85 } tag ||
            !Regex.IsMatch(tag, @"\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{2,8})*\z"))
            return MessageCatalog.DefaultLanguage;
        return Catalog.NormalizeLanguage(tag);
    }
}
