using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LessonRelay.Api;

[Route("api/scheduling-requests")]
[Authorize(Roles = Roles.Academic)]
public sealed class SchedulingRequestsController(SchedulingRequestService requests) : RelayController
{
    [HttpGet]
    public Task<IReadOnlyList<SchedulingRequestDto>> List(int? studentId, string? subject, DateOnly? from, DateOnly? to,
        string? status, CancellationToken ct) => requests.ListAsync(studentId, subject, from, to, status, ct);

    [HttpGet("{id:int}")]
    public Task<SchedulingRequestDto> Get(int id, CancellationToken ct) => requests.GetAsync(id, ct);

    [HttpPost]
    public async Task<ActionResult<SchedulingRequestDto>> Create(SchedulingRequestInput input, CancellationToken ct)
    {
        var row = (await requests.CreateManyAsync([input], ct))[0];
        return CreatedAtAction(nameof(Get), new { id = row.Id }, row);
    }

    [HttpPut("{id:int}")]
    public Task<SchedulingRequestDto> Update(int id, UpdateSchedulingRequest edit, CancellationToken ct) =>
        requests.UpdateAsync(id, edit, ct);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await requests.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:int}/archive")]
    public async Task<IActionResult> Archive(int id, CancellationToken ct)
    {
        await requests.ArchiveAsync(id, ct);
        return NoContent();
    }
}
