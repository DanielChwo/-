# V1.1 Windows 桌面验收

验收数据来自项目的合成账号和独立 MySQL 9.4 数据库。发布包保留了原有 WPF、ASP.NET Core、MySQL 和共享 DTO 项目。本版没有新增表或字段。

## 同一组数据的操作对比

启动按到达登录页前必须完成的操作计数，键入每个数据库字段不单独计数。导航窗口数统计可见 WPF 窗口，关键确认与文件选择器的操作另行验收。

| 操作 | V1.0 | V1.1 |
| --- | --- | --- |
| 打开单机发布包，启动进程未设置 MySQL 环境变量 | 双击后先出现「连接数据库」。填参数并点「启动」才进入登录，共 2 次操作，另需输入连接信息。 | 首次由部署人员在 API 保存连接。日常双击即显示登录，共 1 次操作。服务断开后点「重试」可在原窗口继续。 |
| 查看周课表、学生档案和月报 | 周课表与月报在主窗，学生档案打开第二个窗口。 | 主要模块共用一个窗口，详情在侧栏，窄窗口的课节详情使用主内容区。 |
| 搜索同名档案并新增 UX-S-3 | 默认显示 1、10、11、2、3。保存后清空搜索，选中新档案。 | 显示 1、2、3、10、11，原筛选仍在并高亮第 3 条。若当前筛选隐藏该生，可点「查看新学生」。 |
| 从课表查课，再从消息发起改期 | 查询、选课、申请调课；打开「从群消息提取」，核对日期并查找，在候选对话框点「采用到申请表」，回申请表填写原因并发出。 | Ctrl+F 聚焦师生搜索，查询并选课；在右栏申请调课，展开「从消息提取时间」，对照原文修订日期并勾选确认，查找并选用时段，填写原因并发送。同一区域保留原安排和拟改安排。 |

学生编号保留原显示格式。含数字的编号按最后一组连续数字的数值排序，按原编号、内部 ID 打破相同数值的平局。本版学生 API 沿用一次返回当前筛选结果的接口，表格滚动浏览，没有分页功能。

## 手动验收路径

1. 按 README 配置 API 后双击 WPF。关闭已有开发 API 后观察登录页的故障提示，恢复服务后点击「重试」，在同一窗口登录。单机包会自行尝试启动随包 API。
2. 在独立空库运行 `pwsh -File ./scripts/Verify-V10.ps1 -PrepareOnly`。使用脚本输出的教务账号，在「学生与教学档案」创建四条同名档案，用 UX-S-1、UX-S-2、UX-S-10、UX-S-11 编号。搜索 UX-S-，新增 UX-S-3。尝试用重复编号提交，改正后保存。再新增编号 ZZ-HIDDEN-4、姓名不同的学生，检查提示和「查看新学生」。关掉详情并确认排序与当前行保留。
3. 教务切到「周课表」，用 Ctrl+F 搜索脚本提供的改期课节对应学生。选课并点「申请调课」，粘贴「周日下午可以，最好三点以后」，提取后确认日期、查候选、选时段、填原因并发送。教师登录后在「我的工作台」查看变更和未读状态，审批后从课节详情核对历史。
4. 教师打开「课后反馈」，分别看待填写、待发放和已登记发放。为已结束课节补登授课并提交草稿。复制微信文本后刷新，状态仍为待发放。登记后切到「已登记发放」回查。已有历史的课节可通过「上次同科反馈」打开 PDF 或图片讲义。
5. 教师打开「我的月报」，选择月份及「待核对」，通过课节编号回查，关闭详情回到原筛选。教务可加教师筛选。「导出当前筛选」下载同口径的三张工作表。
6. 用 Tab 和 Shift+Tab 检查焦点，Ctrl+F 聚焦课表搜索，Enter 查询，Esc 关闭课节详情。把窗口缩至 900 × 620，并在 Windows 100% 和 125% 显示比例下复演第 3 步。

