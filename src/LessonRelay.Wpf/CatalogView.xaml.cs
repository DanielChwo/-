using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class CatalogView : UserControl
{
    private static readonly TimeZoneInfo SchoolZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SchoolZone).DateTime);

    private readonly LessonRelayApiClient api;
    private readonly int? selfTeacherId;
    private readonly Window owner;
    private int? hiddenStudentId;
    private bool initialized;
    private bool teacherMode;
    private bool busy;
    private int? personId;
    private StudentDto? student;
    private TeacherProfileDto? teacher;
    private DateOnly weekStart = Monday(Today);

    internal CatalogView(Window owner, LessonRelayApiClient api, int? teacherId = null)
    {
        this.api = api;
        selfTeacherId = teacherId;
        teacherMode = teacherId.HasValue;
        InitializeComponent();
        this.owner = owner;
        WeekField.SelectedDate = weekStart.ToDateTime(TimeOnly.MinValue);
        if (teacherId.HasValue)
        {
            DetailPane.Visibility = Visibility.Visible;
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            ClosePersonButton.Visibility = Visibility.Collapsed;
            ListColumn.Width = new GridLength(0);
            GapColumn.Width = new GridLength(0);
            PeoplePane.Visibility = Visibility.Collapsed;
        }

    }

    public event Action<int>? LessonRequested;
    public event Action? SessionExpired;
    public async Task OpenAsync()
    {
        if (initialized) return;
        await RefreshAsync();
    }

    public Task RefreshAsync() => RunAsync(async () =>
    {
        await ReloadPeopleAsync();
        initialized = true;
    });

    private async void StudentsTab_Click(object sender, RoutedEventArgs e) => await RunAsync(() => SwitchAsync(false));
    private async void TeachersTab_Click(object sender, RoutedEventArgs e) => await RunAsync(() => SwitchAsync(true));
    private async void Search_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ReloadPeopleAsync());
    private async void SearchField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RunAsync(() => ReloadPeopleAsync());
    }

    private async void StudentFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !teacherMode && !busy) await RunAsync(() => ReloadPeopleAsync());
    }

    private async Task SwitchAsync(bool teachers)
    {
        if (teacherMode == teachers) return;
        teacherMode = teachers;
        personId = null;
        SearchField.Clear();
        ClosePersonDetail();
        await ReloadPeopleAsync();
    }

    private async Task ReloadPeopleAsync(int? selectedId = null)
    {
        if (selfTeacherId is int ownId)
        {
            await LoadPersonAsync(ownId);
            return;
        }

        StudentsTab.Style = (Style)FindResource(teacherMode ? "QuietButton" : "SelectedTabButton");
        TeachersTab.Style = (Style)FindResource(teacherMode ? "SelectedTabButton" : "QuietButton");
        AddStudentButton.Visibility = StudentFilters.Visibility = teacherMode ? Visibility.Collapsed : Visibility.Visible;
        PeopleGrid.Columns[0].Header = teacherMode ? "教师编号" : "学生编号";
        SearchHint.Text = teacherMode ? "按姓名、教师编号或邮箱查找" : "按姓名或学生编号查找";
        var term = SearchField.Text.Trim();
        PersonRow[] rows;
        if (teacherMode)
        {
            var teachers = await api.FindTeachersAsync(term);
            rows = teachers.Select((t, index) => new PersonRow(t.Id, t.TeacherNumber, t.Name,
                t.IsSchedulable ? "可排课" : "待配置或停用", index)).ToArray();
        }
        else
        {
            bool? active = StudentFilter.SelectedIndex switch { 1 => true, 2 => false, _ => null };
            var students = await api.FindStudentsAsync(term, active);
            rows = students.Select((s, index) => new PersonRow(s.Id, s.StudentNumber, s.Name,
                s.IsActive ? StudentEditor.StatusText(s.StudyStatus) : "已停用", index)).ToArray();
        }

        RecordCount.Text = $"共 {rows.Length} 条";
        CatalogEmpty.Text = term.Length > 0 || !teacherMode && StudentFilter.SelectedIndex > 0
            ? "没有找到匹配的档案。请调整搜索词或档案状态。"
            : (teacherMode ? "暂无教师档案。" : "暂无学生档案，点击「新增学生」开始录入。");
        CatalogEmpty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var preferred = selectedId ?? (PeopleGrid.SelectedItem as PersonRow)?.Id;
        var sort = PeopleGrid.Items.SortDescriptions.ToArray();
        var columns = PeopleGrid.Columns.Select(c => c.SortDirection).ToArray();
        PeopleGrid.ItemsSource = rows;
        using (PeopleGrid.Items.DeferRefresh())
            foreach (var item in sort) PeopleGrid.Items.SortDescriptions.Add(item);
        for (var i = 0; i < columns.Length; i++) PeopleGrid.Columns[i].SortDirection = columns[i];
        var selected = rows.FirstOrDefault(r => r.Id == preferred);
        PeopleGrid.SelectedItem = selected;
        if (selected is null) ClosePersonDetail();
        else if (selectedId.HasValue || DetailPane.Visibility == Visibility.Visible)
        {
            if (selectedId.HasValue)
            {
                PeopleGrid.ScrollIntoView(selected);
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (PeopleGrid.ItemContainerGenerator.ContainerFromItem(selected) is DataGridRow row) WorkspaceMotion.Reveal(row);
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            await LoadPersonAsync(selected.Id);
        }
    }

    private async void PeopleGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || busy) return;
        await RunAsync(() => LoadPersonAsync((PeopleGrid.SelectedItem as PersonRow)?.Id));
    }

    private async void OpenPerson_Click(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(PeopleGrid, source) is not DataGridRow) return;
        if (PeopleGrid.SelectedItem is PersonRow row) await RunAsync(() => LoadPersonAsync(row.Id));
    }

    private void PeopleGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenPerson_Click(sender, e);
        }
        else if (e.Key == Key.Escape && DetailPane.Visibility == Visibility.Visible && !selfTeacherId.HasValue)
        {
            e.Handled = true;
            ClosePerson_Click(sender, e);
        }
    }

    private void ClosePerson_Click(object sender, RoutedEventArgs e)
    {
        var offset = WorkspaceMotion.ScrollViewerFor(PeopleGrid)?.VerticalOffset;
        ClosePersonDetail();
        PeopleGrid.Focus();
        if (offset is double position)
            _ = Dispatcher.InvokeAsync(() => WorkspaceMotion.ScrollViewerFor(PeopleGrid)?.ScrollToVerticalOffset(position),
                System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ClosePersonDetail()
    {
        if (selfTeacherId.HasValue) return;
        DetailPane.Visibility = Visibility.Collapsed;
        GapColumn.Width = DetailColumn.Width = new GridLength(0);
        personId = null;
    }
    private async Task LoadPersonAsync(int? id)
    {
        personId = null;
        student = null;
        teacher = null;
        EmptyDetail.Visibility = Visibility.Visible;
        DetailContent.Visibility = Visibility.Collapsed;
        if (id is not int current) { ClosePersonDetail(); return; }
        var opening = DetailPane.Visibility != Visibility.Visible;
        DetailPane.Visibility = Visibility.Visible;
        if (!selfTeacherId.HasValue)
        {
            ListColumn.Width = new GridLength(42, GridUnitType.Star);
            GapColumn.Width = new GridLength(12);
            DetailColumn.Width = new GridLength(58, GridUnitType.Star);
            if (opening) WorkspaceMotion.OpenPane(DetailPane);
        }
        EmptyDetail.Text = "正在加载档案…";

        if (teacherMode)
        {
            teacher = await api.TeachingProfileAsync(current);
            PersonName.Text = teacher.DisplayName;
            PersonState.Text = teacher.IsSchedulable ? "可排课" : "尚不可排课";
            PersonDescription.Text = $"可授科目  {string.Join("、", teacher.Subjects.DefaultIfEmpty("待配置"))}\n" +
                $"排课备注  {OrDash(teacher.SchedulingNotes)}";
        }
        else
        {
            student = await api.StudentAsync(current);
            PersonName.Text = student.DisplayName;
            PersonState.Text = $"{(student.IsActive ? "档案启用" : "档案停用")}  ·  {StudentEditor.StatusText(student.StudyStatus)}";
            PersonDescription.Text = $"备注  {OrDash(student.Notes)}";
            ActiveButton.Content = student.IsActive ? "停用档案" : "恢复档案";
        }

        personId = current;
        EditProfileButton.Visibility = selfTeacherId.HasValue ? Visibility.Collapsed : Visibility.Visible;
        EditProfileButton.Content = teacherMode ? "编辑教学资料" : "编辑学生档案";
        ActiveButton.Visibility = DeleteButton.Visibility = teacherMode ? Visibility.Collapsed : Visibility.Visible;
        await ReloadWindowsAsync();
        RelatedGrid.ItemsSource = (await api.RelatedLessonsAsync(teacherMode, current)).Select(l => new LinkedLessonRow(l)).ToArray();
        EmptyDetail.Visibility = Visibility.Collapsed;
        DetailContent.Visibility = Visibility.Visible;
    }

    private async void AddStudent_Click(object sender, RoutedEventArgs e) => await RunAsync(() => EditStudentAsync(null));

    private async void EditProfile_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (teacher is not { } current)
        {
            if (student is not null) await EditStudentAsync(student);
            return;
        }

        var form = new FormDialog(owner, "编辑教学资料");
        var subjects = form.TextField("可授科目（每行一项）", string.Join(Environment.NewLine, current.Subjects), 5200, multiline: true);
        var notes = form.TextField("排课备注（选填）", current.SchedulingNotes, multiline: true);
        TeacherProfileRequest? request = null;
        form.Validate = () =>
        {
            var names = subjects.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (names.Length > 64 || names.Any(s => s.Length > 80))
                throw new InvalidOperationException("最多填写 64 个科目，每项最多 80 个字符。");
            request = new(names, notes.Text);
        };
        form.SaveAsync = async () =>
        {
            await api.UpdateTeachingProfileAsync(current.Id, request!);
            return true;
        };
        if (form.ShowDialog() != true) return;
        await ReloadPeopleAsync(current.Id);
        StatusText.Text = "教学资料已更新。";
    });

    private async Task EditStudentAsync(StudentDto? existing)
    {
        if (StudentEditor.Show(owner, api, existing) is not { } saved) return;
        await LocateStudentAsync(saved.Id);
        if (hiddenStudentId is null) StatusText.Text = existing is null ? "已添加学生。" : "学生档案已保存。";
    }

    public async Task LocateStudentAsync(int id)
    {
        await ReloadPeopleAsync(id);
        hiddenStudentId = PeopleGrid.SelectedItem is PersonRow selected && selected.Id == id ? null : id;
        RevealStudent.Visibility = hiddenStudentId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (hiddenStudentId.HasValue) StatusText.Text = "已添加，当前筛选未显示";
    }

    private async void RevealStudent_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (hiddenStudentId is not int id) return;
        SearchField.Clear();
        StudentFilter.SelectedIndex = 0;
        await LocateStudentAsync(id);
        if (hiddenStudentId is null) StatusText.Text = "已定位新学生。";
    });

    private async void RetryPeople_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void ToggleStudent_Click(object sender, RoutedEventArgs e)
    {
        if (student is not { } current) return;
        await RunAsync(async () =>
        {
            if (current.IsActive)
            {
                if (!Ask($"停用 {current.DisplayName} 的档案？", "停用档案")) return;
                await api.DeactivateStudentAsync(current.Id);
            }
            else
            {
                await api.RestoreStudentAsync(current.Id);
            }
            await ReloadPeopleAsync(current.Id);
            StatusText.Text = current.IsActive ? "学生档案已停用。" : "学生档案已恢复。";
        });
    }

    private async void DeleteStudent_Click(object sender, RoutedEventArgs e)
    {
        if (student is not { } current) return;
        await RunAsync(async () =>
        {
            if (!Ask($"删除 {current.DisplayName} 的档案？", "删除档案")) return;
            await api.DeleteStudentAsync(current.Id);
            await ReloadPeopleAsync();
            StatusText.Text = "学生档案已删除。";
        });
    }

    private async void PreviousWeek_Click(object sender, RoutedEventArgs e) => await RunAsync(() => SelectWeekAsync(weekStart.AddDays(-7)));
    private async void NextWeek_Click(object sender, RoutedEventArgs e) => await RunAsync(() => SelectWeekAsync(weekStart.AddDays(7)));
    private async void WeekField_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || busy || WeekField.SelectedDate is not DateTime day) return;
        await RunAsync(() => SelectWeekAsync(DateOnly.FromDateTime(day)));
    }

    private Task SelectWeekAsync(DateOnly day)
    {
        weekStart = Monday(day);
        WeekField.SelectedDate = weekStart.ToDateTime(TimeOnly.MinValue);
        return ReloadWindowsAsync();
    }

    private async Task ReloadWindowsAsync()
    {
        if (personId is not int id) return;
        var windows = await api.AvailabilityAsync(teacherMode, id, weekStart);
        AvailabilityGrid.ItemsSource = windows;
        AvailabilityGrid.SelectedItem = null;
        EditWindowButton.IsEnabled = DeleteWindowButton.IsEnabled = false;
        WeekLabel.Text = $"{weekStart:yyyy-MM-dd} 至 {weekStart.AddDays(6):yyyy-MM-dd}  ·  {windows.Count} 个可用时段";
    }

    private void AvailabilityGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        EditWindowButton.IsEnabled = DeleteWindowButton.IsEnabled = AvailabilityGrid.SelectedItem is AvailabilityWindowDto;

    private async void AddWindow_Click(object sender, RoutedEventArgs e) => await RunAsync(() => SaveWindowAsync(null));
    private async void EditWindow_Click(object sender, RoutedEventArgs e)
    {
        if (AvailabilityGrid.SelectedItem is AvailabilityWindowDto current)
            await RunAsync(() => SaveWindowAsync(current));
    }

    private async void DeleteWindow_Click(object sender, RoutedEventArgs e)
    {
        if (personId is not int id || AvailabilityGrid.SelectedItem is not AvailabilityWindowDto current) return;
        await RunAsync(async () =>
        {
            var affected = await api.PreviewAvailabilityAsync(teacherMode, id, current.Id, null);
            if (!ConfirmImpact("删除可用时段", affected, $"删除 {current.Date:yyyy-MM-dd} {current.Start:HH:mm}–{current.End:HH:mm}？")) return;
            var result = await api.ChangeAvailabilityAsync(teacherMode, id, current.Id, null);
            await ReloadWindowsAsync();
            StatusText.Text = ChangeStatus("可用时段已删除。", result.AffectedLessons.Count);
        });
    }

    private async Task SaveWindowAsync(AvailabilityWindowDto? existing)
    {
        if (personId is not int id) return;

        var form = new FormDialog(owner, existing is null ? "添加可用时段" : "修改可用时段");
        var defaultDate = Monday(Today) == weekStart ? Today : weekStart;
        var day = form.TextField("日期  yyyy-MM-dd", (existing?.Date ?? defaultDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 10);
        var start = form.TextField("开始时间  HH:mm", (existing?.Start ?? new TimeOnly(9, 0)).ToString("HH:mm", CultureInfo.InvariantCulture), 5);
        var end = form.TextField("结束时间  HH:mm（00:00 表示次日零点）", (existing?.End ?? new TimeOnly(12, 0)).ToString("HH:mm", CultureInfo.InvariantCulture), 5);
        AvailabilityRequest? request = null;
        form.Validate = () =>
        {
            if (!DateOnly.TryParseExact(day.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                date.Year is < 2000 or > 9998)
                throw new InvalidOperationException("日期格式应为 yyyy-MM-dd。");
            if (!TimeOnly.TryParseExact(start.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startTime) ||
                !TimeOnly.TryParseExact(end.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime) ||
                (endTime <= startTime && !(endTime == TimeOnly.MinValue && startTime != TimeOnly.MinValue)))
                throw new InvalidOperationException("请按 HH:mm 填写时间，结束时间须晚于开始时间。");
            request = new(date, startTime, endTime);
        };
        var affectedCount = 0;
        form.SaveAsync = async () =>
        {
            if (existing is null) await api.AddAvailabilityAsync(teacherMode, id, request!);
            else
            {
                var affected = await api.PreviewAvailabilityAsync(teacherMode, id, existing.Id, request);
                if (affected.Count != 0 && !ConfirmImpact("修改可用时段", affected)) return false;
                var result = await api.ChangeAvailabilityAsync(teacherMode, id, existing.Id, request);
                affectedCount = result.AffectedLessons.Count;
            }
            return true;
        };
        if (form.ShowDialog() != true || request is null) return;
        await SelectWeekAsync(request.Date);
        StatusText.Text = ChangeStatus("可用时段已保存。", affectedCount);
    }

    private bool ConfirmImpact(string title, IReadOnlyList<RelatedLessonDto> affected, string optionalPrompt = "")
    {
        if (affected.Count == 0) return optionalPrompt == "" || Ask(optionalPrompt, title);
        var list = string.Join("\n", affected.Take(8).Select(l => $"#{l.LessonId}  {l.Subject}  {l.Start:MM-dd HH:mm}  {l.StudentName}"));
        if (affected.Count > 8) list += $"\n还有 {affected.Count - 8} 节";
        var prompt = $"以下 {affected.Count} 节课与调整后的可用时段不一致，保存后可在课表中发起调课。\n\n{list}\n\n继续{title}？";
        return Ask(prompt, title);
    }

    private void RelatedGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (busy || RelatedGrid.SelectedItem is not LinkedLessonRow linked) return;
        LessonRequested?.Invoke(linked.LessonId);
    }

    private bool Ask(string prompt, string label) =>
        MessageBox.Show(owner, prompt, label, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private async Task RunAsync(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        Workspace.IsEnabled = RevealStudent.IsEnabled = false;
        RetryPeople.Visibility = Visibility.Collapsed;
        StatusText.Text = "正在处理…";
        StatusText.Foreground = (Brush)FindResource("Muted");
        try
        {
            await operation();
        }
        catch (ApiFailure ex) when (ex.Status == HttpStatusCode.Unauthorized)
        {
            SessionExpired?.Invoke();
        }
        catch (ApiFailure ex) { Error(ex.Message); }
        catch (HttpRequestException) { Error("连接 API 失败，请检查后端是否启动。"); }
        catch (TaskCanceledException) { Error("请求超时，请重试。"); }
        catch (InvalidOperationException ex) { Error(ex.Message); }
        finally
        {
            busy = false;
            Workspace.IsEnabled = RevealStudent.IsEnabled = true;
            if (StatusText.Text == "正在处理…") StatusText.Text = "";
        }
    }

    private void Error(string message)
    {
        RetryPeople.Visibility = Visibility.Visible;
        StatusText.Foreground = (Brush)FindResource("Danger");
        StatusText.Text = message;
    }

    private static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    private static string OrDash(string value) => value.Length == 0 ? "—" : value;
    private static string ChangeStatus(string prefix, int count) => count == 0 ? prefix : $"{prefix} 有 {count} 节课需要检查。";
    private sealed record PersonRow(int Id, string Number, string Name, string State, int NumberOrder = 0);

    private sealed record LinkedLessonRow(RelatedLessonDto Lesson)
    {
        public int LessonId => Lesson.LessonId;
        public string Subject => Lesson.Subject;
        public string StudentName => Lesson.StudentName;
        public string TeacherName => Lesson.TeacherName;
        public DateTime Start => Lesson.Start;
        public string Status => Lesson.IsCancelled ? "已取消" : "有效";
    }
}
