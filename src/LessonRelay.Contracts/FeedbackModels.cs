using System.Text.Json.Serialization;

namespace LessonRelay.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<FeedbackDeliveryStatus>))]
public enum FeedbackDeliveryStatus { Draft, AwaitingDelivery, Delivered }

[JsonConverter(typeof(JsonStringEnumConverter<FeedbackTodoStep>))]
public enum FeedbackTodoStep { RegisterAttendance, WriteFeedback, ContinueDraft, Deliver, Delivered }

public record PreviousFeedbackDto(int LessonId, string Subject, DateOnly ActualDate, string TeacherName, FeedbackDto Feedback);
public record FeedbackTodoDto(int LessonId, string StudentName, string Subject, DateTime ScheduledStart,
    DateOnly? ActualDate, FeedbackTodoStep Step, DateTime? DeliveredAt = null);

[JsonConverter(typeof(JsonStringEnumConverter<MonthlyChangeKind>))]
public enum MonthlyChangeKind { Leave, Reschedule }

public record MonthlyChangeDto(int LessonId, int RecordId, MonthlyChangeKind Kind, string TeacherName, string StudentName,
    RescheduleStatus? RescheduleStatus, LeaveDisposition? LeaveDisposition, LeaveParty? Party,
    string Reason, DateTime HappenedAt, DateTime? OriginalStart, DateTime? OriginalEnd, DateTime? NewStart, DateTime? NewEnd,
    string RecordedBy, DateTime RecordedAt, string? HandledBy, DateTime? HandledAt, int? OriginalVersion, int? AppliedVersion)
{
    public string KindText => Kind == MonthlyChangeKind.Leave ? "请假" : "改期";
    public string PartyText => Party switch { LeaveParty.Student => "学生", LeaveParty.Teacher => "教师", _ => "" };
    public string StatusText => Kind == MonthlyChangeKind.Leave
        ? (LeaveDisposition == Contracts.LeaveDisposition.Cancelled ? "取消本次" : "继续协调")
        : RescheduleStatus switch
        {
            Contracts.RescheduleStatus.Approved => "已批准",
            Contracts.RescheduleStatus.Rejected => "已拒绝",
            Contracts.RescheduleStatus.Withdrawn => "已撤回",
            Contracts.RescheduleStatus.Cancelled => "已取消",
            _ => "待审批"
        };
}
