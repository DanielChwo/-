using System.Net.Http;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using LessonRelay.Contracts;
using Microsoft.Win32;

namespace LessonRelay.Wpf;

internal sealed class PeopleProfileView : UserControl
{
    private readonly Window owner;
    private readonly LessonRelayApiClient api;
    private readonly StackPanel content = new() { Margin = new Thickness(24) };
    private readonly TextBlock account = new() { Margin = new Thickness(0, 0, 0, 15), LineHeight = 25 };
    private readonly TextBox phone = new() { MaxLength = 16, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox code = new() { MaxLength = 6, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    private readonly TeacherAvatarBadge avatar = new();
    private string? teacherName;
    private bool busy;

    public PeopleProfileView(Window owner, LessonRelayApiClient api)
    {
        this.api = api;
        this.owner = owner;
        content.MaxWidth = 590;
        content.HorizontalAlignment = HorizontalAlignment.Left;
        Content = new ScrollViewer
        {
            Content = new Border { Style = (Style)FindResource("Card"), Child = content },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        content.Children.Add(account);
        var avatarBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        avatar.Margin = new Thickness(0, 0, 12, 0);
        avatarBar.Children.Add(avatar);
        avatarBar.Children.Add(Button("选择或更换头像", UploadAvatarAsync));
        avatarBar.Children.Add(Button("恢复默认", RestoreAvatarAsync));
        content.Children.Add(avatarBar);
        content.Children.Add(new Label { Content = "手机号码", Target = phone, Padding = new Thickness(0, 0, 0, 5) });
        content.Children.Add(phone);
        content.Children.Add(new TextBlock
        {
            Text = "支持中国大陆手机号和以 + 开头的国际号码。验证码 5 分钟内有效。",
            Margin = new Thickness(0, 0, 0, 9), Foreground = (System.Windows.Media.Brush)FindResource("Muted")
        });
        content.Children.Add(Button("发送短信验证码", SendAsync));
        content.Children.Add(new Label { Content = "6 位短信验证码", Target = code, Padding = new Thickness(0, 14, 0, 5) });
        content.Children.Add(code);
        content.Children.Add(Button("验证并绑定", VerifyAsync, true));
        content.Children.Add(status);
    }

    public Task RefreshAsync() => RunAsync(async () =>
    {
        var profile = await api.ProfileAsync();
        teacherName = profile.Name;
        ShowProfile(profile);
        avatar.SetPhoto(teacherName, await api.AvatarBytesAsync());
    });

    private Button Button(string label, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left };
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task SendAsync()
    {
        var number = FormDialog.Required(phone, "手机号码");
        status.Text = "正在发送短信验证码…";
        var delivery = await api.SendPhoneAsync(number);
        var submission = delivery.DemoCode is null ? "验证码已提交发送，请查看手机。" : "演示验证码已生成。";
        status.Text = $"{submission}北京时间 {delivery.ResendAt:HH:mm:ss} 后可重发。";
        PeopleVerificationUi.ShowDelivery(owner, delivery);
    }

    private async Task VerifyAsync()
    {
        var profile = await api.VerifyPhoneAsync(PeopleVerificationUi.ReadCode(code.Text));
        ShowProfile(profile);
        code.Clear();
        status.Text = "手机号已验证并绑定。";
    }

    private async Task UploadAvatarAsync()
    {
        var dialog = new OpenFileDialog { Filter = "头像图片 (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png" };
        if (dialog.ShowDialog(owner) != true) return;
        var content = await FeedbackAttachmentsWindow.ReadLimitedAsync(dialog.FileName, 2 * 1024 * 1024);
        var badge = new TeacherAvatarBadge { Width = 120, Height = 120, CornerRadius = new CornerRadius(60), Margin = new Thickness(0, 8, 0, 20) };
        badge.SetPhoto(teacherName, content);
        var confirmation = new Window
        {
            Owner = owner, Title = "预览头像", Width = 315, Height = 255, ResizeMode = ResizeMode.NoResize,
            Style = (Style)FindResource("WindowStyle"), WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(badge);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var use = new Button { Content = "上传此头像", IsDefault = true };
        use.Click += (_, _) => confirmation.DialogResult = true;
        actions.Children.Add(use);
        actions.Children.Add(new Button { Content = "返回", IsCancel = true });
        panel.Children.Add(actions);
        confirmation.Content = panel;
        if (confirmation.ShowDialog() != true) return;
        await api.ReplaceAvatarAsync(Path.GetFileName(dialog.FileName), content);
        avatar.SetPhoto(teacherName, content);
        status.Text = "头像已更新。";
    }

    private async Task RestoreAvatarAsync()
    {
        await api.RemoveAvatarAsync();
        avatar.SetPhoto(teacherName, null);
        status.Text = "已恢复默认头像。";
    }

    private void ShowProfile(UserProfileDto profile)
    {
        account.Text = $"姓名   {profile.Name}\n登录名   {profile.Username}\n教师编号   {profile.TeacherNumber ?? "—"}\n" +
            $"邮箱   {profile.Email ?? "—"}（{(profile.EmailVerifiedAt.HasValue ? "已验证" : "待验证")}）\n" +
            $"绑定手机号   {profile.Phone ?? "未绑定"}";
        phone.Text = profile.Phone ?? "";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        content.IsEnabled = false;
        status.Text = "";
        try { await action(); }
        catch (ApiFailure error) { status.Text = error.Message; }
        catch (InvalidOperationException error) { status.Text = error.Message; }
        catch (IOException error) { status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { status.Text = error.Message; }
        catch (HttpRequestException) { status.Text = "连接 API 失败，请检查后端。"; }
        catch (TaskCanceledException) { status.Text = "请求超时，请重试。"; }
        finally { content.IsEnabled = true; busy = false; }
    }
}
