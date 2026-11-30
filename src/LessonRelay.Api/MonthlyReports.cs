using System.Data;
using System.Globalization;
using ClosedXML.Excel;
using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class MonthlyReportQuery(LessonDb db, SchoolClock clock)
{
    public async Task<MonthlyReportDto> RunAsync(string month, int? teacherId, Actor actor, MonthlyReportFilter? filter = null)
    {
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            start.Year is < 2000 or > 9998)
            throw RuleViolation.Invalid("月份格式应为 yyyy-MM。");
        if (actor.IsTeacher && teacherId is int requestedTeacher && requestedTeacher != actor.Id) throw RuleViolation.Forbidden();
        var scope = actor.IsTeacher ? actor.Id : teacherId;
        var end = start.AddMonths(1);
        var startTime = start.ToDateTime(TimeOnly.MinValue);
        var endTime = end.ToDateTime(TimeOnly.MinValue);
        var now = clock.Now;
        var term = filter?.StudentSearch?.Trim() ?? "";
        var key = filter?.LessonId;
        var needsCheck = filter?.NeedsCheck == true;
        var filtered = term.Length > 0 || key.HasValue || needsCheck;
        var records = db.Lessons.AsNoTracking().Where(l => scope == null || l.TeacherId == scope);
        if (term.Length > 0) records = records.Where(l => l.Student.Name.Contains(term));
        if (key.HasValue) records = records.Where(l => l.Id == key);
        if (needsCheck) records = records.Where(l => l.Attendance == null && !l.IsCancelled && l.End < now);
        var eligibleIds = records.Select(l => l.Id);

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var teachers = await db.Accounts.AsNoTracking()
            .Where(a => (a.Role == Roles.Teacher || db.Lessons.Any(l => l.TeacherId == a.Id)) && (scope == null || a.Id == scope))
            .OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.Name, Number = db.TeacherProfiles.Where(p => p.TeacherId == a.Id)
                .Select(p => p.TeacherNumber).FirstOrDefault() }).ToListAsync();
        if (scope is not null && teachers.Count == 0) throw RuleViolation.Missing("教师");

        var lessons = await (
            from l in records
            let belongsToLessonMonth = l.Attendance != null
                ? l.Attendance.ActualDate >= start && l.Attendance.ActualDate < end
                : l.Start >= startTime && l.Start < endTime
            let deliveredInMonth = l.Feedback != null && l.Feedback.DeliveredAt >= startTime && l.Feedback.DeliveredAt < endTime
            where belongsToLessonMonth || deliveredInMonth
            orderby l.Start, l.Id
            select new
            {
                l.TeacherId,
                Row = new MonthlyLessonDto(l.Id, l.ScheduleVersion, l.Teacher.Name, l.Student.Name, l.Subject,
                    l.Start, l.End, l.Location, l.IsCancelled,
                    l.Attendance == null ? null : l.Attendance.ActualDate,
                    l.Attendance == null || !belongsToLessonMonth ? null : l.Attendance.Minutes,
                    l.Attendance == null ? null : l.Attendance.Result,
                    l.Feedback != null && l.Feedback.Status == FeedbackStatus.Submitted,
                    belongsToLessonMonth, deliveredInMonth,
                    l.Feedback == null ? null : l.Feedback.DeliveredAt,
                    l.Feedback == null || l.Feedback.DeliveredBy == null ? null : l.Feedback.DeliveredBy.Name,
                    l.Attendance == null && !l.IsCancelled && l.End < now)
            }).ToListAsync();

        var reschedules = await db.Reschedules.AsNoTracking()
            .Where(r => scope == null || r.Lesson.TeacherId == scope)
            .Where(r => !filtered || eligibleIds.Contains(r.LessonId))
            .Where(r => (r.HandledAt ?? r.RequestedAt) >= startTime && (r.HandledAt ?? r.RequestedAt) < endTime)
            .OrderBy(r => r.HandledAt ?? r.RequestedAt).ThenBy(r => r.Id)
            .Include(r => r.Lesson).ThenInclude(l => l.Teacher)
            .Include(r => r.Lesson).ThenInclude(l => l.Student)
            .Include(r => r.RequestedBy).Include(r => r.HandledBy)
            .ToListAsync();
        var leaveChanges = await db.Set<LeaveRecord>().AsNoTracking()
            .Where(r => scope == null || r.Lesson.TeacherId == scope)
            .Where(r => !filtered || eligibleIds.Contains(r.LessonId))
            .Where(r => r.LeaveAt >= startTime && r.LeaveAt < endTime)
            .Select(r => new MonthlyChangeDto(r.LessonId, r.Id, MonthlyChangeKind.Leave, r.Lesson.Teacher.Name, r.Lesson.Student.Name,
                null, r.Disposition, r.Party, r.Reason, r.LeaveAt, null, null, null, null,
                r.HandledBy.Name, r.RecordedAt, null, null, null, null)).ToListAsync();
        await transaction.CommitAsync();

        var held = lessons.Where(l => l.Row.BelongsToLessonMonth && l.Row.Result == AttendanceResult.Held && !l.Row.IsCancelled)
            .ToLookup(l => l.TeacherId);
        var delivered = lessons.Where(l => l.Row.FeedbackDeliveredInMonth).ToLookup(l => l.TeacherId);
        var summary = teachers.Select(t => new MonthlySummaryDto(t.Id, t.Name, held[t.Id].Count(),
            held[t.Id].Sum(l => l.Row.Minutes!.Value), delivered[t.Id].Count(), t.Number)).ToArray();
        var rescheduleDetails = reschedules.Select(LessonService.ToDto).ToArray();
        var changes = leaveChanges.Concat(rescheduleDetails.Select(r => new MonthlyChangeDto(r.LessonId, r.Id,
            MonthlyChangeKind.Reschedule, r.TeacherName, r.StudentName, r.Status, null, null, r.Reason,
            r.HandledAt ?? r.RequestedAt, r.OriginalStart, r.OriginalEnd, r.NewStart, r.NewEnd,
            r.RequestedBy, r.RequestedAt, r.HandledBy, r.HandledAt, r.OriginalVersion, r.AppliedVersion)))
            .OrderBy(r => r.HappenedAt).ThenBy(r => r.Kind).ThenBy(r => r.RecordId).ToArray();
        return new MonthlyReportDto(month, summary, lessons.Select(l => l.Row).ToArray(), rescheduleDetails, changes);
    }
}

