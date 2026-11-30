using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using System.Windows.Threading;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class MainWindow
{
    private int? currentLessonId;
    private bool closingWindow;

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WorkspaceRail is null) return;
        var compact = e.NewSize.Width < 1060;
        RailColumn.Width = new GridLength(compact ? 68 : 202);
        WorkspaceChrome.SetIsCompact(WorkspaceRail, compact);
        RailBrand.Visibility = RailUser.Visibility = VisibleWhen(!compact);
    }

    private void LessonGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenSelectedLesson_Click(sender, e);
    }

    private void LessonPage_SizeChanged(object sender, SizeChangedEventArgs e) => SetDetailWidth();

    private void SetDetailWidth()
    {
        if (LessonDetailPane is null || LessonListPane is null) return;
        var open = LessonDetailPane.Visibility == Visibility.Visible;
        var editing = RescheduleForm?.Content is not null;
        var fullWidth = open && LessonPage.ActualWidth < (editing ? 860 : 735);
        LessonListPane.Visibility = fullWidth ? Visibility.Hidden : Visibility.Visible;
        WeekToolbar.Visibility = VisibleWhen(!(fullWidth && editing));
        AddStudentButton.IsEnabled = CreateLessonButton.IsEnabled = !editing;
        Grid.SetColumn(LessonDetailPane, fullWidth ? 0 : 2);
        Grid.SetColumnSpan(LessonDetailPane, fullWidth ? 3 : 1);
        LessonDetailGap.Width = new GridLength(open && !fullWidth ? 12 : 0);
        LessonDetailWidth.Width = open && !fullWidth
            ? new GridLength(editing ? 64 : 52, GridUnitType.Star)
            : new GridLength(0);
    }
    private void MainWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (page != Page.Lessons || session is null || busy) return;
        if (e.Key == Key.Escape && LessonDetailPane.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CloseLessonDetail_Click(sender, e);
        }
    }

    private void FindSchedule_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = page == Page.Lessons && session is not null && !busy;
        e.Handled = true;
    }

    private void FindSchedule_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        StudentSearch.Focus();
        StudentSearch.SelectAll();
        e.Handled = true;
    }
    private void StudentSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        QuerySchedule_Click(sender, e);
    }

    private async void OpenSelectedLesson_Click(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(LessonGrid, source) is not DataGridRow) return;
        if (LessonGrid.SelectedItem is not LessonRow row) return;
        if (currentLessonId == row.LessonId) return;
        await RunAsync(async () =>
        {
            if (await LeaveRescheduleAsync())
            {
                LessonGrid.SelectedItem = row;
                await LoadDetailAsync(row);
            }
        });
    }

    private async void CloseLessonDetail_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!await LeaveRescheduleAsync()) return;
        if (scheduleReturn is not null) { await RestoreScheduleAsync(); return; }
        var offset = LessonScrollOffset;
        ShowDetail(null);
        LessonGrid.Focus();
        RestoreLessonScroll(offset);
    });

    private async Task RefreshScheduleAsync()
    {
        if (await LeaveRescheduleAsync()) await ReloadLessonsAsync();
    }

    private Task ProposeAsync(LessonDto lesson, RescheduleSuggestionDto? suggestion = null)
    {
        if (RescheduleForm.Content is RescheduleEditor existing)
        {
            existing.BringIntoView();
            return Task.CompletedTask;
        }
        var tomorrow = SchoolNow.Date.AddDays(1).AddHours(10);
        var editor = new RescheduleEditor(api, lesson, lesson.Start > tomorrow ? lesson.Start.AddDays(1) : tomorrow, suggestion);
        editor.CloseRequested += async () => { await LeaveRescheduleAsync(); };
        editor.Saved += async () =>
        {
            ClearReschedule();
            if (lessonOrigin == Page.Report) reportNeedsRefresh = true;
            try
            {
                await ReloadLessonsAsync(lesson.LessonId);
                ShowWorkspaceResult("调课已申请，当前时段保留至审批。");
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or ApiFailure)
            {
                WorkspaceStatus.Text = "调课已申请。课节暂时无法刷新，请稍后重试。";
            }
        };
        RescheduleForm.Content = editor;
        RescheduleForm.Visibility = Visibility.Visible;
        DetailPaneHeading.Text = "申请调课";
        LessonDetailScroll.Visibility = Visibility.Collapsed;
        SetDetailWidth();
        WorkspaceMotion.OpenPane(RescheduleForm);
        _ = Dispatcher.InvokeAsync(editor.FocusFirstField, DispatcherPriority.Input);
        return Task.CompletedTask;
    }

    private async Task<bool> LeaveRescheduleAsync()
    {
        if (RescheduleForm.Content is not RescheduleEditor editor) return true;
        if (editor.IsWorking) return false;
        if (editor.IsDirty)
        {
            var choice = MessageBox.Show(this, "有未保存的调课申请。选择「是」发送申请，「否」放弃，「取消」继续编辑。",
                "未保存的调课申请", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return false;
            if (choice == MessageBoxResult.Yes) return await editor.SaveAsync();
        }
        ClearReschedule();
        return true;
    }

    private void ClearReschedule()
    {
        RescheduleForm.Content = null;
        RescheduleForm.Visibility = Visibility.Collapsed;
        DetailPaneHeading.Text = "课节详情";
        LessonDetailScroll.Visibility = Visibility.Visible;
        SetDetailWidth();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (closingWindow || RescheduleForm.Content is null) return;
        e.Cancel = true;
        await Dispatcher.InvokeAsync(() => { });
        if (!await LeaveRescheduleAsync()) return;
        closingWindow = true;
        Close();
    }

    private double LessonScrollOffset => WorkspaceMotion.ScrollViewerFor(LessonGrid)?.VerticalOffset ?? 0;

    private void RestoreLessonScroll(double value) => _ = Dispatcher.InvokeAsync(() =>
        WorkspaceMotion.ScrollViewerFor(LessonGrid)?.ScrollToVerticalOffset(value), DispatcherPriority.Loaded);

}
