using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LessonRelay.Contracts;
using LessonRelay.Wpf;

internal static partial class Program
{
    private static async Task VerifyWorkspaceAsync(MainWindow window)
    {
        var baseline = Environment.GetEnvironmentVariable("LESSON_RELAY_DESKTOP_BASELINE") == "1";
        var api = typeof(MainWindow).GetField("api", Private)!.GetValue(window)!;
        typeof(MainWindow).GetMethod("SignOut", Private)!.Invoke(window, null);
        if (!baseline) await CaptureAsync(window, "login", 96);
        var staff = await (Task<LoginResponse>)api.GetType().GetMethod("SignInAsync")!.Invoke(api, ["ielts-staff", Password])!;
        await Run(window, "EnterWorkspaceAsync", staff);
        using var http = new HttpClient { BaseAddress = new Uri(Environment.GetEnvironmentVariable("LESSON_RELAY_API_URL")!) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staff.AccessToken);
        foreach (var number in new[] { 1, 2, 10, 11 })
            await PostAsync<StudentDto>("api/students", new StudentRequest("排序验收同名", "", $"UX-S-{number}", StudentStudyStatus.Enrolled));
        var baselineNumbers = new[] { "UX-S-1", "UX-S-10", "UX-S-11", "UX-S-2", "UX-S-3" };
        var sortedNumbers = new[] { "UX-S-1", "UX-S-2", "UX-S-3", "UX-S-10", "UX-S-11" };

        if (baseline)
        {
            var modalTask = WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) == 2, "旧版档案未打开第二个窗口。");
            var closeTask = CloseOldCatalogAsync();
            Click(Control<Button>(window, "CatalogNav"));
            await closeTask;
            await modalTask;
            var oldRows = await http.GetFromJsonAsync<List<StudentDto>>("api/students?search=UX-S-");
            Check(oldRows!.Select(r => r.StudentNumber).SequenceEqual(baselineNumbers), "旧版基线编号顺序与预期不符。");
            var (baselineLesson, baselineDay) = await PrepareRescheduleFixtureAsync();
            await Run(window, "OpenLessonByIdAsync", baselineLesson.LessonId);
            var comparisonTask = VerifyOldRescheduleAsync(baselineDay);
            Click(Control<WrapPanel>(window, "LessonActions").Children.OfType<Button>().Single(b => Equals(b.Content, "申请调课")));
            await comparisonTask;
            await WaitUntilAsync(() => Control<TextBlock>(window, "WorkspaceStatus").Text.Contains("调课已申请"), "旧版调课未送出。");
            Console.WriteLine("V1.0 同组数据：1、10、11、2、3；档案窗口数 2；新增清空筛选；改期原文弹层时窗口数 3。");
            return;
        }

        Click(Control<Button>(window, "CatalogNav"));
        var catalogPage = Control<ContentControl>(window, "CatalogPage");
        await WaitUntilAsync(() => catalogPage.Content is FrameworkElement c && Control<Grid>(c, "Workspace").IsEnabled &&
            Control<DataGrid>(c, "PeopleGrid").Items.Count > 0, "档案未加载。");
        var catalog = (FrameworkElement)catalogPage.Content;
        var search = Control<TextBox>(catalog, "SearchField");
        var people = Control<DataGrid>(catalog, "PeopleGrid");
        search.Text = "UX-S-";
        await Run(catalog, "ReloadPeopleAsync", new object?[] { null });
        Check(people.Items.Count == 4, "学生编号搜索没有返回四个基线档案。");

        // Use the actual WPF editor. A duplicate response must keep the entered value, then allow correction.
        var entryTask = FillStudentDialogAsync("UX-S-2", "UX-S-3", expectDuplicate: true);
        Click(Control<Button>(catalog, "AddStudentButton"));
        await entryTask;
        await WaitUntilAsync(() => people.Items.Count == 5 && people.SelectedItem is not null, "新增记录没有出现在原筛选并定位。");
        Check(people.Items.Cast<object>().Select(Number).SequenceEqual(sortedNumbers), "WPF 默认编号顺序须为 1、2、3、10、11。");
        Check(Number(people.SelectedItem) == "UX-S-3" && search.Text == "UX-S-", "新增后未定位第 3 条或搜索词丢失。");
        await WaitUntilAsync(() => Control<Grid>(catalog, "Workspace").IsEnabled, "新增学生刷新尚未结束。");
        await CaptureAsync(window, "students", 96);

        var row = people.SelectedItem;
        var closed = Control<Button>(catalog, "ClosePersonButton");
        await WaitUntilAsync(() => closed.IsVisible, "新增学生详情未加载。");
        people.Items.SortDescriptions.Add(new SortDescription("NumberOrder", ListSortDirection.Descending));
        Click(closed);
        Check(people.SelectedItem == row && search.Text == "UX-S-" &&
            people.Items.SortDescriptions.Single().Direction == ListSortDirection.Descending, "关闭详情后列表状态丢失。");
        await WaitUntilAsync(() => Control<Grid>(catalog, "Workspace").IsEnabled, "档案排序尚未结束。");
        var hiddenTask = FillStudentDialogAsync("ZZ-HIDDEN-4", null, expectDuplicate: false, name: "另一名同学");
        Click(Control<Button>(catalog, "AddStudentButton"));
        await hiddenTask;
        var reveal = Control<Button>(catalog, "RevealStudent");
        await WaitUntilAsync(() => reveal.IsVisible && reveal.IsEnabled && Control<Grid>(catalog, "Workspace").IsEnabled, "新增后没有提示它被当前筛选隐藏。");
        Check(Control<TextBlock>(catalog, "StatusText").Text == "已添加，当前筛选未显示" &&
            search.Text == "UX-S-", "隐藏提示或原搜索不正确。");
        Click(reveal);
        try
        {
            await WaitUntilAsync(() => people.SelectedItem is { } selected && Number(selected) == "ZZ-HIDDEN-4", "查看新学生未定位。");
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException($"{ex.Message} 搜索 {search.Text}，行数 {people.Items.Count}，状态 {Control<TextBlock>(catalog, "StatusText").Text}。", ex);
        }

        for (var i = 1; i <= 20; i++)
            await PostAsync<StudentDto>("api/students", new StudentRequest("滚动保留验收", "", $"UX-LONG-{i}", StudentStudyStatus.Enrolled));
        search.Text = "UX-LONG-";
        await Run(catalog, "ReloadPeopleAsync", new object?[] { null });
        var last = people.Items[people.Items.Count - 1];
        people.ScrollIntoView(last);
        people.SelectedItem = last;
        await WaitUntilAsync(() => closed.IsVisible && Control<Grid>(catalog, "Workspace").IsEnabled, "滚动样本详情未加载。");
        window.UpdateLayout();
        var scroller = VisualDescendants(people).OfType<ScrollViewer>().First();
        await WaitUntilAsync(() => scroller.VerticalOffset > 0, "滚动样本未离开列表顶部。");
        var beforeClose = scroller.VerticalOffset;
        Click(closed);
        await Task.Delay(170);
        Check(Math.Abs(scroller.VerticalOffset - beforeClose) <= 1 &&
            people.SelectedItem == last && search.Text == "UX-LONG-", "学生详情关闭后未保留滚动和选中项。");

        foreach (var nav in new[] { "LessonNav", "ReportNav", "CatalogNav", "LessonNav" })
        {
            Click(Control<Button>(window, nav));
            await WaitMainAsync(window);
            Check(Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) == 1, $"导航 {nav} 打开了额外窗口。");
        }

        var searchField = Control<TextBox>(window, "StudentSearch");
        searchField.Text = "IELTS-S01";
        searchField.Select(0, 0);
        ApplicationCommands.Find.Execute(null, window);
        Check(searchField.SelectionLength == searchField.Text.Length &&
            window.InputBindings.OfType<KeyBinding>().Any(b => b.Key == Key.F && b.Modifiers == ModifierKeys.Control),
            "周课表 Ctrl+F 命令没有定位搜索框。");
        var teacherSelector = Control<ComboBox>(window, "ScheduleTeacherFilter");
        var automation = new ComboBoxAutomationPeer(teacherSelector);
        var expand = (IExpandCollapseProvider)automation.GetPattern(PatternInterface.ExpandCollapse);
        expand.Expand();
        await WaitUntilAsync(() => teacherSelector.IsDropDownOpen &&
            teacherSelector.Template.FindName("PART_Popup", teacherSelector) is System.Windows.Controls.Primitives.Popup { IsOpen: true },
            "统一样式后的筛选下拉框无法打开。");
        expand.Collapse();
        searchField.Text = "无匹配样例-不存在";
        await Run(window, "ReloadLessonsAsync", new object?[] { null });
        Check(Control<TextBlock>(window, "ScheduleEmpty").IsVisible &&
            Control<TextBlock>(window, "ScheduleEmpty").Text.Contains("没有找到符合"), "课表缺少筛选未匹配提示。");
        searchField.Clear();
        var (lesson, nextDay) = await PrepareRescheduleFixtureAsync();
        var week = lesson.Start.Date.AddDays(-(((int)lesson.Start.DayOfWeek + 6) % 7));
        Control<TextBox>(window, "WeekField").Text = week.ToString("yyyy-MM-dd");
        await Run(window, "ReloadLessonsAsync", new object?[] { null });
        await CaptureAsync(window, "weekly-schedule", 96);
        await Run(window, "OpenLessonByIdAsync", lesson.LessonId);
        var lessonActions = Control<WrapPanel>(window, "LessonActions");
        Click(lessonActions.Children.OfType<Button>().Single(b => Equals(b.Content, "申请调课")));
        await WaitMainAsync(window);
        var formHost = Control<ContentControl>(window, "RescheduleForm");
        await WaitUntilAsync(() => formHost.Content is FrameworkElement { IsVisible: true }, $"改单未在右栏展开。{Control<TextBlock>(window, "WorkspaceStatus").Text}");
        var editor = (FrameworkElement)formHost.Content;
        Check(Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) == 1, "调课申请打开了额外窗口。");
        var inputs = Descendants(editor).OfType<TextBox>().ToArray();
        Check(inputs.Length == 11, "改期可编辑字段缺失。");
        Check(Descendants(editor).OfType<TextBlock>().Any(t => t.Text.Contains("时间已调整")), "缺少原安排与拟改字段的差异提示。");
        await CaptureAsync(window, "reschedule", 96);
        var assist = Descendants(editor).OfType<Expander>().Single();
        assist.IsExpanded = true;
        inputs[3].Text = "周日下午可以，最好三点以后";
        var extract = Descendants(assist).OfType<Button>().Single(b => Equals(b.Content, "从消息提取时间"));
        Click(extract);
        var review = Descendants(assist).OfType<CheckBox>().Last();
        await WaitUntilAsync(() => Descendants(assist).OfType<TextBlock>().Any(t => t.Text.Contains("请补充并确认具体日期")), "模糊日期未就地提示。");
        ScrollToAssist(window, assist);
        await CaptureAsync(window, "reschedule-assist", 96);
        var save = Descendants(editor).OfType<Button>().Single(b => Equals(b.Content, "发送申请"));
        var fixedPosition = save.TransformToAncestor(editor).Transform(new Point(0, 0)).Y;
        inputs[2].Text = "同一组演示数据，教务核对后调整";
        Click(save);
        await WaitUntilAsync(() => Descendants(editor).OfType<TextBlock>().Any(t => t.Text.Contains("日期有歧义")), "未核对日期依然能提交。");
        Check(inputs[2].Text == "同一组演示数据，教务核对后调整", "失败丢失了已填写的原因。");
        await CaptureAsync(window, "reschedule-save-error", 96);
        var editorScroll = VisualDescendants(editor).OfType<ScrollViewer>().First();
        editorScroll.ScrollToEnd();
        await Task.Delay(160);
        Check(editorScroll.VerticalOffset > 0 && save.IsVisible &&
            Math.Abs(save.TransformToAncestor(editor).Transform(new Point(0, 0)).Y - fixedPosition) <= 2,
            "改期滚动后发送按钮位置发生变化。");
        inputs[4].Text = inputs[5].Text = nextDay.ToString("yyyy-MM-dd");
        review.IsChecked = true;
        Click(Descendants(assist).OfType<Button>().Single(b => Equals(b.Content, "查找可行时段")));
        var candidate = Descendants(assist).OfType<ComboBox>().Single();
        await WaitUntilAsync(() => candidate.Items.Count is > 0 and <= 3, "可行时段未返回最多三个候选。");
        candidate.SelectedIndex = 0;
        window.Width = 900;
        window.Height = 620;
        window.UpdateLayout();
        Check(Control<ColumnDefinition>(window, "RailColumn").ActualWidth <= 72 &&
            Control<Border>(window, "WeekToolbar").Visibility == Visibility.Collapsed &&
            Control<Border>(window, "LessonListPane").Visibility == Visibility.Hidden &&
            Control<Border>(window, "LessonDetailPane").ActualWidth >= 550, "窄屏详情没有使用可用内容宽度。");
        ScrollToAssist(window, assist);
        await CaptureAsync(window, "reschedule-125-small", 120);
        Click(save);
        await WaitUntilAsync(() => Control<ContentControl>(window, "RescheduleForm").Content is null &&
            Control<TextBlock>(window, "WorkspaceStatus").Text.Contains("调课已申请"), "申请未成功进入原审批流程。");
        var pending = await http.GetFromJsonAsync<LessonDetailDto>($"api/lessons/{lesson.LessonId}");
        Check(pending?.Reschedules.Single().Status == RescheduleStatus.Pending, "API 未保存改期申请历史。");

        typeof(MainWindow).GetMethod("SignOut", Private)!.Invoke(window, null);
        var instructor = await (Task<LoginResponse>)api.GetType().GetMethod("SignInAsync")!.Invoke(api, ["ielts-teacher", Password])!;
        await Run(window, "EnterWorkspaceAsync", instructor);
        Check(Control<TextBlock>(window, "NextLessonInfo").Text.Length > 0 && Control<Button>(window, "NextLessonButton").IsVisible, "教师首页未显示真实下一节课。");
        Check(Control<Button>(window, "ChangesLink").Content.ToString()!.Contains("1"), "教师首页待处理改期计数不正确。");
        window.Width = 1240;
        window.Height = 820;
        await CaptureAsync(window, "teacher-workbench", 96);

        Click(Control<Button>(window, "FeedbackNav"));
        await WaitMainAsync(window);
        Control<ComboBox>(window, "FeedbackStage").SelectedIndex = 2;
        await WaitMainAsync(window);
        var sentFeedback = Control<DataGrid>(window, "FeedbackGrid");
        Check(sentFeedback.Items.Count > 0 && !Control<Button>(window, "FeedbackDeliver").IsVisible,
            "已登记发放列表不正确，或仍可重复登记。");

        foreach (var nav in new[] { "TemplateNav", "AccountNav", "ReportNav" })
        {
            Click(Control<Button>(window, nav));
            await WaitMainAsync(window);
            Check(Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) == 1, $"导航 {nav} 打开了额外窗口。");
        }
        Control<TextBox>(window, "ReportLessonSearch").Text = lesson.LessonId.ToString();
        await Run(window, "OpenLessonByIdAsync", lesson.LessonId);
        Check(Equals(Control<Button>(window, "ReturnScheduleButton").Content, "返回月报"), "月报回查缺少明确返回路径。");
        await Run(window, "RestoreScheduleAsync");
        Check(Control<Border>(window, "ReportPage").IsVisible &&
            Control<TextBox>(window, "ReportLessonSearch").Text == lesson.LessonId.ToString(), "回到月报后筛选丢失。");
        typeof(MainWindow).GetMethod("SignOut", Private)!.Invoke(window, null);
        var systemAdmin = await (Task<LoginResponse>)api.GetType().GetMethod("SignInAsync")!.Invoke(api, ["sysadmin", "RelayAdmin!26"])!;
        await Run(window, "EnterWorkspaceAsync", systemAdmin);
        var peopleCapture = VerifyPeopleDialogAsync(window);
        Click(Control<Button>(window, "PeopleNav"));
        await peopleCapture;
        Console.WriteLine("V1.2 原生 WPF：图标导航、筛选下拉、空态、学生定位、改期差异、固定提交区、人员表格、反馈和月报回查通过。");

        async Task<(LessonDto Lesson, DateOnly NextDay)> PrepareRescheduleFixtureAsync()
        {
            var teachers = await http.GetFromJsonAsync<List<TeacherDto>>("api/teachers");
            var teacher = teachers!.Single(t => t.TeacherNumber == "IELTS-T01");
            var students = await http.GetFromJsonAsync<List<StudentDto>>("api/students?search=IELTS-S01");
            var student = students!.Single();
            var now = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Asia/Shanghai").Date;
            var originalDay = DateOnly.FromDateTime(now.AddDays(10));
            var nextDay = originalDay.AddDays(7 - (int)originalDay.DayOfWeek);
            foreach (var day in new[] { originalDay, nextDay })
            {
                await PostAsync<object>($"api/students/{student.Id}/availability", new AvailabilityRequest(day, new(13, 0), new(19, 0)));
                await PostAsync<object>($"api/teachers/{teacher.Id}/availability", new AvailabilityRequest(day, new(13, 0), new(19, 0)));
            }
            var lesson = await PostAsync<LessonDto>("api/lessons", new CreateLessonRequest(student.Id, teacher.Id, "雅思阅读",
                originalDay.ToDateTime(new(13, 0)), originalDay.ToDateTime(new(14, 0)), "教室 B", ""));
            return (lesson, nextDay);
        }

        async Task<T> PostAsync<T>(string uri, object data)
        {
            using var response = await http.PostAsJsonAsync(uri, data);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{uri} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }

        async Task CloseOldCatalogAsync()
        {
            await WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Any(w => w != window && w.IsVisible), "旧版学生窗口未出现。");
            var dialog = Application.Current.Windows.OfType<Window>().Single(w => w != window && w.IsVisible);
            var peopleGrid = Control<DataGrid>(dialog, "PeopleGrid");
            await WaitUntilAsync(() => peopleGrid.Items.Count > 0 && Control<Grid>(dialog, "Workspace").IsEnabled, "旧版档案未加载。");
            var field = Control<TextBox>(dialog, "SearchField");
            field.Text = "UX-S-";
            await Run(dialog, "ReloadPeopleAsync", new object?[] { null });
            var entry = FillStudentDialogAsync("UX-S-3", null, expectDuplicate: false);
            Click(Control<Button>(dialog, "AddStudentButton"));
            await entry;
            await WaitUntilAsync(() => peopleGrid.SelectedItem is { } row && Number(row) == "UX-S-3", "旧版未选中新建学生。");
            Check(field.Text.Length == 0, "旧版新增后清空筛选的基线有变化。");
            await CaptureAsync(dialog, "baseline-students", 96);
            dialog.Close();
        }
    }

    private static async Task VerifyPeopleDialogAsync(MainWindow owner)
    {
        await Task.Yield();
        await WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Any(w => w != owner && w.IsVisible && w.Title == "人员管理"),
            "人员管理页面未打开。");
        var dialog = Application.Current.Windows.OfType<Window>().Single(w => w != owner && w.IsVisible && w.Title == "人员管理");
        try
        {
            await WaitUntilAsync(() => Descendants(dialog).OfType<DataGrid>().Any(grid => grid.Items.Count > 0), "人员表格未加载。");
            Check(Descendants(dialog).OfType<Button>().Any(button => Equals(button.Content, "新增人员") && button.IsVisible),
                "人员管理缺少顶部新增入口。");
            await CaptureAsync(dialog, "people", 96);
        }
        finally { dialog.Close(); }
    }

    private static async Task VerifyOldRescheduleAsync(DateOnly nextDay)
    {
        var proposal = await DialogAsync("申请调课");
        var extractTask = FillExtractionAsync();
        Click(Action(proposal, "从群消息提取"));
        await extractTask;
        await WaitUntilAsync(() => Descendants(proposal).OfType<TextBox>().First().Text.StartsWith(nextDay.ToString("yyyy-MM-dd")), "旧版未采用候选。");
        Descendants(proposal).OfType<TextBox>().Last().Text = "同一组演示数据，教务核对后调整";
        Click(Action(proposal, "发送申请"));

        async Task FillExtractionAsync()
        {
            var extraction = await DialogAsync("从群消息提取改期条件");
            Check(Application.Current.Windows.OfType<Window>().Count(w => w.IsVisible) == 3, "旧版原文提取窗口数量不符。");
            var fields = Descendants(extraction).OfType<TextBox>().ToArray();
            fields[0].Text = "周日下午可以，最好三点以后";
            Click(Action(extraction, "提取条件"));
            await WaitUntilAsync(() => fields[1].Text.Contains("待确认"), "旧版未给出日期歧义。");
            fields[2].Text = fields[3].Text = nextDay.ToString("yyyy-MM-dd");
            var pickerTask = ChooseTimeAsync();
            Click(Action(extraction, "按核对条件查找"));
            await pickerTask;
        }

        async Task ChooseTimeAsync()
        {
            var picker = await DialogAsync("可行时段（北京时间）");
            Click(Action(picker, "采用到申请表"));
        }

        static Button Action(Window dialog, string title) =>
            Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, title));

        static async Task<Window> DialogAsync(string title)
        {
            await Task.Yield();
            await WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible && w.Title == title),
                $"旧版未打开 {title}。");
            return Application.Current.Windows.OfType<Window>().Single(w => w.IsVisible && w.Title == title);
        }
    }

    private static async Task FillStudentDialogAsync(string number, string? correction, bool expectDuplicate, string name = "排序验收同名")
    {
        await Task.Yield();
        await WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible && w.Title == "新增学生"), "新增学生表单未打开。");
        var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.IsVisible && w.Title == "新增学生");
        var fields = Descendants(dialog).OfType<TextBox>().ToArray();
        fields[0].Text = number;
        fields[1].Text = name;
        var save = Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, "保存"));
        Click(save);
        if (!expectDuplicate) return;
        await WaitUntilAsync(() => Descendants(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("编号已使用")), "重复编号错误未显示在原表单。");
        Check(dialog.IsVisible && fields[0].Text == number && fields[1].Text == name, "保存失败时表单值丢失。");
        fields[0].Text = correction!;
        Click(save);
    }

    private static async Task VerifyRecoveryAsync(MainWindow window, string signal)
    {
        var retry = Control<Button>(window, "ServiceRetry");
        var state = Control<TextBlock>(window, "ServiceState");
        await WaitUntilAsync(() => retry.IsVisible && state.Text == "暂时无法连接教务服务", "断开时缺少提示和重试。");
        await CaptureAsync(window, "login-offline", 96);
        File.WriteAllText(signal, "offline UI visible");
        await WaitUntilAsync(() => File.Exists(signal + ".online"), "测试服务未恢复。", 25000);
        Click(retry);
        await WaitUntilAsync(() => !retry.IsVisible && state.Text == "", "重试后登录页未恢复。");
        Control<TextBox>(window, "UsernameBox").Text = "sysadmin";
        Control<PasswordBox>(window, "PasswordField").Password = "RelayAdmin!26";
        Click(Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "登录")));
        await WaitUntilAsync(() => Control<Grid>(window, "WorkspaceView").IsVisible, "无需重启的登录没有成功。");
        Check(Application.Current.MainWindow == window, "重试创建了另一主窗口。");
        Console.WriteLine("断线提示、重试、同窗口恢复登录通过。");
    }

    private static string Number(object row) => (string)row.GetType().GetProperty("Number")!.GetValue(row)!;
    private static T Control<T>(FrameworkElement root, string name) where T : class => (T)root.FindName(name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static Task Run(FrameworkElement target, string method, params object?[] args)
    {
        var runner = target.GetType().GetMethod("RunAsync", Private)!;
        return (Task)runner.Invoke(target, [new Func<Task>(() => (Task)target.GetType().GetMethod(method, Private)!.Invoke(target, args)!)])!;
    }

    private static Task WaitMainAsync(MainWindow window) => WaitUntilAsync(
        () => Control<Grid>(window, "WorkspaceView").IsEnabled, "页面加载未完成。");

    private static async Task WaitUntilAsync(Func<bool> condition, string error, int milliseconds = 6500)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            Check(Environment.TickCount64 < deadline, error);
            await Task.Delay(30);
        }
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in VisualDescendants(child)) yield return descendant;
        }
    }

    private static void ScrollToAssist(MainWindow window, Expander assist)
    {
        window.UpdateLayout();
        var form = (FrameworkElement)Control<ContentControl>(window, "RescheduleForm").Content;
        var scroll = VisualDescendants(form).OfType<ScrollViewer>().First();
        var fromTop = assist.TransformToAncestor(scroll).Transform(new Point(0, 0)).Y;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + fromTop - 10);
    }

    private static async Task CaptureAsync(Window window, string name, int dpi)
    {
        var folder = Environment.GetEnvironmentVariable("LESSON_RELAY_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(folder)) return;
        await Task.Delay(170);
        window.UpdateLayout();
        if (window.Content is not FrameworkElement content) return;
        var size = content.RenderSize;
        var nativeDpi = VisualTreeHelper.GetDpi(content);
        if (dpi == 120 && Math.Abs(nativeDpi.PixelsPerInchX - dpi) > 0.1)
        {
            var scope = NameScope.GetNameScope(content);
            var windowScope = NameScope.GetNameScope(window);
            window.Content = null;
            window.UpdateLayout();
            try
            {
                // Exercise WPF measurement and arrangement at 125%, without changing Windows display preferences.
                NameScope.SetNameScope(content, windowScope);
                VisualTreeHelper.SetRootDpi(content, new DpiScale(1.25, 1.25));
                content.Measure(size);
                content.Arrange(new Rect(size));
                content.UpdateLayout();
                Check(Math.Abs(VisualTreeHelper.GetDpi(content).PixelsPerInchX - dpi) < 0.1,
                    "WPF visual root did not use 120 DPI.");
                Render();
            }
            finally
            {
                NameScope.SetNameScope(content, scope);
                VisualTreeHelper.SetRootDpi(content, nativeDpi);
                window.Content = content;
                window.UpdateLayout();
            }
        }
        else Render();

        void Render()
        {
            var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96),
                (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(window.Background, null, new Rect(size));
                drawing.DrawRectangle(new VisualBrush(content)
                {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size)
                }, null, new Rect(size));
            }
            image.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            Directory.CreateDirectory(folder);
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            encoder.Save(file);
        }
    }
}
