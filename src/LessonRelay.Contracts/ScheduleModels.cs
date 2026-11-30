using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<LeaveParty>))]
public enum LeaveParty { Student, Teacher }

[JsonConverter(typeof(JsonStringEnumConverter<LeaveDisposition>))]
public enum LeaveDisposition { Coordinating, Cancelled }

[JsonConverter(typeof(JsonStringEnumConverter<ScheduleFilter>))]
public enum ScheduleFilter { AwaitingConfirmation, Confirmed, LeavePending, ReschedulePending, Cancelled, AvailabilityMismatch }

public sealed class ScheduleSearch
{
    public DateOnly? WeekStart { get; set; }
    public int? TeacherId { get; set; }
    [MaxLength(80)] public string? Subject { get; set; }
    [MaxLength(80)] public string? StudentSearch { get; set; }
    [MaxLength(80)] public string? Search { get; set; }
    public ScheduleFilter? Status { get; set; }
}

public record LeaveRequest([Range(1, int.MaxValue)] int ScheduleVersion, DateTime LeaveAt,
    [property: JsonRequired] LeaveParty Party, [property: JsonRequired] LeaveDisposition Disposition,
    [Required, MaxLength(500)] string Reason);
public record LeaveDto(int Id, int LessonId, LeaveParty Party, LeaveDisposition Disposition,
    DateTime LeaveAt, string Reason, string HandledBy, DateTime RecordedAt);
public record CancellationDto(string? HandledBy, DateTime? HandledAt);
public record ConfirmLessonItem(int LessonId, int ScheduleVersion);
public record ConfirmTomorrowRequest([Required, MinLength(1), MaxLength(100)] ConfirmLessonItem?[] Lessons);
public record ConfirmLessonResult(int LessonId, int ScheduleVersion, bool Confirmed, string Message);
public record TeacherScheduleDto(DateOnly Tomorrow, IReadOnlyList<LessonDto> Unconfirmed,
    IReadOnlyList<RescheduleDto> Changes, LessonDto? NextLesson = null);
