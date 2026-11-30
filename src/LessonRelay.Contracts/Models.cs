using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

public static class Roles
{
    public const string SystemAdministrator = "SystemAdministrator";
    public const string Academic = "Administrator";
    public const string Administrator = Academic;
    public const string Teacher = "Teacher";
}

[JsonConverter(typeof(JsonStringEnumConverter<RescheduleStatus>))]
public enum RescheduleStatus { Pending, Approved, Rejected, Cancelled, Withdrawn }

[JsonConverter(typeof(JsonStringEnumConverter<AttendanceResult>))]
public enum AttendanceResult { Held, NoShow }

[JsonConverter(typeof(JsonStringEnumConverter<FeedbackStatus>))]
public enum FeedbackStatus { Draft, Submitted }

public record LoginRequest([Required, MaxLength(64)] string Username, [Required, MaxLength(128)] string Password);
public record LoginResponse(string AccessToken, int UserId, string DisplayName, string Role);

public record CreateLessonRequest(
    [Range(1, int.MaxValue)] int StudentId, [Range(1, int.MaxValue)] int TeacherId,
    [Required, MaxLength(80)] string Subject, DateTime Start, DateTime End,
    [Required, MaxLength(120)] string Location, [MaxLength(500)] string? Notes);
public record EditLessonRequest([Range(1, int.MaxValue)] int ScheduleVersion,
    [Required, MaxLength(120)] string Location, [MaxLength(500)] string? Notes);
public record VersionRequest([Range(1, int.MaxValue)] int ScheduleVersion);
public record RescheduleRequest([Range(1, int.MaxValue)] int ScheduleVersion,
    DateTime NewStart, DateTime NewEnd, [Required, MaxLength(500)] string Reason);
public record AttendanceRequest([Range(1, int.MaxValue)] int ScheduleVersion,
    DateOnly ActualDate, [Range(0, 1440)] int Minutes, AttendanceResult Result);
public record FeedbackRequest([Required, MaxLength(3000)] string Content,
    [Required, MaxLength(3000)] string Performance, [Required, MaxLength(3000)] string Homework,
    [MaxLength(3000)] string? NextFocus = null);

public record LessonDto(int LessonId, int ScheduleVersion, int StudentId, string StudentName,
    int TeacherId, string TeacherName, string Subject, DateTime Start, DateTime End,
    string Location, string Notes, bool IsCancelled, bool IsConfirmed, int? PendingRescheduleId,
    string StudentNumber = "", string TeacherNumber = "", bool IsLeavePending = false, bool AvailabilityMismatch = false);
public record ConfirmationDto(int ScheduleVersion, string ConfirmedBy, DateTime ConfirmedAt);
public record AttendanceDto(DateOnly ActualDate, int Minutes, AttendanceResult Result);
public record FeedbackDto(string Content, string Performance, string Homework,
    FeedbackStatus Status, DateTime? SubmittedAt, DateTime? DeliveredAt = null, string? DeliveredBy = null,
    string? NextFocus = null)
{
    public FeedbackDeliveryStatus DeliveryStatus => Status == FeedbackStatus.Draft ? FeedbackDeliveryStatus.Draft
        : DeliveredAt.HasValue ? FeedbackDeliveryStatus.Delivered : FeedbackDeliveryStatus.AwaitingDelivery;
}
public record RescheduleDto(int Id, int LessonId, string TeacherName, string StudentName,
    int OriginalVersion, DateTime OriginalStart, DateTime OriginalEnd, DateTime NewStart, DateTime NewEnd,
    string Reason, RescheduleStatus Status, string RequestedBy, DateTime RequestedAt,
    string? HandledBy, DateTime? HandledAt, int? AppliedVersion, DateTime? TeacherReadAt = null);
public record LessonDetailDto(LessonDto Lesson, AttendanceDto? Attendance, FeedbackDto? Feedback,
    IReadOnlyList<ConfirmationDto> Confirmations, IReadOnlyList<RescheduleDto> Reschedules,
    IReadOnlyList<LeaveDto>? Leaves = null, bool CanDelete = false, CancellationDto? Cancellation = null);

public record MonthlySummaryDto(int TeacherId, string TeacherName, int HeldCount, int HeldMinutes,
    int FeedbackDeliveredCount = 0, string? TeacherNumber = null);
public record MonthlyLessonDto(int LessonId, int ScheduleVersion, string TeacherName, string StudentName,
    string Subject, DateTime Start, DateTime End, string Location, bool IsCancelled,
    DateOnly? ActualDate, int? Minutes, AttendanceResult? Result, bool FeedbackSubmitted,
    bool BelongsToLessonMonth = true, bool FeedbackDeliveredInMonth = false,
    DateTime? FeedbackDeliveredAt = null, string? FeedbackDeliveredBy = null, bool NeedsReconciliation = false)
{
    public string ResultText => IsCancelled ? "已取消" : NeedsReconciliation ? "待核对" : Result switch
    {
        AttendanceResult.Held => "已授课",
        AttendanceResult.NoShow => "未到课",
        _ => "待登记"
    };

    public string FeedbackText => FeedbackDeliveredAt.HasValue ? "已登记发放" : FeedbackSubmitted ? "已提交待发放" : "";
    public string ReportScopeText => (BelongsToLessonMonth, FeedbackDeliveredInMonth) switch
    {
        (true, true) => "本月课节及发放",
        (true, false) => "本月课节",
        _ => "本月发放"
    };
}
public record MonthlyReportDto(string Month, IReadOnlyList<MonthlySummaryDto> Summary,
    IReadOnlyList<MonthlyLessonDto> Lessons, IReadOnlyList<RescheduleDto> Reschedules,
    IReadOnlyList<MonthlyChangeDto> Changes);
