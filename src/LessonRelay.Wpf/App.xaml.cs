using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;

namespace LessonRelay.Wpf;

public partial class App : Application
{
    internal const string DefaultServiceUrl = "http://127.0.0.1:5197";
    internal static Uri ServiceAddress
    {
        get
        {
            var url = (Environment.GetEnvironmentVariable("LESSON_RELAY_API_URL") ?? DefaultServiceUrl).Trim();
            if (Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var address) &&
                address.Scheme is "http" or "https" && address.UserInfo.Length == 0 &&
                address.Query.Length == 0 && address.Fragment.Length == 0)
                return address;
            return new Uri(DefaultServiceUrl);
        }
    }

    private readonly CancellationTokenSource shuttingDown = new();
    private Process? bundledApi;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    internal async Task<bool> CheckServiceAsync()
    {
        var address = ServiceAddress;
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var ct = shuttingDown.Token;
        try
        {
            if (await IsReadyAsync(client, address, ct)) return true;

            var executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "api", "LessonRelay.Api.exe"));
            if (address.Scheme != "http" || address.Host != "127.0.0.1" || address.AbsolutePath != "/" ||
                !File.Exists(executable))
            {
                WriteDiagnostic($"教务服务未就绪。地址 {address.GetLeftPart(UriPartial.Authority)}。");
                return false;
            }

            if (bundledApi is null || bundledApi.HasExited)
            {
                bundledApi?.Dispose();
                var start = new ProcessStartInfo(executable)
                {
                    WorkingDirectory = Path.GetDirectoryName(executable)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                start.ArgumentList.Add("--urls");
                start.ArgumentList.Add(address.GetLeftPart(UriPartial.Authority));
                bundledApi = Process.Start(start) ?? throw new InvalidOperationException("无法启动本地 API。");
                bundledApi.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data is { Length: > 0 } message) WriteDiagnostic(message);
                };
                bundledApi.OutputDataReceived += (_, _) => { };
                bundledApi.BeginErrorReadLine();
                bundledApi.BeginOutputReadLine();
            }

            var deadline = Stopwatch.StartNew();
            while (!bundledApi.HasExited && deadline.Elapsed < TimeSpan.FromSeconds(20))
            {
                if (await IsReadyAsync(client, address, ct)) return true;
                await Task.Delay(220, ct);
            }
            WriteDiagnostic(bundledApi.HasExited ? $"本地 API 已退出，代码 {bundledApi.ExitCode}。" : "本地 API 就绪检查超时。");
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            WriteDiagnostic(ex.Message);
            return false;
        }
    }

    internal static async Task<bool> IsReadyAsync(HttpClient client, Uri address, CancellationToken ct = default)
    {
        try
        {
            using var response = await client.GetAsync(new Uri(address, "health"), ct);
            if (!response.IsSuccessStatusCode) return false;
            var data = await response.Content.ReadFromJsonAsync<HealthResponse>(cancellationToken: ct);
            return data?.Status == "ready";
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or NotSupportedException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private sealed record HealthResponse(string Status);

    private static readonly object LogLock = new();
    private static void WriteDiagnostic(string message)
    {
        try
        {
            lock (LogLock)
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LessonRelay", "logs");
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"service-{DateTime.Now:yyyyMMdd}.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceError("{0}", ex.Message); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        shuttingDown.Cancel();
        if (bundledApi is { } process)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { process.Dispose(); }
        }
        shuttingDown.Dispose();
        base.OnExit(e);
    }
}