internal static class MonthlyWorkbookWriter
{
    public static byte[] Create(MonthlyReportDto report)
    {
        using var workbook = new XLWorkbook();
        var summary = workbook.AddWorksheet("授课汇总");
        Fill(summary, ["月份", "教师编号", "教师", "实际授课节数", "实际授课分钟", "反馈发放数"],
            report.Summary.Select<MonthlySummaryDto, XLCellValue[]>(r => [
                DateTime.ParseExact(report.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.TeacherNumber ?? r.TeacherId.ToString(CultureInfo.InvariantCulture), r.TeacherName,
                r.HeldCount, r.HeldMinutes, r.FeedbackDeliveredCount
            ]));
        summary.Column(1).Style.DateFormat.Format = "yyyy-mm";
        var lessons = workbook.AddWorksheet("课节明细");
        Fill(lessons, ["课节编号", "排期版本", "教师", "学生", "科目", "计划开始", "计划结束", "地点",
            "实际日期", "本月授课分钟", "授课状态", "反馈状态", "发放登记时间", "发放登记人", "入月依据"],
            report.Lessons.Select<MonthlyLessonDto, XLCellValue[]>(r => [
                r.LessonId, r.ScheduleVersion, r.TeacherName, r.StudentName, r.Subject, r.Start, r.End, r.Location,
                r.ActualDate?.ToDateTime(TimeOnly.MinValue), r.Minutes, r.ResultText, r.FeedbackText,
                r.FeedbackDeliveredAt, r.FeedbackDeliveredBy ?? "", r.ReportScopeText
            ]));
        lessons.Columns(6, 7).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        lessons.Column(9).Style.DateFormat.Format = "yyyy-mm-dd";
        lessons.Column(13).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";

        var changes = workbook.AddWorksheet("请假与改期明细");
        Fill(changes, ["课节编号", "记录编号", "类型", "教师", "学生", "状态", "请假方", "归属时间", "原因", "登记或申请人",
            "登记或申请时间", "处理人", "处理时间", "原版本", "原开始", "原结束", "拟改开始", "拟改结束", "生效版本"],
            report.Changes.Select<MonthlyChangeDto, XLCellValue[]>(r => [
                r.LessonId, r.RecordId, r.KindText, r.TeacherName, r.StudentName, r.StatusText, r.PartyText,
                r.HappenedAt, r.Reason, r.RecordedBy, r.RecordedAt, r.HandledBy ?? "", r.HandledAt,
                r.OriginalVersion, r.OriginalStart, r.OriginalEnd, r.NewStart, r.NewEnd, r.AppliedVersion
            ]));
        changes.Column(8).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        changes.Column(9).Width = 42;
        changes.Column(11).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        changes.Column(13).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";
        changes.Columns(15, 18).Style.DateFormat.Format = "yyyy-mm-dd hh:mm";

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static void Fill(IXLWorksheet sheet, string[] headings, IEnumerable<XLCellValue[]> rows)
    {
        for (var col = 0; col < headings.Length; col++) sheet.Cell(1, col + 1).Value = headings[col];
        var row = 1;
        foreach (var values in rows)
        {
            row++;
            for (var col = 0; col < values.Length; col++) sheet.Cell(row, col + 1).Value = values[col];
            if (row % 2 == 0) sheet.Range(row, 1, row, headings.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F0F6F3");
        }

        var header = sheet.Range(1, 1, 1, headings.Length);
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1D5345");
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Font.Bold = true;
        sheet.Row(1).Height = 23;
        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, Math.Max(row, 2), headings.Length).SetAutoFilter();
        foreach (var column in sheet.Columns(1, headings.Length))
            column.Width = 24;
    }
}
