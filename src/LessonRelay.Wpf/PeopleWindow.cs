using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class PeopleWindow : Window
{
    private readonly LessonRelayApiClient api;
    private readonly DockPanel layout = new();
    private readonly TabControl tabs = new() { Height = 39, Margin = new Thickness(0, 0, 0, 12) };
    private readonly DataGrid people = new() { MinColumnWidth = 56, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBox search = new() { MaxLength = 100 };
    private readonly ComboBox statusFilter = new() { DisplayMemberPath = nameof(Choice.Label) };
    private readonly TextBlock heading = new() { FontSize = 23, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock accountInfo = new() { LineHeight = 25 };
    private readonly TextBlock count = new() { Margin = new Thickness(0, 0, 0, 5) };
    private readonly TextBlock empty = new() { Visibility = Visibility.Collapsed };
    private readonly Button retry = new() { Content = "重试加载", Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { Margin = new Thickness(0, 10, 0, 0), MinHeight = 22 };
    private readonly WrapPanel actions = new() { Margin = new Thickness(0, 14, 0, 4) };
    private readonly StackPanel impacted = new() { Margin = new Thickness(0, 12, 0, 0) };
    private bool busy;
    private string CurrentRole => tabs.SelectedIndex == 0 ? Roles.Teacher : Roles.Academic;

    public PeopleWindow(Window owner, LessonRelayApiClient api)
    {
        this.api = api;
        Owner = owner;
        Style = (Style)FindResource("WindowStyle");
        Width = 1120;
        Height = 700;
        MinWidth = 930;
        MinHeight = 540;
        Title = "人员管理";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Content = new Border { Padding = new Thickness(20), Child = layout };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 13) };
        var add = Button("新增人员", () => EditAsync(null), primary: true);
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Add(add);
        header.Children.Add(new TextBlock { Text = "人员管理", Style = (Style)FindResource("PageHeading") });
        Place(header, Dock.Top);
        tabs.Items.Add(new TabItem { Header = "教师" });
        tabs.Items.Add(new TabItem { Header = "教务" });
        tabs.SelectedIndex = 0;
        Place(tabs, Dock.Top);
        Place(new Border { Style = (Style)FindResource("Sheet"), Padding = new Thickness(12, 7, 12, 7),
            Child = SetupFilters(), Margin = new Thickness(0, 0, 0, 10) }, Dock.Top);
        var statusBar = new DockPanel();
        retry.Style = (Style)FindResource("QuietButton");
        retry.Click += async (_, _) => await RunAsync(() => RefreshAsync());
        DockPanel.SetDock(retry, Dock.Right);
        statusBar.Children.Add(retry);
        statusBar.Children.Add(status);
        Place(statusBar, Dock.Bottom);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.7, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var registry = new DockPanel();
        DockPanel.SetDock(count, Dock.Top);
        registry.Children.Add(count);
        ScrollViewer.SetHorizontalScrollBarVisibility(people, ScrollBarVisibility.Auto);
        AddColumn("姓名", nameof(PersonAccountDto.Name), 91);
        AddColumn("登录名", nameof(PersonAccountDto.Username), 117);
        AddColumn("编号", nameof(PersonAccountDto.TeacherNumber), 106);
        AddColumn("邮箱", nameof(PersonAccountDto.Email), new DataGridLength(1, DataGridLengthUnitType.Star));
        AddColumn("账号状态", nameof(PersonAccountDto.AccountStatus), 81);
        System.Windows.Automation.AutomationProperties.SetName(people, "人员列表");
        count.Style = (Style)FindResource("SmallLabel");
        count.Margin = new Thickness(12, 9, 0, 8);
        empty.Style = (Style)FindResource("EmptyState");
        var table = new Grid();
        table.Children.Add(people);
        table.Children.Add(empty);
        registry.Children.Add(table);
        var registryCard = new Border { Style = (Style)FindResource("Sheet"), ClipToBounds = true, Child = registry };
        body.Children.Add(registryCard);

        var detail = new StackPanel();
        detail.Children.Add(heading);
        detail.Children.Add(accountInfo);
        detail.Children.Add(actions);
        detail.Children.Add(impacted);
        var detailCard = Card(new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(detailCard, 2);
        body.Children.Add(detailCard);
        layout.Children.Add(body);

        people.SelectionChanged += (_, _) => ShowAccount(people.SelectedItem as PersonAccountDto);
        tabs.SelectionChanged += async (_, e) =>
        {
            if (e.Source != tabs) return;
            search.Clear();
            statusFilter.SelectedIndex = 0;
            await RunAsync(() => RefreshAsync());
        };
        Loaded += async (_, _) => await RunAsync(() => RefreshAsync());
        ShowAccount(null);
    }

    private void Place(UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        layout.Children.Add(element);
    }

    private Border Card(UIElement child) => new() { Style = (Style)FindResource("Card"), Child = child };

    private UIElement SetupFilters()
    {
        var group = new WrapPanel();
        var statusChoices = new Choice[] { new("全部状态", ""), new("已启用", "enabled"), new("待验证", "pending"), new("已停用", "disabled") };
        statusFilter.ItemsSource = statusChoices;
        statusFilter.SelectedIndex = 0;
        search.Width = 195;
        statusFilter.Width = 124;
        group.Children.Add(Field("姓名、编号或邮箱", search));
        group.Children.Add(Field("账号状态", statusFilter));
        search.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await RunAsync(() => RefreshAsync());
        };
        var filterButton = Button("查询", () => RefreshAsync());
        filterButton.VerticalAlignment = VerticalAlignment.Bottom;
        filterButton.Margin = new Thickness(2, 0, 0, 3);
        group.Children.Add(filterButton);
        return group;

        StackPanel Field(string label, Control input)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 10, 3) };
            var title = new TextBlock { Text = label, Style = (Style)FindResource("FieldLabel") };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(input, title);
            column.Children.Add(title);
            column.Children.Add(input);
            return column;
        }
    }

    private void AddColumn(string caption, string property, DataGridLength width) => people.Columns.Add(new DataGridTextColumn
    {
        Header = caption, Binding = new Binding(property), Width = width, MinWidth = width.IsAbsolute ? width.Value : 160
    });

    private async Task RefreshAsync(int? selectedId = null)
    {
        selectedId ??= (people.SelectedItem as PersonAccountDto)?.UserId;
        var filter = (Choice?)statusFilter.SelectedItem;
        var rows = await api.PeopleAsync(CurrentRole, search.Text.Trim(), filter?.Value ?? "");
        people.ItemsSource = rows;
        count.Text = $"共 {rows.Count} 人";
        empty.Text = search.Text.Trim().Length > 0 || statusFilter.SelectedIndex > 0
            ? "没有找到匹配的人员，请调整筛选。"
            : "暂无人员，点击「新增人员」开始录入。";
        empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        people.SelectedItem = rows.FirstOrDefault(p => p.UserId == selectedId) ?? rows.FirstOrDefault();
        ShowAccount(people.SelectedItem as PersonAccountDto);
    }

    private void ShowAccount(PersonAccountDto? user)
    {
        actions.Children.Clear();
        impacted.Children.Clear();
        heading.Text = user?.Name ?? "账号详情";
        if (user is null)
        {
            accountInfo.Text = "选择人员可查看账号资料。";
            return;
        }

        accountInfo.Text = $"人员 ID   {user.UserId}\n登录名   {user.Username}\n邮箱   {user.Email ?? "—"}\n" +
            $"角色   {user.RoleText}\n账号状态   {user.AccountStatus}\n邮箱验证   " +
            (user.EmailVerifiedAt is { } verified ? Display.Time(verified) : "待验证") +
            (user.TeacherNumber is { } number ? $"\n教师编号   {number}" : "");
        actions.Children.Add(Button("编辑", () => EditAsync(user)));
        if (user.IsActive && !user.EmailVerifiedAt.HasValue)
            actions.Children.Add(Button("重发邮箱验证", async () =>
            {
                var delivery = await api.ResendEmailAsync(user.UserId);
                PeopleVerificationUi.ShowDelivery(this, delivery);
                status.Text = delivery.DemoCode is null ? "邮箱验证码已提交发送。" : "演示验证码已生成。";
            }));
        actions.Children.Add(Button(user.IsActive ? "停用" : "恢复", () => SetActiveAsync(user)));
        actions.Children.Add(Button("删除", () => DeleteAsync(user)));
    }

    private async Task EditAsync(PersonAccountDto? user)
    {
        var dialog = new FormDialog(this, user is null ? "新增人员" : "编辑人员", user is null ? "开通账号" : "保存");
        var roles = new Choice[] { new("授课教师", Roles.Teacher), new("教务", Roles.Academic) };
        var role = dialog.Choice("角色", roles, nameof(Choice.Label),
            (user?.Role ?? CurrentRole) == Roles.Teacher ? 0 : 1);
        var name = dialog.TextField("姓名", user?.Name ?? "", maxLength: 80);
        var loginName = dialog.TextField("登录名（字母、数字、点、下划线或连字符）", user?.Username ?? "", maxLength: 64);
        var email = dialog.TextField("邮箱", user?.Email ?? "", maxLength: 254);
        var number = dialog.TextField("教师编号（教师必填）", user?.TeacherNumber ?? "", maxLength: 40);
        number.IsEnabled = role.SelectedIndex == 0;
        role.SelectionChanged += (_, _) => number.IsEnabled = role.SelectedIndex == 0;
        var password = dialog.PasswordField(user is null ? "初始密码（至少 8 位）" : "新密码（留空沿用原密码）");
        PersonAccountRequest? request = null;
        dialog.Validate = () =>
        {
            var selectedRole = ((Choice)role.SelectedItem).Value;
            if ((user is null || password.Password.Length != 0) && password.Password.Length < 8)
                throw new InvalidOperationException("密码至少需要 8 位。");
            request = new PersonAccountRequest(FormDialog.Required(name, "姓名"), FormDialog.Required(loginName, "登录名"),
                FormDialog.Required(email, "邮箱"), selectedRole,
                selectedRole == Roles.Teacher ? FormDialog.Required(number, "教师编号") : null,
                password.Password.Length == 0 ? null : password.Password);
        };
        if (dialog.ShowDialog() != true) return;

        var saved = await api.SavePersonAsync(user?.UserId, request!);
        tabs.SelectedIndex = saved.Account.Role == Roles.Teacher ? 0 : 1;
        search.Clear();
        statusFilter.SelectedIndex = 0;
        await RefreshAsync(saved.Account.UserId);
        status.Text = user is null ? "人员已录入。" : "账号资料已保存。";
        if (saved.Delivery is { } delivery) PeopleVerificationUi.ShowDelivery(this, delivery);
        if (saved.DeliveryError is { } error)
            SetFailure($"账号已保存，邮箱仍待验证。{error}可在账号详情选择「重发邮箱验证」。", false);
    }

    private async Task SetActiveAsync(PersonAccountDto user)
    {
        if (user.IsActive && user.Role == Roles.Teacher && await ShowFutureLessonsAsync(user.UserId)) return;
        var active = !user.IsActive;
        if (!Ask(active ? "恢复账号" : "停用账号",
            active ? $"恢复 {user.Name} 的账号？" : $"停用 {user.Name} 的账号？已有会话将立即失效。")) return;

        try
        {
            await api.SetPersonActiveAsync(user.UserId, active);
            await RefreshAsync(user.UserId);
            status.Text = active ? "账号已恢复。" : "账号已停用。";
        }
        catch (ApiFailure ex) when (!active && ex.Status == HttpStatusCode.Conflict)
        {
            await ShowFutureLessonsAsync(user.UserId);
            status.Text = ex.Message;
        }
    }

    private async Task<bool> ShowFutureLessonsAsync(int userId)
    {
        var lessons = await api.PersonFutureLessonsAsync(userId);
        impacted.Children.Clear();
        if (lessons.Count == 0) return false;

        impacted.Children.Add(new TextBlock
        {
            Text = $"请先由教务处理 {lessons.Count} 节生效课节", FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Firebrick, Margin = new Thickness(0, 0, 0, 6)
        });
        foreach (var lesson in lessons)
            impacted.Children.Add(new TextBlock
            {
                Text = $"#{lesson.LessonId}  {lesson.Subject} · {lesson.StudentName}\n{Display.Duration(lesson.Start, lesson.End)}",
                Margin = new Thickness(0, 0, 0, 8)
            });
        status.Text = "账号仍有关联的生效课节。";
        return true;
    }

    private async Task DeleteAsync(PersonAccountDto user)
    {
        if (!Ask("删除人员", $"删除误建账号 {user.Username}？已有课节、请假或改期历史的账号可以停用。")) return;
        await api.DeletePersonAsync(user.UserId);
        await RefreshAsync();
        status.Text = "人员账号已删除。";
    }

    private Button Button(string label, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 7, 7) };
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private bool Ask(string title, string text) =>
        MessageBox.Show(this, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel) == MessageBoxResult.OK;

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        layout.IsEnabled = false;
        retry.Visibility = Visibility.Collapsed;
        status.Text = "正在加载…";
        status.Foreground = (Brush)FindResource("Muted");
        try { await action(); }
        catch (ApiFailure ex) { SetFailure(ex.Message, false); }
        catch (InvalidOperationException ex) { SetFailure(ex.Message, false); }
        catch (HttpRequestException) { SetFailure("暂时无法连接教务服务。", true); }
        catch (TaskCanceledException) { SetFailure("加载超时，请重试。", true); }
        finally
        {
            if (status.Text == "正在加载…") status.Text = "";
            layout.IsEnabled = true;
            busy = false;
        }
    }

    private void SetFailure(string message, bool canRetry)
    {
        status.Text = message;
        status.Foreground = (Brush)FindResource("Danger");
        retry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
    }
    private sealed record Choice(string Label, string Value);
}
