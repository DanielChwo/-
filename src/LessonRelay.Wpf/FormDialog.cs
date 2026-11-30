using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace LessonRelay.Wpf;

internal sealed class FormDialog : Window
{
    private readonly StackPanel fields = new();
    private readonly TextBlock error = new();
    private readonly TextBlock progress = new() { Text = "正在保存…", Visibility = Visibility.Collapsed };
    private readonly WrapPanel shortcuts = new() { Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private Control? firstField;
    private object?[]? initialValues;
    private bool saving;
    private bool completed;

    public FormDialog(Window owner, string title, string submitLabel = "保存")
    {
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Title = title;
        Width = 500;
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 45);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border
            {
                Margin = new Thickness(24),
                Child = fields
            }
        };
        fields.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 13) });
        fields.Children.Add(shortcuts);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = "返回", IsCancel = true };
        var save = new Button { Content = submitLabel, IsDefault = true, Style = (Style)FindResource("Primary") };
        save.Click += async (_, _) => await TrySaveAsync();
        Closing += async (_, e) =>
        {
            if (saving) { e.Cancel = true; return; }
            if (completed || SaveAsync is null || initialValues is null || initialValues.SequenceEqual(ReadValues())) return;
            e.Cancel = true;
            var choice = MessageBox.Show(this, "有未保存的修改。选择「是」保存，「否」放弃，「取消」继续编辑。",
                "未保存的修改", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return;
            await Dispatcher.InvokeAsync(() => { });
            if (choice == MessageBoxResult.Yes) await TrySaveAsync();
            else
            {
                completed = true;
                DialogResult = false;
            }
        };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        error.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        progress.Style = (Style)FindResource("SmallLabel");
        var errorRow = new StackPanel();
        var errorPanel = new Border { Background = (System.Windows.Media.Brush)FindResource("ErrorSurface"), Padding = new Thickness(9, 6, 9, 6), Child = error };
        var errorStyle = new Style(typeof(Border));
        var noError = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(TextBlock.Text)) { Source = error }, Value = "" };
        noError.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        errorStyle.Triggers.Add(noError);
        errorPanel.Style = errorStyle;
        errorRow.Children.Add(progress);
        errorRow.Children.Add(errorPanel);
        fields.Children.Add(errorRow);
        fields.Children.Add(actions);
        Loaded += (_, _) =>
        {
            initialValues = ReadValues();
            firstField?.Focus();
        };
    }

    public Action? Validate { get; set; }
    public Func<Task<bool>>? SaveAsync { get; set; }

    private object?[] ReadValues() => fields.Children.OfType<Control>()
        .Select(control => control switch
        {
            TextBox box => (object?)box.Text,
            ComboBox combo => combo.SelectedItem,
            PasswordBox password => password.Password.Length,
            _ => null
        }).ToArray();

    private async Task TrySaveAsync()
    {
        if (saving) return;
        error.Text = "";
        try
        {
            Validate?.Invoke();
            if (SaveAsync is not null)
            {
                saving = true;
                fields.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                try { if (!await SaveAsync()) return; }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                    saving = false;
                    fields.IsEnabled = true;
                }
            }
            completed = true;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ApiFailure) { error.Text = ex.Message; }
        catch (HttpRequestException) { error.Text = "暂时无法连接教务服务，请重试。"; }
        catch (TaskCanceledException) { error.Text = "保存超时，请重试。"; }
        finally { if (error.Text.Length > 0) error.BringIntoView(); }
    }

    public void AddAction(string title, Action action)
    {
        var button = Shortcut(title);
        button.Click += (_, _) => action();
    }

    public void AddAsyncAction(string title, Func<Task> action)
    {
        var button = Shortcut(title);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            error.Text = "";
            try { await action(); }
            catch (Exception ex) when (ex is ApiFailure or InvalidOperationException) { error.Text = ex.Message; }
            catch (HttpRequestException) { error.Text = "无法连接 API，请稍后重试。"; }
            catch (TaskCanceledException) { error.Text = "请求超时，请稍后重试。"; }
            finally
            {
                button.IsEnabled = true;
                if (error.Text.Length != 0) error.BringIntoView();
            }
        };
    }

    private Button Shortcut(string title)
    {
        var control = new Button { Content = title, Margin = new Thickness(0, 0, 7, 5) };
        shortcuts.Children.Add(control);
        shortcuts.Visibility = Visibility.Visible;
        return control;
    }

    public TextBox TextField(string label, string value = "", int maxLength = 500, bool multiline = false)
    {
        var control = new TextBox { Text = value, MaxLength = maxLength };
        if (multiline)
        {
            control.AcceptsReturn = true;
            control.TextWrapping = TextWrapping.Wrap;
            control.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            control.Height = 76;
        }
        AddField(label, control);
        return control;
    }

    public PasswordBox PasswordField(string label, int maxLength = 128)
    {
        var control = new PasswordBox { MaxLength = maxLength };
        AddField(label, control);
        return control;
    }

    public ComboBox Choice<T>(string label, IReadOnlyList<T> items, string displayProperty, int initialIndex = 0)
    {
        var control = new ComboBox { ItemsSource = items, DisplayMemberPath = displayProperty, SelectedIndex = initialIndex };
        AddField(label, control);
        return control;
    }

    public static string Required(TextBox control, string field)
    {
        var value = control.Text.Trim();
        if (value.Length == 0) throw new InvalidOperationException($"请填写{field}。");
        return value;
    }

    public static DateTime ReadTime(TextBox control, string field)
    {
        if (!DateTime.TryParseExact(control.Text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var value))
            throw new InvalidOperationException($"{field}格式应为 yyyy-MM-dd HH:mm。");
        return value;
    }

    private void AddField(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        control.Margin = new Thickness(0, 0, 0, 10);
        var position = fields.Children.Count - 2;
        fields.Children.Insert(position, new Label { Content = label, Target = control, Padding = new Thickness(0, 0, 0, 5) });
        fields.Children.Insert(position + 1, control);
        firstField ??= control;
    }
}
