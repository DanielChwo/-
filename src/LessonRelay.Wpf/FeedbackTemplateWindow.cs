using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class FeedbackTemplateWindow : Window
{
    public FeedbackTemplateWindow(Window owner, LessonRelayApiClient api, string lessonSubject)
    {
        Owner = owner;
        Title = "反馈模板库";
        Width = 950;
        Height = 610;
        MinWidth = 770;
        MinHeight = 480;
        Style = (Style)FindResource("WindowStyle");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Content = new FeedbackTemplateView(api, lessonSubject, selected =>
        {
            Selection = selected;
            DialogResult = true;
        });
    }

    public FeedbackTemplateDto? Selection { get; private set; }
}
internal sealed class FeedbackTemplateView : UserControl
{
    private readonly LessonRelayApiClient api;
    private readonly TextBox search = new() { Width = 190, MaxLength = 100 };
    private readonly ComboBox subject = new() { Width = 130, IsEditable = true };
    private readonly CheckBox favorites = new() { Content = "我的收藏", Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock status = new();
    private readonly TextBlock author = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TeacherAvatarBadge avatar = new();
    private readonly DataGrid rows = new() { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false };
    private readonly FlowDocumentScrollViewer preview = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false };
    private bool busy;
    private int previewGeneration;

    public FeedbackTemplateView(LessonRelayApiClient api, string lessonSubject = "", Action<FeedbackTemplateDto>? insert = null)
    {
        this.api = api;
        var shell = new DockPanel { Margin = insert is null ? new Thickness(0) : new Thickness(20) };
        Content = shell;
        var filter = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(filter, Dock.Top);
        shell.Children.Add(filter);
        filter.Children.Add(new Label { Content = "标题或场景", Target = search });
        filter.Children.Add(search);
        filter.Children.Add(new Label { Content = "科目", Target = subject });
        subject.ItemsSource = new[] { "", "雅思写作", "雅思口语", "雅思阅读", "雅思听力", lessonSubject }.Distinct().ToArray();
        filter.Children.Add(subject);
        filter.Children.Add(favorites);
        filter.Children.Add(Button("查询", () => LoadAsync()));

        var commands = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(commands, Dock.Bottom);
        shell.Children.Add(commands);
        commands.Children.Add(Button("收藏 / 取消收藏", ToggleAsync));
        if (insert is not null)
        {
            commands.Children.Add(Button("插入反馈", () =>
            {
                insert(Selected());
                return Task.CompletedTask;
            }));
            commands.Children.Add(new Button { Content = "关闭", IsCancel = true });
        }
        commands.Children.Add(status);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        shell.Children.Add(body);
        rows.Columns.Add(new DataGridTextColumn { Header = "标题", Binding = new Binding(nameof(FeedbackTemplateDto.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        rows.Columns.Add(new DataGridTextColumn { Header = "科目", Binding = new Binding(nameof(FeedbackTemplateDto.Subject)), Width = 110 });
        rows.Columns.Add(new DataGridCheckBoxColumn { Header = "收藏", Binding = new Binding(nameof(FeedbackTemplateDto.IsFavorite)), Width = 57 });
        rows.SelectionChanged += async (_, _) => await ShowSelectionAsync();
        body.Children.Add(rows);
        var details = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        Grid.SetColumn(details, 1);
        body.Children.Add(details);
        var card = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 5) };
        DockPanel.SetDock(card, Dock.Top);
        card.Children.Add(avatar);
        card.Children.Add(author);
        details.Children.Add(card);
        details.Children.Add(preview);
        Loaded += async (_, _) =>
        {
            if (rows.ItemsSource is null) await RefreshAsync();
        };
        search.KeyDown += async (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            await RefreshAsync();
        };
    }

    public Task RefreshAsync() => RunAsync(() => LoadAsync());

    private Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task LoadAsync(int? id = null)
    {
        var list = await api.FeedbackTemplatesAsync(search.Text.Trim(), subject.Text.Trim(), favorites.IsChecked == true);
        rows.ItemsSource = list;
        rows.SelectedItem = list.FirstOrDefault(t => t.Id == id) ?? list.FirstOrDefault();
        status.Text = list.Count == 0 ? "没有匹配的模板，请调整筛选。" : $"共 {list.Count} 个模板";
    }

    private async Task ToggleAsync()
    {
        var selected = Selected();
        await api.SetTemplateFavoriteAsync(selected.Id, !selected.IsFavorite);
        await LoadAsync(selected.Id);
    }

    private FeedbackTemplateDto Selected() => rows.SelectedItem as FeedbackTemplateDto ??
        throw new InvalidOperationException("请选择模板。");

    private async Task ShowSelectionAsync()
    {
        var revision = ++previewGeneration;
        var selected = rows.SelectedItem as FeedbackTemplateDto;
        author.Text = selected is null ? "" : $"{selected.AuthorName} · {selected.Scenario}";
        avatar.SetPhoto(selected?.AuthorName, null);
        preview.Document = FeedbackPreview.Document(selected is null ? "" :
            FeedbackPreview.Body(selected.Content, selected.Performance, selected.Homework, selected.NextFocus));
        if (selected?.AuthorId is not int authorId) return;
        try
        {
            var photo = await api.AvatarBytesAsync(authorId);
            if (revision == previewGeneration) avatar.SetPhoto(selected.AuthorName, photo);
        }
        catch (Exception ex) when (ex is ApiFailure or HttpRequestException or TaskCanceledException) { }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception e) when (e is ApiFailure or InvalidOperationException) { status.Text = e.Message; }
        catch (HttpRequestException) { status.Text = "无法连接 API。"; }
        catch (TaskCanceledException) { status.Text = "请求超时。"; }
        finally { busy = false; }
    }
}
