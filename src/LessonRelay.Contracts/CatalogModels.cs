using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<StudentStudyStatus>))]
public enum StudentStudyStatus { Enrolled, Paused, Completed }

public record StudentRequest([Required, MaxLength(80)] string Name, [MaxLength(500)] string? Notes,
    [MaxLength(32)] string? StudentNumber = null, StudentStudyStatus StudyStatus = StudentStudyStatus.Enrolled);
public record StudentDto(int Id, string Name, string Notes, bool IsActive, string StudentNumber = "",
    StudentStudyStatus StudyStatus = StudentStudyStatus.Enrolled)
{
    public bool IsSchedulable => IsActive && StudyStatus == StudentStudyStatus.Enrolled;
    public string DisplayName => string.IsNullOrEmpty(StudentNumber) ? Name : $"{Name}（{StudentNumber}）";
}

public record TeacherDto(int Id, string Name, string TeacherNumber = "", bool IsSchedulable = true, string[]? Subjects = null)
{
    public string DisplayName => string.IsNullOrEmpty(TeacherNumber) ? Name : $"{Name}（{TeacherNumber}）";
}

public record TeacherProfileDto(int Id, string Name, string TeacherNumber, bool IsSchedulable,
    string[] Subjects, string SchedulingNotes)
{
    public string DisplayName => string.IsNullOrEmpty(TeacherNumber) ? Name : $"{Name}（{TeacherNumber}）";
}

public record TeacherProfileRequest([Required, MaxLength(64)] string[] Subjects, [MaxLength(500)] string? SchedulingNotes);
public record RelatedLessonDto(int LessonId, string Subject, DateTime Start, DateTime End,
    string StudentName, string TeacherName, bool IsCancelled);
public record AvailabilityRequest(DateOnly Date, TimeOnly Start, TimeOnly End);
public record AvailabilityWindowDto(int Id, DateOnly Date, TimeOnly Start, TimeOnly End);
public record AvailabilityPreviewRequest([Range(1, int.MaxValue)] int SlotId, AvailabilityRequest? Replacement);
public record AvailabilityChangeDto(AvailabilityWindowDto? Window, IReadOnlyList<RelatedLessonDto> AffectedLessons);
