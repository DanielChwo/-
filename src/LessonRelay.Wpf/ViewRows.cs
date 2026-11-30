using System.Globalization;
using System.Windows.Data;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public sealed class ItemSelectedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value is not null && value != System.Windows.DependencyProperty.UnsetValue;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

internal static class Display
{
    public static string Time(DateTime time) => time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Duration(DateTime start, DateTime end) => $"{Time(start)} 至 {Time(end)}";
    public static string Hours(DateTime start, DateTime end) =>
        start.Date == end.Date ? $"{start:HH:mm}–{end:HH:mm}" : $"{start:HH:mm}–{end:MM-dd HH:mm}";
    public static string DayTitle(DateTime date) => date.ToString("M月d日 dddd", CultureInfo.GetCultureInfo("zh-CN"));
    public static string Attendance(AttendanceResult? result) => result switch
    {
        AttendanceResult.Held => "已授课",
        AttendanceResult.NoShow => "未到课",
        _ => "待登记"
    };

    public static string Change(RescheduleStatus status) => status switch
    {
        RescheduleStatus.Approved => "已批准",
        RescheduleStatus.Rejected => "已拒绝",
        RescheduleStatus.Cancelled => "已取消",
        RescheduleStatus.Withdrawn => "已撤回",
        _ => "待审批"
    };
}

internal sealed record LessonRow(LessonDto Lesson)
{
    public int LessonId => Lesson.LessonId;
    public string Subject => Lesson.Subject;
    public string StudentName => Lesson.StudentName;
    public string TeacherName => Lesson.TeacherName;
    public string StudentLabel => string.IsNullOrEmpty(Lesson.StudentNumber) ? StudentName : $"{StudentName}（{Lesson.StudentNumber}）";
    public string TeacherLabel => string.IsNullOrEmpty(Lesson.TeacherNumber) ? TeacherName : $"{TeacherName}（{Lesson.TeacherNumber}）";
    public DateTime Start => Lesson.Start;
    public string TimeLabel => $"{Display.DayTitle(Lesson.Start)}\n{Display.Hours(Lesson.Start, Lesson.End)}";
    public bool NeedsAttention => !Lesson.IsCancelled && (Lesson.IsLeavePending || Lesson.PendingRescheduleId.HasValue || Lesson.AvailabilityMismatch);
    public bool IsSettled => !NeedsAttention && !Lesson.IsCancelled && Lesson.IsConfirmed;
    public string ScheduleStatus => (Lesson.IsCancelled ? "已取消"
        : Lesson.IsLeavePending ? "请假待处理"
        : Lesson.PendingRescheduleId.HasValue ? "调课待审"
        : Lesson.IsConfirmed ? "已确认" : "待确认") + (Lesson.AvailabilityMismatch ? " · 时段不符" : "");
}

internal sealed record HistoryRow(RescheduleDto Change)
{
    public string Heading => $"申请 {Change.Id} · {Display.Change(Change.Status)} · " +
        (Change.AppliedVersion is int version ? $"版本 {Change.OriginalVersion} → {version}" : $"原版本 {Change.OriginalVersion}");
    public string OriginalDate => Display.DayTitle(Change.OriginalStart);
    public string OriginalHours => Display.Hours(Change.OriginalStart, Change.OriginalEnd);
    public string ProposedDate => Display.DayTitle(Change.NewStart);
    public string ProposedHours => Display.Hours(Change.NewStart, Change.NewEnd);
    public bool DateChanged => Change.OriginalStart.Date != Change.NewStart.Date || Change.OriginalEnd.Date != Change.NewEnd.Date;
    private bool ClockChanged => Change.OriginalStart.TimeOfDay != Change.NewStart.TimeOfDay || Change.OriginalEnd.TimeOfDay != Change.NewEnd.TimeOfDay;
    public string Difference => (DateChanged, ClockChanged) switch
    {
        (true, true) => "日期和时段已变更",
        (true, false) => "日期已变更",
        (false, true) => "时段已变更",
        _ => ""
    };
    public string Reason => $"改期原因  {Change.Reason}";
    public string Audit => $"申请  {Change.RequestedBy} · {Display.Time(Change.RequestedAt)}" +
        (Change.HandledAt is DateTime time ? $"\n处理  {Change.HandledBy} · {Display.Time(time)}" : "") +
        (Change.TeacherReadAt is DateTime read ? $"\n教师已读  {Display.Time(read)}" : "\n教师未读");
}
