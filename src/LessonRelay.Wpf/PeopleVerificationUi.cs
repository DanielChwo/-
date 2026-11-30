using System.Text.RegularExpressions;
using System.Windows;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal static class PeopleVerificationUi
{
    public static Task VerifyEmailAsync(Window owner, LessonRelayApiClient api, string initialUsername = "")
    {
        var dialog = new EmailVerificationWindow(owner, api, initialUsername);
        if (dialog.ShowDialog() == true)
            MessageBox.Show(owner, "邮箱已验证，请使用原密码登录。", "邮箱验证成功", MessageBoxButton.OK, MessageBoxImage.Information);
        return Task.CompletedTask;
    }

    public static void ShowDelivery(Window owner, VerificationDeliveryDto delivery)
    {
        if (delivery.DemoCode is { } code)
        {
            var dialog = new FormDialog(owner, $"{delivery.Channel} · 演示发送", "完成");
            var recipient = dialog.TextField("发送对象", delivery.Target);
            var field = dialog.TextField("演示验证码", code, maxLength: 6);
            var expires = dialog.TextField("有效至（北京时间）", delivery.ExpiresAt.ToString("yyyy-MM-dd HH:mm:ss"));
            recipient.IsReadOnly = field.IsReadOnly = expires.IsReadOnly = true;
            dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
            dialog.ShowDialog();
            return;
        }

        var instruction = delivery.Channel == "邮箱" ? "请查看收件箱和垃圾邮件。" : "请查看手机短信。";
        MessageBox.Show(owner, $"验证码已提交发送。{instruction}有效期至 {delivery.ExpiresAt:HH:mm:ss}（北京时间）。",
            $"{delivery.Channel}验证码", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static string ReadCode(string input)
    {
        var code = input.Trim();
        if (!Regex.IsMatch(code, @"^[0-9]{6}$")) throw new InvalidOperationException("请输入 6 位验证码。");
        return code;
    }
}
