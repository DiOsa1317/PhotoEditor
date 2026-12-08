using Microsoft.AspNetCore.SignalR;

namespace Notifications;

public class NotificationsHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var sessionId = Context.GetHttpContext()?.Request.Query["sessionId"].ToString();
        if (!Guid.TryParseExact(sessionId, "D", out var parsedSessionId))
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, parsedSessionId.ToString());
        await base.OnConnectedAsync();
    }
}