using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class MainWindow
{
    private ScheduleReturnState? scheduleReturn;
    private Page? lessonOrigin;

    private void ApplyRoleUi()
    {
        var teacher = session?.Role == Roles.Teacher;
        PeopleNav.Visibility = VisibleWhen(IsSystemAdmin);
        WorkbenchNav.Visibility = AccountNav.Visibility = TemplateNav.Visibility = FeedbackNav.Visibility = VisibleWhen(teacher);
        CatalogNav.Visibility = LessonNav.Visibility = ReportNav.Visibility = VisibleWhen(!IsSystemAdmin);
        SchedulingNav.Visibility = VisibleWhen(IsAdmin);
        CatalogNav.Content = IsAdmin ? "学生与教学档案" : "我的教学档案";
        ReportNav.Content = IsAdmin ? "授课月报" : "我的月报";
        ReportNeedsCheck.Visibility = VisibleWhen(teacher);
        ScheduleTeacherPanel.Visibility = TeacherFilterPanel.Visibility = VisibleWhen(IsAdmin);
    }

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
    private static DateOnly WeekOf(DateTime date) => DateOnly.FromDateTime(date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7)));

    private void InitializeScheduleFilters()
    {
        ScheduleStateFilter.ItemsSource = new[]
        {
            new StateChoice("全部状态", null), new StateChoice("待确认", ScheduleFilter.AwaitingConfirmation),
            new StateChoice("已确认", ScheduleFilter.Confirmed), new StateChoice("请假待处理", ScheduleFilter.LeavePending),
            new StateChoice("调课待审", ScheduleFilter.ReschedulePending), new StateChoice("已取消", ScheduleFilter.Cancelled),
            new StateChoice("可用时段不一致", ScheduleFilter.AvailabilityMismatch)
        };
        ResetScheduleFilters();
    }

    private void ResetScheduleFilters()
    {
        WeekField.Text = Display.Day(WeekOf(SchoolNow));
        SubjectSearch.Clear();
        StudentSearch.Clear();
        ScheduleStateFilter.SelectedIndex = 0;
        if (ScheduleTeacherFilter.HasItems) ScheduleTeacherFilter.SelectedIndex = 0;
    }

    private DateOnly ReadWeek()
    {
        if (!DateOnly.TryParseExact(WeekField.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || start.Year is < 2000 or > 9998)
            throw new InvalidOperationException("周起始日期格式应为 yyyy-MM-dd。");
        return WeekOf(start.ToDateTime(TimeOnly.MinValue));
    }

    private ScheduleSearch ReadScheduleFilters()
    {
        var current = ReadWeek();
        WeekField.Text = Display.Day(current);
        var days = current.AddDays(6);
        WeekRange.Text = current.Year == days.Year
            ? $"{current:M月d日} 至 {days:M月d日} · {current:yyyy}"
            : $"{current:yyyy年M月d日} 至 {days:yyyy年M月d日}";
        return new ScheduleSearch
        {
            WeekStart = current, Subject = SubjectSearch.Text.Trim(), Search = StudentSearch.Text.Trim(),
            TeacherId = IsAdmin && ScheduleTeacherFilter.SelectedItem is TeacherDto { Id: > 0 } teacher ? teacher.Id : null,
            Status = (ScheduleStateFilter.SelectedItem as StateChoice)?.Status
        };
    }

    private async Task LoadScheduleTeacherFilterAsync()
    {
        var selected = (ScheduleTeacherFilter.SelectedItem as TeacherDto)?.Id;
        var teachers = new[] { new TeacherDto(0, "全部教师") }.Concat(await api.TeachersAsync()).ToArray();
        ScheduleTeacherFilter.ItemsSource = teachers;
        ScheduleTeacherFilter.SelectedItem = teachers.FirstOrDefault(t => t.Id == selected) ?? teachers[0];
    }

    private async void QuerySchedule_Click(object sender, RoutedEventArgs e) => await RunAsync(RefreshScheduleAsync);
    private async void PreviousWeek_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ShiftWeekAsync(-7));
    private async void NextWeek_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ShiftWeekAsync(7));

    private async Task ShiftWeekAsync(int days)
    {
        if (!await LeaveRescheduleAsync()) return;
        WeekField.Text = Display.Day(ReadWeek().AddDays(days));
        await ReloadLessonsAsync();
    }

    private async Task OpenLessonByIdAsync(int id)
    {
        if (!await LeaveRescheduleAsync()) return;
        var detail = await api.LessonAsync(id);
        if (page == Page.Lessons && LessonGrid.Items.OfType<LessonRow>().FirstOrDefault(r => r.LessonId == id) is { } visible)
        {
            LessonGrid.SelectedItem = visible;
            ShowDetail(detail);
            LessonGrid.ScrollIntoView(visible);
            return;
        }
        scheduleReturn ??= new(WeekField.Text, SubjectSearch.Text, StudentSearch.Text,
            (ScheduleTeacherFilter.SelectedItem as TeacherDto)?.Id, ScheduleStateFilter.SelectedIndex,
            (LessonGrid.SelectedItem as LessonRow)?.LessonId, ReadLessonOrdering(), LessonScrollOffset,
            LessonDetailPane.Visibility == Visibility.Visible);
        if (page != Page.Lessons) lessonOrigin = page;
        ReturnScheduleButton.Content = lessonOrigin switch
        {
            Page.Report => "返回月报", Page.Catalog => "返回档案", Page.Workbench => "返回工作台",
            Page.Feedback => "返回课后反馈",
            _ => "返回课表筛选"
        };
        ResetScheduleFilters();
        ReturnScheduleButton.Visibility = Visibility.Visible;
        WeekField.Text = Display.Day(WeekOf(detail.Lesson.Start));
        if (page == Page.Lessons) await ReloadLessonsAsync(id);
        else await NavigateAsync(Page.Lessons, id);
        if (LessonGrid.SelectedItem is { } selected) LessonGrid.ScrollIntoView(selected);
    }

    private async void ReturnSchedule_Click(object sender, RoutedEventArgs e) => await RunAsync(RestoreScheduleAsync);

    private async Task RestoreScheduleAsync()
    {
        if (scheduleReturn is not { } state || !await LeaveRescheduleAsync()) return;
        WeekField.Text = state.Week;
        SubjectSearch.Text = state.Subject;
        StudentSearch.Text = state.Search;
        ScheduleStateFilter.SelectedIndex = state.State;
        ScheduleTeacherFilter.SelectedItem = ScheduleTeacherFilter.Items.OfType<TeacherDto>().FirstOrDefault(t => t.Id == state.Teacher);
        ApplyLessonOrdering(state.Order);
        await ReloadLessonsAsync(state.SelectedLesson);
        if (!state.DetailOpen) ShowDetail(null);
        RestoreLessonScroll(state.Scroll);
        if (lessonOrigin is Page source) await NavigateAsync(source);
        lessonOrigin = null;
        scheduleReturn = null;
        ReturnScheduleButton.Visibility = Visibility.Collapsed;
    }

    private LessonOrdering ReadLessonOrdering() => new(LessonGrid.Items.SortDescriptions.ToArray(),
        LessonGrid.Columns.Select(c => c.SortDirection).ToArray());

    private void ApplyLessonOrdering(LessonOrdering order)
    {
        if (!LessonGrid.Items.CanSort) return;
        using (LessonGrid.Items.DeferRefresh())
        {
            LessonGrid.Items.SortDescriptions.Clear();
            foreach (var sort in order.Sort) LessonGrid.Items.SortDescriptions.Add(sort);
        }
        for (var i = 0; i < Math.Min(order.Glyphs.Length, LessonGrid.Columns.Count); i++)
            LessonGrid.Columns[i].SortDirection = order.Glyphs[i];
    }

    private async void People_Click(object sender, RoutedEventArgs e) => await RunAsync(() =>
    {
        new PeopleWindow(this, api).ShowDialog();
        return Task.CompletedTask;
    });

    private async void Catalog_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Catalog));

    private async Task EnsureCatalogAsync()
    {
        if (CatalogPage.Content is not CatalogView catalog)
        {
            catalog = new CatalogView(this, api, IsAdmin ? null : session?.UserId);
            catalog.LessonRequested += async id => await RunAsync(() => OpenLessonByIdAsync(id));
            catalog.SessionExpired += () =>
            {
                SignOut();
                SetError("登录已过期，请重新登录。");
            };
            CatalogPage.Content = catalog;
        }
        await catalog.OpenAsync();
    }
    private async void Scheduling_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var window = new SchedulingWindow(this, api);
        window.ShowDialog();
        if (window.SessionExpired)
        {
            SignOut();
            SetError("登录已过期，请重新登录。");
        }
        else if (window.SelectedLessonId is int id) await OpenLessonByIdAsync(id);
        else if (page == Page.Lessons) await RefreshPageAsync();
    });

    private async void AddStudent_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (await StudentEditor.CreateAsync(this, api) is not { } student) return;
        await NavigateAsync(Page.Catalog);
        if (CatalogPage.Content is CatalogView catalog) await catalog.LocateStudentAsync(student.Id);
        WorkspaceStatus.Text = $"已新增学生 {student.DisplayName}。";
    });

    private async void Account_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Profile));
    private async void Template_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Templates));
    private async void VerifyEmail_Click(object sender, RoutedEventArgs e) => await RunAsync(() =>
        PeopleVerificationUi.VerifyEmailAsync(this, api, UsernameBox.Text));

    private async void Workbench_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Workbench));

    private async Task ReloadWorkbenchAsync()
    {
        var selectedChange = (WorkbenchChangeGrid.SelectedItem as WorkbenchChangeRow)?.Change.Id;
        var selectedTodo = (TodoGrid.SelectedItem as TodoRow)?.Todo.LessonId;
        var scheduleTask = api.TeacherScheduleAsync();
        var feedbackTask = api.FeedbackTodosAsync();
        await Task.WhenAll(scheduleTask, feedbackTask, RefreshAvatarAsync());
        var schedule = await scheduleTask;
        var feedback = await feedbackTask;
        ShowNextLesson(schedule.NextLesson);
        var pending = schedule.Changes.Count(r => r.Status == RescheduleStatus.Pending);
        var unread = schedule.Changes.Count(r => !r.TeacherReadAt.HasValue);
        TomorrowHeading.Text = $"明日课表 · {schedule.Tomorrow:MM-dd}";
        TomorrowEmpty.Visibility = VisibleWhen(schedule.Unconfirmed.Count == 0);
        ChangesEmpty.Visibility = VisibleWhen(schedule.Changes.Count == 0);
        FeedbackEmpty.Visibility = VisibleWhen(feedback.Count == 0);
        ChangesHeading.Text = unread == 0 ? "调课与通知" : $"调课与通知 · {unread} 条未读";
        TomorrowLink.Content = $"明日待确认  {schedule.Unconfirmed.Count}";
        ChangesLink.Content = $"待处理变更  {pending}";
        FeedbackLink.Content = $"待发反馈  {feedback.Count(row => row.Step == FeedbackTodoStep.Deliver)}";
        TomorrowGrid.ItemsSource = schedule.Unconfirmed.Select(l => new TomorrowRow(l)).ToArray();
        WorkbenchChangeGrid.ItemsSource = schedule.Changes.Select(r => new WorkbenchChangeRow(r)).ToArray();
        WorkbenchFeedbackHeading.Text = "反馈待办";
        TodoGrid.ItemsSource = feedback.Select(f => new TodoRow(f)).ToArray();
        WorkbenchChangeGrid.SelectedItem = WorkbenchChangeGrid.Items.OfType<WorkbenchChangeRow>().FirstOrDefault(r => r.Change.Id == selectedChange);
        TodoGrid.SelectedItem = TodoGrid.Items.OfType<TodoRow>().FirstOrDefault(r => r.Todo.LessonId == selectedTodo);
    }

    private async Task RefreshAvatarAsync()
    {
        WorkbenchAvatar.SetPhoto(session?.DisplayName, null);
        try { WorkbenchAvatar.SetPhoto(session?.DisplayName, await api.AvatarBytesAsync()); }
        catch (Exception error) when (error is ApiFailure or HttpRequestException or TaskCanceledException) { }
    }

    private void SelectTomorrow_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in TomorrowGrid.Items.OfType<TomorrowRow>()) row.IsChecked = true;
    }

    private async void ConfirmSelected_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var rows = TomorrowGrid.Items.OfType<TomorrowRow>().Where(r => r.IsChecked)
            .Select(r => new ConfirmLessonItem(r.LessonId, r.Lesson.ScheduleVersion)).ToArray();
        if (rows.Length == 0) throw new InvalidOperationException("请勾选要确认的课节。");
        if (rows.Length > 100) throw new InvalidOperationException("每次可确认最多 100 节，请分批勾选。");
        var result = await api.ConfirmTomorrowAsync(new ConfirmTomorrowRequest(rows));
        await ReloadWorkbenchAsync();
        var failed = result.Where(r => !r.Confirmed).ToArray();
        WorkspaceStatus.Text = $"已确认 {result.Count - failed.Length} 节，失败 {failed.Length} 节。";
        if (failed.Length == 0) return;
        var dialog = new FormDialog(this, "批量确认结果", "关闭");
        var errors = dialog.TextField("需要处理的课节", string.Join("\n",
            failed.Select(r => $"课节 {r.LessonId} · 版本 {r.ScheduleVersion} · {r.Message}")), 15000, multiline: true);
        errors.IsReadOnly = true;
        errors.Height = 210;
        dialog.ShowDialog();
    });

    private async void TomorrowRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TomorrowGrid.SelectedItem is TomorrowRow row) await RunAsync(() => OpenLessonByIdAsync(row.LessonId));
    }

    private void WorkbenchChange_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var row = WorkbenchChangeGrid.SelectedItem as WorkbenchChangeRow;
        WorkbenchChangeDetail.Text = row is null ? "" :
            $"原安排  {Display.Duration(row.Change.OriginalStart, row.Change.OriginalEnd)}\n" +
            $"拟改为  {Display.Duration(row.Change.NewStart, row.Change.NewEnd)}\n原因  {row.Change.Reason}";
    }

    private async void ViewChange_Click(object sender, RoutedEventArgs e)
    {
        if (WorkbenchChangeGrid.SelectedItem is WorkbenchChangeRow row)
            await RunAsync(() => OpenLessonByIdAsync(row.Change.LessonId));
    }

    private async void ReadChange_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (WorkbenchChangeGrid.SelectedItem is not WorkbenchChangeRow row) throw new InvalidOperationException("请选择一条改期通知。");
        await api.ReadChangeAsync(row.Change.Id);
        await ReloadWorkbenchAsync();
        WorkspaceStatus.Text = "通知已标记为已读。";
    });

    private async void ApproveChange_Click(object sender, RoutedEventArgs e) => await RunAsync(() => DecideFromWorkbenchAsync(true));
    private async void RejectChange_Click(object sender, RoutedEventArgs e) => await RunAsync(() => DecideFromWorkbenchAsync(false));

    private async Task DecideFromWorkbenchAsync(bool approve)
    {
        if (WorkbenchChangeGrid.SelectedItem is not WorkbenchChangeRow { Change.Status: RescheduleStatus.Pending } row)
            throw new InvalidOperationException("请选择一条待审批改期。");
        var message = approve ? "批准后，拟改时间将生效并确认新版本。" : "拒绝后，课节保留当前安排。";
        if (!Ask(approve ? "批准调课" : "拒绝调课", message)) return;
        await api.DecideAsync(row.Change.Id, approve);
        await ReloadWorkbenchAsync();
        ShowWorkspaceResult(approve ? "调课已批准，新版本已确认。" : "调课已拒绝。");
    }

    private async void ViewTodo_Click(object sender, RoutedEventArgs e)
    {
        if (TodoGrid.SelectedItem is TodoRow row) await RunAsync(() => OpenLessonByIdAsync(row.Todo.LessonId));
    }

    private async void CopyTodo_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var item = ReadDeliveryTodo();
        await CopyFeedbackAsync(await api.LessonAsync(item.LessonId));
    });

    private async void DeliverTodo_Click(object sender, RoutedEventArgs e) => await RunAsync(() => DeliverFeedbackAsync(ReadDeliveryTodo().LessonId));

    private FeedbackTodoDto ReadDeliveryTodo() => TodoGrid.SelectedItem is TodoRow { Todo.Step: FeedbackTodoStep.Deliver } row
        ? row.Todo : throw new InvalidOperationException("请选择已提交、待发放的反馈。");

    private Task CopyFeedbackAsync(LessonDetailDto detail)
    {
        try { Clipboard.SetText(FeedbackDisplay.DeliveryText(detail)); }
        catch (ExternalException) { throw new InvalidOperationException("剪贴板暂时不可用，请重试。"); }
        WorkspaceStatus.Text = "已复制微信文本。发放后可登记。";
        return Task.CompletedTask;
    }

    private async Task DeliverFeedbackAsync(int id)
    {
        if (!Ask("登记发放", "确认已经向学员或家长发放本次反馈？")) return;
        await api.DeliverFeedbackAsync(id);
        if (lessonOrigin == Page.Report) reportNeedsRefresh = true;
        if (page == Page.Workbench) await ReloadWorkbenchAsync();
        else if (page == Page.Feedback) await ReloadFeedbackPageAsync();
        else await ReloadLessonsAsync(id);
        WorkspaceStatus.Text = "反馈发放已登记。";
    }

    private async Task ShowPreviousFeedbackAsync(int id)
    {
        var previous = await api.PreviousFeedbackAsync(id);
        if (previous is null)
        {
            WorkspaceStatus.Text = "暂无同一学员、同一科目的已提交反馈。";
            return;
        }
        var dialog = new FormDialog(this, "上次同科反馈", "关闭");
        var text = dialog.TextField($"课节 {previous.LessonId} · {Display.Day(previous.ActualDate)} · {previous.Subject}",
            $"课堂内容  {previous.Feedback.Content}\n学生表现  {previous.Feedback.Performance}\n课后作业  {previous.Feedback.Homework}" +
            (string.IsNullOrWhiteSpace(previous.Feedback.NextFocus) ? "" : $"\n下次重点  {previous.Feedback.NextFocus}"),
            10000, multiline: true);
        text.IsReadOnly = true;
        text.Height = 235;
        dialog.AddAction("打开上次讲义附件", () =>
            new FeedbackAttachmentsWindow(dialog, api, previous.LessonId, false).ShowDialog());
        dialog.ShowDialog();
    }

    private async Task RecordLeaveAsync(LessonDto lesson)
    {
        var dialog = new FormDialog(this, "登记请假");
        var party = dialog.Choice("请假方", new[] { "学生", "教师" }, "");
        var at = dialog.TextField("请假日期和时间  yyyy-MM-dd HH:mm", Display.Time(lesson.Start), 16);
        var reason = dialog.TextField("请假原因", maxLength: 500, multiline: true);
        var disposition = dialog.Choice("处理方式", new[] { "继续协调", "取消本次" }, "");
        LeaveRequest? request = null;
        dialog.Validate = () => request = new(lesson.ScheduleVersion, FormDialog.ReadTime(at, "请假时间"),
            party.SelectedIndex == 0 ? LeaveParty.Student : LeaveParty.Teacher,
            disposition.SelectedIndex == 0 ? LeaveDisposition.Coordinating : LeaveDisposition.Cancelled,
            FormDialog.Required(reason, "请假原因"));
        await SaveLessonFormAsync(dialog, lesson.LessonId, () => api.RecordLeaveAsync(lesson.LessonId, request!), "请假已登记。");
    }

    private async void ReportLesson_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReportLessonGrid.SelectedItem is MonthlyLessonDto row) await RunAsync(() => OpenLessonByIdAsync(row.LessonId));
    }

    private async void ReportLessonNumber_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MonthlyLessonDto row })
            await RunAsync(() => OpenLessonByIdAsync(row.LessonId));
    }

    private async void ReportChange_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ReportChangeGrid.SelectedItem is MonthlyChangeDto row) await RunAsync(() => OpenLessonByIdAsync(row.LessonId));
    }

    private sealed record StateChoice(string Name, ScheduleFilter? Status);
    private sealed record WorkbenchChangeRow(RescheduleDto Change)
    {
        public string Status => Display.Change(Change.Status);
        public string OriginalTime => $"{Change.OriginalStart:MM-dd}\n{Change.OriginalStart:HH:mm}";
        public string ProposedTime => $"{Change.NewStart:MM-dd}\n{Change.NewStart:HH:mm}";
        public string ReadState => Change.TeacherReadAt.HasValue ? "已读" : "未读";
    }
    private sealed record TodoRow(FeedbackTodoDto Todo)
    {
        public string Step => FeedbackDisplay.Step(Todo.Step);
    }

    private sealed class TomorrowRow(LessonDto lesson) : INotifyPropertyChanged
    {
        private bool isChecked;
        public LessonDto Lesson { get; } = lesson;
        public int LessonId => Lesson.LessonId;
        public DateTime Start => Lesson.Start;
        public string StudentLabel => new LessonRow(Lesson).StudentLabel;
        public string Subject => Lesson.Subject;

        public bool IsChecked
        {
            get => isChecked;
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
