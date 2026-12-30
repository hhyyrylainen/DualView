namespace DualView.Shared.Responses;

/// <summary>
///   Info about whether the client can use the server
/// </summary>
public class WebLoginStatusResponse
{
    /// <summary>
    ///   True if normal requests work
    /// </summary>
    public bool HasAccess { get; set; }

    /// <summary>
    ///   True when the access is due to a login instead of being on the same computer as the server
    /// </summary>
    public bool LoggedIn { get; set; }

    /// <summary>
    ///   True if a password has been set, without one it is not possible to log in
    /// </summary>
    public bool PasswordSet { get; set; }

    /// <summary>
    ///   True if the password can be changed by this client, which is only allowed on the same computer
    /// </summary>
    public bool CanChangePassword { get; set; }
}
