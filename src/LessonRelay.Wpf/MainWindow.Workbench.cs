using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class MainWindow
{
    private int? nextLessonId;

    private void ShowNextLesson(LessonDto? lesson)
    {
        nextLessonId = lesson?.LessonId;
        NextLessonButton.Visibility = VisibleWhen(nextLessonId.HasValue);
        NextLessonClock.Visibility = VisibleWhen(lesson is not null);
        NextLessonTitle.Text = lesson?.Subject ?? "暂无后续课节";
        if (lesson is null)
        {
            NextLessonInfo.Text = "发布课表后，这里会显示你的下一节课。";
            NextLessonStatus.Text = "";
            return;
        }
        var row = new LessonRow(lesson);
        NextLessonDay.Text = Display.DayTitle(lesson.Start);
        NextLessonTime.Text = Display.Hours(lesson.Start, lesson.End);
        NextLessonInfo.Text = $"{row.StudentLabel}　{lesson.Location}";
        NextLessonStatus.Text = row.ScheduleStatus;
    }

    private async void NextLesson_Click(object sender, RoutedEventArgs e)
    {
        if (nextLessonId is int id) await RunAsync(() => OpenLessonByIdAsync(id));
    }

    private void TomorrowLink_Click(object sender, RoutedEventArgs e) => FocusWork(TomorrowGrid);
    private void ChangesLink_Click(object sender, RoutedEventArgs e) =>
        FocusWork(WorkbenchChangeGrid, WorkbenchChangeGrid.Items.OfType<WorkbenchChangeRow>()
            .FirstOrDefault(r => r.Change.Status == RescheduleStatus.Pending));

    private static void FocusWork(DataGrid grid, object? item = null)
    {
        if (grid.HasItems)
        {
            grid.SelectedItem = item ?? grid.SelectedItem ?? grid.Items[0];
            grid.ScrollIntoView(grid.SelectedItem);
        }
        grid.Focus();
    }

    private async void FeedbackLink_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        FeedbackStage.SelectedIndex = 1;
        await NavigateAsync(Page.Feedback);
        FocusWork(FeedbackGrid);
    });

    private async void FeedbackPage_Click(object sender, RoutedEventArgs e) => await RunAsync(() => NavigateAsync(Page.Feedback));

    private async void FeedbackStage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (session?.Role == Roles.Teacher && page == Page.Feedback) await RunAsync(ReloadFeedbackPageAsync);
    }

    private async Task ReloadFeedbackPageAsync()
    {
        var stage = FeedbackStage.SelectedIndex;
        var previous = (FeedbackGrid.SelectedItem as TodoRow)?.Todo.LessonId;
        var list = stage == 2 ? await api.DeliveredFeedbackAsync() : await api.FeedbackTodosAsync();
        var rows = list.Where(r => stage == 2 || (r.Step == FeedbackTodoStep.Deliver) == (stage == 1))
            .Select(r => new TodoRow(r)).ToArray();
        FeedbackGrid.ItemsSource = rows;
        FeedbackGrid.SelectedItem = rows.FirstOrDefault(r => r.Todo.LessonId == previous);
        FeedbackCopy.Visibility = VisibleWhen(stage is 1 or 2);
        FeedbackDeliver.Visibility = VisibleWhen(stage == 1);
        FeedbackPageCount.Text = rows.Length == 0 ? "当前状态暂无反馈。" : $"共 {rows.Length} 条";
    }

    private async void OpenFeedbackLesson_Click(object sender, RoutedEventArgs e)
    {
        if (e is MouseButtonEventArgs && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FeedbackGrid, source) is not DataGridRow) return;
        if (FeedbackGrid.SelectedItem is TodoRow row) await RunAsync(() => OpenLessonByIdAsync(row.Todo.LessonId));
    }

    private async void CopyFeedbackRow_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (FeedbackGrid.SelectedItem is not TodoRow row) throw new InvalidOperationException("请选择一份反馈。");
        await CopyFeedbackAsync(await api.LessonAsync(row.Todo.LessonId));
    });

    private async void DeliverFeedbackRow_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (FeedbackGrid.SelectedItem is not TodoRow { Todo.Step: FeedbackTodoStep.Deliver } row)
            throw new InvalidOperationException("请选择待发放反馈。");
        await DeliverFeedbackAsync(row.Todo.LessonId);
    });
}
