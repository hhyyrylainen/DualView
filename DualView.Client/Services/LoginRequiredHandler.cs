using System.Net;

namespace DualView.Client.Services;

/// <summary>
///   Causes the login screen to be shown when any request is rejected
/// </summary>
public class LoginRequiredHandler : DelegatingHandler
{
    private readonly LoginState loginState;

    public LoginRequiredHandler(LoginState loginState) : base(new HttpClientHandler())
    {
        this.loginState = loginState;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            loginState.ReportAccessLost();

        return response;
    }
}
