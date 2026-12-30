using System.Security.Claims;
using System.Security.Cryptography;
using Backend.Models;
using Backend.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DualView.Server.Security;

public sealed class WebLoginService : IWebLoginService, IDisposable
{
    private const string StampClaim = "DualViewLoginStamp";

    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<WebLoginService> logger;
    private readonly PasswordHasher<WebLoginService> passwordHasher = new();
    private readonly SemaphoreSlim changeLock = new(1, 1);

    /// <summary>
    ///   The current login data is kept in memory as it is needed for each request
    /// </summary>
    private LoginState? currentState;

    public WebLoginService(IServiceScopeFactory scopeFactory, ILogger<WebLoginService> logger)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
    }

    public async Task<bool> IsPasswordSetAsync()
    {
        return (await GetStateAsync()).Login != null;
    }

    public async Task<ClaimsPrincipal?> LoginAsync(string password)
    {
        var login = (await GetStateAsync()).Login;

        if (login == null || passwordHasher.VerifyHashedPassword(this, login.PasswordHash, password) ==
            PasswordVerificationResult.Failed)
        {
            return null;
        }

        // Uses the stamp the password was checked against, so if the password is changed at the same time, this login
        // is immediately invalid
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(StampClaim, login.SecurityStamp)],
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    public async Task<bool> IsLoginValidAsync(ClaimsPrincipal? login)
    {
        return IsValid(login, await GetStateAsync());
    }

    public async Task SetPasswordAsync(string? password)
    {
        await changeLock.WaitAsync();
        try
        {
            var hash = password != null ? passwordHasher.HashPassword(this, password) : null;
            var stamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

            await using var scope = scopeFactory.CreateAsyncScope();
            var databaseService = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
            await databaseService.SetWebLoginAsync(hash, stamp);

            var oldState = Interlocked.Exchange(ref currentState,
                new LoginState(await databaseService.GetWebLoginAsync()));

            if (oldState != null)
                await oldState.Revoked.CancelAsync();
        }
        finally
        {
            changeLock.Release();
        }

        logger.LogInformation("Web login password was {Action}, all existing logins are now invalid",
            password != null ? "changed" : "removed");
    }

    public CancellationToken GetRevokedToken(ClaimsPrincipal? login)
    {
        if (login?.HasClaim(c => c.Type == StampClaim) != true)
            return CancellationToken.None;

        var state = Volatile.Read(ref currentState);

        // The password may have been changed after the login was checked
        return state != null && IsValid(login, state) ? state.Revoked.Token : new CancellationToken(true);
    }

    public void Dispose()
    {
        changeLock.Dispose();
    }

    private static bool IsValid(ClaimsPrincipal? login, LoginState state)
    {
        var stamp = login?.FindFirst(StampClaim)?.Value;
        return stamp != null && state.Login != null && stamp == state.Login.SecurityStamp;
    }

    private async ValueTask<LoginState> GetStateAsync()
    {
        var state = Volatile.Read(ref currentState);
        if (state != null)
            return state;

        await changeLock.WaitAsync();
        try
        {
            if (currentState != null)
                return currentState;

            await using var scope = scopeFactory.CreateAsyncScope();
            var databaseService = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
            state = new LoginState(await databaseService.GetWebLoginAsync());
            Volatile.Write(ref currentState, state);
            return state;
        }
        finally
        {
            changeLock.Release();
        }
    }

    private sealed class LoginState(WebLogin? login)
    {
        public WebLogin? Login { get; } = login;

        /// <summary>
        ///   Triggers when this is no longer the current state. Not disposed as connections may still be using this.
        /// </summary>
        public CancellationTokenSource Revoked { get; } = new();
    }
}
