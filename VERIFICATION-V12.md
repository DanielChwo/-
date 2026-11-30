# V1.2 视觉与交互验收

## 从 V1.1 到 V1.2

| 页面 | 改动 |
| --- | --- |
| 登录与导航 | 暖白登录页保留账号和服务状态。导航用浅色底、图标与深青选中态，在窄窗下缩成图标栏。 |
| 教师工作台 | 下一节课使用独立的日期和时段区。确认表占左侧，右侧纵向排列「调课与通知」和「反馈待办」。 |
| 周课表 | 页首显示当前周与新建入口。筛选独立成区，日期和时段、姓名和编号分行，进度只有一处。 |
| 学生与人员 | 页首显示新增入口，列表使用统一表头、交替行、可见选中态。已选择的学生仍可在右侧查看。 |
| 改期 | 原安排与拟改安排并列。调整过的时间字段以深青描边和文字说明提示。原消息与提取结果并列，发送和返回按钮固定在底部，失败提示也留在该处。 |

常用控件统一使用 `App.xaml` 的配色、字体、间距和焦点样式。侧栏打开、定位和主要保存结果使用短动效。关闭 Windows 动画效果后，侧栏和状态按即时方式更新。启动与重试沿用原有 API 配置，本版没有业务 API 或数据库结构变更。

设计参考在 WPF 中落实为可折叠左侧导航、统一的识别顺序、原文与改期结果并列。附带的 frontend-design 文件用于布局评审和视觉检查。[Material 3 导航栏](https://m3.material.io/components/navigation-rail/overview) · [Windows 左侧导航](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview) · [Apple 布局指南](https://developer.apple.com/design/human-interface-guidelines/layout)

## 复验路径

1. 解压新版 ZIP，按 README 配置 API。双击新包的 `Start-LessonRelay.cmd`，检查登录、短信入口、邮箱验证和断线后的「重试」。
2. 用教务演示账号打开周课表。按 Ctrl+F 聚焦搜索框，按 Enter 查询，输入一个不存在的筛选词查看无匹配提示。用 Tab 验证按钮、文本框和下拉框都有可见焦点。
3. 从课表进入课节详情，选择「申请调课」。核对左侧旧时间、右侧拟改时间和改动提示。展开「从消息提取时间」，确认滚动以后依然能看到发送按钮。先尝试未核对时提交，确认原文和表单内容仍在。完成核对后重试。
4. 把窗口缩到 900 × 620，检查紧凑导航、全宽详情、候选和固定提交区。教师登录后检查下一节课和待办，管理员登录后检查人员表格与新增入口。
5. 如需在实际显示器复演，在 Windows 显示设置中分别使用 100% 和 125%，重新打开窗口并执行第 2 到第 4 步。可在辅助功能中关闭动画效果，复核侧栏和选中位置。

## 构建与隔离测试

```powershell
dotnet build LessonRelay.sln --no-restore -m:1 /p:UseSharedCompilation=false
dotnet build scripts/desktop-smoke/ReleaseDesktopSmoke.csproj --no-restore
$smoke = 'scripts/desktop-smoke/bin/Debug/net10.0-windows/ReleaseDesktopSmoke.dll'
$env:LESSON_RELAY_SCREENSHOTS = Join-Path $PWD 'artifacts/desktop-v12'
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite V1 -DesktopSmokeDll $smoke
pwsh -File scripts/Invoke-IsolatedVerification.ps1 -Suite Recovery -DesktopSmokeDll $smoke
pwsh -File scripts/Build-Release.ps1
```

需要生成 ZIP 时，先按 README 还原 win-x64 依赖。隔离用例使用合成学生、教师、课节和历史记录。
