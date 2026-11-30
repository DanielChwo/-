using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class AiFeedbackWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly int lessonId;
    private readonly TextBox notes = Editor(maxLength: 5000);
    private readonly TextBox content = Editor();
    private readonly TextBox performance = Editor();
    private readonly TextBox homework = Editor();
    private readonly TextBox nextFocus = Editor();
    private readonly CheckBox external = new() { Content = "允许发送已脱敏的文字给 OpenAI", Margin = new Thickness(0, 0, 0, 9) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button use = new() { Content = "采用草稿", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Grid columns = new();
    private bool usedOpenAi;
    private bool busy;

    public AiFeedbackWindow(Window owner, LessonRelayApiClient api, int lessonId)
    {
        this.api = api;
        this.lessonId = lessonId;
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Title = "整理课堂反馈";
        Width = 950;
        Height = 675;
        MinWidth = 770;
        MinHeight = 530;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var panel = new DockPanel { Margin = new Thickness(22) };
        Content = panel;
        var title = new TextBlock { Text = "整理课堂反馈", FontSize = 26, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(title, Dock.Top);
        panel.Children.Add(title);
        DockPanel.SetDock(status, Dock.Bottom);
        panel.Children.Add(status);
        panel.Children.Add(columns);

        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var original = new DockPanel();
        var coach = new TextBlock { Text = "原课堂笔记", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(coach, Dock.Top);
        original.Children.Add(coach);
        var actions = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        original.Children.Add(actions);
        actions.Children.Add(external);
        var organize = new Button { Content = "生成草稿", HorizontalAlignment = HorizontalAlignment.Left };
        organize.Click += async (_, _) => await GenerateAsync();
        actions.Children.Add(organize);
        System.Windows.Automation.AutomationProperties.SetName(notes, "原课堂笔记");
        original.Children.Add(notes);
        columns.Children.Add(original);

        var right = new DockPanel();
        Grid.SetColumn(right, 2);
        columns.Children.Add(right);
        use.Style = (Style)FindResource("Primary");
        use.Margin = new Thickness(0, 11, 0, 0);
        DockPanel.SetDock(use, Dock.Bottom);
        right.Children.Add(use);
        use.Click += (_, _) =>
        {
            Suggestion = new FeedbackAiSuggestion(usedOpenAi, content.Text.Trim(), performance.Text.Trim(),
                homework.Text.Trim(), string.IsNullOrWhiteSpace(nextFocus.Text) ? null : nextFocus.Text.Trim());
            DialogResult = true;
        };

        var fields = new Grid();
        right.Children.Add(fields);
        PlaceField(fields, "课堂内容", content);
        PlaceField(fields, "学生表现", performance);
        PlaceField(fields, "作业", homework);
        PlaceField(fields, "下次重点", nextFocus);
        Loaded += (_, _) => notes.Focus();
    }

    public FeedbackAiSuggestion? Suggestion { get; private set; }

    private async Task GenerateAsync()
    {
        if (busy) return;
        if (string.IsNullOrWhiteSpace(notes.Text))
        {
            status.Text = "请填写课堂笔记。";
            return;
        }

        busy = true;
        columns.IsEnabled = false;
        status.Text = "正在整理…";
        try
        {
            var draft = await api.SuggestFeedbackAsync(lessonId, notes.Text, external.IsChecked == true);
            usedOpenAi = draft.UsedOpenAi;
            content.Text = draft.Content;
            performance.Text = draft.Performance;
            homework.Text = draft.Homework;
            nextFocus.Text = draft.NextFocus ?? "";
            use.IsEnabled = true;
            status.Text = draft.UsedOpenAi ? "OpenAI 草稿，核对后可逐项修改。" : "本地演示草稿，核对后可逐项修改。";
        }
        catch (ApiFailure ex) { status.Text = ex.Message; }
        catch (HttpRequestException) { status.Text = "无法连接服务，请检查 API 是否运行。"; }
        catch (OperationCanceledException) { status.Text = "整理超时，原笔记仍可继续编辑。"; }
        catch (InvalidOperationException ex) { status.Text = ex.Message; }
        finally
        {
            busy = false;
            columns.IsEnabled = true;
        }
    }

    private static void PlaceField(Grid fields, string label, TextBox text)
    {
        var row = fields.RowDefinitions.Count;
        fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        fields.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var heading = new Label { Content = label, Target = text, Margin = new Thickness(0, 0, 0, 3) };
        Grid.SetRow(heading, row);
        fields.Children.Add(heading);
        Grid.SetRow(text, row + 1);
        text.Margin = new Thickness(0, 0, 0, 7);
        fields.Children.Add(text);
    }

    private static TextBox Editor(int maxLength = 3000) => new()
    {
        MaxLength = maxLength,
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(8)
    };
}
