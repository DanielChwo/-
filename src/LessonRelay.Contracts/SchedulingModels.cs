using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<SchedulingAlgorithm>))]
public enum SchedulingAlgorithm { Baseline, OrTools }

public record SchedulingRequestInput(
    [Range(1, int.MaxValue)] int StudentId,
    [Required, MaxLength(80)] string Subject,
    DateOnly StartDate, DateOnly EndDate,
    [Range(1, 14)] int LessonsPerWeek,
    [Range(15, 480)] int Minutes,
    [Range(1, int.MaxValue)] int? TeacherId = null,
    [MaxLength(120)] string Location = "待定",
    [MaxLength(500)] string? Notes = null,
    DayOfWeek[]? ExcludedDays = null,
    TimeOnly? Earliest = null,
    TimeOnly? Latest = null,
    bool PreferAfternoon = false);

public record UpdateSchedulingRequest([Range(1, int.MaxValue)] int Version, [Required] SchedulingRequestInput Input);

public record SchedulingItemDto(int Id, int RequestId, DateOnly WeekStart, DateOnly StartDate, DateOnly EndDate,
    int Ordinal, int? PublishedLessonId, bool IsRetired = false);

public record SchedulingRequestDto(int Id, int Version, int StudentId, string StudentName, string StudentNumber,
    string Subject, DateOnly StartDate, DateOnly EndDate, int LessonsPerWeek, int Minutes,
    int? TeacherId, string? TeacherName, string? TeacherNumber, string Location, string Notes,
    DayOfWeek[] ExcludedDays, TimeOnly? Earliest, TimeOnly? Latest, bool PreferAfternoon,
    bool IsArchived, IReadOnlyList<SchedulingItemDto> Items)
{
    public int TotalItems => Items.Count;
    public int PublishedItems => Items.Count(item => item.PublishedLessonId.HasValue);
    public string StudentLabel => $"{StudentName}（{StudentNumber}）";
}

public record ScheduleCandidate(int ItemId, int TeacherId, int StudentId, DateTime Start, DateTime End,
    int TeacherWaitMinutes, int StudentWaitMinutes, bool Preferred,
    string? TeacherName = null, string? TeacherNumber = null);

public record RescheduleSuggestionDto(DateTime Start, DateTime End,
    int TeacherWaitDeltaMinutes, int StudentWaitDeltaMinutes);
