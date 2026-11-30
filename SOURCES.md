# 参考来源

| 来源 | 使用情况 |
|---|---|
| [微软 ASP.NET Core TodoApi 教程](https://learn.microsoft.com/aspnet/core/tutorials/first-web-api) · [源仓库许可](https://github.com/dotnet/AspNetCore.Docs/blob/main/LICENSE) | 参考控制器、DTO、DbContext 与资源路由组织。自行实现学生、课节、反馈和改期模型。 |
| [微软 WPF Samples](https://github.com/microsoft/WPF-Samples) · [MIT](https://github.com/microsoft/WPF-Samples/blob/main/LICENSE) | 参考 DataGrid 数据绑定和选中行。XAML 布局、对话框及 API 调用为本项目实现。 |
| [CommunityToolkit MVVM Samples](https://github.com/CommunityToolkit/MVVM-Samples) | 参考 UI 状态与操作的职责。首版使用 WPF 原生数据绑定与事件。 |
| [JWT Bearer](https://learn.microsoft.com/aspnet/core/security/authentication/configure-jwt-bearer-authentication) · [资源授权](https://learn.microsoft.com/aspnet/core/security/authorization/resource-based) | 使用微软 NuGet 包验证令牌，在课节服务校验授课教师身份。 |
| [EF Core 事务示例](https://learn.microsoft.com/ef/core/saving/transactions) · [Pomelo 9.0.0](https://github.com/PomeloFoundation/Pomelo.EntityFrameworkCore.MySql/releases/tag/9.0.0) | 通过 NuGet 使用 Pomelo。项目定义排期写入锁、冲突检查和原子审批。 |
| [Stateless](https://github.com/dotnet-state-machine/stateless) | 参考按状态处理业务动作的组织方式。本项目用 C# 实现排期确认与审批规则。 |
| [ClosedXML](https://github.com/ClosedXML/ClosedXML) · [MIT](https://github.com/ClosedXML/ClosedXML/blob/develop/LICENSE) | 通过 NuGet 调用工作簿和筛选 API。工作表字段、月报口径与样式为本项目实现。 |

项目以官方示例为设计参考，业务代码和界面自行编写。NuGet 依赖的版本记录在各项目文件中。

## V0.2 参考

- WPF 的周课表和多选确认继续沿用官方示例的数据绑定方式。新增人员、档案、可用时段、请假和反馈发放由本项目实现。参见 [WPF Samples](https://github.com/microsoft/WPF-Samples) 和 [ASP.NET Core 示例](https://github.com/dotnet/AspNetCore.Docs)。
- 月报沿用 ClosedXML 的建表、保存和自动筛选 API。参见 [工作簿示例](https://github.com/ClosedXML/ClosedXML/blob/develop/docs/index.rst) 和 [自动筛选示例](https://github.com/ClosedXML/ClosedXML/blob/develop/docs/features/autofilter.rst)。

## V0.3 参考

- ClosedXML 读取模板和已填写的需求，保留原工作表及行号。列映射、预览校验和导入确认在本项目实现。[ClosedXML](https://github.com/ClosedXML/ClosedXML)
- CP-SAT 使用可选区间与 NoOverlap 为教师和学生分别防止重叠。本项目展开按周课项、过滤合法候选并保留锁定安排。[OR-Tools NoOverlap C# 示例](https://github.com/google/or-tools/blob/stable/ortools/sat/samples/NoOverlapSampleSat.cs)
- 分别使用需求和反馈的 JSON Schema 整理文本。模型输出进入人工核对，需求及反馈修改通过已有业务接口保存。[OpenAI .NET Structured Outputs 示例](https://github.com/openai/openai-dotnet/blob/main/examples/Chat/Example06_StructuredOutputs.cs)
- 草案发布复用 MySQL 排期锁和 EF Core 事务，复查结束后一次写入完整批次。[EF Core 事务](https://learn.microsoft.com/ef/core/saving/transactions)

## V1.0 参考

- Windows API 用系统图像解码验证头像和反馈图片，文件大小、尺寸和反馈归属由本项目校验。[.NET Image.FromStream](https://learn.microsoft.com/en-us/dotnet/api/system.drawing.image.fromstream)
