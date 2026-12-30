using DualView.Shared.Responses;

namespace DualView.Client.Services;

/// <summary>
///   Knows if the server can currently be used or if a login is needed
/// </summary>
public class LoginState
{
    public event Action? OnChanged;

    /// <summary>
    ///   Latest status from the server or null if it is not known yet
    /// </summary>
    public WebLoginStatusResponse? Status { get; private set; }

    public void Update(WebLoginStatusResponse status)
    {
        Status = status;
        OnChanged?.Invoke();
    }

    /// <summary>
    ///   Called when the server rejected a request
    /// </summary>
    public void ReportAccessLost()
    {
        if (Status is not { HasAccess: true })
            return;

        Update(new WebLoginStatusResponse
        {
            PasswordSet = Status.PasswordSet,
        });
    }
}
