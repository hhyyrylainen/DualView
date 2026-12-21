using System.ComponentModel.DataAnnotations;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using DualView.Shared.Requests;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;

namespace DualView.Server.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class UploadSectionController : Controller
{
    private readonly IDatabaseService databaseService;
    private readonly IImportSectionSimilarityService importSectionSimilarityService;

    public UploadSectionController(IDatabaseService databaseService,
        IImportSectionSimilarityService importSectionSimilarityService)
    {
        this.databaseService = databaseService;
        this.importSectionSimilarityService = importSectionSimilarityService;
    }

    [HttpPost("getOrCreate")]
    public async Task<ActionResult<long>> GetOrCreateUploadSection([FromQuery] string? name)
    {
        return (await databaseService.GetOrCreateUploadSectionAsync(name)).Id;
    }

    [HttpGet]
    public async Task<ActionResult<List<UploadSectionDTO>>> GetAll()
    {
        var sections = await databaseService.GetUploadSectionsAsync();
        return sections.Select(section => section.GetDTO()).ToList();
    }

    [HttpGet("recent")]
    public async Task<ActionResult<List<RecentImportSectionDTO>>> GetRecent()
    {
        return await databaseService.GetRecentImportSectionsAsync();
    }

    [HttpGet("{sectionId:long}")]
    public async Task<ActionResult<UploadSectionDTO>> Get([FromRoute] long sectionId)
    {
        var section = await databaseService.GetUploadSectionAsync(sectionId);
        if (section == null)
        {
            // To make fetch work
            return Json(null);
        }

        return section.GetDTO();
    }

    [HttpPost("{sectionId:long}/clone")]
    public async Task<ActionResult<UploadSectionDTO>> Clone(long sectionId)
    {
        try
        {
            return (await databaseService.CloneUploadSectionAsync(sectionId)).GetDTO();
        }
        catch (ArgumentException ex)
        {
            return NotFound(ex.Message);
        }
    }

    [HttpGet("{sectionId:long}/appliedTag")]
    public async Task<ActionResult<List<AppliedTagDTO>>> GetAppliedTags(long sectionId)
    {
        return (await databaseService.GetUploadSectionAppliedTagsAsync(sectionId))
            .Select(tag => tag.GetDTO()).ToList();
    }

    [HttpPost("{sectionId:long}/appliedTag")]
    public async Task<ActionResult<long>> AddAppliedTag(long sectionId, AddAppliedTagRequest request)
    {
        if (request.ParsedTag != null)
            return Ok(await databaseService.AddParsedAppliedTagToUploadSectionAsync(sectionId, request.ParsedTag));

        return await databaseService.AddAppliedTagToUploadSectionAsync(sectionId, request.TagId, request.ModifierIds,
            request.CombinedWithAppliedTagId, request.CombineWord);
    }

    [HttpDelete("{sectionId:long}/appliedTag/{appliedTagId:long}")]
    public async Task<IActionResult> RemoveAppliedTag(long sectionId, long appliedTagId)
    {
        await databaseService.RemoveAppliedTagFromUploadSectionAsync(sectionId, appliedTagId);
        return Ok();
    }

    [HttpPost("{sectionId:long}/sortByVisualSimilarity")]
    public async Task<ActionResult<long>> SortByVisualSimilarity([Required] long sectionId,
        [FromQuery] VisualSimilaritySortMode mode = VisualSimilaritySortMode.Paired)
    {
        return await importSectionSimilarityService.StartSortByVisualSimilarity(sectionId, mode);
    }

    [HttpGet("{sectionId:long}/similarityGroups")]
    public ActionResult<VisualSimilarityGroupsDTO?> GetSimilarityGroups([Required] long sectionId)
    {
        var groups = importSectionSimilarityService.GetLastSimilarityGroups(sectionId);
        if (groups == null)
        {
            // To make fetch work
            return Json(null);
        }

        return groups;
    }

    [HttpGet("targetNames")]
    public async Task<ActionResult<List<string>>> GetTargetNames([FromQuery] string search, [FromQuery] int limit = 100)
    {
        if (search.Trim().Length <= 2)
            return new List<string>();

        return await databaseService.SearchUploadTargetNamesAsync(search, limit);
    }

    [HttpPut("{sectionId:long}")]
    public async Task<ActionResult> Update(long sectionId, UploadSectionDTO request)
    {
        var section = await databaseService.GetUploadSectionAsync(sectionId);
        if (section == null) return NotFound();
        section.Name = request.Name.Trim();
        section.KeepTarget = request.KeepTarget;
        section.RemoveAfterImport = request.RemoveAfterImport;
        section.PreventFullImport = request.PreventFullImport;
        section.TargetFolderId = request.TargetFolderId;
        await databaseService.SaveUploadSectionAsync(section);
        return Ok();
    }

    [HttpDelete("{sectionId:long}")]
    public async Task<ActionResult> Delete(long sectionId)
    {
        if (await databaseService.GetUploadSectionAsync(sectionId) == null)
            return NotFound();

        await databaseService.DeleteUploadSectionAsync(sectionId);
        return Ok();
    }

    [HttpPost("active")]
    public async Task<ActionResult> SetActive([FromBody] long? sectionId)
    {
        try
        {
            await databaseService.SetUploadSectionActiveAsync(sectionId);
            return Ok();
        }
        catch (ArgumentException ex)
        {
            return NotFound(ex.Message);
        }
    }

    [HttpPost("active/addMedia")]
    public async Task<ActionResult> AddMediaToActive([FromBody] List<long> mediaIds)
    {
        await databaseService.AddMediaToActiveUploadSectionAsync(mediaIds);
        return Ok();
    }

    [HttpPost("{sectionId:long}/removeMedia")]
    public async Task<ActionResult> RemoveMedia(long sectionId, UploadSectionMediaRequest request)
    {
        await databaseService.RemoveMediaFromUploadSectionAsync(sectionId, request.MediaIds);
        return Ok();
    }

    [HttpPost("{sectionId:long}/reorder")]
    public async Task<ActionResult> Reorder(long sectionId, UploadSectionMediaRequest request)
    {
        await databaseService.ReorderUploadSectionAsync(sectionId, request.MediaIds);
        return Ok();
    }

    [HttpPost("{sectionId:long}/import")]
    public async Task<ActionResult<UploadSectionImportResultDTO>> Import(long sectionId, [FromBody] List<long>? mediaIds)
    {
        try
        {
            return Ok(await databaseService.ImportUploadSectionAsync(sectionId, mediaIds));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("{sectionId:long}/addMedia")]
    public async Task<ActionResult> AddMediaToUploadSection([Required] long sectionId,
        [FromQuery] [Required] long mediaId, [FromQuery] [Required] int index)
    {
        await databaseService.AddMediaToUploadSectionAsync(mediaId, sectionId, index);
        return Ok();
    }

    [HttpGet("{sectionId:long}/nextIndex")]
    public async Task<ActionResult<int>> GetNextUploadSectionIndex([Required] long sectionId)
    {
        return await databaseService.GetNextUploadSectionIndexAsync(sectionId);
    }
}
