using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MSLX.Daemon.Hubs;

[Authorize(Roles = "admin")]
public class DaemonUpdateHub : Hub
{
    internal const string UpdateGroupId = "daemon-update";

    public override async Task OnConnectedAsync()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, TaskProgress.Group(UpdateGroupId));
        await base.OnConnectedAsync();
    }

    public async Task JoinGroup(string serverId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, serverId);
    }

    public async Task LeaveGroup(string serverId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, serverId);
    }
}