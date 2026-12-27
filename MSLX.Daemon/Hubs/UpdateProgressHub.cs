using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MSLX.Daemon.Hubs;

[Authorize(Roles = "admin")]
public class UpdateProgressHub : Hub
{
    public async Task JoinGroup(string serverId)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, TaskProgress.Group(serverId));
    }
    
    public async Task LeaveGroup(string serverId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, TaskProgress.Group(serverId));
    }
}
