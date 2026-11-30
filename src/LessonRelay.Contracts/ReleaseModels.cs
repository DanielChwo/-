using System.ComponentModel.DataAnnotations;

namespace LessonRelay.Contracts;

public record SmsLoginRequest([Required, MaxLength(24)] string Phone,
    [Required, RegularExpression("^[0-9]{6}$")] string Code);

public record RescheduleMessageSuggestion(DateOnly? StartDate, DateOnly? EndDate, TimeOnly? Earliest,
    TimeOnly? Latest, DayOfWeek[] ExcludedDays, TimeOnly? PreferredAfter, TimeOnly? PreferredBefore,
    string[] HardLimits, string[] Preferences, string[] Evidence, string[] NeedsConfirmation, bool UsedOpenAi);

public record RescheduleCandidateQuery(DateOnly StartDate, DateOnly EndDate, TimeOnly? Earliest = null,
    TimeOnly? Latest = null, DayOfWeek[]? ExcludedDays = null, TimeOnly? PreferredAfter = null,
    TimeOnly? PreferredBefore = null);
public record RescheduleCandidateDto(DateTime Start, DateTime End, int? TeacherWaitDeltaMinutes, int? StudentWaitDeltaMinutes);
public record RescheduleCandidatesDto(IReadOnlyList<RescheduleCandidateDto> Options, string? Message);

public record FeedbackAttachmentDto(int Id, string FileName, string ContentType, int Bytes, DateTime UploadedAt);
public record AvatarDto(int Id, DateTime UpdatedAt);

public record FeedbackTemplateInput([Required, MaxLength(100)] string Title, [Required, MaxLength(200)] string Scenario,
    [Required, MaxLength(80)] string Subject, [Required, MaxLength(3000)] string Content,
    [Required, MaxLength(3000)] string Performance, [Required, MaxLength(3000)] string Homework, [MaxLength(3000)] string? NextFocus);
public record FeedbackTemplateDto(int Id, string Title, string Scenario, string Subject, string Content,
    string Performance, string Homework, string? NextFocus, int? AuthorId, string AuthorName, bool IsFavorite);

public sealed class MonthlyReportFilter
{
    [MaxLength(80)] public string? StudentSearch { get; set; }
    [Range(1, int.MaxValue)] public int? LessonId { get; set; }
    public bool NeedsCheck { get; set; }
}
