using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class SchedulingWindow : Window
{
    private readonly LessonRelayApiClient api;
    private ScheduleDraftDto? draft;
    private Dictionary<int, string> draftIssues = [];
    private bool busy;

    internal SchedulingWindow(Window owner, LessonRelayApiClient api)
    {
        this.api = api;
        InitializeComponent();
        Owner = owner;
        Width = Math.Clamp(SystemParameters.WorkArea.Width - 40, MinWidth, Width);
        Height = Math.Clamp(SystemParameters.WorkArea.Height - 40, MinHeight, Height);

        StatusFilter.ItemsSource = new[]
        {
            new LabeledValue<string>("待排", "pending"), new LabeledValue<string>("已完成", "complete"),
            new LabeledValue<string>("已归档", "archived"), new LabeledValue<string>("全部", "all")
        };
        StatusFilter.SelectedIndex = 0;
        AlgorithmPicker.ItemsSource = new[]
        {
            new LabeledValue<SchedulingAlgorithm>("OR-Tools", SchedulingAlgorithm.OrTools),
            new LabeledValue<SchedulingAlgorithm>("候选少优先", SchedulingAlgorithm.Baseline)
        };
        AlgorithmPicker.SelectedIndex = 0;
        Loaded += async (_, _) => await RunAsync(async () =>
        {
            await ReloadDemandsAsync();
            await ReloadDraftListAsync();
        }, "正在加载排课工作台…");
    }

    public int? SelectedLessonId { get; private set; }
    public bool SessionExpired { get; private set; }

    private SchedulingDemandRow? SelectedDemand => DemandGrid.SelectedItem as SchedulingDemandRow;
    private SchedulingLessonRow? SelectedItem => (DraftTabs.SelectedItem == UnscheduledTab
        ? UnscheduledGrid.SelectedItem : ScheduledGrid.SelectedItem) as SchedulingLessonRow;
    private SchedulingAlgorithm SelectedAlgorithm => (AlgorithmPicker.SelectedItem as LabeledValue<SchedulingAlgorithm>)?.Value
        ?? SchedulingAlgorithm.OrTools;

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        await ReloadDemandsAsync();
        await ReloadDraftListAsync(draft?.Id);
        ShowStatus("工作台已刷新。");
    });

    private async void Search_Click(object sender, RoutedEventArgs e) => await RunAsync(() => ReloadDemandsAsync());

    private async void AddStudent_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (await StudentEditor.CreateAsync(this, api) is { } student)
            ShowStatus($"已新增学生 {student.DisplayName}，可在新增需求时选择。");
    });

    private void DateFilter_ValidationError(object sender, DatePickerDateValidationErrorEventArgs e)
    {
        e.ThrowException = false;
        ShowStatus("请输入有效日期，或从日历中选择日期。", error: true);
    }
    private async void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RunAsync(() => ReloadDemandsAsync());
    }

    private async Task ReloadDemandsAsync(int? selectedId = null, bool selectSaved = false)
    {
        var currentId = selectedId ?? SelectedDemand?.Record.Id;
        var checkedIds = DemandGrid.Items.OfType<SchedulingDemandRow>().Where(r => r.IsChecked)
            .Select(r => r.Record.Id).ToHashSet();
        if (selectSaved && selectedId is int savedId) checkedIds.Add(savedId);
        var status = (StatusFilter.SelectedItem as LabeledValue<string>)?.Value ?? "pending";
        var from = FromFilter.SelectedDate is DateTime start ? DateOnly.FromDateTime(start) : (DateOnly?)null;
        var to = ToFilter.SelectedDate is DateTime end ? DateOnly.FromDateTime(end) : (DateOnly?)null;
        if (from > to) throw new InvalidOperationException("查询起始日期不能晚于结束日期。");

        var records = await api.SchedulingRequestsAsync(SubjectSearch.Text.Trim(), from, to, status);
        var student = StudentSearch.Text.Trim();
        var rows = records.Where(r => student.Length == 0 || r.StudentName.Contains(student, StringComparison.OrdinalIgnoreCase)
                || r.StudentNumber.Contains(student, StringComparison.OrdinalIgnoreCase))
            .Select(r => new SchedulingDemandRow(r) { IsChecked = checkedIds.Contains(r.Id) })
            .ToArray();
        foreach (var row in rows) row.PropertyChanged += (_, _) => UpdateSelectionSummary();
        DemandGrid.ItemsSource = rows;
        DemandGrid.SelectedItem = rows.FirstOrDefault(r => r.Record.Id == currentId) ?? rows.FirstOrDefault();
        ShowDemand();
        UpdateSelectionSummary();
    }

    private void DemandGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) ShowDemand();
    }

    private void ShowDemand()
    {
        var record = SelectedDemand?.Record;
        EditDemandButton.IsEnabled = record is { IsArchived: false };
        DeleteDemandButton.IsEnabled = record is { PublishedItems: 0 };
        ArchiveDemandButton.IsEnabled = record is { IsArchived: false, PublishedItems: > 0 };
        if (record is null)
        {
            DemandDetails.Text = "请选择需求查看限制与偏好。";
            return;
        }

        var teacher = record.TeacherName is { } name ? SchedulingText.Person(name, record.TeacherNumber) : "任意有资格的教师";
        var days = record.ExcludedDays.Length == 0 ? "不限日期" : $"避开 {SchedulingText.Days(record.ExcludedDays)}";
        var time = record.Earliest.HasValue || record.Latest.HasValue
            ? $" · 可排 {SchedulingText.Time(record.Earliest)} 至 {SchedulingText.Time(record.Latest)}" : "";
        DemandDetails.Text = $"{record.StartDate:yyyy-MM-dd} 至 {record.EndDate:yyyy-MM-dd} · 每周 {record.LessonsPerWeek} 节 · 每节 {record.Minutes} 分钟" +
            $"\n{teacher} · {days}{time}" + (record.PreferAfternoon ? " · 偏好下午" : "") +
            $"\n{(record.IsArchived ? "已归档 · " : "")}已发布 {record.PublishedItems}/{record.TotalItems} 节" +
            (record.Notes.Length > 0 ? $"\n{record.Notes}" : "");
    }

    private void UpdateSelectionSummary()
    {
        var rows = DemandGrid.Items.OfType<SchedulingDemandRow>().ToArray();
        var checkedCount = rows.Count(r => r.IsChecked);
        var items = rows.Where(r => r.IsChecked).Sum(r => r.Remaining);
        SelectionSummary.Text = $"{rows.Length} 条需求 · 已勾选 {checkedCount} 条 / {items} 个待排项";
        CreateDraftButton.IsEnabled = CompareButton.IsEnabled = checkedCount > 0;
    }

    private void SelectAllDemands_Click(object sender, RoutedEventArgs e)
    {
        var rows = DemandGrid.Items.OfType<SchedulingDemandRow>().Where(r => r.CanSchedule).ToArray();
        var check = rows.Any(r => !r.IsChecked);
        foreach (var row in rows) row.IsChecked = check;
    }

    private int[] SelectedRequestIds()
    {
        var ids = DemandGrid.Items.OfType<SchedulingDemandRow>().Where(r => r.IsChecked)
            .Select(r => r.Record.Id).ToArray();
        if (ids.Length == 0) throw new InvalidOperationException("请先勾选至少一条可排需求。");
        if (ids.Length > 60) throw new InvalidOperationException("每次最多选择 60 条需求。");
        return ids;
    }

    private async void NewDemand_Click(object sender, RoutedEventArgs e) => await RunAsync(() => EditDemandAsync(null));
    private async void EditDemand_Click(object sender, RoutedEventArgs e) => await RunAsync(() => EditDemandAsync(SelectedDemand?.Record));
    private async void DemandGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedDemand?.Record is { IsArchived: false } record && ClickedDataRow(e))
            await RunAsync(() => EditDemandAsync(record));
    }

    private async Task EditDemandAsync(SchedulingRequestDto? existing)
    {
        var studentsTask = api.FindStudentsAsync();
        var teachersTask = api.FindTeachersAsync();
        await Task.WhenAll(studentsTask, teachersTask);
        var students = studentsTask.Result.Where(s => s.IsSchedulable || s.Id == existing?.StudentId).ToArray();
        var teachers = teachersTask.Result.Where(t => t.IsSchedulable || t.Id == existing?.TeacherId).ToArray();
        var input = SchedulingDialogs.EditDemand(this, api, existing, students, teachers);
        if (input is null) return;
        var saved = existing is null ? await api.AddSchedulingRequestAsync(input)
            : await api.UpdateSchedulingRequestAsync(existing.Id, new UpdateSchedulingRequest(existing.Version, input));
        if (draft is not null) DisplayDraft(await api.ScheduleDraftAsync(draft.Id), SelectedItem?.Record.Id);
        await ReloadDemandsAsync(saved.Id, selectSaved: existing is null);
        var update = existing is null ? "需求已新增。" : $"需求已保存（版本 {saved.Version}）。";
        ShowStatus(draft?.HasStaleRequests == true ? update + " 请重新求解或复查当前草案。" : update);
    }

    private async void DeleteDemand_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var record = SelectedDemand?.Record;
        if (record is null || !Ask("删除需求", $"删除 {SelectedDemand!.Student}的「{record.Subject}」需求？")) return;
        await api.DeleteSchedulingRequestAsync(record.Id);
        await ReloadDemandsAsync();
        ShowStatus("需求已删除。");
    });

    private async void ArchiveDemand_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var record = SelectedDemand?.Record;
        if (record is null || !Ask("归档需求", $"归档 {SelectedDemand!.Student}的「{record.Subject}」需求？已发布课节仍可回查。")) return;
        await api.ArchiveSchedulingRequestAsync(record.Id);
        await ReloadDemandsAsync();
        if (draft is not null) DisplayDraft(await api.ScheduleDraftAsync(draft.Id), SelectedItem?.Record.Id);
        ShowStatus("需求已归档。");
    });

    private async void Excel_Click(object sender, RoutedEventArgs e) => await RunAsync(() => OpenIntakeAsync(IntakeMode.Excel));
    private async void Message_Click(object sender, RoutedEventArgs e) => await RunAsync(() => OpenIntakeAsync(IntakeMode.Message));

    private async Task OpenIntakeAsync(IntakeMode mode)
    {
        var window = new IntakeWindow(this, api, mode);
        window.ShowDialog();
        if (!window.Changed) return;
        await ReloadDemandsAsync();
        ShowStatus("需求列表已更新。");
    }

    private async Task ReloadDraftListAsync(int? selectedId = null, ScheduleDraftDto? detail = null)
    {
        var selectedItemId = SelectedItem?.Record.Id;
        var rows = (await api.ScheduleDraftsAsync()).Select(d => new SchedulingDraftRow(d)).ToArray();
        var selected = rows.FirstOrDefault(r => r.Record.Id == (selectedId ?? draft?.Id)) ?? rows.FirstOrDefault();
        DraftPicker.ItemsSource = rows;
        DraftPicker.SelectedItem = selected;
        if (selected is null) DisplayDraft(null);
        else
        {
            var record = detail?.Id == selected.Record.Id ? detail : await api.ScheduleDraftAsync(selected.Record.Id);
            DisplayDraft(record, selectedItemId);
        }
    }

    private async void DraftPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || busy || DraftPicker.SelectedItem is not SchedulingDraftRow row) return;
        await RunAsync(async () =>
        {
            DisplayDraft(await api.ScheduleDraftAsync(row.Record.Id));
        }, "正在加载课表草案…");
    }

    private void DisplayDraft(ScheduleDraftDto? record, int? selectedItemId = null, bool keepIssues = false)
    {
        draft = record;
        if (!keepIssues) draftIssues = [];
        var rows = (record?.Items ?? []).Select(row => new SchedulingLessonRow(row, draftIssues.GetValueOrDefault(row.Id))).ToArray();
        var scheduled = rows.Where(r => r.Record.Start.HasValue).OrderBy(r => r.Record.Start)
            .ThenBy(r => r.Record.TeacherName).ThenBy(r => r.Record.StudentName).ToArray();
        var unplanned = rows.Where(r => !r.Record.Start.HasValue).OrderBy(r => r.Record.WeekStart)
            .ThenBy(r => r.Record.StudentName).ThenBy(r => r.Record.Ordinal).ToArray();
        var grouped = new ListCollectionView(scheduled);
        grouped.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SchedulingLessonRow.Day)));
        ScheduledGrid.ItemsSource = grouped;
        UnscheduledGrid.ItemsSource = unplanned;
        ScheduledTab.Header = $"已排课节（{scheduled.Length}）";
        UnscheduledTab.Header = $"未排原因（{unplanned.Length}）";

        if (scheduled.FirstOrDefault(r => r.Record.Id == selectedItemId) is { } scheduledItem)
        {
            ScheduledGrid.SelectedItem = scheduledItem;
            DraftTabs.SelectedItem = ScheduledTab;
        }
        if (unplanned.FirstOrDefault(r => r.Record.Id == selectedItemId) is { } unplannedItem)
        {
            UnscheduledGrid.SelectedItem = unplannedItem;
            DraftTabs.SelectedItem = UnscheduledTab;
        }
        if (record is null)
        {
            DraftMetrics.Text = "勾选需求后生成课表草案。";
            SetDraftNotice(null);
        }
        else
        {
            DraftMetrics.Text = $"{SchedulingText.Algorithm(record.Algorithm)} · 版本 {record.Version} · {SchedulingText.Metrics(record.Metrics)}";
            SetDraftNotice(record.PublishedAt is DateTime published
                ? $"已发布 {record.PublishedLessonIds.Length} 节课 · {published:yyyy-MM-dd HH:mm}。双击课节可回查原有课表。"
                : record.HasStaleRequests ? "草案引用的需求已更新或归档。请重新求解，或另选可排需求生成新草案。" : null);
        }
        UpdateDraftActions();
    }

    private void SetDraftNotice(string? message)
    {
        DraftNotice.Text = message ?? "";
        DraftNotice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateDraftActions()
    {
        var editable = draft is { PublishedAt: null };
        var selected = SelectedItem?.Record;
        DeleteDraftButton.IsEnabled = ResolveButton.IsEnabled = RecheckButton.IsEnabled = editable;
        PublishButton.IsEnabled = editable && draft?.Metrics.Scheduled > 0;
        AdjustButton.IsEnabled = editable && selected is { IsLocked: false };
        AdjustButton.Content = selected is { Start: null } ? "添加课节" : "换时段";
        LockButton.IsEnabled = editable && selected?.Start.HasValue == true;
        LockButton.Content = selected?.IsLocked == true ? "解锁" : "锁定";
        RemoveButton.IsEnabled = editable && selected is { IsLocked: false, Start: not null };
        OpenLessonButton.IsEnabled = selected?.PublishedLessonId.HasValue == true;
    }

    private void DraftItem_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) UpdateDraftActions();
    }

    private void DraftTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && e.Source == DraftTabs) UpdateDraftActions();
    }

    private async void Generate_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var ids = SelectedRequestIds();
        var form = new FormDialog(this, "生成课表草案", "生成");
        var title = form.TextField("草案标题（可空）", maxLength: 80);
        if (form.ShowDialog() != true) return;

        ShowStatus("正在生成候选并求解…");
        var result = await api.CreateScheduleDraftAsync(new CreateScheduleDraft(title.Text.Trim(), ids, SelectedAlgorithm));
        await ReloadDraftListAsync(result.Id, result);
        ShowStatus($"草案已生成。{SchedulingText.Metrics(result.Metrics)}。");
    });

    private async void Compare_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var requestIds = SelectedRequestIds();
        var results = await api.CompareSchedulesAsync(requestIds);
        SchedulingDialogs.ShowComparison(this, results);
        ShowStatus("两种算法使用相同需求完成比较。");
    }, "正在使用两种算法求解…");

    private async void DeleteDraft_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected || !Ask("删除草案", $"确认删除「{selected.Title}」？")) return;
        await api.DeleteScheduleDraftAsync(selected.Id, selected.Version);
        draft = null;
        await ReloadDraftListAsync();
        ShowStatus("草案已删除。");
    });

    private async void DraftItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!ClickedDataRow(e)) return;
        if (SelectedItem?.Record.PublishedLessonId is int lessonId) NavigateToLesson(lessonId);
        else if (AdjustButton.IsEnabled) await RunAsync(SelectOptionAsync);
    }

    private static bool ClickedDataRow(MouseButtonEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        while (node is Visual)
        {
            if (node is DataGridRow) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private async void Adjust_Click(object sender, RoutedEventArgs e) => await RunAsync(SelectOptionAsync);

    private async Task SelectOptionAsync()
    {
        if (draft is not { PublishedAt: null } selected || SelectedItem?.Record is not { IsLocked: false } item) return;
        var options = await api.DraftOptionsAsync(selected.Id, item.Id);
        if (options.Count == 0)
        {
            ShowStatus("当前课项没有可换的合法候选。请查看可用时段或复查草案。");
            return;
        }

        var chosen = SchedulingDialogs.ChooseOption(this, item, options);
        if (chosen is null) return;
        await ApplyChangeAsync(selected, item, new UpdateDraftLesson(selected.Version, DraftLessonAction.Assign, chosen.TeacherId, chosen.Start));
    }

    private async void Lock_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected || SelectedItem?.Record is not { Start: not null } item) return;
        await ApplyChangeAsync(selected, item, new UpdateDraftLesson(selected.Version, DraftLessonAction.SetLock, IsLocked: !item.IsLocked));
    });

    private async void Remove_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected || SelectedItem?.Record is not { IsLocked: false } item) return;
        if (!Ask("移出课节", "把这节安排移回待排？")) return;
        await ApplyChangeAsync(selected, item, new UpdateDraftLesson(selected.Version, DraftLessonAction.Remove));
    });

    private async Task ApplyChangeAsync(ScheduleDraftDto selected, DraftLessonDto item, UpdateDraftLesson update)
    {
        var result = await api.UpdateDraftLessonAsync(selected.Id, item.Id, update);
        DisplayDraft(result, item.Id);
        await RefreshDraftPickerLabelAsync(result.Id);
        ShowStatus($"草案已保存到版本 {result.Version}。");
    }

    private async Task RefreshDraftPickerLabelAsync(int selectedId)
    {
        var rows = (await api.ScheduleDraftsAsync()).Select(d => new SchedulingDraftRow(d)).ToArray();
        DraftPicker.ItemsSource = rows;
        DraftPicker.SelectedItem = rows.FirstOrDefault(row => row.Record.Id == selectedId);
    }

    private async void Resolve_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected) return;
        var result = await api.SolveScheduleDraftAsync(selected.Id, new SolveScheduleDraft(selected.Version, SelectedAlgorithm));
        DisplayDraft(result, SelectedItem?.Record.Id);
        await RefreshDraftPickerLabelAsync(result.Id);
        ShowStatus($"草案已重新求解。{SchedulingText.Metrics(result.Metrics)}。");
    }, "正在保留锁定课节并求解其余安排…");

    private async void Recheck_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected) return;
        var result = await api.RecheckScheduleDraftAsync(selected.Id, selected.Version);
        ShowRecheck(result);
    }, "正在复查正式课表与师生可用时间…");

    private void ShowRecheck(DraftRecheckDto result)
    {
        if (draft is null) return;
        draftIssues = result.Issues.Where(issue => issue.DraftLessonId.HasValue)
            .GroupBy(issue => issue.DraftLessonId!.Value)
            .ToDictionary(group => group.Key, group => string.Join("；", group.Select(issue => issue.Message)));
        DisplayDraft(draft, SelectedItem?.Record.Id, keepIssues: true);
        if (result.Issues.Count == 0)
        {
            ShowStatus($"草案版本 {result.Version} 复查通过，可以发布。");
            return;
        }

        SetDraftNotice($"复查发现 {result.Issues.Count} 项需要处理。表格状态标为「待处理」。");
        var itemId = SchedulingDialogs.ShowIssues(this, draft, result.Issues);
        if (itemId is int id) DisplayDraft(draft, id, keepIssues: true);
        SetDraftNotice($"复查发现 {result.Issues.Count} 项需要处理。表格状态标为「待处理」。");
        ShowStatus($"复查发现 {result.Issues.Count} 项需要处理。", error: true);
    }

    private async void Publish_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (draft is not { PublishedAt: null } selected) return;
        var prompt = $"将 {selected.Metrics.Scheduled} 节已排课节发布给教师？";
        if (selected.Metrics.Unscheduled > 0) prompt += $"\n其余 {selected.Metrics.Unscheduled} 节仍待排，可进入下一次草案。";
        if (!Ask("发布课表", prompt)) return;
        ShowStatus("正在复查并发布…");
        var result = await api.PublishScheduleDraftAsync(selected.Id, selected.Version);
        DisplayDraft(result, SelectedItem?.Record.Id);
        await RefreshDraftPickerLabelAsync(result.Id);
        await ReloadDemandsAsync();
        ShowStatus($"已发布 {result.PublishedLessonIds.Length} 节正式课，教师可从工作台查看。");
    });

    private void OpenLesson_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItem?.Record.PublishedLessonId is int id) NavigateToLesson(id);
    }

    private void NavigateToLesson(int lessonId)
    {
        SelectedLessonId = lessonId;
        Close();
    }

    private bool Ask(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private void ShowStatus(string text, bool error = false)
    {
        StatusLine.Text = text;
        StatusLine.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Muted");
    }

    private async Task RunAsync(Func<Task> action, string? progress = null)
    {
        if (busy) return;
        busy = true;
        WorkArea.IsEnabled = false;
        ShowStatus(progress ?? "");
        try { await action(); }
        catch (ApiFailure ex) when (ex.Status == HttpStatusCode.Unauthorized)
        {
            SessionExpired = true;
            Close();
        }
        catch (ApiFailure ex) when (ex.Status == HttpStatusCode.Conflict)
        {
            await ShowConflictAsync(ex);
        }
        catch (Exception ex) when (ex is ApiFailure or InvalidOperationException or HttpRequestException or System.IO.IOException)
        {
            ShowStatus(ex.Message, error: true);
        }
        catch (TaskCanceledException)
        {
            ShowStatus("请求超时。可刷新后重试。", error: true);
        }
        finally
        {
            busy = false;
            WorkArea.IsEnabled = true;
        }
    }

    private async Task ShowConflictAsync(ApiFailure conflict)
    {
        ShowStatus(conflict.Message, error: true);
        if (draft is not { PublishedAt: null } current) return;
        if (conflict.DraftIssues is { Count: > 0 } draftConflicts)
        {
            ShowRecheck(new DraftRecheckDto(current.Version, draftConflicts));
            return;
        }
        try
        {
            var fresh = await api.ScheduleDraftAsync(current.Id);
            if (fresh.Version != current.Version || fresh.PublishedAt.HasValue)
            {
                DisplayDraft(fresh, SelectedItem?.Record.Id);
                await RefreshDraftPickerLabelAsync(fresh.Id);
                ShowStatus($"{conflict.Message} 已刷新到版本 {fresh.Version}。", error: true);
            }
            else
            {
                var check = await api.RecheckScheduleDraftAsync(fresh.Id, fresh.Version);
                if (check.Issues.Count > 0) ShowRecheck(check);
            }
        }
        catch (Exception ex) when (ex is ApiFailure or HttpRequestException or TaskCanceledException)
        {
            ShowStatus($"{conflict.Message} 可点击刷新核对当前状态。", error: true);
        }
    }

    private sealed record LabeledValue<T>(string Label, T Value);
}
