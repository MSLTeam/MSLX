using Microsoft.AspNetCore.SignalR;
using MSLX.SDK.Localization;

namespace MSLX.Daemon.Hubs;

internal static class TaskProgress
{
    internal static string Group(string serverId) => $"{CurrentLanguage}:{serverId}";

    // SignalR 对同组只序列化一次，按订阅者语言分组，避免发送任务创建者的译文。
    internal static async Task SendAsync(IHubClients clients, string serverId, TaskText message,
        Func<IClientProxy, string, Task> send)
    {
        foreach (var language in Catalog.Languages)
        {
            using var scope = MessageCatalog.UseLanguage(language);
            await send(clients.Group(Group(serverId)), message.ToString());
        }
    }
}
