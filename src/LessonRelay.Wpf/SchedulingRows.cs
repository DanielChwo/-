using System.ComponentModel;
using System.Globalization;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal static class SchedulingText
{
    public static string Person(string name, string? number) => string.IsNullOrWhiteSpace(number) ? name : $"{name}（{number}）";

    public static string Algorithm(SchedulingAlgorithm value) => value == SchedulingAlgorithm.OrTools ? "OR-Tools" : "候选少优先";

    public static string Days(IEnumerable<DayOfWeek> days) => string.Join("、", days.Select(d => "周" + "日一二三四五六"[(int)d]));

    public static string Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "不限";

    public static string DateRange(DateOnly from, DateOnly to) => $"{from:MM-dd} 至 {to:MM-dd}";

    public static string Timing(DateTime? from, DateTime? to) =>
        from is DateTime start && to is DateTime end
            ? $"{start:MM-dd HH:mm}–{(start.Date == end.Date ? end.ToString("HH:mm") : end.ToString("MM-dd HH:mm"))}"
            : "待定";

    public static string Wait(int minutes) => minutes switch
    {
        > 0 => $"+{minutes}",
        < 0 => $"−{Math.Abs((long)minutes)}",
        _ => "0"
    };

    public static string Metrics(DraftMetricsDto metrics) =>
        $"已排 {metrics.Scheduled} 节 · 未排 {metrics.Unscheduled} 节 · 撞课 {metrics.Conflicts} 节 · 等待 {metrics.TotalWaitingMinutes} 分钟 · {metrics.ElapsedMs} ms" +
        (metrics.TimeLimitReached ? " · 达到求解时限" : "");
}

internal sealed class SchedulingDemandRow(SchedulingRequestDto record) : INotifyPropertyChanged
{
    private bool isChecked;
    public SchedulingRequestDto Record { get; } = record;
    public string Student => SchedulingText.Person(Record.StudentName, Record.StudentNumber);
    public string Subject => Record.Subject;
    public string Dates => SchedulingText.DateRange(Record.StartDate, Record.EndDate);
    public int Remaining => Record.TotalItems - Record.PublishedItems;
    public bool CanSchedule => !Record.IsArchived && Remaining > 0;

    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value || value && !CanSchedule) return;
            isChecked = value;
            PropertyChanged?.Invoke(this, new(nameof(IsChecked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed record SchedulingDraftRow(ScheduleDraftSummaryDto Record)
{
    public string Label => $"{Record.Title} · {Record.UpdatedAt:MM-dd HH:mm} · {(Record.PublishedAt.HasValue ? "已发布" : $"版本 {Record.Version}")}";
}

internal sealed record SchedulingLessonRow(DraftLessonDto Record, string? Warning = null)
{
    public string Student => SchedulingText.Person(Record.StudentName, Record.StudentNumber);
    public string Subject => Record.Subject;
    public string Day => Record.Start is DateTime start
        ? $"{start:yyyy-MM-dd} · {SchedulingText.Days([start.DayOfWeek])}" : "";
    public string Timing => Record.Start is DateTime start && Record.End is DateTime end && start.Date == end.Date
        ? $"{start:HH:mm}–{end:HH:mm}" : SchedulingText.Timing(Record.Start, Record.End);
    public string Teacher => SchedulingText.Person(Record.TeacherName ?? "", Record.TeacherNumber);
    public string Wait => $"师 {SchedulingText.Wait(Record.TeacherWaitMinutes)}／生 {SchedulingText.Wait(Record.StudentWaitMinutes)}";
    public string State => Warning is not null ? "待处理" : Record.PublishedLessonId is int id ? $"课节 {id}" : Record.IsLocked ? "已锁定" : "已排";
    public string Week => $"{Record.WeekStart:MM-dd} · 第 {Record.Ordinal} 节";
    public string Reason => Warning ?? Record.UnscheduledReason ?? "尚未选定可用时段";
}

internal sealed record SchedulingOptionRow(DraftOptionDto Record)
{
    public string Teacher => SchedulingText.Person(Record.TeacherName, Record.TeacherNumber);
    public string Timing => SchedulingText.Timing(Record.Start, Record.End);
    public string TeacherWait => SchedulingText.Wait(Record.TeacherWaitMinutes);
    public string StudentWait => SchedulingText.Wait(Record.StudentWaitMinutes);
    public string Preference => Record.Preferred ? "符合时段偏好" : "";
}

internal sealed record SchedulingSuggestionRow(RescheduleSuggestionDto Record)
{
    public string Timing => SchedulingText.Timing(Record.Start, Record.End);
    public string TeacherWait => SchedulingText.Wait(Record.TeacherWaitDeltaMinutes);
    public string StudentWait => SchedulingText.Wait(Record.StudentWaitDeltaMinutes);
}
