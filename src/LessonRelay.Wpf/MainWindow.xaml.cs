using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LessonRelay.Contracts;
using Microsoft.Win32;

namespace LessonRelay.Wpf;

public partial class MainWindow : Window
{
    private enum Page { Lessons, People, Workbench, Report, Catalog, Profile, Templates, Feedback }

    private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static DateTime SchoolNow => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SchoolZone).DateTime;
    private readonly LessonRelayApiClient api = new();
    private LoginResponse? session;
    private Page page;
    private bool busy;
    private bool reportNeedsRefresh;
    private bool IsAdmin => session?.Role == Roles.Academic;
    private bool IsSystemAdmin => session?.Role == Roles.SystemAdministrator;

    public MainWindow()
    {
        InitializeComponent();
        InitializeScheduleFilters();
        MonthField.Text = SchoolNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        Loaded += async (_, _) =>
        {
            UsernameBox.Focus();
            await CheckServiceAsync();
        };
        Closing += MainWindow_Closing;
        Closed += (_, _) => api.Dispose();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(UsernameBox.Text) || PasswordField.Password.Length == 0)
            throw new InvalidOperationException("请输入账号和密码。");
        await EnterWorkspaceAsync(await api.SignInAsync(UsernameBox.Text.Trim(), PasswordField.Password));
    });

    private async void SmsSignIn_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var window = new SmsLoginWindow(this, api);
        if (window.ShowDialog() == true && window.Result is { } account) await EnterWorkspaceAsync(account);
    });

    private async Task EnterWorkspaceAsync(LoginResponse account)
    {
        session = account;
        PasswordField.Clear();
        UserLabel.Text = session.DisplayName;
        RoleLabel.Text = IsSystemAdmin ? "系统管理员" : IsAdmin ? "教务" : "授课教师";
        ApplyRoleUi();
        SignInView.Visibility = Visibility.Collapsed;
        WorkspaceView.Visibility = Visibility.Visible;
        await NavigateAsync(IsSystemAdmin ? Page.People : IsAdmin ? Page.Lessons : Page.Workbench);
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (!busy && await LeaveRescheduleAsync()) SignOut();
    }

    private void SignOut()
    {
        session = null;
        api.SignOut();
        WorkspaceView.Visibility = Visibility.Collapsed;
        SignInView.Visibility = Visibility.Visible;
        LessonGrid.ItemsSource = null;
        ScheduleTeacherFilter.ItemsSource = null;
        TomorrowGrid.ItemsSource = null;
        WorkbenchChangeGrid.ItemsSource = null;
        TodoGrid.ItemsSource = null;
        FeedbackGrid.ItemsSource = null;
        NextLessonButton.Visibility = Visibility.Collapsed;
        nextLessonId = null;
        FeedbackStage.SelectedIndex = 0;
        TeacherFilter.ItemsSource = null;
        SummaryGrid.ItemsSource = null;
        ReportLessonGrid.ItemsSource = null;
        ReportChangeGrid.ItemsSource = null;
        ClearReschedule();
        ShowDetail(null);
        lessonOrigin = null;
        reportNeedsRefresh = false;
        CatalogPage.Content = ProfilePage.Content = TemplatePage.Content = null;
        scheduleReturn = null;
        ReturnScheduleButton.Visibility = Visibility.Collapsed;
        ReportStudentSearch.Clear();
        ReportLessonSearch.Clear();
        ReportNeedsCheck.IsChecked = false;
        WorkbenchAvatar.SetPhoto(null, null);
        ResetScheduleFilters();
        PasswordField.Clear();
        PasswordField.Focus();
    }

    private async void Lessons_Click(object sender, RoutedEventArgs e) => await RunAsync(
        scheduleReturn is null ? () => NavigateAsync(Page.Lessons) : RestoreScheduleAsync);
    private async void Report_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Report));
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(RefreshPageAsync);

    private async Task NavigateAsync(Page next, int? selectedLessonId = null)
    {
        if (next != page && !await LeaveRescheduleAsync()) return;
        var previousPage = page;
        page = next;
        LessonPage.Visibility = next == Page.Lessons ? Visibility.Visible : Visibility.Collapsed;
        PeoplePage.Visibility = next == Page.People ? Visibility.Visible : Visibility.Collapsed;
        WorkbenchPage.Visibility = next == Page.Workbench ? Visibility.Visible : Visibility.Collapsed;
        WorkbenchAvatar.Visibility = VisibleWhen(next == Page.Workbench && session?.Role == Roles.Teacher);
        ReportPage.Visibility = VisibleWhen(next == Page.Report);
        CatalogPage.Visibility = VisibleWhen(next == Page.Catalog);
        ProfilePage.Visibility = VisibleWhen(next == Page.Profile);
        TemplatePage.Visibility = VisibleWhen(next == Page.Templates);
        FeedbackPage.Visibility = VisibleWhen(next == Page.Feedback);
        foreach (var (button, target) in new[] { (LessonNav, Page.Lessons), (PeopleNav, Page.People),
                     (WorkbenchNav, Page.Workbench), (ReportNav, Page.Report), (CatalogNav, Page.Catalog),
                     (AccountNav, Page.Profile), (TemplateNav, Page.Templates), (FeedbackNav, Page.Feedback) })
            WorkspaceChrome.SetIsCurrent(button, target == next);
        AddStudentButton.Visibility = CreateLessonButton.Visibility = VisibleWhen(next == Page.Lessons && IsAdmin);
        ReportExportButton.Visibility = VisibleWhen(next == Page.Report);

        (PageTitle.Text, PageDescription.Text) = next switch
        {
            Page.Lessons => (IsAdmin ? "教务周课表" : "我的周课表", "查询课节、查看排期与变更。"),
            Page.People => ("人员管理", "开通教师与教务账号，处理验证和账号状态。"),
            Page.Workbench => ("我的工作台", Display.DayTitle(SchoolNow)),
            Page.Catalog => (IsAdmin ? "学生与教学档案" : "我的教学档案", "查询档案、可用时段和关联课节。"),
            Page.Profile => ("个人中心", "维护头像和绑定手机号。"),
            Page.Feedback => ("课后反馈", "填写、发放并回查课后反馈。"),
            Page.Templates => ("反馈模板库", "查找、预览和收藏常用反馈模板。"),
            _ => (IsAdmin ? "授课月报" : "我的月报", "按实际授课日期统计节数和分钟数。")
        };

        if (next == Page.Catalog) { await EnsureCatalogAsync(); return; }
        if (next == Page.Profile && ProfilePage.Content is null)
        {
            var profile = new PeopleProfileView(this, api);
            ProfilePage.Content = profile;
            await profile.RefreshAsync();
            return;
        }
        if (next == Page.Profile || next == Page.Templates)
        {
            if (next == Page.Templates && TemplatePage.Content is null) TemplatePage.Content = new FeedbackTemplateView(api);
            return;
        }

        if (next == Page.Report && lessonOrigin == Page.Report && ReportLessonGrid.ItemsSource is not null)
        {
            if (reportNeedsRefresh) await RefreshReturnedReportAsync();
            return;
        }
        if (next == Page.Report && IsAdmin)
        {
            var selected = ReportTeacher;
            var teachers = new[] { new TeacherDto(0, "全部教师") }.Concat(await api.TeachersAsync()).ToArray();
            TeacherFilter.ItemsSource = teachers;
            TeacherFilter.SelectedItem = teachers.FirstOrDefault(t => t.Id == selected) ?? teachers[0];
        }
        if (next == Page.Lessons)
        {
            if (IsAdmin && ScheduleTeacherFilter.ItemsSource is null) await LoadScheduleTeacherFilterAsync();
            if (selectedLessonId.HasValue || LessonGrid.ItemsSource is null || previousPage == next)
                await ReloadLessonsAsync(selectedLessonId);
        }
        else await RefreshPageAsync();
    }

    private Task RefreshPageAsync() => page switch
    {
        Page.Lessons => RefreshScheduleAsync(),
        Page.People => Task.CompletedTask,
        Page.Workbench => ReloadWorkbenchAsync(),
        Page.Catalog => (CatalogPage.Content as CatalogView)?.RefreshAsync() ?? Task.CompletedTask,
        Page.Profile => (ProfilePage.Content as PeopleProfileView)?.RefreshAsync() ?? Task.CompletedTask,
        Page.Templates => (TemplatePage.Content as FeedbackTemplateView)?.RefreshAsync() ?? Task.CompletedTask,
        Page.Feedback => ReloadFeedbackPageAsync(),
        _ => ReloadReportAsync()
    };

    private async Task ReloadLessonsAsync(int? selectedId = null)
    {
        var previous = selectedId ?? (LessonGrid.SelectedItem as LessonRow)?.LessonId;
        var open = selectedId.HasValue || LessonDetailPane.Visibility == Visibility.Visible;
        var ordering = ReadLessonOrdering();
        var filters = ReadScheduleFilters();
        var rows = (await api.LessonsAsync(filters)).Select(l => new LessonRow(l)).ToArray();
        var hasFilter = filters.TeacherId.HasValue || filters.Status.HasValue ||
            !string.IsNullOrWhiteSpace(filters.Subject) || !string.IsNullOrWhiteSpace(filters.Search);
        ScheduleEmpty.Text = hasFilter ? "没有找到符合筛选条件的课节。请修改筛选后查询。" : "本周暂无课节。可切换到其他周查看。";
        ScheduleEmpty.Visibility = VisibleWhen(rows.Length == 0);
        LessonGrid.ItemsSource = rows;
        ApplyLessonOrdering(ordering);
        var active = rows.Count(r => !r.Lesson.IsCancelled);
        var confirmed = rows.Count(r => !r.Lesson.IsCancelled && r.Lesson.IsConfirmed);
        LessonCount.Text = $"共 {rows.Length} 节　已确认 {confirmed}/{active}";
        var current = rows.FirstOrDefault(l => l.LessonId == previous);
        LessonGrid.SelectedItem = current;
        if (open) await LoadDetailAsync(current);
        else ShowDetail(null);
    }

    private async void LessonGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (session is null || page != Page.Lessons || busy) return;
        var desiredId = (LessonGrid.SelectedItem as LessonRow)?.LessonId;
        await RunAsync(async () =>
        {
            var allowed = await LeaveRescheduleAsync();
            var selectedId = allowed ? desiredId : currentLessonId;
            var selected = LessonGrid.Items.OfType<LessonRow>().FirstOrDefault(r => r.LessonId == selectedId);
            LessonGrid.SelectedItem = selected;
            if (allowed) await LoadDetailAsync(selected);
        });
    }

    private async Task LoadDetailAsync(LessonRow? selected)
    {
        if (selected is null) { ShowDetail(null); return; }
        WorkspaceStatus.Text = "正在加载课节…";
        ShowDetail(await api.LessonAsync(selected.LessonId));
        WorkspaceStatus.Text = "";
    }

    private void ShowDetail(LessonDetailDto? detail)
    {
        currentLessonId = detail?.Lesson.LessonId;
        var opening = detail is not null && LessonDetailPane.Visibility != Visibility.Visible;
        LessonDetailPane.Visibility = VisibleWhen(detail is not null);
        SetDetailWidth();
        if (opening) WorkspaceMotion.OpenPane(LessonDetailPane);
        LessonActions.Children.Clear();
        FeedbackActions.Children.Clear();
        DetailHint.Visibility = detail is null ? Visibility.Visible : Visibility.Collapsed;
        DetailBody.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.ItemsSource = detail?.Reschedules.Select(r => new HistoryRow(r)).ToArray();
        if (detail is null) return;

        var l = detail.Lesson;
        var attendance = detail.Attendance;
        var feedback = detail.Feedback;
        DetailTitle.Text = l.Subject;
        LessonDetailScroll.ScrollToTop();
        DetailMeta.Text = $"课节 {l.LessonId}   ·   版本 {l.ScheduleVersion}   ·   {new LessonRow(l).ScheduleStatus}";
        var row = new LessonRow(l);
        DetailSchedule.Text = $"{row.StudentLabel} / {row.TeacherLabel}\n{Display.Duration(l.Start, l.End)}\n{l.Location}";
        AvailabilityWarning.Text = l.AvailabilityMismatch ? "与当前可用时段不一致" : "";
        LessonUpdateFlag.Visibility = VisibleWhen(!l.IsConfirmed && l.ScheduleVersion > 1 && !l.IsCancelled);
        LessonUpdateText.Text = detail.Reschedules.Any(change => change.AppliedVersion == l.ScheduleVersion)
            ? "这节课的时间已更新，请重新核对。"
            : "这节课的安排已更新，请重新核对。";
        DetailNotes.Text = string.IsNullOrEmpty(l.Notes) ? "" : $"备注  {l.Notes}";
        AttendanceText.Text = attendance is null ? l.IsCancelled ? "已取消" : "待登记授课结果"
            : $"{Display.Attendance(attendance.Result)}   ·   {Display.Day(attendance.ActualDate)}   ·   {attendance.Minutes} 分钟";
        FeedbackText.Text = feedback is null ? FeedbackDisplay.Status(null)
            : $"{FeedbackDisplay.Status(feedback.DeliveryStatus)}\n" +
              $"课堂内容  {feedback.Content}\n学生表现  {feedback.Performance}\n课后作业  {feedback.Homework}" +
              (string.IsNullOrWhiteSpace(feedback.NextFocus) ? "" : $"\n下次重点  {feedback.NextFocus}") +
              (feedback.DeliveredAt is { } delivered ? $"\n发放  {feedback.DeliveredBy} · {Display.Time(delivered)}" : "");
        NoChanges.Visibility = detail.Reschedules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmationText.Text = detail.Confirmations.Count == 0 ? "暂无确认记录"
            : string.Join("\n", detail.Confirmations.Select(c => $"版本 {c.ScheduleVersion}  ·  {c.ConfirmedBy}  ·  {Display.Time(c.ConfirmedAt)}"));
        LeaveHistoryText.Text = detail.Leaves is { Count: > 0 } leaves
            ? string.Join("\n\n", leaves.Select(r => $"{(r.Party == LeaveParty.Student ? "学生" : "教师")}请假 · " +
                $"{(r.Disposition == LeaveDisposition.Cancelled ? "取消本次" : "继续协调")} · {Display.Time(r.LeaveAt)}\n" +
                $"{r.Reason}\n登记  {r.HandledBy} · {Display.Time(r.RecordedAt)}")) : "暂无请假记录";
        CancellationHistoryText.Text = detail.Cancellation is { HandledAt: DateTime cancelledAt } cancellation
            ? $"已取消  ·  {cancellation.HandledBy}  ·  {Display.Time(cancelledAt)}"
            : l.IsCancelled ? "已取消" : "";
        CancellationHistoryText.Visibility = VisibleWhen(l.IsCancelled);
        if (!IsAdmin) ActionButton(FeedbackActions, "上次同科反馈", () => ShowPreviousFeedbackAsync(l.LessonId));
        if (feedback is not null)
        {
            ActionButton(FeedbackActions, "Markdown 预览", () =>
            {
                FeedbackPreview.Show(this, $"课节 #{l.LessonId} · 反馈预览",
                    FeedbackPreview.Body(feedback.Content, feedback.Performance, feedback.Homework, feedback.NextFocus));
                return Task.CompletedTask;
            });
            ActionButton(FeedbackActions, "反馈附件", () =>
            {
                new FeedbackAttachmentsWindow(this, api, l.LessonId, !IsAdmin && feedback.Status == FeedbackStatus.Draft).ShowDialog();
                return Task.CompletedTask;
            });
        }
        if (l.IsCancelled) return;

        var pending = l.PendingRescheduleId;
        var version = new VersionRequest(l.ScheduleVersion);
        if (IsAdmin)
        {
            ActionButton(LessonActions, "编辑课节", () => EditLessonAsync(detail));
            if (attendance is null && pending is null) ActionButton(LessonActions, "申请调课", () => ProposeAsync(l), primary: true);
            if (attendance is null && pending is null) ActionButton(LessonActions, "推荐改期", async () =>
            {
                var suggestion = await SchedulingDialogs.RecommendRescheduleAsync(this, api, l);
                if (suggestion is not null) await ProposeAsync(l, suggestion);
            });
            if (attendance is null) ActionButton(LessonActions, "登记请假", () => RecordLeaveAsync(l));
            if (pending is int changeId)
                ActionButton(LessonActions, "撤回改期", () => ConfirmActionAsync("撤回改期", "撤回后保留当前时段和申请记录。",
                    l.LessonId, () => api.WithdrawAsync(changeId), "改期申请已撤回。"));
            if (detail.CanDelete) ActionButton(LessonActions, "删除误建课节", () => ConfirmActionAsync("删除课节",
                $"确认删除课节 {l.LessonId}？", l.LessonId, () => api.DeleteLessonAsync(l.LessonId, l.ScheduleVersion), "课节已删除。"));
            if (attendance is null) ActionButton(LessonActions, "取消课节", () =>
                ConfirmActionAsync("取消课节", "取消后将释放时段，保留课节及已有历史。", l.LessonId,
                    () => api.CancelLessonAsync(l.LessonId, version), "课节已取消。"));
            return;
        }

        if (!l.IsConfirmed)
            ActionButton(LessonActions, "确认排期", () => MutateLessonAsync(l.LessonId,
                () => api.ConfirmAsync(l.LessonId, version), "当前版本已确认。"), primary: true);
        if (pending is int id)
        {
            if (detail.Reschedules.Single(r => r.Id == id).TeacherReadAt is null)
                ActionButton(LessonActions, "标记改期已读", () => MutateLessonAsync(l.LessonId, () => api.ReadChangeAsync(id), "通知已标记为已读。"));
            ActionButton(LessonActions, "批准调课", () => ConfirmActionAsync("批准调课", "批准后，拟改时间将生效并确认新版本。",
                l.LessonId, () => api.DecideAsync(id, true), "调课已批准，新版本已确认。"), primary: true);
            ActionButton(LessonActions, "拒绝调课", () => ConfirmActionAsync("拒绝调课", "拒绝后，课节保留当前安排。",
                l.LessonId, () => api.DecideAsync(id, false), "调课已拒绝。"));
        }
        if (l.End <= SchoolNow && pending is null && !l.IsLeavePending && feedback?.Status != FeedbackStatus.Submitted)
            ActionButton(FeedbackActions, attendance is null ? "登记授课" : "修改授课登记", () => AttendanceAsync(detail));
        if (attendance?.Result == AttendanceResult.Held && feedback?.Status != FeedbackStatus.Submitted)
            ActionButton(FeedbackActions, feedback is null ? "填写反馈" : "编辑草稿", () => EditFeedbackAsync(detail));
        if (feedback?.Status == FeedbackStatus.Draft)
        {
            ActionButton(FeedbackActions, "提交反馈", () => ConfirmActionAsync("提交反馈", "提交后教务可查看反馈，草稿将锁定。",
                l.LessonId, () => api.SubmitFeedbackAsync(l.LessonId), "反馈已提交。"), primary: true);
            ActionButton(FeedbackActions, "删除草稿", () => ConfirmActionAsync("删除草稿", "确定删除此课节的反馈草稿？",
                l.LessonId, () => api.DeleteFeedbackAsync(l.LessonId), "反馈草稿已删除。"));
        }
        if (feedback?.Status == FeedbackStatus.Submitted)
        {
            ActionButton(FeedbackActions, "复制微信文本", () => CopyFeedbackAsync(detail));
            if (feedback.DeliveredAt is null) ActionButton(FeedbackActions, "登记发放", () => DeliverFeedbackAsync(l.LessonId));
        }
    }

    private async void CreateLesson_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var students = await api.SchedulableStudentsAsync();
        var teachers = await api.SchedulableTeachersAsync();
        if (teachers.Count == 0) throw new InvalidOperationException("请先为已验证的教师配置可授科目。");
        var dialog = new FormDialog(this, "新建课节", "创建课节");
        var student = dialog.Choice("学生", students, nameof(StudentDto.DisplayName));
        dialog.AddAsyncAction("新增学生", async () =>
        {
            if (await StudentEditor.CreateAsync(dialog, api) is not { } created) return;
            if (!created.IsSchedulable) throw new InvalidOperationException("学生档案已保存。设为在读后可参加排课。");
            students.Add(created);
            student.ItemsSource = students.ToArray();
            student.SelectedItem = created;
        });
        var teacher = dialog.Choice("教师", teachers, nameof(TeacherDto.DisplayName));
        var subject = dialog.Choice<string>("科目", [], "");
        void ReloadSubjects()
        {
            subject.ItemsSource = (teacher.SelectedItem as TeacherDto)?.Subjects ?? [];
            subject.SelectedIndex = 0;
        }
        teacher.SelectionChanged += (_, _) => ReloadSubjects();
        ReloadSubjects();
        var startDefault = new[] { SchoolNow.Date.AddDays(1), ReadWeek().ToDateTime(TimeOnly.MinValue) }.Max().AddHours(10);
        var start = dialog.TextField("开始时间  yyyy-MM-dd HH:mm", Display.Time(startDefault), 16);
        var end = dialog.TextField("结束时间  yyyy-MM-dd HH:mm", Display.Time(startDefault.AddMinutes(90)), 16);
        var location = dialog.TextField("地点", maxLength: 120);
        var notes = dialog.TextField("备注（选填）");
        CreateLessonRequest? request = null;
        dialog.Validate = () => request = new(
            (student.SelectedItem as StudentDto)?.Id ?? throw new InvalidOperationException("请选择或新增一名在读学生。"),
            ((TeacherDto)teacher.SelectedItem).Id,
            subject.SelectedItem as string ?? throw new InvalidOperationException("请为选中的教师配置可授科目。"),
            FormDialog.ReadTime(start, "开始时间"), FormDialog.ReadTime(end, "结束时间"),
            FormDialog.Required(location, "地点"), notes.Text);
        LessonDto? lesson = null;
        dialog.SaveAsync = async () =>
        {
            lesson = await api.CreateLessonAsync(request!);
            return true;
        };
        if (dialog.ShowDialog() != true || lesson is null) return;
        await OpenLessonByIdAsync(lesson.LessonId);
        WorkspaceStatus.Text = $"课节 {lesson.LessonId} 已创建。";
    });

    private async Task EditLessonAsync(LessonDetailDto detail)
    {
        var l = detail.Lesson;
        var dialog = new FormDialog(this, "编辑课节");
        var location = dialog.TextField("地点", l.Location, 120);
        if (detail.Attendance is not null || l.PendingRescheduleId.HasValue) location.IsReadOnly = true;
        var notes = dialog.TextField("备注（选填）", l.Notes);
        EditLessonRequest? request = null;
        dialog.Validate = () => request = new(l.ScheduleVersion, FormDialog.Required(location, "地点"), notes.Text);
        await SaveLessonFormAsync(dialog, l.LessonId, () => api.EditLessonAsync(l.LessonId, request!), "课节已更新，请重新核对安排。");
    }

    private async Task AttendanceAsync(LessonDetailDto detail)
    {
        var l = detail.Lesson;
        var existing = detail.Attendance;
        var dialog = new FormDialog(this, "登记授课结果");
        var options = new[] { new Outcome("已授课", AttendanceResult.Held), new Outcome("未到课", AttendanceResult.NoShow) };
        var result = dialog.Choice("授课结果", options, nameof(Outcome.Name), existing?.Result == AttendanceResult.NoShow ? 1 : 0);
        var date = dialog.TextField("实际日期  yyyy-MM-dd", Display.Day(existing?.ActualDate ?? DateOnly.FromDateTime(l.Start)), 10);
        var minutes = dialog.TextField("实际分钟数（未到课填 0）",
            (existing?.Minutes ?? (int)(l.End - l.Start).TotalMinutes).ToString(CultureInfo.InvariantCulture), 4);
        result.SelectionChanged += (_, _) => minutes.Text = ((Outcome)result.SelectedItem).Result == AttendanceResult.NoShow ? "0"
            : (existing is { Result: AttendanceResult.Held } ? existing.Minutes : (int)(l.End - l.Start).TotalMinutes).ToString(CultureInfo.InvariantCulture);

        AttendanceRequest? request = null;
        dialog.Validate = () =>
        {
            if (!DateOnly.TryParseExact(date.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw new InvalidOperationException("实际日期格式应为 yyyy-MM-dd。");
            if (!int.TryParse(minutes.Text.Trim(), out var count) || count is < 0 or > 1440)
                throw new InvalidOperationException("分钟数须在 0 和 1440 之间。");
            request = new(l.ScheduleVersion, day, count, ((Outcome)result.SelectedItem).Result);
        };
        await SaveLessonFormAsync(dialog, l.LessonId, () => api.AttendanceAsync(l.LessonId, request!), "授课结果已登记。");
    }

    private async Task EditFeedbackAsync(LessonDetailDto detail)
    {
        var existing = detail.Feedback;
        var dialog = new FormDialog(this, "课后反馈", "保存草稿");
        var content = dialog.TextField("课堂内容", existing?.Content ?? "", 3000, multiline: true);
        var performance = dialog.TextField("学生表现", existing?.Performance ?? "", 3000, multiline: true);
        var homework = dialog.TextField("课后作业", existing?.Homework ?? "", 3000, multiline: true);
        var nextFocus = dialog.TextField("下次重点（选填）", existing?.NextFocus ?? "", 3000, multiline: true);
        dialog.AddAction("整理课堂笔记", () =>
        {
            var ai = new AiFeedbackWindow(dialog, api, detail.Lesson.LessonId);
            if (ai.ShowDialog() != true || ai.Suggestion is not { } suggestion) return;
            content.Text = suggestion.Content;
            performance.Text = suggestion.Performance;
            homework.Text = suggestion.Homework;
            nextFocus.Text = suggestion.NextFocus ?? "";
        });
        dialog.AddAction("预览 Markdown", () => FeedbackPreview.Show(dialog, "反馈预览",
            FeedbackPreview.Body(content.Text, performance.Text, homework.Text, nextFocus.Text)));
        if (existing is not null)
            dialog.AddAction("管理附件", () => new FeedbackAttachmentsWindow(dialog, api, detail.Lesson.LessonId, true).ShowDialog());
        dialog.AddAction("从模板库插入", () =>
        {
            var library = new FeedbackTemplateWindow(dialog, api, detail.Lesson.Subject);
            if (library.ShowDialog() != true || library.Selection is not { } template) return;
            content.Text = template.Content;
            performance.Text = template.Performance;
            homework.Text = template.Homework;
            nextFocus.Text = template.NextFocus ?? "";
        });
        dialog.AddAsyncAction("新建共享模板", () => CreateFeedbackTemplateAsync(dialog, detail.Lesson.Subject));
        FeedbackRequest? request = null;
        dialog.Validate = () => request = new(FormDialog.Required(content, "课堂内容"),
            FormDialog.Required(performance, "学生表现"), FormDialog.Required(homework, "课后作业"), nextFocus.Text.Trim());
        await SaveLessonFormAsync(dialog, detail.Lesson.LessonId,
            () => api.SaveFeedbackAsync(detail.Lesson.LessonId, request!, existing is null), "反馈草稿已保存。");
    }

    private int? ReportTeacher => IsAdmin && TeacherFilter.SelectedItem is TeacherDto { Id: > 0 } teacher ? teacher.Id : null;

    private async void QueryReport_Click(object sender, RoutedEventArgs e) => await RunAsync(ReloadReportAsync);
    private async Task ReloadReportAsync()
    {
        var filter = ReadReportFilter();
        var report = await api.ReportAsync(MonthField.Text.Trim(), ReportTeacher, filter);
        SummaryGrid.ItemsSource = report.Summary;
        ReportLessonGrid.ItemsSource = report.Lessons;
        ReportChangeGrid.ItemsSource = report.Changes;
        reportNeedsRefresh = false;
        if (filter.NeedsCheck || filter.LessonId.HasValue || !string.IsNullOrEmpty(filter.StudentSearch))
            ReportTabs.SelectedIndex = 1;
        var scope = ReportTeacher.HasValue || !IsAdmin ? report.Summary.Single().TeacherName : "全部教师";
        ReportTotals.Text = $"{report.Month}  ·  {scope}  ·  授课 {report.Summary.Sum(s => s.HeldCount)} 节 / {report.Summary.Sum(s => s.HeldMinutes)} 分钟  ·  发放 {report.Summary.Sum(s => s.FeedbackDeliveredCount)} 份" +
            (report.Lessons.Count == 0 && report.Changes.Count == 0 ? " · 没有匹配的课节或变更" : "");
    }

    private async void ExportReport_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await ReloadReportAsync();
        var month = MonthField.Text.Trim();
        var dialog = new SaveFileDialog
        {
            Title = "保存授课月报", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx", FileName = $"课有回响-{month}-月报.xlsx"
        };
        if (dialog.ShowDialog(this) != true) return;
        await File.WriteAllBytesAsync(dialog.FileName, await api.ExportAsync(month, ReportTeacher, ReadReportFilter()));
        WorkspaceStatus.Text = $"已导出 {Path.GetFileName(dialog.FileName)}";
    });

    private void ActionButton(Panel panel, string text, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 7, 6) };
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Click += async (_, _) => await RunAsync(action);
        panel.Children.Add(button);
    }

    private Task ConfirmActionAsync(string title, string prompt, int id, Func<Task> action, string result) =>
        Ask(title, prompt) ? MutateLessonAsync(id, action, result) : Task.CompletedTask;

    private bool Ask(string title, string prompt) =>
        MessageBox.Show(this, prompt, title, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private async Task SaveLessonFormAsync(FormDialog dialog, int lessonId, Func<Task> save, string result)
    {
        dialog.SaveAsync = async () =>
        {
            await save();
            return true;
        };
        if (dialog.ShowDialog() != true) return;
        if (lessonOrigin == Page.Report) reportNeedsRefresh = true;
        await ReloadLessonsAsync(lessonId);
        ShowWorkspaceResult(result);
    }
    private async Task MutateLessonAsync(int id, Func<Task> action, string result)
    {
        await action();
        if (lessonOrigin == Page.Report) reportNeedsRefresh = true;
        await ReloadLessonsAsync(id);
        ShowWorkspaceResult(result);
    }

    private void ShowWorkspaceResult(string message)
    {
        WorkspaceFeedback.Background = (Brush)FindResource("ChangedSurface");
        WorkspaceStatus.Foreground = (Brush)FindResource("Green");
        WorkspaceStatus.Text = message;
        WorkspaceMotion.Reveal(WorkspaceFeedback);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        SignInError.Text = "";
        WorkspaceStatus.Text = session is null ? "" : "正在加载…";
        WorkspaceStatus.Foreground = (Brush)FindResource("Muted");
        WorkspaceFeedback.Background = Brushes.Transparent;
        WorkspaceProgress.Visibility = VisibleWhen(session is not null);
        WorkspaceProgress.IsIndeterminate = SystemParameters.ClientAreaAnimation;
        WorkspaceProgress.Value = 35;
        WorkspaceRetry.Visibility = Visibility.Collapsed;
        SignInView.IsEnabled = WorkspaceView.IsEnabled = false;
        try
        {
            await action();
        }
        catch (ApiFailure failure)
        {
            if (failure.Status == HttpStatusCode.Unauthorized && session is not null) SignOut();
            SetError(failure.Message);
        }
        catch (HttpRequestException)
        {
            SetError("暂时无法连接教务服务，请重试。");
            if (session is null) _ = CheckServiceAsync();
            else WorkspaceRetry.Visibility = Visibility.Visible;
        }
        catch (TaskCanceledException)
        {
            SetError("请求超时，请重试。");
            if (session is not null) WorkspaceRetry.Visibility = Visibility.Visible;
        }
        catch (IOException ex) { SetError($"保存文件失败。{ex.Message}"); }
        catch (UnauthorizedAccessException) { SetError("没有权限写入所选保存位置。"); }
        catch (InvalidOperationException ex) { SetError(ex.Message); }
        finally
        {
            busy = false;
            if (WorkspaceStatus.Text == "正在加载…") WorkspaceStatus.Text = "";
            WorkspaceProgress.Visibility = Visibility.Collapsed;
            WorkspaceProgress.IsIndeterminate = false;
            SignInView.IsEnabled = WorkspaceView.IsEnabled = true;
            if (session is null) PasswordField.Focus();
        }
    }

    private void SetError(string text)
    {
        if (session is null) SignInError.Text = text;
        else
        {
            WorkspaceStatus.Foreground = (Brush)FindResource("Danger");
            WorkspaceFeedback.Background = (Brush)FindResource("ErrorSurface");
            WorkspaceStatus.Text = text;
        }
    }

    private sealed record Outcome(string Name, AttendanceResult Result);
}
