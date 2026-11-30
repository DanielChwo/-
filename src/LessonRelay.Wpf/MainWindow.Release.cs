using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

public partial class MainWindow
{
    private MonthlyReportFilter ReadReportFilter()
    {
        var number = ReportLessonSearch.Text.Trim();
        int? id = null;
        if (number.Length != 0)
        {
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                throw new InvalidOperationException("请输入有效的课节编号。");
            id = value;
        }
        return new()
        {
            StudentSearch = ReportStudentSearch.Text.Trim(),
            LessonId = id,
            NeedsCheck = session?.Role == Roles.Teacher && ReportNeedsCheck.IsChecked == true
        };
    }

    private async Task CreateFeedbackTemplateAsync(Window owner, string lessonSubject)
    {
        var form = new FormDialog(owner, "新建共享模板", "保存模板");
        var title = form.TextField("标题", maxLength: 100);
        var situation = form.TextField("适用场景", maxLength: 200);
        var subject = form.TextField("科目", lessonSubject, 80);
        var content = form.TextField("课堂内容（请移除学员个人信息）", maxLength: 3000, multiline: true);
        var performance = form.TextField("学生表现", maxLength: 3000, multiline: true);
        var homework = form.TextField("课后作业", maxLength: 3000, multiline: true);
        var focus = form.TextField("下次重点（选填）", maxLength: 3000, multiline: true);
        FeedbackTemplateInput? input = null;
        form.Validate = () => input = new(FormDialog.Required(title, "标题"), FormDialog.Required(situation, "适用场景"),
            FormDialog.Required(subject, "科目"), FormDialog.Required(content, "课堂内容"),
            FormDialog.Required(performance, "学生表现"), FormDialog.Required(homework, "课后作业"), focus.Text.Trim());
        form.SaveAsync = async () =>
        {
            await api.CreateTemplateAsync(input!);
            return true;
        };
        if (form.ShowDialog() != true) return;
        MessageBox.Show(owner, "共享模板已保存，可在模板库中查询和插入。", "反馈模板");
    }

    private async Task RefreshReturnedReportAsync()
    {
        var tab = ReportTabs.SelectedIndex;
        var grids = new[] { SummaryGrid, ReportLessonGrid, ReportChangeGrid };
        var positions = grids.Select(grid => (Selection: grid.SelectedItem, Sort: grid.Items.SortDescriptions.ToArray(),
            Glyphs: grid.Columns.Select(column => column.SortDirection).ToArray(),
            Offset: WorkspaceMotion.ScrollViewerFor(grid)?.VerticalOffset ?? 0)).ToArray();
        await ReloadReportAsync();
        ReportTabs.SelectedIndex = tab;
        for (var i = 0; i < grids.Length; i++)
        {
            var grid = grids[i];
            var position = positions[i];
            using (grid.Items.DeferRefresh())
                foreach (var sort in position.Sort) grid.Items.SortDescriptions.Add(sort);
            for (var j = 0; j < position.Glyphs.Length; j++) grid.Columns[j].SortDirection = position.Glyphs[j];
            grid.SelectedItem = position.Selection switch
            {
                MonthlyLessonDto lesson => grid.Items.OfType<MonthlyLessonDto>().FirstOrDefault(r => r.LessonId == lesson.LessonId),
                MonthlyChangeDto change => grid.Items.OfType<MonthlyChangeDto>().FirstOrDefault(r => r.RecordId == change.RecordId && r.Kind == change.Kind),
                _ => position.Selection
            };
            _ = Dispatcher.InvokeAsync(() => WorkspaceMotion.ScrollViewerFor(grid)?.ScrollToVerticalOffset(position.Offset), DispatcherPriority.Loaded);
        }
    }

    private sealed record LessonOrdering(SortDescription[] Sort, ListSortDirection?[] Glyphs);
    private sealed record ScheduleReturnState(string Week, string Subject, string Search, int? Teacher, int State,
        int? SelectedLesson, LessonOrdering Order, double Scroll, bool DetailOpen);
}
