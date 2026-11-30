using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class RescheduleEditor : UserControl
{
    private readonly LessonRelayApiClient api;
    private readonly LessonDto lesson;
    private readonly TextBox start;
    private readonly TextBox end;
    private readonly TextBox reason;
    private readonly TextBox message;
    private readonly TextBox from;
    private readonly TextBox to;
    private readonly TextBox earliest;
    private readonly TextBox latest;
    private readonly TextBox avoid;
    private readonly TextBox preferredAfter;
    private readonly TextBox preferredBefore;
    private readonly TextBlock evidence = new() { Margin = new(0, 6, 0, 10) };
    private readonly TextBlock state = new() { Margin = new(0, 6, 0, 6) };
    private readonly TextBlock messageHint = new() { Margin = new(0, 0, 0, 8) };
    private readonly CheckBox external = new() { Content = new TextBlock { Text = "同意发送已脱敏文本给配置的模型" }, Margin = new(0, 2, 0, 8) };
    private readonly CheckBox reviewed = new() { Content = new TextBlock { Text = "已与师生核对日期和条件" }, Margin = new(0, 2, 0, 8) };
    private readonly ComboBox candidates = new() { DisplayMemberPath = nameof(Candidate.Title), Visibility = Visibility.Collapsed, Margin = new(0, 2, 0, 6) };
    private readonly DockPanel shell = new();
    private readonly StackPanel root = new() { Margin = new Thickness(15, 12, 15, 9) };
    private readonly Border footer;
    private readonly TextBlock changeNote = new() { Margin = new(0, 4, 0, 0) };
    private readonly string[] initial;
    private bool hasExtraction;
    private bool needsReview;
    private bool working;
    internal bool IsDirty => !initial.SequenceEqual(Values());
    internal bool IsWorking => working;
    internal event Func<Task>? Saved;
    internal event Func<Task>? CloseRequested;

    internal RescheduleEditor(LessonRelayApiClient api, LessonDto lesson, DateTime defaultStart, RescheduleSuggestionDto? suggestion)
    {
        this.api = api;
        this.lesson = lesson;
        Content = shell;
        var bottom = new StackPanel();
        footer = new Border { Child = bottom, Padding = new(13, 6, 13, 6), BorderThickness = new(0, 1, 0, 0),
            BorderBrush = (Brush)FindResource("Line"), Background = (Brush)FindResource("Surface") };
        DockPanel.SetDock(footer, Dock.Bottom);
        shell.Children.Add(footer);
        shell.Children.Add(new ScrollViewer
        {
            Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        root.Children.Add(new TextBlock { Text = $"{lesson.Subject}　{lesson.StudentName}　课节 {lesson.LessonId}",
            Style = (Style)FindResource("SmallLabel"), Margin = new(0, 0, 0, 11) });
        var comparison = TwoColumns(root, "原安排", "拟改安排", changed: true);
        AddOriginal(comparison.Left, "开始时间", lesson.Start);
        AddOriginal(comparison.Left, "结束时间", lesson.End);
        comparison.Left.Children.Add(new TextBlock { Text = lesson.Location, Style = (Style)FindResource("SmallLabel"), Margin = new(0, 6, 0, 0) });
        start = Field(comparison.Right, "开始时间", Display.Time(suggestion?.Start ?? defaultStart), 16, "yyyy-MM-dd HH:mm");
        end = Field(comparison.Right, "结束时间", Display.Time(suggestion?.End ?? defaultStart + (lesson.End - lesson.Start)), 16, "yyyy-MM-dd HH:mm");
        changeNote.Style = (Style)FindResource("SmallLabel");
        changeNote.Foreground = (Brush)FindResource("Green");
        comparison.Right.Children.Add(changeNote);
        start.TextChanged += (_, _) => ShowTimeDifference();
        end.TextChanged += (_, _) => ShowTimeDifference();
        ShowTimeDifference();
        reason = Field(root, "改期原因", "", 500, multiline: true);

        var assist = new Expander { Header = "从消息提取时间", FontWeight = FontWeights.SemiBold, Margin = new(0, 4, 0, 9) };
        root.Children.Add(assist);
        var assistBody = new StackPanel { Margin = new(0, 9, 0, 0) };
        System.Windows.Documents.TextElement.SetFontWeight(assistBody, FontWeights.Normal);
        assist.Content = assistBody;
        assist.Expanded += (_, _) => _ = Dispatcher.InvokeAsync(() => assist.BringIntoView(new Rect(0, 0, 40, 185)),
            System.Windows.Threading.DispatcherPriority.Loaded);
        var split = TwoColumns(assistBody, "群消息原文", "提取结果（可修改）");
        message = Field(split.Left, "粘贴脱敏消息", "", 5000, multiline: true);
        message.Height = 125;
        split.Left.Children.Add(external);
        split.Left.Children.Add(Command("从消息提取时间", ExtractAsync));
        split.Left.Children.Add(evidence);
        split.Left.Children.Add(Command("只手填拟改时段", () =>
        {
            hasExtraction = false;
            needsReview = false;
            reviewed.IsChecked = false;
            assist.IsExpanded = false;
            start.Focus();
            return Task.CompletedTask;
        }, runInEditor: false));
        var dates = Pair(split.Right);
        from = Field(dates.Left, "开始日期", "", 10, "yyyy-MM-dd");
        to = Field(dates.Right, "结束日期", "", 10, "yyyy-MM-dd");
        var range = Pair(split.Right);
        earliest = Field(range.Left, "最早开始", "", 5, "HH:mm，可空");
        latest = Field(range.Right, "最晚结束", "", 5, "HH:mm，可空");
        avoid = Field(split.Right, "避开整天（可空）", "", 60, "如 周三、周五");
        var preference = Pair(split.Right);
        preferredAfter = Field(preference.Left, "偏好晚于", "", 5, "HH:mm，可空");
        preferredBefore = Field(preference.Right, "偏好早于", "", 5, "HH:mm，可空");
        split.Right.Children.Add(messageHint);
        split.Right.Children.Add(reviewed);
        split.Right.Children.Add(Command("查找可行时段", FindAsync));
        assistBody.Children.Add(candidates);
        candidates.SelectionChanged += (_, _) =>
        {
            if (candidates.SelectedItem is not Candidate item) return;
            start.Text = Display.Time(item.Value.Start);
            end.Text = Display.Time(item.Value.End);
        };
        foreach (var input in new[] { from, to, earliest, latest, avoid, preferredAfter, preferredBefore })
            input.TextChanged += (_, _) =>
            {
                candidates.ItemsSource = null;
                candidates.Visibility = Visibility.Collapsed;
                reviewed.IsChecked = false;
            };
        message.TextChanged += (_, _) =>
        {
            reviewed.IsChecked = false;
            candidates.ItemsSource = null;
            candidates.Visibility = Visibility.Collapsed;
        };

        state.Visibility = Visibility.Collapsed;
        bottom.Children.Add(state);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(state, System.Windows.Automation.AutomationLiveSetting.Polite);
        var commands = new WrapPanel();
        commands.HorizontalAlignment = HorizontalAlignment.Right;
        bottom.Children.Add(commands);
        commands.Children.Add(Command("发送申请", async () => { await SaveAsync(); }, true, runInEditor: false));
        commands.Children.Add(Command("返回详情", async () => { if (CloseRequested is { } close) await close(); }, runInEditor: false));
        initial = Values();
    }

    private string[] Values() => [start.Text, end.Text, reason.Text, message.Text, from.Text, to.Text, earliest.Text,
        latest.Text, avoid.Text, preferredAfter.Text, preferredBefore.Text];

    private async Task ExtractAsync()
    {
        var draft = await api.ExtractRescheduleAsync(lesson.LessonId, FormDialog.Required(message, "群消息"), external.IsChecked == true);
        from.Text = draft.StartDate is { } first ? Display.Day(first) : "";
        to.Text = draft.EndDate is { } last ? Display.Day(last) : "";
        earliest.Text = Time(draft.Earliest);
        latest.Text = Time(draft.Latest);
        preferredAfter.Text = Time(draft.PreferredAfter);
        preferredBefore.Text = Time(draft.PreferredBefore);
        avoid.Text = SchedulingText.Days(draft.ExcludedDays);
        evidence.Text = (draft.UsedOpenAi ? "已提取草稿\n" : "本机演示提取\n") + Lines("硬限制", draft.HardLimits) + Lines("偏好", draft.Preferences) +
            Lines("原文依据", draft.Evidence) + Lines("待确认", draft.NeedsConfirmation);
        hasExtraction = true;
        needsReview = draft.NeedsConfirmation.Length > 0 || draft.StartDate is null || draft.EndDate is null;
        messageHint.Text = needsReview ? "请补充并确认具体日期与条件。也可以直接核对上面的拟改时段。" : "核对并确认后可查找候选。";
        messageHint.Foreground = (Brush)FindResource(needsReview ? "Notice" : "Muted");
        reviewed.IsChecked = false;
        state.Text = "条件已提取，请核对。";
    }

    private async Task FindAsync()
    {
        if (reviewed.IsChecked != true) throw new InvalidOperationException("请先核对并确认日期和条件。");
        if (!DateOnly.TryParseExact(from.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first) ||
            !DateOnly.TryParseExact(to.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var last) || first > last)
            throw new InvalidOperationException("请填写并核对开始、结束日期，格式为 yyyy-MM-dd。");
        if (!IntakeValues.TryDays(avoid.Text, out var excluded))
            throw new InvalidOperationException("避开日期请按周三、周五格式填写。");
        var query = new RescheduleCandidateQuery(first, last, ParseTime(earliest.Text), ParseTime(latest.Text), excluded,
            ParseTime(preferredAfter.Text), ParseTime(preferredBefore.Text));
        if (query.Earliest >= query.Latest || query.PreferredAfter >= query.PreferredBefore)
            throw new InvalidOperationException("请核对时间上下限。");
        var result = await api.ConstrainedCandidatesAsync(lesson.LessonId, query);
        var options = result.Options.Take(3).Select(row => new Candidate(row)).ToArray();
        candidates.ItemsSource = options;
        candidates.Visibility = options.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        candidates.SelectedIndex = -1;
        state.Text = options.Length == 0 ? result.Message ?? "暂无可行时段，可以调整条件。" : "请选择时段，选中后可继续修改拟改安排。";
    }

    internal async Task<bool> SaveAsync()
    {
        var saved = false;
        await ExecuteAsync(async () =>
        {
            if (hasExtraction && reviewed.IsChecked != true)
                throw new InvalidOperationException(needsReview
                    ? "消息中的日期有歧义，请先核对具体时段，并在提取区确认。"
                    : "请先在提取区确认日期和条件，或选择只手填拟改时段。");
            var begins = FormDialog.ReadTime(start, "拟改开始");
            var ends = FormDialog.ReadTime(end, "拟改结束");
            if (ends <= begins) throw new InvalidOperationException("拟改结束须晚于开始。");
            if (needsReview && candidates.SelectedItem is null && start.Text == initial[0] && end.Text == initial[1] &&
                (from.Text.Trim() != Display.Day(DateOnly.FromDateTime(begins)) || to.Text.Trim() != Display.Day(DateOnly.FromDateTime(ends))))
                throw new InvalidOperationException("请填写已核对的拟改时段，或从候选中选用一项。");
            await api.ProposeAsync(lesson.LessonId, new(lesson.ScheduleVersion, begins, ends, FormDialog.Required(reason, "改期原因")));
            saved = true;
        }, "正在发送申请…");
        if (saved && Saved is { } onSaved) await onSaved();
        return saved;
    }

    private async Task ExecuteAsync(Func<Task> action, string busyText)
    {
        if (working) return;
        working = true;
        shell.IsEnabled = false;
        SetStatus(busyText, false);
        try { await action(); }
        catch (Exception ex) when (ex is ApiFailure or InvalidOperationException) { SetStatus(ex.Message, true); }
        catch (HttpRequestException) { SetStatus("暂时无法连接教务服务，可以手动填写或重试。", true); }
        catch (TaskCanceledException) { SetStatus("请求超时，请重试。", true); }
        finally { shell.IsEnabled = true; working = false; }
    }

    private void SetStatus(string text, bool error)
    {
        state.Text = text;
        state.Visibility = Visibility.Visible;
        footer.Background = (Brush)FindResource(error ? "ErrorSurface" : "Surface");
        state.Foreground = (Brush)FindResource(error ? "Danger" : "Muted");
        if (error) state.BringIntoView();
    }

    private Button Command(string caption, Func<Task> action, bool primary = false, bool runInEditor = true)
    {
        var button = new Button { Content = caption, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 8, 6) };
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Click += async (_, _) =>
        {
            if (runInEditor) await ExecuteAsync(action, "正在处理…");
            else await action();
        };
        return button;
    }

    private static TextBox Field(Panel panel, string label, string value, int max, string? hint = null, bool multiline = false)
    {
        var box = new TextBox { Text = value, MaxLength = max, MinWidth = 0, Margin = new(0, 0, 0, 7),
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (multiline) { box.Height = 62; box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
        var caption = new TextBlock { Text = label, Style = (Style)panel.FindResource("FieldLabel") };
        System.Windows.Automation.AutomationProperties.SetLabeledBy(box, caption);
        if (hint is not null) box.ToolTip = hint;
        panel.Children.Add(caption);
        panel.Children.Add(box);
        return box;
    }

    private (StackPanel Left, StackPanel Right) TwoColumns(Panel host, string leftTitle, string rightTitle, bool changed = false)
    {
        var grid = new Grid { Margin = new(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        host.Children.Add(grid);
        return (Column(leftTitle, 0, "QuietSurface"), Column(rightTitle, 1, changed ? "ChangedSurface" : "Surface"));

        StackPanel Column(string title, int index, string brush)
        {
            var panel = new StackPanel();
            var frame = new Border { Child = panel, Background = (Brush)FindResource(brush), Padding = new(9),
                Margin = index == 0 ? new(0, 0, 4, 0) : new(4, 0, 0, 0), CornerRadius = new(3),
                BorderBrush = (Brush)FindResource(changed && index == 1 ? "Green" : "Line"),
                BorderThickness = changed && index == 1 ? new Thickness(3, 1, 1, 1) : new Thickness(1) };
            Grid.SetColumn(frame, index);
            grid.Children.Add(frame);
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 7) });
            return panel;
        }
    }

    internal void FocusFirstField() => start.Focus();

    private void AddOriginal(Panel host, string label, DateTime value)
    {
        host.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("FieldLabel") });
        host.Children.Add(new TextBlock { Text = Display.Time(value), FontSize = 15, FontFamily = (FontFamily)FindResource("ClockFont"),
            Margin = new(0, 3, 0, 13) });
    }

    private void ShowTimeDifference()
    {
        var begins = Changed(start, lesson.Start);
        var ends = Changed(end, lesson.End);
        changeNote.Text = (begins, ends) switch
        {
            (true, true) => "开始和结束时间已调整",
            (true, false) => "开始时间已调整",
            (false, true) => "结束时间已调整",
            _ => "时间与原安排相同"
        };

        bool Changed(TextBox field, DateTime existing)
        {
            var changed = DateTime.TryParseExact(field.Text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value) && value != existing;
            field.BorderBrush = (Brush)FindResource(changed ? "FocusRing" : "Line");
            return changed;
        }
    }

    private static (StackPanel Left, StackPanel Right) Pair(Panel host)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel { Margin = new(0, 0, 4, 0) };
        var right = new StackPanel { Margin = new(4, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        host.Children.Add(grid);
        return (left, right);
    }

    private static string Time(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
    private static string Lines(string title, string[] values) => values.Length == 0 ? "" : $"{title}  {string.Join("；", values)}\n";
    private static TimeOnly? ParseTime(string text) => IntakeValues.TryOptionalTime(text, out var result)
        ? result : throw new InvalidOperationException("时间格式为 HH:mm。");
    private static string Delta(int? value) => value is int minutes ? $"{minutes:+0;-0;0} 分" : "无法计算";
    private sealed record Candidate(RescheduleCandidateDto Value)
    {
        public string Title => $"{Value.Start:MM-dd HH:mm}–{Value.End:HH:mm}  教师 {Delta(Value.TeacherWaitDeltaMinutes)}  学生 {Delta(Value.StudentWaitDeltaMinutes)}";
    }
}
