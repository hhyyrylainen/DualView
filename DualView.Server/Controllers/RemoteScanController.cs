using Backend.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Requests;
using Microsoft.AspNetCore.Mvc;

namespace DualView.Server.Controllers;

[ApiController]
[Route("api/v1/remoteScan")]
public class RemoteScanController : Controller
{
    private readonly IRemoteScanService remoteScanService;
    private readonly IRemoteDownloadService remoteDownloadService;

    public RemoteScanController(IRemoteScanService remoteScanService, IRemoteDownloadService remoteDownloadService)
    {
        this.remoteScanService = remoteScanService;
        this.remoteDownloadService = remoteDownloadService;
    }

    [HttpGet("events")]
    public async Task<IReadOnlyList<RemoteScanEventDTO>> GetEvents(CancellationToken cancellationToken)
    {
        var events = await remoteScanService.GetEventsAsync(cancellationToken);
        return events.Select(scanEvent => new RemoteScanEventDTO
        {
            CreatedAt = scanEvent.CreatedAt,
            EventType = scanEvent.EventType,
            MainUrl = scanEvent.ImageUrl,
            ReferrerUrl = scanEvent.ReferrerUrl,
            Detail = scanEvent.Detail,
            Attempt = scanEvent.Attempt,
            Acknowledged = scanEvent.Acknowledged,
        }).ToList();
    }

    [HttpPost("events/acknowledge")]
    public async Task<IActionResult> AcknowledgeEvents([FromBody] AcknowledgeRemoteScanEventsRequest request,
        CancellationToken cancellationToken)
    {
        await remoteScanService.AcknowledgeEventsAsync(request.MainUrl, request.ReferrerUrl, cancellationToken);
        return Ok();
    }

    [HttpPost("events/clear")]
    public async Task<IActionResult> ClearEvents(CancellationToken cancellationToken)
    {
        await remoteScanService.ClearEventsAsync(cancellationToken);
        return Ok();
    }

    [HttpPost("download/skipCurrent")]
    public ActionResult<bool> SkipCurrentDownload()
    {
        return remoteDownloadService.SkipCurrentDownloadRetries();
    }
}
