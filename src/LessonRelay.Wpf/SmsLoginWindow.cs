using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class SmsLoginWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly TextBox phone = new() { MaxLength = 24 };
    private readonly TextBox code = new() { MaxLength = 6 };
    private readonly Button send = new() { Content = "发送验证码" };
    private readonly Button login = new() { Content = "登录", IsDefault = true };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch elapsed = new();
    private TimeSpan resend;
    private bool busy;

    public SmsLoginWindow(Window owner, LessonRelayApiClient api)
    {
        this.api = api;
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Title = "短信验证码登录";
        Width = 435;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = Title, FontSize = 23, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 13) });
        panel.Children.Add(new Label { Content = "已绑定手机号", Target = phone });
        panel.Children.Add(phone);
        panel.Children.Add(new Label { Content = "六位验证码", Target = code });
        var row = new DockPanel();
        DockPanel.SetDock(send, Dock.Right);
        send.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(send);
        row.Children.Add(code);
        panel.Children.Add(row);
        status.Margin = new Thickness(0, 11, 0, 0);
        panel.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(new Button { Content = "返回", IsCancel = true });
        login.Style = (Style)FindResource("Primary");
        buttons.Children.Add(login);
        panel.Children.Add(buttons);
        send.Click += async (_, _) => await RunAsync(SendAsync);
        login.Click += async (_, _) => await RunAsync(LoginAsync);
        timer.Tick += (_, _) => UpdateSendButton();
        Loaded += (_, _) => phone.Focus();
        Closed += (_, _) => timer.Stop();
    }

    public LoginResponse? Result { get; private set; }

    private async Task SendAsync()
    {
        var delivery = await api.SendSmsLoginAsync(FormDialog.Required(phone, "手机号"));
        resend = delivery.ResendAt - delivery.SentAt;
        elapsed.Restart();
        timer.Start();
        status.Text = delivery.DemoCode is { } demo
            ? $"演示短信 · 验证码 {demo} · 5 分钟内有效。"
            : "已提交短信发送，请查看手机。验证码 5 分钟内有效。";
        code.Focus();
    }

    private async Task LoginAsync()
    {
        var result = await api.SignInWithSmsAsync(FormDialog.Required(phone, "手机号"), PeopleVerificationUi.ReadCode(code.Text));
        if (IsVisible) { Result = result; DialogResult = true; }
        else api.SignOut();
    }

    private void UpdateSendButton()
    {
        var seconds = elapsed.IsRunning ? Math.Max(0, (int)Math.Ceiling((resend - elapsed.Elapsed).TotalSeconds)) : 0;
        send.Content = seconds > 0 ? $"{seconds} 秒后重发" : "发送验证码";
        send.IsEnabled = !busy && seconds == 0;
        if (seconds == 0) timer.Stop();
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        phone.IsEnabled = code.IsEnabled = login.IsEnabled = false;
        UpdateSendButton();
        try { await operation(); }
        catch (ApiFailure e) { status.Text = e.Message; }
        catch (InvalidOperationException e) { status.Text = e.Message; }
        catch (HttpRequestException) { status.Text = "无法连接 API，请稍后重试。"; }
        catch (TaskCanceledException) { status.Text = "请求超时，请重试。"; }
        finally
        {
            busy = false;
            phone.IsEnabled = code.IsEnabled = login.IsEnabled = true;
            UpdateSendButton();
        }
    }
}
