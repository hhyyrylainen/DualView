using System.ComponentModel.DataAnnotations;
using Backend.Services;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using Microsoft.AspNetCore.Mvc;

namespace DualView.Server.Controllers;

/// <summary>
///   Endpoints for submitting and polling automatic image tagging jobs through AIRunManager.
/// </summary>
[ApiController]
[Route("api/v1/[controller]")]
public class AutoTaggingController : Controller
{
    private readonly IAutoTaggingService autoTaggingService;

    public AutoTaggingController(IAutoTaggingService autoTaggingService)
    {
        this.autoTaggingService = autoTaggingService;
    }

    [HttpPost("submit")]
    public async Task<ActionResult<AutoTagJobSubmissionResponse>> Submit(
        [FromBody] [Required] AutoTagSubmitRequest request)
    {
        var result = await autoTaggingService.SubmitImageTaggingAsync(request, HttpContext.RequestAborted);
        if (!result.Success)
            return StatusCode(result.StatusCode, result.ErrorMessage);

        return StatusCode(result.StatusCode, result.Value);
    }

    [HttpGet("jobs/{jobId}")]
    public async Task<ActionResult<AutoTagJobStatusResponse>> GetJobStatus([Required] string jobId)
    {
        var result = await autoTaggingService.GetJobStatusAsync(jobId, HttpContext.RequestAborted);
        if (!result.Success)
            return StatusCode(result.StatusCode, result.ErrorMessage);

        return Ok(result.Value);
    }
}
