using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DualView.Server.Utilities;

/// <summary>
///   Sends the message of exceptions caused by invalid requests to the client, instead of an error without any details
/// </summary>
/// <remarks>
///   <para>
///     Libraries also use the same exception types for bugs, so these are logged. The more specific types, like
///     <see cref="ArgumentNullException"/> and <see cref="ObjectDisposedException"/>, are always handled as bugs.
///   </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class ReportInvalidRequestsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var exception = context.Exception;

        if (exception.GetType() == typeof(ArgumentException))
        {
            context.Result = new BadRequestObjectResult(exception.Message);
        }
        else if (exception.GetType() == typeof(InvalidOperationException))
        {
            context.Result = new ConflictObjectResult(exception.Message);
        }
        else
        {
            return;
        }

        context.HttpContext.RequestServices.GetRequiredService<ILogger<ReportInvalidRequestsAttribute>>()
            .LogWarning(exception, "Request was rejected: {Action}", context.ActionDescriptor.DisplayName);
    }
}
