using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LessonRelay.Contracts;
using Microsoft.Win32;

namespace LessonRelay.Wpf;

internal enum IntakeMode { Excel, Message }

internal sealed class IntakeWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly DockPanel layout = new() { Margin = new Thickness(22) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button save = new() { IsEnabled = false };
    private ExcelDemandPreview? workbook;
    private DemandMessageSuggestion? suggestion;
    private bool busy;

    public IntakeWindow(Window owner, LessonRelayApiClient api, IntakeMode mode)
    {
        this.api = api;
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Title = mode == IntakeMode.Excel ? "Excel 导入排课需求" : "从群消息整理排课需求";
        Width = 990;
        Height = 620;
        MinWidth = 820;
        MinHeight = 505;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Content = layout;

        AddDock(new TextBlock
        {
            Text = Title,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 12)
        }, Dock.Top);
        AddDock(status, Dock.Bottom);
        if (mode == IntakeMode.Excel) BuildExcelPanel();
        else BuildMessagePanel();
    }

    public bool Changed { get; private set; }

    private void BuildExcelPanel()
    {
        AddDock(new TextBlock
        {
            Text = "按模板填写学生编号和日期等字段。系统会列出每一行的检查结果，确认后保存通过的行。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        }, Dock.Top);
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        AddDock(toolbar, Dock.Top);

        var template = MakeButton("下载模板");
        template.Click += async (_, _) =>
        {
            var dialog = new SaveFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", FileName = "排课需求导入模板.xlsx", AddExtension = true };
            if (dialog.ShowDialog(this) != true) return;
            await RunAsync(async () =>
            {
                await File.WriteAllBytesAsync(dialog.FileName, await api.DownloadDemandTemplateAsync());
                status.Text = "已保存导入模板。";
            });
        };

        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = true };
        grid.Columns.Add(Column("工作表", nameof(ExcelDemandRow.Worksheet), 130));
        grid.Columns.Add(Column("行号", nameof(ExcelDemandRow.Row), 58));
        grid.Columns.Add(Column("学生编号", nameof(ExcelDemandRow.StudentNumber), 116));
        grid.Columns.Add(Column("科目", nameof(ExcelDemandRow.Subject), 95));
        grid.Columns.Add(Column("检查结果", nameof(ExcelDemandRow.Result), new DataGridLength(1, DataGridLengthUnitType.Star)));

        var open = MakeButton("选择 Excel 并预览");
        open.Click += async (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            grid.ItemsSource = null;
            workbook = null;
            save.IsEnabled = false;
            await RunAsync(async () =>
            {
                var preview = await api.PreviewDemandFileAsync(dialog.FileName);
                workbook = preview;
                grid.ItemsSource = preview.Rows;
                var valid = preview.Rows.Count(r => r.IsValid);
                save.IsEnabled = valid > 0;
                status.Text = $"预览 {preview.Rows.Count} 行，可保存 {valid} 行，需修正 {preview.Rows.Count - valid} 行。";
            });
        };

        save.Content = "保存通过的行";
        save.Style = (Style)FindResource("Primary");
        save.Click += async (_, _) =>
        {
            var valid = workbook?.Rows.Where(row => row.IsValid).Select(row => row.Input!).ToArray() ?? [];
            if (valid.Length == 0 || MessageBox.Show(this, $"确定新增 {valid.Length} 条排课需求？",
                "确认导入", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            await RunAsync(async () =>
            {
                await api.SaveDemandImportAsync(valid);
                Changed = true;
                DialogResult = true;
            });
        };
        toolbar.Children.Add(template);
        toolbar.Children.Add(open);
        toolbar.Children.Add(save);
        layout.Children.Add(grid);
    }

    private void BuildMessagePanel()
    {
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var source = new DockPanel();
        var actions = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        source.Children.Add(actions);
        var original = new TextBox
        {
            MaxLength = 5000,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(9)
        };
        System.Windows.Automation.AutomationProperties.SetName(original, "群消息");
        source.Children.Add(original);
        columns.Children.Add(source);

        var review = new DockPanel();
        Grid.SetColumn(review, 2);
        columns.Children.Add(review);
        save.Content = "核对并保存";
        save.Style = (Style)FindResource("Primary");
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 12, 0, 0);
        DockPanel.SetDock(save, Dock.Bottom);
        review.Children.Add(save);
        var interpreted = new TextBlock
        {
            Text = "整理结果会显示在这里。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12)
        };
        review.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = interpreted
        });

        var external = new CheckBox { Content = "允许发送已脱敏的文字给 OpenAI", Margin = new Thickness(0, 0, 0, 9) };
        actions.Children.Add(external);
        var extract = MakeButton("整理消息");
        actions.Children.Add(extract);
        original.TextChanged += (_, _) =>
        {
            suggestion = null;
            save.IsEnabled = false;
            interpreted.Text = "整理结果会显示在这里。";
            status.Text = "";
        };
        extract.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(original.Text))
            {
                status.Text = "请先粘贴一条群消息。";
                return;
            }
            await RunAsync(async () =>
            {
                var draft = await api.PreviewDemandMessageAsync(original.Text, external.IsChecked == true);
                suggestion = draft;
                interpreted.Text = Describe(draft);
                save.IsEnabled = true;
            });
        };
        save.Click += async (_, _) =>
        {
            if (suggestion is not { } draft) return;
            await RunAsync(() => ReviewAsync(draft));
        };
        layout.Children.Add(columns);
    }

    private async Task ReviewAsync(DemandMessageSuggestion draft)
    {
        var students = (await api.StudentsAsync()).Where(s => s.IsSchedulable)
            .Select(s => new IntakePerson(s.Id, s.StudentNumber, s.Name)).ToArray();
        var teachers = (await api.TeachersAsync()).Where(t => t.IsSchedulable)
            .Select(t => new IntakePerson(t.Id, t.TeacherNumber, t.Name)).ToArray();
        var studentChoices = draft.Students.Where(s => students.Any(p => p.Id == s.Id)).Concat(students).DistinctBy(s => s.Id).ToArray();
        var teacherChoices = new[] { new IntakePerson(0, "", "不限教师") }
            .Concat(draft.Teachers.Where(t => teachers.Any(p => p.Id == t.Id))).Concat(teachers).DistinctBy(t => t.Id).ToArray();
        var bestStudent = draft.Students.Count == 1 ? Array.FindIndex(studentChoices, s => s.Id == draft.Students[0].Id) : -1;
        var bestTeacher = draft.Teachers.Count == 1 ? Array.FindIndex(teacherChoices, t => t.Id == draft.Teachers[0].Id)
            : draft.TeacherClue is null ? 0 : -1;

        var dialog = new FormDialog(this, "核对排课需求");
        if (draft.UnresolvedRestrictions.Count > 0)
        {
            var restrictions = dialog.TextField("原消息待核对", string.Join(Environment.NewLine, draft.UnresolvedRestrictions), 3000, multiline: true);
            restrictions.IsReadOnly = true;
        }
        var student = dialog.Choice("学生（按编号核对）", studentChoices, nameof(IntakePerson.Label), bestStudent);
        var teacher = dialog.Choice("指定老师（可不限）", teacherChoices, nameof(IntakePerson.Label), bestTeacher);
        var subject = dialog.TextField("科目", draft.Subject ?? "", 80);
        var start = dialog.TextField("开始日期 yyyy-MM-dd", draft.StartDate?.ToString("yyyy-MM-dd") ?? "");
        var end = dialog.TextField("结束日期 yyyy-MM-dd", draft.EndDate?.ToString("yyyy-MM-dd") ?? "");
        var count = dialog.TextField("每周节数", draft.LessonsPerWeek?.ToString(CultureInfo.InvariantCulture) ?? "");
        var duration = dialog.TextField("每节分钟数", draft.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "");
        var days = dialog.TextField("不可上课星期", IntakeValues.ShowDays(draft.ExcludedDays));
        var earliest = dialog.TextField("最早开始 HH:mm", draft.Earliest?.ToString("HH:mm") ?? "");
        var latest = dialog.TextField("最晚结束 HH:mm", draft.Latest?.ToString("HH:mm") ?? "");
        var preferred = dialog.Choice("下午优先", new[] { "否", "是" }, "", draft.PreferAfternoon ? 1 : 0);
        var location = dialog.TextField("地点", "待定", 120);
        var notes = dialog.TextField("排课备注（可选）", "", 500, multiline: true);

        SchedulingRequestInput? input = null;
        dialog.Validate = () =>
        {
            var studentId = (student.SelectedItem as IntakePerson)?.Id ?? throw new InvalidOperationException("请选择学生。");
            var teacherId = (teacher.SelectedItem as IntakePerson)?.Id ?? throw new InvalidOperationException("请选择指定老师或不限教师。");
            if (!IntakeValues.TryDate(start.Text, out var first) || !IntakeValues.TryDate(end.Text, out var last) || first > last)
                throw new InvalidOperationException("请选择有效的起止日期。");
            if (!int.TryParse(count.Text, out var weekly) || weekly is < 1 or > 14 || !int.TryParse(duration.Text, out var minutes) || minutes is < 15 or > 480)
                throw new InvalidOperationException("每周节数须为 1 至 14，时长须为 15 至 480 分钟。");
            if (!IntakeValues.TryDays(days.Text, out var excluded))
                throw new InvalidOperationException("星期格式示例为 周三、周五。");
            if (!IntakeValues.TryOptionalTime(earliest.Text, out var from) || !IntakeValues.TryOptionalTime(latest.Text, out var to) || from >= to)
                throw new InvalidOperationException("请检查最早开始和最晚结束时间。");
            input = new SchedulingRequestInput(studentId, FormDialog.Required(subject, "科目"), first, last, weekly,
                minutes, teacherId == 0 ? null : teacherId, location.Text.Trim(), notes.Text.Trim(), excluded, from, to,
                preferred.SelectedIndex == 1);
        };
        if (dialog.ShowDialog() != true || input is null) return;
        await api.SaveReviewedDemandAsync(input);
        Changed = true;
        DialogResult = true;
    }

    private static string Describe(DemandMessageSuggestion draft)
    {
        var missing = draft.MissingFields.Count == 0 ? "无" : string.Join("、", draft.MissingFields);
        var choices = draft.Students.Count == 0 ? "请从档案选择学生" : string.Join("、", draft.Students.Select(s => s.Label));
        var days = draft.ExcludedDays.Length == 0 ? "未提取" : IntakeValues.ShowDays(draft.ExcludedDays);
        var time = $"{draft.Earliest?.ToString("HH:mm") ?? "—"} 至 {draft.Latest?.ToString("HH:mm") ?? "—"}";
        var source = draft.UsedOpenAi ? "OpenAI 草稿" : "本地演示草稿";
        var summary = new List<string>
        {
            source, $"学生线索  {draft.StudentClue ?? "待补"}",
            $"学生候选  {choices}", $"科目  {draft.Subject ?? "待补"}",
            $"日期  {draft.StartDate?.ToString("yyyy-MM-dd") ?? "待补"} 至 {draft.EndDate?.ToString("yyyy-MM-dd") ?? "待补"}",
            $"每周节数  {draft.LessonsPerWeek?.ToString() ?? "待补"}",
            $"每节分钟数  {draft.Minutes?.ToString() ?? "待补"}", $"老师线索  {draft.TeacherClue ?? "未提取"}",
            $"不可上课  {days}", $"每日时间  {time}",
            $"下午优先  {(draft.PreferAfternoon ? "是" : "否")}", $"待补字段  {missing}"
        };
        if (draft.UnresolvedRestrictions.Count > 0) summary.Add($"待核对限制  {string.Join("；", draft.UnresolvedRestrictions)}");
        return string.Join(Environment.NewLine, summary);
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        layout.IsEnabled = false;
        status.Text = "正在处理…";
        try
        {
            await work();
            if (status.Text == "正在处理…") status.Text = "";
        }
        catch (ApiFailure ex) { status.Text = ex.Message; }
        catch (HttpRequestException) { status.Text = "无法连接服务，请检查 API 是否运行。"; }
        catch (OperationCanceledException) { status.Text = "请求超时，请重试。"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { status.Text = ex.Message; }
        finally
        {
            busy = false;
            layout.IsEnabled = true;
        }
    }

    private void AddDock(UIElement child, Dock dock)
    {
        DockPanel.SetDock(child, dock);
        layout.Children.Add(child);
    }

    private static Button MakeButton(string title) => new() { Content = title, HorizontalAlignment = HorizontalAlignment.Left };

    private static DataGridTextColumn Column(string label, string property, DataGridLength width) =>
        new() { Header = label, Binding = new Binding(property), Width = width };
}
