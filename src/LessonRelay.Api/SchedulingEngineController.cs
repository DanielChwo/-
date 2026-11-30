using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LessonRelay.Api;

[Route("api/lessons/{id:int}/reschedule-suggestions")]
[Authorize(Roles = Roles.Academic)]
public sealed class RescheduleSuggestionsController(SchedulingEngine engine) : RelayController
{
    [HttpGet]
    public Task<IReadOnlyList<RescheduleSuggestionDto>> List(int id, DateOnly? startDate, DateOnly? endDate,
        CancellationToken ct) => engine.SuggestAsync(id, startDate, endDate, ct);
}
