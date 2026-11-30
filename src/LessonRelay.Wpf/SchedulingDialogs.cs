using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal static class SchedulingDialogs
{
    private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly char[] DaySeparators = ['、', '，', ',', ' ', '；', ';'];

    public static SchedulingRequestInput? EditDemand(Window owner, LessonRelayApiClient api, SchedulingRequestDto? existing,
        IReadOnlyList<StudentDto> students, IReadOnlyList<TeacherDto> teachers)
    {
        var dialog = new FormDialog(owner, existing is null ? "新增排课需求" : "编辑排课需求");
        var studentChoices = students.Select(s => new PersonChoice(s.Id, s.DisplayName)).ToArray();
        var teacherChoices = new[] { new PersonChoice(null, "任意具备科目资格的教师") }
            .Concat(teachers.Select(t => new PersonChoice(t.Id, t.DisplayName))).ToArray();
        var student = dialog.Choice("学生", studentChoices, nameof(PersonChoice.Label),
            Math.Max(0, Array.FindIndex(studentChoices, row => row.Id == existing?.StudentId)));
        dialog.AddAsyncAction("新增学生", async () =>
        {
            if (await StudentEditor.CreateAsync(dialog, api) is not { } created) return;
            if (!created.IsSchedulable) throw new InvalidOperationException("学生档案已保存。设为在读后可参加排课。");
            var choice = new PersonChoice(created.Id, created.DisplayName);
            studentChoices = [.. studentChoices, choice];
            student.ItemsSource = studentChoices;
            student.SelectedItem = choice;
        });
        var teacher = dialog.Choice("指定教师（可选）", teacherChoices, nameof(PersonChoice.Label),
            Math.Max(0, Array.FindIndex(teacherChoices, row => row.Id == existing?.TeacherId)));
        var subject = dialog.TextField("科目", existing?.Subject ?? "", 80);
        var tomorrow = Today().AddDays(1);
        var from = dialog.TextField("开始日期（yyyy-MM-dd）", Display.Day(existing?.StartDate ?? tomorrow), 10);
        var to = dialog.TextField("结束日期（yyyy-MM-dd，含当天）", Display.Day(existing?.EndDate ?? tomorrow.AddDays(13)), 10);
        var count = dialog.TextField("每周节数（1–14）", (existing?.LessonsPerWeek ?? 2).ToString(CultureInfo.InvariantCulture), 2);
        var minutes = dialog.TextField("每节分钟数（15–480）", (existing?.Minutes ?? 90).ToString(CultureInfo.InvariantCulture), 3);
        var excluded = dialog.TextField("避开的星期（如 周三、周日，可空）",
            SchedulingText.Days(existing?.ExcludedDays ?? []), 48);
        var earliest = dialog.TextField("最早开始（HH:mm，可空）", FieldTime(existing?.Earliest), 5);
        var latest = dialog.TextField("最晚结束（HH:mm，可空）", FieldTime(existing?.Latest), 5);
        var afternoon = dialog.Choice("时段偏好", new[] { "无", "优先下午" }, "", existing?.PreferAfternoon == true ? 1 : 0);
        var location = dialog.TextField("地点（可空）", existing?.Location ?? "", 120);
        var notes = dialog.TextField("备注（可空）", existing?.Notes ?? "", 500, multiline: true);
        SchedulingRequestInput? result = null;
        dialog.Validate = () =>
        {
            var start = ReadDate(from.Text, "开始日期");
            var end = ReadDate(to.Text, "结束日期");
            if (start > end) throw new InvalidOperationException("开始日期不能晚于结束日期。");
            var startTime = ReadTime(earliest.Text, "最早开始");
            var endTime = ReadTime(latest.Text, "最晚结束");
            if (startTime >= endTime) throw new InvalidOperationException("最早开始时间应早于最晚结束时间。");
            if (student.SelectedItem is not PersonChoice { Id: int studentId })
                throw new InvalidOperationException("请选择学生。");
            result = new SchedulingRequestInput(studentId, FormDialog.Required(subject, "科目"), start, end,
                ReadWholeNumber(count.Text, "每周节数", 1, 14), ReadWholeNumber(minutes.Text, "每节分钟数", 15, 480),
                (teacher.SelectedItem as PersonChoice)?.Id,
                string.IsNullOrWhiteSpace(location.Text) ? "待定" : location.Text.Trim(),
                notes.Text.Trim(), ReadDays(excluded.Text), startTime, endTime, afternoon.SelectedIndex == 1);
        };
        return dialog.ShowDialog() == true ? result : null;
    }

    public static DraftOptionDto? ChooseOption(Window owner, DraftLessonDto item, IReadOnlyList<DraftOptionDto> options)
    {
        var rows = options.Select(o => new SchedulingOptionRow(o)).ToArray();
        var selected = ShowTable(owner, item.Start.HasValue ? "选择新的候选时段" : "添加草案课节",
            $"{SchedulingText.Person(item.StudentName, item.StudentNumber)} · {item.Subject} · {item.WeekStart:yyyy-MM-dd} 当周第 {item.Ordinal} 节",
            rows,
            [("教师", nameof(SchedulingOptionRow.Teacher), 160), ("时段（北京时间）", nameof(SchedulingOptionRow.Timing), 185),
             ("教师等待增减（分）", nameof(SchedulingOptionRow.TeacherWait), 125), ("学生等待增减（分）", nameof(SchedulingOptionRow.StudentWait), 125),
             ("偏好", nameof(SchedulingOptionRow.Preference), 115)], "采用时段", _ => true);
        return selected?.Record;
    }

    public static async Task<RescheduleSuggestionDto?> RecommendRescheduleAsync(Window owner, LessonRelayApiClient api, LessonDto lesson)
    {
        var initial = Today().AddDays(1);
        var dialog = new FormDialog(owner, "查询改期候选", "查询");
        var from = dialog.TextField("开始日期（yyyy-MM-dd）", Display.Day(initial), 10);
        var to = dialog.TextField("结束日期（yyyy-MM-dd，含当天）", Display.Day(initial.AddDays(6)), 10);
        DateOnly first = default, last = default;
        dialog.Validate = () =>
        {
            first = ReadDate(from.Text, "开始日期");
            last = ReadDate(to.Text, "结束日期");
            if (first > last) throw new InvalidOperationException("开始日期不能晚于结束日期。");
        };
        if (dialog.ShowDialog() != true) return null;

        var candidates = await api.RescheduleSuggestionsAsync(lesson.LessonId, first, last);
        if (candidates.Count == 0)
        {
            MessageBox.Show(owner, "这段日期内没有满足师生可用时间和现有课表的候选。", "改期候选", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var rows = candidates.Select(c => new SchedulingSuggestionRow(c)).ToArray();
        var option = ShowTable(owner, "改期候选",
            $"原安排 {lesson.Start:MM-dd HH:mm}–{lesson.End:MM-dd HH:mm} · 教师和学生的等待变化均相对原安排。",
            rows,
            [("候选时段（北京时间）", nameof(SchedulingSuggestionRow.Timing), 230),
             ("教师等待增减（分）", nameof(SchedulingSuggestionRow.TeacherWait), 160),
             ("学生等待增减（分）", nameof(SchedulingSuggestionRow.StudentWait), 160)],
            "采用时段", _ => true);
        return option?.Record;
    }

    public static void ShowComparison(Window owner, IReadOnlyList<ScheduleComparisonDto> results)
    {
        var rows = results.Select(result => new ComparisonRow(result)).ToArray();
        ShowTable(owner, "排课算法比较", "两组结果使用相同的需求、师生可用时间和正式课表。",
            rows, [("算法", nameof(ComparisonRow.Algorithm), 125), ("排成", "Metrics.Scheduled", 68),
                ("未排", "Metrics.Unscheduled", 68), ("撞课", "Metrics.Conflicts", 68),
                ("总等待（分）", "Metrics.TotalWaitingMinutes", 112), ("求解耗时（ms）", "Metrics.ElapsedMs", 135),
                ("求解状态", nameof(ComparisonRow.Status), 130)]);
    }

    public static int? ShowIssues(Window owner, ScheduleDraftDto draft, IReadOnlyList<DraftIssueDto> issues)
    {
        var lessons = draft.Items.ToDictionary(item => item.Id);
        var rows = issues.Select(issue =>
        {
            var lesson = issue.DraftLessonId is int itemId ? lessons.GetValueOrDefault(itemId) : null;
            var label = lesson is null ? "草案" : $"{lesson.StudentName} · {lesson.Subject} · {SchedulingText.Timing(lesson.Start, lesson.End)}";
            return new IssueRow(issue.DraftLessonId, label, issue.Message);
        }).ToArray();
        var selected = ShowTable(owner, "草案复查", $"版本 {draft.Version} 发现 {issues.Count} 项需要处理。",
            rows, [("受影响安排", nameof(IssueRow.Lesson), 245), ("原因", nameof(IssueRow.Message), 440)],
            "定位课节", row => row.ItemId.HasValue);
        return selected?.ItemId;
    }

    private static T? ShowTable<T>(Window owner, string title, string summary, IReadOnlyList<T> rows,
        IReadOnlyList<(string Header, string BindingPath, int Width)> columns,
        string? confirmLabel = null, Func<T, bool>? canAccept = null) where T : class
    {
        var window = new Window
        {
            Owner = owner,
            Style = (Style)owner.FindResource("WindowStyle"),
            Title = title,
            Width = Math.Min(Math.Max(columns.Sum(c => c.Width) + 84, 585), SystemParameters.WorkArea.Width - 25),
            Height = Math.Min(Math.Max(230 + rows.Count * 40, 330), 590),
            MinWidth = 525, MinHeight = 290,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var panel = new DockPanel { Margin = new Thickness(20) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5) });
        header.Children.Add(new TextBlock { Text = summary });
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);

        var grid = new DataGrid { ItemsSource = rows, SelectionMode = DataGridSelectionMode.Single, SelectedIndex = 0 };
        AutomationProperties.SetName(grid, title);
        foreach (var (caption, path, width) in columns)
            grid.Columns.Add(new DataGridTextColumn { Header = caption, Binding = new Binding(path), MinWidth = width, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = confirmLabel is null ? "关闭" : "返回", IsCancel = true };
        buttons.Children.Add(cancel);
        T? result = null;
        if (confirmLabel is not null && canAccept is not null)
        {
            var accept = new Button { Content = confirmLabel, Style = (Style)owner.FindResource("Primary"), IsDefault = true, Margin = new Thickness(0) };
            void UpdateButton() => accept.IsEnabled = grid.SelectedItem is T row && canAccept(row);
            void Accept()
            {
                if (grid.SelectedItem is not T row || !canAccept(row)) return;
                result = row;
                window.DialogResult = true;
            }
            accept.Click += (_, _) => Accept();
            grid.SelectionChanged += (_, _) => UpdateButton();
            UpdateButton();
            buttons.Children.Add(accept);
        }

        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(grid);
        window.Content = panel;
        window.ShowDialog();
        return result;
    }

    private static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SchoolZone).DateTime);
    private static string FieldTime(TimeOnly? value) => value?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";

    private static DateOnly ReadDate(string input, string label)
    {
        if (!DateOnly.TryParseExact(input.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
            throw new InvalidOperationException($"{label}请用 yyyy-MM-dd 格式。");
        return result;
    }

    private static TimeOnly? ReadTime(string input, string label)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (!TimeOnly.TryParseExact(input.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            throw new InvalidOperationException($"{label}请用 HH:mm 格式。");
        return time;
    }

    private static int ReadWholeNumber(string input, string label, int min, int max)
    {
        if (!int.TryParse(input.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw new InvalidOperationException($"{label}应为 {min} 到 {max} 的整数。");
        return value;
    }

    private static DayOfWeek[] ReadDays(string input) => input.Split(DaySeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(value => value switch
        {
            "周一" or "一" or "1" => DayOfWeek.Monday,
            "周二" or "二" or "2" => DayOfWeek.Tuesday,
            "周三" or "三" or "3" => DayOfWeek.Wednesday,
            "周四" or "四" or "4" => DayOfWeek.Thursday,
            "周五" or "五" or "5" => DayOfWeek.Friday,
            "周六" or "六" or "6" => DayOfWeek.Saturday,
            "周日" or "周天" or "日" or "天" or "7" => DayOfWeek.Sunday,
            _ => throw new InvalidOperationException("避开的星期请用「周三、周日」这样的格式。")
        }).Distinct().ToArray();

    private sealed record PersonChoice(int? Id, string Label);
    private sealed record IssueRow(int? ItemId, string Lesson, string Message);
    private sealed record ComparisonRow(ScheduleComparisonDto Record)
    {
        public string Algorithm => SchedulingText.Algorithm(Record.Algorithm);
        public DraftMetricsDto Metrics => Record.Metrics;
        public string Status => Metrics.TimeLimitReached ? "达到时限" : "已结束";
    }
}
