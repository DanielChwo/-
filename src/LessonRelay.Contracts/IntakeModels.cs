using System.ComponentModel.DataAnnotations;

namespace LessonRelay.Contracts;

public record ExcelDemandRow(string Worksheet, int Row, string StudentNumber, string Subject,
    SchedulingRequestInput? Input, IReadOnlyList<string> Errors)
{
    public bool IsValid => Input is not null && Errors.Count == 0;
    public string Result => IsValid ? "可保存" : string.Join("；", Errors);
}

public record ExcelDemandPreview(IReadOnlyList<ExcelDemandRow> Rows);

public record ConfirmExcelDemandImport(
    [Required, MinLength(1), MaxLength(500)] SchedulingRequestInput[] Rows);

public record IntakeText([Required, MaxLength(5000)] string Text, bool AllowExternal = false);

public record IntakePerson(int Id, string Number, string Name)
{
    public string Label => Number.Length == 0 ? Name : $"{Name}（{Number}）";
}

public record DemandMessageSuggestion(bool UsedOpenAi, string? StudentClue, string? Subject, DateOnly? StartDate,
    DateOnly? EndDate, int? LessonsPerWeek, int? Minutes, string? TeacherClue, DayOfWeek[] ExcludedDays,
    TimeOnly? Earliest, TimeOnly? Latest, bool PreferAfternoon, IReadOnlyList<string> UnresolvedRestrictions,
    IReadOnlyList<string> MissingFields, IReadOnlyList<IntakePerson> Students, IReadOnlyList<IntakePerson> Teachers);

public record FeedbackAiSuggestion(bool UsedOpenAi, string Content, string Performance, string Homework, string? NextFocus);
