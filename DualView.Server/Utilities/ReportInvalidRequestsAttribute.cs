using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DualView.Server.Utilities;

/// <summary>
///   Sends the message of exceptions caused by invalid requests to the client, instead of an error without any details
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class ReportInvalidRequestsAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        context.Result = context.Exception switch
        {
            ArgumentException e => new BadRequestObjectResult(e.Message),
            InvalidOperationException e => new ConflictObjectResult(e.Message),
            _ => context.Result,
        };
    }
}