## 回归命令

```powershell
dotnet build LessonRelay.sln --no-restore -m:1 /p:UseSharedCompilation=false
dotnet build scripts/desktop-smoke/ReleaseDesktopSmoke.csproj --no-restore
$smoke = 'scripts/desktop-smoke/bin/Debug/net10.0-windows/ReleaseDesktopSmoke.dll'
$env:LESSON_RELAY_SCREENSHOTS = Join-Path $PWD 'artifacts/desktop-v11'
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite V1 -DesktopSmokeDll $smoke
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Recovery -DesktopSmokeDll $smoke
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Baseline
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite People
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Catalog
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Scheduling
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Legacy
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Upgrade
pwsh -File scripts/Build-Release.ps1
```

`UseApiLocalSettings` 可与 `PackagedDesktop` 一起使用。把发布包解压至临时路径，然后把 WPF 可执行文件作为 `-ApiExecutable` 传给验证脚本，测试脚本会临时写入独立数据库设置并清理。已有配置文件会保留。

## 实测结果

- .NET 10 构建通过，0 个警告、0 个错误。仓库的业务回归由 PowerShell 脚本和 WPF 冒烟程序执行。
- V1 套件通过 143 项 API 断言、9 项已有 WPF 断言及 5 项重启后头像持久化断言。新增的原生界面流程通过同名排序、重复编号后改正、隐藏筛选、单窗导航、Ctrl+F、模糊日期、时段候选、改期送审与月报返回检查。
- V0.3 基线通过 138 项断言。人员 79 项、档案 63 项、排期规则 56 项、旧版流程 84 项、反馈 53 项。V0.3 到本版的升级通过 84 项回归，额外核对了旧课节 ID 和纯文本反馈。
- 单机 ZIP 解压后读取 API 已保存的数据库配置，启动、退出和重启通过。通过关闭并恢复外部测试 API 复测登录页「重试」，同一窗口完成密码登录。
- 截图来自原生 WPF 的合成账号。截图检查覆盖 96 DPI 渲染，以及缩至 900 × 620 的 120 DPI 渲染。Windows 系统显示比例的两档手动切换、真实短信供应商、真实外部模型未在本轮实测。

## 改动文件

| 范围 | 主要文件 |
| --- | --- |
| 启动、服务状态、部署 | `App.xaml.cs`、`MainWindow.Connection.cs`、`LessonRelayApiClient.cs`、API `Program.cs` 和项目文件 |
| 单窗导航、学生、模板、个人中心 | `MainWindow.xaml`、`MainWindow.xaml.cs`、`MainWindow.Schedule.cs`、`CatalogView.xaml` 及其代码、`FeedbackTemplateWindow.cs`、`PeopleProfileView.cs` |
| 数值排序、保存及提示 | `StudentNumberOrder.cs`、`CatalogService.cs`、`StudentEditor.cs`、`FormDialog.cs` |
| 下一节课、课后反馈与月报 | `MainWindow.Workbench.cs`、`ScheduleCollaboration.cs`、`LessonService.cs`、`FeedbackDelivery.cs`、`FeedbackClient.cs`、`MainWindow.Release.cs`、相应共享 DTO |
| 改期、无障碍及视觉 | `RescheduleEditor.cs`、`MainWindow.Detail.cs`、`ViewRows.cs`、`App.xaml`、`WorkspaceMotion.cs` |
| 复测和打包 | `scripts/desktop-smoke`、`Invoke-IsolatedVerification.ps1`、`Build-Release.ps1`、`Directory.Build.props`、`README.md` |

Windows 左侧导航和自适应布局参考微软文档。附带的 frontend-design 文件用于字体层级、密度和截图检查。本版继续使用仓库原生 WPF 控件。[Windows 桌面导航](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview) · [微软公开示例](https://github.com/microsoft/WinUI-Gallery)
