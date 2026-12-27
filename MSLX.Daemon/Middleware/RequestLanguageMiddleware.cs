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
        context.Response.Headers.AppendCommaSeparatedValues("Vary", "Accept-Language");
        await next(context);
    }

    private static string SelectLanguage(HttpContext context)
    {
        // 浏览器的 WebSocket 握手不能设置自定义请求头。
        if (context.GetEndpoint()?.Metadata.GetMetadata<HubMetadata>() != null &&
            context.Request.Query["lang"].FirstOrDefault() is { } query &&
            Catalog.SupportedLanguage(query) is { } hubLanguage)
            return hubLanguage;

        foreach (var preference in context.Request.GetTypedHeaders().AcceptLanguage
                     .Where(item => item.Quality is null or > 0)
                     .OrderByDescending(item => item.Quality ?? 1))
        {
            if (Catalog.SupportedLanguage(preference.Value.ToString()) is { } language)
                return language;
        }
        return MessageCatalog.DefaultLanguage;
    }
}
