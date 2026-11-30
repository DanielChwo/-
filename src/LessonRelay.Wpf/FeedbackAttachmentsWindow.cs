using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using LessonRelay.Contracts;
using Microsoft.Win32;

namespace LessonRelay.Wpf;

internal sealed class FeedbackAttachmentsWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly int lessonId;
    private readonly Grid host = new();
    private readonly TextBlock status = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly DataGrid files = new() { CanUserAddRows = false, AutoGenerateColumns = false, IsReadOnly = true };
    private bool busy;

    public FeedbackAttachmentsWindow(Window owner, LessonRelayApiClient api, int lessonId, bool editable)
    {
        this.api = api;
        this.lessonId = lessonId;
        Owner = owner;
        Title = $"课节 #{lessonId} · 反馈附件";
        Width = 690; Height = 410;
        Style = (Style)FindResource("WindowStyle");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var dock = new DockPanel { Margin = new Thickness(20) };
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        DockPanel.SetDock(actions, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(actions);
        dock.Children.Add(status);
        if (editable) actions.Children.Add(Button("上传附件", UploadAsync));
        actions.Children.Add(Button("预览图片", PreviewAsync));
        actions.Children.Add(Button("下载", DownloadAsync));
        if (editable) actions.Children.Add(Button("移除", DeleteAsync));
        actions.Children.Add(new Button { Content = "关闭", IsCancel = true });
        files.Columns.Add(new DataGridTextColumn { Header = "文件名", Binding = new Binding(nameof(FeedbackAttachmentDto.FileName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        files.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding(nameof(FeedbackAttachmentDto.ContentType)), Width = 120 });
        files.Columns.Add(new DataGridTextColumn { Header = "字节", Binding = new Binding(nameof(FeedbackAttachmentDto.Bytes)), Width = 85 });
        dock.Children.Add(files);
        host.Children.Add(dock);
        Content = host;
        Loaded += async (_, _) => await RunAsync(ReloadAsync);
    }

    private Button Button(string text, Func<Task> action)
    {
        var control = new Button { Content = text };
        control.Click += async (_, _) => await RunAsync(action);
        return control;
    }

    private async Task ReloadAsync() => files.ItemsSource = await api.AttachmentsAsync(lessonId);

    private async Task UploadAsync()
    {
        var picker = new OpenFileDialog { Filter = "PDF 或图片 (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png" };
        if (picker.ShowDialog(this) != true) return;
        var file = await ReadLimitedAsync(picker.FileName, 5 * 1024 * 1024);
        await api.UploadAttachmentAsync(lessonId, Path.GetFileName(picker.FileName), file);
        await ReloadAsync();
        status.Text = "附件已保存。";
    }

    private async Task PreviewAsync()
    {
        var file = Selected();
        if (file.ContentType == "application/pdf") { status.Text = "PDF 可以下载后在本地查看。"; return; }
        using var stream = new MemoryStream(await api.AttachmentBytesAsync(lessonId, file.Id));
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        new Window { Owner = this, Title = file.FileName, Width = 700, Height = 575,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new Image { Source = image, Margin = new Thickness(8) } }.ShowDialog();
    }

    private async Task DownloadAsync()
    {
        var file = Selected();
        var dialog = new SaveFileDialog { FileName = file.FileName, Filter = "当前类型|*" + Path.GetExtension(file.FileName) };
        if (dialog.ShowDialog(this) != true) return;
        await File.WriteAllBytesAsync(dialog.FileName, await api.AttachmentBytesAsync(lessonId, file.Id));
        status.Text = "附件已下载。";
    }

    private async Task DeleteAsync()
    {
        var file = Selected();
        if (MessageBox.Show(this, $"移除 {file.FileName}？", "移除附件", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        await api.DeleteAttachmentAsync(lessonId, file.Id);
        await ReloadAsync();
        status.Text = "附件已移除。";
    }

    private FeedbackAttachmentDto Selected() => files.SelectedItem as FeedbackAttachmentDto ??
        throw new InvalidOperationException("请先选择附件。");

    private async Task RunAsync(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        host.IsEnabled = false;
        status.Text = "";
        try { await operation(); }
        catch (Exception e) when (e is ApiFailure or InvalidOperationException or IOException or UnauthorizedAccessException or FileFormatException or NotSupportedException) { status.Text = e.Message; }
        catch (HttpRequestException) { status.Text = "无法连接 API，请稍后重试。"; }
        catch (TaskCanceledException) { status.Text = "请求超时，请重试。"; }
        finally { busy = false; host.IsEnabled = true; }
    }

    internal static async Task<byte[]> ReadLimitedAsync(string path, int limit)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length < 1 || stream.Length > limit)
            throw new InvalidOperationException($"文件应在 {limit / 1024 / 1024} MB 以内。");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes);
        return bytes;
    }
}
