using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using LessonRelay.Contracts;
using LessonRelay.Wpf;

internal static partial class Program
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Password = "RelayIELTS!10";

    [STAThread]
    private static int Main()
    {
        var application = new App();
        application.InitializeComponent();
        application.Startup += (_, _) => _ = application.Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle, new Action(async () =>
            {
                try
                {
                    var window = (MainWindow)application.MainWindow;
                    if (Environment.GetEnvironmentVariable("LESSON_RELAY_RECOVERY_SIGNAL") is { Length: > 0 } signal)
                        await VerifyRecoveryAsync(window, signal);
                    else
                    {
                        await VerifyAsync(window);
                        await VerifyWorkspaceAsync(window);
                    }
                    application.Shutdown(0);
                }
                catch (Exception error) { Console.Error.WriteLine(error); application.Shutdown(1); }
            }));
        return application.Run();
    }

    private static async Task VerifyAsync(MainWindow window)
    {
        Check(Descendants(window).OfType<Button>().Any(b => Equals(b.Content, "短信验证码登录")), "登录页缺少短信入口。");
        if (Environment.GetEnvironmentVariable("LESSON_RELAY_DESKTOP_BASELINE") != "1")
            await VerifyEmailDialogAsync(window);
        var api = typeof(MainWindow).GetField("api", Private)!.GetValue(window)!;
        var staff = await SignInAsync("ielts-staff");
        using var http = new HttpClient
        {
            BaseAddress = new Uri(Environment.GetEnvironmentVariable("LESSON_RELAY_API_URL")!.TrimEnd('/') + "/")
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staff.AccessToken);
        var today = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow, "Asia/Shanghai").Date;
        var past = today.AddDays(-1);
        var monday = past.AddDays(-(((int)past.DayOfWeek + 6) % 7));
        var week = monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var lessons = await http.GetFromJsonAsync<List<LessonDto>>($"api/lessons?weekStart={week}&search=IELTS-S01") ?? [];
        var own = lessons.Single(l => l.Start.Date == past && l.TeacherNumber == "IELTS-T01");

        var grid = Control<DataGrid>("LessonGrid");
        var keyword = Control<TextBox>("StudentSearch");
        var subject = Control<TextBox>("SubjectSearch");
        var weekField = Control<TextBox>("WeekField");
        var filter = Control<ComboBox>("ScheduleTeacherFilter");
        var state = Control<ComboBox>("ScheduleStateFilter");
        weekField.Text = week;
        keyword.Text = "IELTS-T02";
        subject.Text = "雅思";
        filter.SelectedItem = filter.Items.Cast<TeacherDto>().Single(t => t.TeacherNumber == "IELTS-T02");
        state.SelectedIndex = 1;
        await Run("ReloadLessonsAsync", [null]);
        Check(grid.Items.Count == 1, "叠加搜索和筛选后课表未返回目标记录。");
        Check((string)grid.Items[0].GetType().GetProperty("StudentLabel")!.GetValue(grid.Items[0])! == "周同学（IELTS-S02）",
            "同名学生没有显示可定位的编号。");
        grid.Items.SortDescriptions.Add(new SortDescription("StudentLabel", ListSortDirection.Descending));
        await Run("OpenLessonByIdAsync", [own.LessonId]);
        Check(Control<Button>("ReturnScheduleButton").Visibility == Visibility.Visible &&
            Control<TextBlock>("DetailMeta").Text.Contains($"课节 {own.LessonId}", StringComparison.Ordinal), "跳转详情未准确定位。");
        await Run("RestoreScheduleAsync", []);
        Check(keyword.Text == "IELTS-T02" && subject.Text == "雅思" && weekField.Text == week &&
            state.SelectedIndex == 1 && (filter.SelectedItem as TeacherDto)?.TeacherNumber == "IELTS-T02" &&
            grid.Items.SortDescriptions.Any(s => s.PropertyName == "StudentLabel" && s.Direction == ListSortDirection.Descending) &&
            grid.Items.Count == 1, "从详情返回后丢失搜索、筛选或排序。");

        typeof(MainWindow).GetMethod("SignOut", Private)!.Invoke(window, null);
        await SignInAsync("ielts-teacher");
        Check(Control<TeacherAvatarBadge>("WorkbenchAvatar").Background is ImageBrush, "教师工作台未显示已上传头像。");
        Check(Equals(Control<Button>("ReportNav").Content, "我的月报") &&
            Control<CheckBox>("ReportNeedsCheck").Visibility == Visibility.Visible, "教师月报缺少待核对筛选。");
        Control<TextBox>("MonthField").Text = past.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        Control<TextBox>("ReportStudentSearch").Text = "周同";
        Control<TextBox>("ReportLessonSearch").Text = own.LessonId.ToString(CultureInfo.InvariantCulture);
        await Run("ReloadReportAsync", []);
        var rows = Control<DataGrid>("ReportLessonGrid").Items.OfType<MonthlyLessonDto>().ToArray();
        Check(rows is [{ Minutes: 90 }] && rows[0].LessonId == own.LessonId, "月报页面未显示筛选后的实际课时。");

        var previewClass = typeof(MainWindow).Assembly.GetType("LessonRelay.Wpf.FeedbackPreview")!;
        var preview = (FlowDocument)previewClass.GetMethod("Document")!.Invoke(null, ["## 阅读\n- **证据句**"] )!;
        Check(preview.Blocks.OfType<Paragraph>().Any(p => p.Inlines.OfType<Bold>().Any()), "反馈 Markdown 未呈现加粗。");
        Console.WriteLine("WPF 原生控件通过 9 项断言（短信入口、搜索、回查、筛选/排序恢复、头像、月报及 Markdown）。");

        T Control<T>(string name) where T : class => (T)window.FindName(name);
        Task Invoke(string method, object?[] args) => (Task)typeof(MainWindow).GetMethod(method, Private)!.Invoke(window, args)!;
        Task Run(string method, object?[] args) => Invoke("RunAsync", [new Func<Task>(() => Invoke(method, args))]);
        async Task<LoginResponse> SignInAsync(string name)
        {
            var result = await (Task<LoginResponse>)api.GetType().GetMethod("SignInAsync")!.Invoke(api, [name, Password])!;
            await Run("EnterWorkspaceAsync", [result]);
            return result;
        }
    }

    private static async Task VerifyEmailDialogAsync(MainWindow window)
    {
        var username = (TextBox)window.FindName("UsernameBox");
        var original = username.Text;
        username.Text = "missing-email-smoke-user";
        var modal = ExerciseEmailDialogAsync();
        try
        {
            Click(Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "验证邮箱")));
            await modal;
        }
        finally { username.Text = original; }
        Console.WriteLine("WPF 邮箱验证通过：登录页打开表单、预填账号、发送请求并在表单中保留输入和显示错误。");

        async Task ExerciseEmailDialogAsync()
        {
            await WaitUntilAsync(() => Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible && w.Title == "验证账号邮箱"),
                "登录页无法打开邮箱验证窗口。");
            var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Title == "验证账号邮箱");
            try
            {
                var fields = Descendants(dialog).OfType<TextBox>().ToArray();
                var password = Descendants(dialog).OfType<PasswordBox>().Single();
                var send = Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, "发送验证码"));
                Check(send.IsEnabled && fields[0].Text == username.Text, "自助发送按钮或账号预填缺失。");
                password.Password = "invalid-password";
                Click(send);
                await WaitUntilAsync(() => send.IsEnabled && Descendants(dialog).OfType<TextBlock>().Any(t => t.Text.Contains("账号或密码错误")),
                    "发送失败后未显示服务端错误并允许重试。");
                Check(fields[0].Text == username.Text && fields[1].Text.Length == 0 && password.Password == "invalid-password", "发送失败后表单输入丢失。");
            }
            finally { dialog.Close(); }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
