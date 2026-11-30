# V1.0 改动与验收记录

## 工作区与迁移

当前目录没有 `.git` 元数据，也未找到适用的 `AGENTS.md`。改动直接写入既有解决方案，发布包为本次交付快照。三项运行项目仍为 WPF、ASP.NET Core API 和共享 Contracts。额外的 WPF 测试程序在 `scripts/desktop-smoke`，未加入运行解决方案。

数据库通过既有初始化逻辑自动升级。版本 4 为 `ContactChallenges` 增加可空的登录码签发版本，并创建附件、头像映射、反馈模板和收藏表。模板种子在升级时加入。旧课程和反馈保留原主键及原字段。没有头像的账号由 WPF 使用默认头像。建议先备份库，再用 V1.0 启动器连接原库。

## 改动索引

| 功能 | WPF | API、服务与数据 |
| --- | --- | --- |
| 群消息改期 | `MainWindow.xaml.cs`、`RescheduleAiDialog.cs` | `RescheduleDraft.cs`、`SchedulingEngine.cs`，沿用 `LessonService.cs` 和审批事务 |
| 手机登录 | `SmsLoginWindow.cs`、`ReleaseApiClient.cs` | `SmsLogin.cs`、`PeopleService.cs`、`PeopleData.cs`、`Program.cs` |
| 反馈与附件 | `FeedbackPreview.cs`、`FeedbackAttachmentsWindow.cs`、`MainWindow.xaml.cs` | `FeedbackMedia.cs`，复用反馈草稿状态与课节归属 |
| 头像与模板 | `PeopleProfileWindow.cs`、`TeacherAvatarBadge.cs`、`FeedbackTemplateWindow.cs` | `FeedbackMedia.cs`、`FeedbackTemplates.cs`、`SchemaUpgrade.cs` |
| 课表与月报 | `MainWindow.xaml`、`MainWindow.Schedule.cs`、`MainWindow.Release.cs`、`ScheduleClient.cs` | `LessonService.cs`、`MonthlyReports.cs`、`Controllers.cs` |
| 共享契约 | `ReleaseModels.cs`、`ScheduleModels.cs`、`Models.cs` | 现有 URL 与旧请求字段继续支持 |

V0.3 的 WPF 使用界面事件和代码后置持有视图状态，例如 `MainWindow.Schedule.cs`、`SchedulingWindow.xaml.cs`。V1.0 继续复用这些入口。V0.3 中真实短信与反馈模板库没有可运行实现，Excel 排课导入模板属于已有的不同功能。

## 执行方式

在 Windows、.NET 10 SDK 和 MySQL 9.4 环境使用 PowerShell 7。隔离运行器会启动临时数据目录，因此可以与本机已有 MySQL 并存。

```powershell
dotnet restore LessonRelay.sln -r win-x64 -p:NuGetAuditMode=all
dotnet build LessonRelay.sln --no-restore -m:1 /p:UseSharedCompilation=false
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite V1
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite Baseline
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite Scheduling
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite Upgrade
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite Legacy
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite People
pwsh -File ./scripts/Invoke-IsolatedVerification.ps1 -Suite Catalog
dotnet build ./scripts/desktop-smoke/ReleaseDesktopSmoke.csproj -m:1
```

发布包启动联调时，将运行器的 `-ApiExecutable` 指向解压包里的 `wpf/LessonRelay.Wpf.exe`，同时加上 `-PackagedDesktop`。可加 `-DesktopSmokeDll` 指定已构建的 `ReleaseDesktopSmoke.dll`。

## 已取得的结果

- V0.3 修改前的构建 0 警告、0 错误。排课 138 项、跨月及历史 84 项、反馈 53 项、人员 79 项、学员与档案 63 项，共 417 项通过。
- V1.0 功能验收 143 项，重启后头像持久化和恢复默认另有 5 项。覆盖短信登录和核销、拒绝重发前的旧码、拒绝过期及错误码、停用账号、具备图片头部但解码失败的文件、保留原头像、PDF 与图片权限、待核对补登、模板收藏、模糊搜索和 Excel 数据类型。
- WPF 原生控件测试 9 项，包括短信入口、同名编号、筛选与排序恢复、已上传头像、月报实际课时与 Markdown 加粗。
- V1.0 回归累计通过 557 项。V0.3 排课 138 项、课项规则与改期 56 项、旧版升级与历史 84 项、历史业务 84 项、旧反馈跨月发放 53 项、人员 79 项、档案 63 项。
- 同一历史课节两次改期后，7 月实际授课 0 节、8 月实际授课 1 节 90 分钟；V1.0 样本的四个工作簿通过 Open XML 结构校验。
- 真实 OpenAI、真实短信投递和节省时间属于待验收项。本机验证码仅用于明确标注的演示模式。
