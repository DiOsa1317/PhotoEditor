using Microsoft.AspNetCore.SignalR;
using Shared.Infrastructure.Interfaces;

namespace Notifications;

public class NotificationsHub : Hub
{
    private readonly ISessionRepository _sessionRepository;

    public NotificationsHub(ISessionRepository sessionRepository)
    {
        _sessionRepository = sessionRepository;
    }

    public override async Task OnConnectedAsync()
    {
        var sessionId = Context.GetHttpContext()?.Request.Query["sessionId"].ToString();
        if (!string.IsNullOrEmpty(sessionId) && _sessionRepository.GetUserBySessionId(sessionId) is not null)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, sessionId);
        }

        await base.OnConnectedAsync();
    }
}