using System.ComponentModel.DataAnnotations;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LessonRelay.Api;

[Route("api/schedule-drafts")]
[Authorize(Roles = Roles.Academic)]
public sealed class DraftController(DraftService drafts) : RelayController
{
    [HttpGet]
    public Task<List<ScheduleDraftSummaryDto>> List() => drafts.ListAsync();

    [HttpGet("{id:int}")]
    public Task<ScheduleDraftDto> Get(int id) => drafts.GetAsync(id);

    [HttpPost]
    public async Task<ActionResult<ScheduleDraftDto>> Create(CreateScheduleDraft request, CancellationToken cancellationToken)
    {
        var draft = await drafts.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = draft.Id }, draft);
    }

    [HttpPost("compare")]
    public Task<List<ScheduleComparisonDto>> Compare(CompareScheduleRequest request, CancellationToken cancellationToken) =>
        drafts.CompareAsync(request, cancellationToken);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, [FromQuery, Range(1, int.MaxValue)] int version)
    {
        await drafts.DeleteAsync(id, version);
        return NoContent();
    }

    [HttpGet("{id:int}/items/{itemId:int}/options")]
    public Task<IReadOnlyList<DraftOptionDto>> Options(int id, int itemId, CancellationToken cancellationToken) =>
        drafts.OptionsAsync(id, itemId, cancellationToken);

    [HttpPatch("{id:int}/items/{itemId:int}")]
    public Task<ScheduleDraftDto> UpdateItem(int id, int itemId, UpdateDraftLesson request, CancellationToken cancellationToken) =>
        drafts.UpdateItemAsync(id, itemId, request, cancellationToken);

    [HttpPost("{id:int}/solve")]
    public Task<ScheduleDraftDto> Solve(int id, SolveScheduleDraft request, CancellationToken cancellationToken) =>
        drafts.SolveAsync(id, request, cancellationToken);

    [HttpPost("{id:int}/recheck")]
    public Task<DraftRecheckDto> Recheck(int id, DraftVersionRequest request) => drafts.RecheckAsync(id, request.Version);

    [HttpPost("{id:int}/publish")]
    public Task<ScheduleDraftDto> Publish(int id, DraftVersionRequest request) =>
        drafts.PublishAsync(id, request.Version, CurrentActor);
}
