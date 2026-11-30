using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class EmailVerificationWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly TextBox username = new() { MaxLength = 64 };
    private readonly PasswordBox password = new() { MaxLength = 128 };
    private readonly TextBox code = new() { MaxLength = 6 };
    private readonly Button send = new() { Content = "发送验证码", Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button verify = new() { Content = "完成验证", IsDefault = true };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch elapsed = new();
    private TimeSpan resendDelay;
    private bool busy;

    public EmailVerificationWindow(Window owner, LessonRelayApiClient api, string initialUsername)
    {
        this.api = api;
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Title = "验证账号邮箱";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = Title, FontSize = 22, FontWeight = FontWeights.Bold });
        panel.Children.Add(new TextBlock
        {
            Text = "填写账号和登录密码，验证码将发送到管理员为你登记的邮箱。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 12)
        });
        username.Text = initialUsername;
        panel.Children.Add(new Label { Content = "账号", Target = username });
        panel.Children.Add(username);
        panel.Children.Add(new Label { Content = "账号密码", Target = password });
        panel.Children.Add(password);
        panel.Children.Add(new Label { Content = "6 位邮箱验证码", Target = code });
        var row = new DockPanel();
        DockPanel.SetDock(send, Dock.Right);
        row.Children.Add(send);
        row.Children.Add(code);
        panel.Children.Add(row);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        actions.Children.Add(new Button { Content = "返回", IsCancel = true });
        verify.Style = (Style)FindResource("Primary");
        actions.Children.Add(verify);
        panel.Children.Add(actions);

        send.Click += async (_, _) =>
        {
            if (await RunAsync("正在发送验证码…", SendAsync)) code.Focus();
        };
        verify.Click += async (_, _) =>
        {
            if (await RunAsync("正在验证…", VerifyAsync)) DialogResult = true;
        };
        timer.Tick += (_, _) => UpdateSendButton();
        Loaded += (_, _) => (username.Text.Length == 0 ? (Control)username : password).Focus();
        Closed += (_, _) => timer.Stop();
    }

    private LoginRequest ReadCredentials()
    {
        var name = FormDialog.Required(username, "账号");
        if (password.Password.Length == 0) throw new InvalidOperationException("请填写账号密码。");
        return new(name, password.Password);
    }

    private async Task SendAsync()
    {
        var delivery = await api.SendEmailCodeAsync(ReadCredentials());
        resendDelay = delivery.ResendAt - delivery.SentAt;
        elapsed.Restart();
        if (IsVisible) timer.Start();
        code.Clear();
        status.Text = delivery.DemoCode is { } demo
            ? $"演示发送 · 验证码 {demo} · 5 分钟内有效。"
            : "验证码已提交发送，请查看收件箱和垃圾邮件。验证码 5 分钟内有效。";
    }

    private Task VerifyAsync()
    {
        var credentials = ReadCredentials();
        return api.VerifyEmailAsync(new(credentials.Username, credentials.Password, PeopleVerificationUi.ReadCode(code.Text)));
    }

    private void UpdateSendButton()
    {
        var seconds = Math.Max(0, (int)Math.Ceiling((resendDelay - elapsed.Elapsed).TotalSeconds));
        send.Content = seconds > 0 ? $"{seconds} 秒后重发" : elapsed.IsRunning ? "重发验证码" : "发送验证码";
        send.IsEnabled = !busy && seconds == 0;
        if (seconds == 0) timer.Stop();
    }

    private async Task<bool> RunAsync(string progress, Func<Task> operation)
    {
        if (busy) return false;
        busy = true;
        username.IsEnabled = password.IsEnabled = code.IsEnabled = verify.IsEnabled = false;
        status.Text = progress;
        status.ClearValue(TextBlock.ForegroundProperty);
        UpdateSendButton();
        try
        {
            await operation();
            return IsVisible;
        }
        catch (Exception ex) when (ex is ApiFailure or InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            status.Foreground = (System.Windows.Media.Brush)FindResource("Danger");
            status.Text = ex switch
            {
                HttpRequestException => "暂时无法连接教务服务，请重试。",
                TaskCanceledException => "请求超时，请重试。",
                _ => ex.Message
            };
            return false;
        }
        finally
        {
            busy = false;
            username.IsEnabled = password.IsEnabled = code.IsEnabled = verify.IsEnabled = true;
            UpdateSendButton();
        }
    }
}
