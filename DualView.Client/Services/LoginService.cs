using System.Net;
using System.Net.Http.Json;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using DualView.Shared.Utils;

namespace DualView.Client.Services;

public class LoginService
{
    private const string BasePath = "api/v1/Auth";

    private readonly HttpClient httpClient;
    private readonly LoginState loginState;

    public LoginService(HttpClient httpClient, LoginState loginState)
    {
        this.httpClient = httpClient;
        this.loginState = loginState;
    }

    /// <summary>
    ///   Asks the server if it can be used without logging in (again)
    /// </summary>
    public async Task RefreshStatusAsync()
    {
        loginState.Update(await httpClient.GetFromJsonAsync<WebLoginStatusResponse>($"{BasePath}/status") ??
            throw new Exception("The server didn't return the login status"));
    }

    /// <summary>
    ///   Tries to log in
    /// </summary>
    /// <returns>Null if successful, otherwise a message about the problem</returns>
    public async Task<string?> LoginAsync(string password)
    {
        using var response = await httpClient.PostAsJsonAsync($"{BasePath}/login",
            new WebLoginRequest { Password = password });

        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                return "Wrong password";
            case HttpStatusCode.TooManyRequests:
                return "Too many attempts, please wait a minute";
        }

        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        await RefreshStatusAsync();
        return null;
    }

    public async Task LogoutAsync()
    {
        using var response = await httpClient.PostAsync($"{BasePath}/logout", null);
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        await RefreshStatusAsync();
    }

    /// <summary>
    ///   Changes the password needed for using the server from other devices. This logs out all of them.
    /// </summary>
    public async Task SetPasswordAsync(string password)
    {
        using var response = await httpClient.PutAsJsonAsync($"{BasePath}/password",
            new SetWebPasswordRequest { Password = password });
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        await RefreshStatusAsync();
    }

    /// <summary>
    ///   Removes the password, which prevents using the server from other devices
    /// </summary>
    public async Task RemovePasswordAsync()
    {
        using var response = await httpClient.DeleteAsync($"{BasePath}/password");
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        await RefreshStatusAsync();
    }
}
