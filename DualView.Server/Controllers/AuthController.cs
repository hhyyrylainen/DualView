using DualView.Server.Security;
using DualView.Server.Services;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DualView.Server.Controllers;

/// <summary>
///   Login for using the web interface from other devices
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class AuthController : Controller
{
    private readonly ILogger<AuthController> logger;
    private readonly IWebLoginService webLogin;
    private readonly IServerConfigurationService configuration;

    public AuthController(ILogger<AuthController> logger, IWebLoginService webLogin,
        IServerConfigurationService configuration)
    {
        this.logger = logger;
        this.webLogin = webLogin;
        this.configuration = configuration;
    }

    /// <summary>
    ///   The option for always requiring a login exists for when local connections can't be recognized, so then nothing
    ///   can be trusted to be local
    /// </summary>
    private bool IsLocal => !configuration.AlwaysRequireLogin && LocalConnection.IsLocal(HttpContext);

    [HttpGet("status")]
    [AllowAnonymous]
    public async Task<ActionResult<WebLoginStatusResponse>> GetStatus()
    {
        var loggedIn = User.Identity?.IsAuthenticated == true;

        return new WebLoginStatusResponse
        {
            HasAccess = loggedIn || IsLocal,
            LoggedIn = loggedIn,
            PasswordSet = await webLogin.IsPasswordSetAsync(),
            CanChangePassword = IsLocal,
        };
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(WebLoginSetup.LoginRateLimit)]
    public async Task<IActionResult> Login([FromBody] WebLoginRequest request)
    {
        var principal = await webLogin.LoginAsync(request.Password);

        if (principal == null)
        {
            logger.LogWarning("Failed web login attempt from {RemoteAddress}", HttpContext.Connection.RemoteIpAddress);
            return Problem("Wrong password", statusCode: StatusCodes.Status401Unauthorized);
        }

        logger.LogInformation("Successful web login from {RemoteAddress}", HttpContext.Connection.RemoteIpAddress);
        await HttpContext.SignInAsync(principal, new AuthenticationProperties { IsPersistent = true });
        return Ok();
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync();
        return Ok();
    }

    [HttpPut("password")]
    public async Task<IActionResult> SetPassword([FromBody] SetWebPasswordRequest request)
    {
        if (!IsLocal)
            return PasswordChangeNotAllowed();

        await webLogin.SetPasswordAsync(request.Password);
        return Ok();
    }

    [HttpDelete("password")]
    public async Task<IActionResult> RemovePassword()
    {
        if (!IsLocal)
            return PasswordChangeNotAllowed();

        await webLogin.SetPasswordAsync(null);
        return Ok();
    }

    [NonAction]
    private ObjectResult PasswordChangeNotAllowed()
    {
        return Problem("The password can only be changed on the computer running the server",
            statusCode: StatusCodes.Status403Forbidden);
    }
}
