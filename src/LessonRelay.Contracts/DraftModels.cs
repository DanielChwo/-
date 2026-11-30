using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<DraftLessonAction>))]
public enum DraftLessonAction { Assign, Remove, SetLock }

public record CreateScheduleDraft([MaxLength(80)] string? Title,
    [Required, MinLength(1), MaxLength(60)] int[] RequestIds, SchedulingAlgorithm Algorithm);
public record CompareScheduleRequest([Required, MinLength(1), MaxLength(60)] int[] RequestIds);
public record DraftVersionRequest([Range(1, int.MaxValue)] int Version);
public record SolveScheduleDraft([Range(1, int.MaxValue)] int Version, SchedulingAlgorithm Algorithm);
public record UpdateDraftLesson([Range(1, int.MaxValue)] int Version, DraftLessonAction Action,
    int? TeacherId = null, DateTime? Start = null, bool? IsLocked = null);

public record DraftRequestDto(int RequestId, int RequestVersion, int CurrentVersion, bool IsArchived);
public record DraftLessonDto(int Id, int RequestItemId, int RequestId, int StudentId, string StudentName,
    string StudentNumber, string Subject, DateOnly WeekStart, int Ordinal, int? TeacherId, string? TeacherName,
    string? TeacherNumber, DateTime? Start, DateTime? End, string Location, bool IsLocked, string? UnscheduledReason,
    int? PublishedLessonId, int TeacherWaitMinutes, int StudentWaitMinutes);
public record DraftOptionDto(int TeacherId, string TeacherName, string TeacherNumber, DateTime Start, DateTime End,
    int TeacherWaitMinutes, int StudentWaitMinutes, bool Preferred);
public record DraftMetricsDto(int Scheduled, int Unscheduled, int Conflicts, int TotalWaitingMinutes,
    long ElapsedMs, bool TimeLimitReached);
public record ScheduleDraftSummaryDto(int Id, string Title, int Version, SchedulingAlgorithm Algorithm,
    DateTime CreatedAt, DateTime UpdatedAt, DateTime? PublishedAt, int Scheduled, int Unscheduled);
public record ScheduleDraftDto(int Id, string Title, int Version, SchedulingAlgorithm Algorithm, DateTime CreatedAt,
    DateTime UpdatedAt, DateTime? PublishedAt, IReadOnlyList<DraftRequestDto> Requests,
    IReadOnlyList<DraftLessonDto> Items, DraftMetricsDto Metrics)
{
    public int[] PublishedLessonIds => Items.Where(i => i.PublishedLessonId.HasValue)
        .Select(i => i.PublishedLessonId!.Value).ToArray();
    public bool HasStaleRequests => !PublishedAt.HasValue && Requests.Any(r => r.RequestVersion != r.CurrentVersion || r.IsArchived);
}
public record DraftIssueDto(int? DraftLessonId, string Message);
public record DraftRecheckDto(int Version, IReadOnlyList<DraftIssueDto> Issues);
public record ScheduleComparisonDto(SchedulingAlgorithm Algorithm, DraftMetricsDto Metrics);
