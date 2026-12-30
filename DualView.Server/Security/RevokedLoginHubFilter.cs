using Microsoft.AspNetCore.SignalR;

namespace DualView.Server.Security;

/// <summary>
///   Closes SignalR connections when the login they were opened with is no longer valid. Otherwise an already open
///   connection would keep receiving updates.
/// </summary>
public class RevokedLoginHubFilter : IHubFilter
{
    private readonly IWebLoginService webLogin;

    public RevokedLoginHubFilter(IWebLoginService webLogin)
    {
        this.webLogin = webLogin;
    }

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        var connection = context.Context;
        var registration = webLogin.GetRevokedToken(connection.User).Register(connection.Abort);
        connection.ConnectionAborted.Register(() => registration.Unregister());

        await next(context);
    }
}
