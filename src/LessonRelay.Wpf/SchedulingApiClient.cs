using System.Globalization;
using System.Net.Http;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public Task<List<SchedulingRequestDto>> SchedulingRequestsAsync(string? subject, DateOnly? from, DateOnly? to, string status)
    {
        var terms = new List<string> { $"status={Uri.EscapeDataString(status)}" };
        if (!string.IsNullOrWhiteSpace(subject)) terms.Add($"subject={Uri.EscapeDataString(subject)}");
        if (from is DateOnly start) terms.Add($"from={start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        if (to is DateOnly end) terms.Add($"to={end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        return GetAsync<List<SchedulingRequestDto>>($"api/scheduling-requests?{string.Join("&", terms)}");
    }

    public Task<SchedulingRequestDto> AddSchedulingRequestAsync(SchedulingRequestInput input) =>
        SendAsync<SchedulingRequestDto>(HttpMethod.Post, "api/scheduling-requests", input);

    public Task<SchedulingRequestDto> UpdateSchedulingRequestAsync(int id, UpdateSchedulingRequest input) =>
        SendAsync<SchedulingRequestDto>(HttpMethod.Put, $"api/scheduling-requests/{id}", input);

    public Task DeleteSchedulingRequestAsync(int id) => DeleteAsync($"api/scheduling-requests/{id}");
    public Task ArchiveSchedulingRequestAsync(int id) => PostAsync($"api/scheduling-requests/{id}/archive");

    public Task<List<ScheduleDraftSummaryDto>> ScheduleDraftsAsync() =>
        GetAsync<List<ScheduleDraftSummaryDto>>("api/schedule-drafts");

    public Task<ScheduleDraftDto> ScheduleDraftAsync(int id) => GetAsync<ScheduleDraftDto>($"api/schedule-drafts/{id}");

    public Task<ScheduleDraftDto> CreateScheduleDraftAsync(CreateScheduleDraft request) =>
        SendAsync<ScheduleDraftDto>(HttpMethod.Post, "api/schedule-drafts", request);

    public Task DeleteScheduleDraftAsync(int id, int version) => DeleteAsync($"api/schedule-drafts/{id}?version={version}");

    public Task<List<DraftOptionDto>> DraftOptionsAsync(int id, int itemId) =>
        GetAsync<List<DraftOptionDto>>($"api/schedule-drafts/{id}/items/{itemId}/options");

    public Task<ScheduleDraftDto> UpdateDraftLessonAsync(int id, int itemId, UpdateDraftLesson request) =>
        SendAsync<ScheduleDraftDto>(HttpMethod.Patch, $"api/schedule-drafts/{id}/items/{itemId}", request);

    public Task<ScheduleDraftDto> SolveScheduleDraftAsync(int id, SolveScheduleDraft request) =>
        SendAsync<ScheduleDraftDto>(HttpMethod.Post, $"api/schedule-drafts/{id}/solve", request);

    public Task<DraftRecheckDto> RecheckScheduleDraftAsync(int id, int version) =>
        SendAsync<DraftRecheckDto>(HttpMethod.Post, $"api/schedule-drafts/{id}/recheck", new DraftVersionRequest(version));

    public Task<ScheduleDraftDto> PublishScheduleDraftAsync(int id, int version) =>
        SendAsync<ScheduleDraftDto>(HttpMethod.Post, $"api/schedule-drafts/{id}/publish", new DraftVersionRequest(version));

    public Task<List<ScheduleComparisonDto>> CompareSchedulesAsync(int[] requestIds) =>
        SendAsync<List<ScheduleComparisonDto>>(HttpMethod.Post, "api/schedule-drafts/compare", new CompareScheduleRequest(requestIds));

    public Task<List<RescheduleSuggestionDto>> RescheduleSuggestionsAsync(int id, DateOnly from, DateOnly to) =>
        GetAsync<List<RescheduleSuggestionDto>>($"api/lessons/{id}/reschedule-suggestions?startDate={Display.Day(from)}&endDate={Display.Day(to)}");
}
