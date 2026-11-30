using System.Globalization;
using System.IO.Compression;
using System.Xml;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

[Route("api/scheduling-requests")]
[Authorize(Roles = Roles.Academic)]
public sealed class ExcelDemandController(ExcelDemandImport importer, SchedulingRequestService demands) : RelayController
{
    private const string ExcelType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet("import-template")]
    public IActionResult Template() => File(ExcelDemandImport.Workbook(), ExcelType, "排课需求导入模板.xlsx");

    [HttpGet("import-demo")]
    public IActionResult Demo([FromQuery] DateOnly firstWeek) =>
        firstWeek.Year is >= 2000 and <= 2099
            ? File(ExcelDemandImport.Workbook(firstWeek), ExcelType, "暑期排课需求-30条合成样例.xlsx")
            : BadRequest(new ProblemDetails { Title = "请提供 2000 至 2099 年的样例首周日期。" });

    [HttpPost("import-preview")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(5 * 1024 * 1024)]
    public async Task<ExcelDemandPreview> Preview(IFormFile file, CancellationToken ct)
    {
        if (file.Length is 0 or > ExcelDemandImport.MaximumBytes ||
            !Path.GetExtension(file.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw RuleViolation.Invalid("请选择不大于 4 MB 的 .xlsx 文件。");
        await using var contents = file.OpenReadStream();
        return await importer.PreviewAsync(contents, ct);
    }

    [HttpPost("import")]
    public Task<IReadOnlyList<SchedulingRequestDto>> Import(ConfirmExcelDemandImport request, CancellationToken ct) =>
        demands.CreateManyAsync(request.Rows, ct);
}

public sealed class ExcelDemandImport(LessonDb db, SchedulingRequestService demands)
{
    public const long MaximumBytes = 4 * 1024 * 1024;
    private const long MaxExpandedBytes = 30 * 1024 * 1024;
    private const int MaximumRows = 500;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] Headers =
    [
        "学生编号", "科目", "开始日期", "结束日期", "每周节数", "每节分钟数",
        "指定教师编号", "地点", "备注", "不可上课星期", "最早开始", "最晚结束", "下午优先"
    ];

    public async Task<ExcelDemandPreview> PreviewAsync(Stream input, CancellationToken ct)
    {
        var lines = ReadLines(input);
        var studentNumbers = Numbers(lines, 0);
        var students = await db.Students.AsNoTracking().Where(s => studentNumbers.Contains(s.StudentNumber))
            .Select(s => new { s.Id, s.StudentNumber })
            .ToDictionaryAsync(s => s.StudentNumber, s => s.Id, StringComparer.OrdinalIgnoreCase, ct);
        var teacherNumbers = Numbers(lines, 6);
        var teachers = await db.TeacherProfiles.AsNoTracking().Where(t => teacherNumbers.Contains(t.TeacherNumber))
            .Select(t => new { t.TeacherId, t.TeacherNumber })
            .ToDictionaryAsync(t => t.TeacherNumber, t => t.TeacherId, StringComparer.OrdinalIgnoreCase, ct);

        var result = new List<ExcelDemandRow>(lines.Count);
        foreach (var line in lines)
        {
            ct.ThrowIfCancellationRequested();
            var value = line.Values;
            var errors = line.Errors;
            SchedulingRequestInput? parsed = null;
            if (errors.Count == 0)
            {
                var student = 0;
                if (value[0].Length == 0) errors.Add("学生编号不能为空。");
                else if (value[0].Length > 32) errors.Add("学生编号最多 32 个字符。");
                else if (!students.TryGetValue(value[0], out student)) errors.Add($"找不到学生编号 {value[0]}。");

                int? teacher = null;
                if (value[6].Length != 0)
                {
                    if (value[6].Length > 32) errors.Add("指定教师编号最多 32 个字符。");
                    else if (teachers.TryGetValue(value[6], out var id)) teacher = id;
                    else errors.Add($"找不到教师编号 {value[6]}。");
                }

                if (value[1].Length == 0) errors.Add("科目不能为空。");
                if (!IntakeValues.TryDate(value[2], out var start)) errors.Add("开始日期应为 yyyy-MM-dd。");
                if (!IntakeValues.TryDate(value[3], out var end)) errors.Add("结束日期应为 yyyy-MM-dd。");
                if (!int.TryParse(value[4], NumberStyles.None, Invariant, out var count)) errors.Add("每周节数应为整数。");
                if (!int.TryParse(value[5], NumberStyles.None, Invariant, out var minutes)) errors.Add("每节分钟数应为整数。");
                if (!IntakeValues.TryDays(value[9], out var days)) errors.Add("不可上课星期格式示例为 周三、周五。");
                if (!IntakeValues.TryOptionalTime(value[10], out var earliest)) errors.Add("最早开始应为 HH:mm。");
                if (!IntakeValues.TryOptionalTime(value[11], out var latest)) errors.Add("最晚结束应为 HH:mm。");
                if (!TryPreference(value[12], out var afternoon)) errors.Add("下午优先填 是 或 否。");
                if (errors.Count == 0)
                {
                    try
                    {
                        parsed = await demands.ValidateAsync(new SchedulingRequestInput(student, value[1], start, end, count,
                            minutes, teacher, value[7].Length == 0 ? "待定" : value[7], value[8], days, earliest, latest, afternoon), ct);
                    }
                    catch (RuleViolation ex) { errors.Add(ex.Message); }
                }
            }
            result.Add(new ExcelDemandRow(line.Worksheet, line.Row, Display(value[0], 32), Display(value[1], 80), parsed, errors));
        }

        if (result.Count == 0) throw RuleViolation.Invalid("工作簿没有可读取的需求行。");
        return new ExcelDemandPreview(result);
    }

    private static string[] Numbers(IEnumerable<ExcelLine> lines, int column) => lines.Select(l => l.Values[column])
        .Where(n => n.Length is > 0 and <= 32).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static List<ExcelLine> ReadLines(Stream input)
    {
        try
        {
            // Inspect the package before loading it into memory through ClosedXML.
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true))
            {
                if (archive.Entries.Count > 512)
                    throw RuleViolation.Invalid("工作簿内容过大，请拆分文件后再导入。");
                var buffer = new byte[16 * 1024];
                var expandedBytes = 0L;
                foreach (var entry in archive.Entries)
                {
                    if (entry.Length > MaxExpandedBytes - expandedBytes)
                        throw RuleViolation.Invalid("工作簿内容过大，请拆分文件后再导入。");
                    using var part = entry.Open();
                    int count;
                    while ((count = part.Read(buffer)) != 0)
                    {
                        expandedBytes += count;
                        if (expandedBytes > MaxExpandedBytes)
                            throw RuleViolation.Invalid("工作簿内容过大，请拆分文件后再导入。");
                    }
                }
            }

            input.Position = 0;
            using var book = new XLWorkbook(input);
            var lines = new List<ExcelLine>();
            foreach (var sheet in book.Worksheets)
            {
                var rows = sheet.RowsUsed(XLCellsUsedOptions.Contents);
                var header = rows.FirstOrDefault();
                if (header is null) continue;
                var positions = new Dictionary<string, int>(StringComparer.Ordinal);
                var duplicate = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in header.CellsUsed(XLCellsUsedOptions.Contents))
                {
                    if (cell.HasFormula) continue;
                    var name = cell.GetString().Trim();
                    if (Headers.Contains(name) && !positions.TryAdd(name, cell.Address.ColumnNumber))
                        duplicate.Add(name);
                }

                var missing = Headers.Take(6).Where(name => !positions.ContainsKey(name)).ToArray();
                if (missing.Length != 0 || duplicate.Count != 0)
                {
                    var errors = new List<string>();
                    if (missing.Length != 0) errors.Add($"缺少列 {string.Join("、", missing)}。");
                    if (duplicate.Count != 0) errors.Add($"重复列 {string.Join("、", duplicate)}。");
                    lines.Add(new ExcelLine(sheet.Name, header.RowNumber(), Headers.Select(_ => "").ToArray(), errors));
                    continue;
                }

                foreach (var row in rows.Skip(1))
                {
                    if (lines.Count >= MaximumRows) throw RuleViolation.Invalid("单次最多预览 500 条工作表行。");
                    var values = new string[Headers.Length];
                    var errors = new List<string>();
                    for (var col = 0; col < Headers.Length; col++)
                    {
                        values[col] = "";
                        if (!positions.TryGetValue(Headers[col], out var ordinal)) continue;
                        var cell = row.Cell(ordinal);
                        if (cell.HasFormula) errors.Add($"{Headers[col]}应填入实际值。");
                        else values[col] = ReadValue(cell, col);
                    }
                    if (values.Any(v => v.Length != 0) || errors.Count != 0)
                        lines.Add(new ExcelLine(sheet.Name, row.RowNumber(), values, errors));
                }
            }
            return lines;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OpenXmlPackageException
            or ArgumentException or XmlException or FormatException or InvalidOperationException)
        {
            throw RuleViolation.Invalid("无法读取此 Excel 文件，请另存为 .xlsx 后重试。");
        }
    }

    private static string ReadValue(IXLCell cell, int col)
    {
        if (cell.DataType == XLDataType.Blank) return "";
        if (col is 2 or 3)
        {
            if (cell.DataType == XLDataType.DateTime)
                return cell.GetDateTime().ToString("yyyy-MM-dd", Invariant);
            if (cell.DataType == XLDataType.Number && cell.GetDouble() is >= 2 and <= 2958465)
                return DateTime.FromOADate(cell.GetDouble()).ToString("yyyy-MM-dd", Invariant);
        }
        if (col is 10 or 11)
        {
            if (cell.DataType == XLDataType.TimeSpan && TimeSpan.Zero <= cell.GetTimeSpan() &&
                cell.GetTimeSpan() < TimeSpan.FromDays(1))
                return TimeOnly.FromTimeSpan(cell.GetTimeSpan()).ToString("HH:mm", Invariant);
            if (cell.DataType == XLDataType.DateTime)
                return cell.GetDateTime().ToString("HH:mm", Invariant);
            if (cell.DataType == XLDataType.Number && cell.GetDouble() is >= 0 and < 1)
                return TimeOnly.FromTimeSpan(TimeSpan.FromDays(cell.GetDouble())).ToString("HH:mm", Invariant);
        }
        if (cell.DataType == XLDataType.Number) return cell.GetDouble().ToString(Invariant);
        return cell.GetString().Trim();
    }

    private static bool TryPreference(string value, out bool result)
    {
        result = value.ToLowerInvariant() is "是" or "yes" or "true" or "1";
        return result || value.ToLowerInvariant() is "" or "否" or "no" or "false" or "0";
    }

    private static string Display(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    public static byte[] Workbook(DateOnly? firstWeek = null)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("排课需求");
        for (var i = 0; i < Headers.Length; i++) sheet.Cell(1, i + 1).Value = Headers[i];
        var row = sheet.Range(1, 1, 1, Headers.Length);
        row.Style.Font.Bold = true;
        row.Style.Font.FontColor = XLColor.White;
        row.Style.Fill.BackgroundColor = XLColor.FromHtml("#285953");
        sheet.Row(1).Height = 22;
        sheet.SheetView.FreezeRows(1);
        sheet.Columns(1, Headers.Length).Width = 16;
        sheet.Column(9).Width = 35;
        sheet.Columns(3, 4).Style.DateFormat.Format = "yyyy-mm-dd";
        sheet.Columns(11, 12).Style.DateFormat.Format = "hh:mm";
        if (firstWeek is { } first)
        {
            var monday = first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
            for (var i = 1; i <= 30; i++)
            {
                var r = i + 1;
                var week = monday.AddDays((i - 1) / 10 * 7);
                sheet.Cell(r, 1).Value = $"V03-S{i:00}";
                sheet.Cell(r, 2).Value = "阅读";
                sheet.Cell(r, 3).Value = week.ToDateTime(TimeOnly.MinValue);
                sheet.Cell(r, 4).Value = week.AddDays(6).ToDateTime(TimeOnly.MinValue);
                sheet.Cell(r, 5).Value = i <= 6 ? 2 : 1;
                if (i != 2) sheet.Cell(r, 6).Value = 60;
                sheet.Cell(r, 8).Value = "暑期教室";
                sheet.Cell(r, 9).Value = i switch
                {
                    1 or 30 => "合成同名学生，按编号核对",
                    2 => "缺少分钟数",
                    3 => "师生交集小于 60 分钟",
                    4 => "合法时段被已发布课节占用",
                    _ => "合成示例"
                };
                if (i == 1) sheet.Cell(r, 10).Value = "周三";
                if (i % 3 == 0) sheet.Cell(r, 13).Value = "是";
            }
        }

        using var output = new MemoryStream();
        book.SaveAs(output);
        return output.ToArray();
    }

    private sealed record ExcelLine(string Worksheet, int Row, string[] Values, List<string> Errors);
}
