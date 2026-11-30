using System.Net.Http;
using System.Windows;

namespace LessonRelay.Wpf;

public partial class MainWindow
{
    private bool checkingService;

    private async void ServiceRetry_Click(object sender, RoutedEventArgs e) => await CheckServiceAsync();

    private async Task CheckServiceAsync()
    {
        if (checkingService) return;
        checkingService = true;
        ServiceBox.Visibility = Visibility.Visible;
        ServiceBox.Background = (System.Windows.Media.Brush)FindResource("QuietSurface");
        ServiceRetry.Visibility = Visibility.Collapsed;
        ServiceState.Text = "正在检查教务服务…";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var available = Application.Current is App app
                ? await app.CheckServiceAsync()
                : await App.IsReadyAsync(client, App.ServiceAddress);
            ServiceState.Text = available ? "" : "暂时无法连接教务服务";
            ServiceRetry.Visibility = ServiceBox.Visibility = VisibleWhen(!available);
            if (!available) ServiceBox.Background = (System.Windows.Media.Brush)FindResource("WarningSurface");
        }
        finally { checkingService = false; }
    }
}
