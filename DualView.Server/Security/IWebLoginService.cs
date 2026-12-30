using System.Security.Claims;

namespace DualView.Server.Security;

/// <summary>
///   Handles the password that allows using the server from other devices
/// </summary>
public interface IWebLoginService
{
    public Task<bool> IsPasswordSetAsync();

    /// <summary>
    ///   Checks a password
    /// </summary>
    /// <returns>Data to store in the login cookie or null if the password is wrong (or no password is set)</returns>
    public Task<ClaimsPrincipal?> LoginAsync(string password);

    /// <summary>
    ///   Checks that a previous login has not been revoked by a password change
    /// </summary>
    public Task<bool> IsLoginValidAsync(ClaimsPrincipal? login);

    /// <summary>
    ///   Changes the password, which logs out all browsers
    /// </summary>
    /// <param name="password">New password or null to prevent logging in</param>
    public Task SetPasswordAsync(string? password);

    /// <summary>
    ///   Gets a token for closing long-lived connections once the login used for opening them is revoked. Never
    ///   triggers for connections that don't use a login.
    /// </summary>
    public CancellationToken GetRevokedToken(ClaimsPrincipal? login);
}
