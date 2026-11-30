using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class SchedulingRequestService(LessonDb db)
{
    private const int MaxWeeks = 12;
    private const int MaxBatchRows = 300;

    public async Task<IReadOnlyList<SchedulingRequestDto>> ListAsync(int? studentId, string? subject, DateOnly? from,
        DateOnly? to, string? status, CancellationToken ct)
    {
        if (from > to) throw RuleViolation.Invalid("查询起始日期不能晚于截止日期。");
        var term = subject?.Trim();
        var query = Requests();
        if (studentId is int student) query = query.Where(r => r.StudentId == student);
        if (!string.IsNullOrEmpty(term)) query = query.Where(r => r.Subject.Contains(term));
        if (from is DateOnly start) query = query.Where(r => r.EndDate >= start);
        if (to is DateOnly end) query = query.Where(r => r.StartDate <= end);
        query = status?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" => query,
            "pending" => query.Where(r => !r.IsArchived && r.Items.Any(i => !i.IsRetired && !i.PublishedLessonId.HasValue)),
            "complete" => query.Where(r => !r.IsArchived && r.Items.Any(i => i.PublishedLessonId.HasValue) &&
                !r.Items.Any(i => !i.IsRetired && !i.PublishedLessonId.HasValue)),
            "archived" => query.Where(r => r.IsArchived),
            _ => throw RuleViolation.Invalid("需求状态应为 pending、complete、archived 或 all。")
        };
        var rows = await query.OrderByDescending(r => r.Id).ToListAsync(ct);
        return rows.Select(ToDto).ToArray();
    }

    public async Task<SchedulingRequestDto> GetAsync(int id, CancellationToken ct) =>
        ToDto(await Requests().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw RuleViolation.Missing("排课需求"));

    public async Task<IReadOnlyList<SchedulingRequestDto>> CreateManyAsync(IReadOnlyList<SchedulingRequestInput> rows,
        CancellationToken ct = default)
    {
        if (rows.Count is < 1 or > MaxBatchRows)
            throw RuleViolation.Invalid($"每次须提交 1 到 {MaxBatchRows} 条排课需求。");

        var created = await ScheduleWrite.RunAsync(db, async () =>
        {
            var entries = new List<SchedulingRequest>(rows.Count);
            foreach (var row in rows)
            {
                var input = await ValidateAsync(row, ct);
                var request = new SchedulingRequest();
                Apply(request, input);
                ExpandItems(request);
                db.SchedulingRequests.Add(request);
                entries.Add(request);
            }
            return entries;
        });
        var ids = created.Select(r => r.Id).ToArray();
        var saved = await Requests().Where(r => ids.Contains(r.Id)).OrderBy(r => r.Id).ToListAsync(ct);
        return saved.Select(ToDto).ToArray();
    }

    public async Task<SchedulingRequestDto> UpdateAsync(int id, UpdateSchedulingRequest edit, CancellationToken ct)
    {
        await ScheduleWrite.RunAsync(db, async () =>
        {
            var request = await RequireAsync(id, ct);
            if (request.Version != edit.Version)
                throw RuleViolation.Conflict("需求版本已变化，请刷新后再编辑。");
            if (request.IsArchived)
                throw RuleViolation.Conflict("已归档的需求不能修改。");
            var input = await ValidateAsync(edit.Input, ct);
            if (request.Items.Any(i => i.PublishedLessonId.HasValue) && (request.StudentId != input.StudentId ||
                !request.Subject.Equals(input.Subject, StringComparison.OrdinalIgnoreCase)))
                throw RuleViolation.Conflict("需求已有已发布课节，学生和科目须保留。");
            Apply(request, input);
            request.Version++;
            ExpandItems(request);
            return request;
        });
        return await GetAsync(id, ct);
    }

    public Task ArchiveAsync(int id, CancellationToken ct) => ScheduleWrite.RunAsync(db, async () =>
    {
        var request = await RequireAsync(id, ct);
        if (!request.IsArchived)
        {
            request.IsArchived = true;
            request.Version++;
        }
        return request;
    });

    public Task DeleteAsync(int id, CancellationToken ct) => ScheduleWrite.RunAsync(db, async () =>
    {
        var request = await RequireAsync(id, ct);
        if (request.Items.Any(i => i.PublishedLessonId.HasValue) ||
            await db.Set<DraftRequest>().AnyAsync(d => d.RequestId == id, ct))
            throw RuleViolation.Conflict("需求已有排课草案或发布记录，可归档以保留历史。");
        db.SchedulingRequests.Remove(request);
        return request;
    });

    public async Task<SchedulingRequestInput> ValidateAsync(SchedulingRequestInput input, CancellationToken ct = default)
    {
        var subject = input.Subject?.Trim() ?? "";
        var location = input.Location?.Trim() ?? "";
        var notes = input.Notes?.Trim() ?? "";
        if (subject.Length is < 1 or > 80) throw RuleViolation.Invalid("科目须填写 1 到 80 个字符。");
        if (location.Length > 120 || notes.Length > 500)
            throw RuleViolation.Invalid("地点和备注分别最多 120 和 500 个字符。");
        ValidateRange(input.StartDate, input.EndDate);
        if (input.LessonsPerWeek is < 1 or > 14) throw RuleViolation.Invalid("每周节数须填写 1 到 14。");
        if (input.Minutes is < 15 or > 480) throw RuleViolation.Invalid("每节时长须填写 15 到 480 分钟。");
        if (input.Earliest >= input.Latest)
            throw RuleViolation.Invalid("最早开始须早于最晚结束。");

        var days = input.ExcludedDays?.Distinct().Order().ToArray() ?? [];
        if (days.Length > 6 || days.Any(d => !Enum.IsDefined(d)))
            throw RuleViolation.Invalid("不可上课星期须填写有效的星期，至少保留一个可上课日。");
        if (input.StudentId < 1) throw RuleViolation.Invalid("请选择学生。");
        var student = await db.Students.AsNoTracking().SingleOrDefaultAsync(s => s.Id == input.StudentId, ct);
        if (student is null) throw RuleViolation.Missing("学生");
        if (!student.IsActive || student.StudyStatus != StudentStudyStatus.Enrolled)
            throw RuleViolation.Conflict("该学生档案当前无法排课。");

        if (input.TeacherId is int teacherId)
        {
            var teacher = await db.TeacherProfiles.AsNoTracking().Include(p => p.Teacher).Include(p => p.Subjects)
                .SingleOrDefaultAsync(p => p.TeacherId == teacherId, ct);
            if (teacher is null) throw RuleViolation.Missing("指定教师");
            if (!SchedulingEngine.IsActiveTeacher(teacher))
                throw RuleViolation.Conflict("指定教师已停用或尚未验证邮箱。");
            if (!SchedulingEngine.Teaches(teacher, subject))
                throw RuleViolation.Conflict("指定教师无法教授该科目。");
        }

        return input with { Subject = subject, Location = location.Length == 0 ? "待定" : location,
            Notes = notes, ExcludedDays = days };
    }

    internal static void ValidateRange(DateOnly start, DateOnly end)
    {
        if (start.Year < 2000 || end.Year > 9998 || start > end)
            throw RuleViolation.Invalid("请填写有效的日期范围。");
        if ((Monday(end).DayNumber - Monday(start).DayNumber) / 7 + 1 > MaxWeeks)
            throw RuleViolation.Invalid($"日期范围最多覆盖 {MaxWeeks} 个自然周。");
    }

    private static void Apply(SchedulingRequest target, SchedulingRequestInput input)
    {
        target.StudentId = input.StudentId;
        target.TeacherId = input.TeacherId;
        target.Subject = input.Subject;
        target.StartDate = input.StartDate;
        target.EndDate = input.EndDate;
        target.LessonsPerWeek = input.LessonsPerWeek;
        target.Minutes = input.Minutes;
        target.Location = input.Location;
        target.Notes = input.Notes ?? "";
        target.ExcludedDaysMask = input.ExcludedDays!.Aggregate(0, (mask, day) => mask | (1 << (int)day));
        target.Earliest = input.Earliest;
        target.Latest = input.Latest;
        target.PreferAfternoon = input.PreferAfternoon;
    }

    private static void ExpandItems(SchedulingRequest request)
    {
        var available = request.Items.Where(i => !i.IsRetired).ToDictionary(i => (i.WeekStart, i.Ordinal));
        for (var week = Monday(request.StartDate); week <= request.EndDate; week = week.AddDays(7))
        {
            var start = week < request.StartDate ? request.StartDate : week;
            var weekEnd = week.AddDays(6);
            var end = weekEnd > request.EndDate ? request.EndDate : weekEnd;
            for (var ordinal = 1; ordinal <= request.LessonsPerWeek; ordinal++)
            {
                if (!available.Remove((week, ordinal), out var item))
                {
                    item = new SchedulingItem { WeekStart = week, Ordinal = ordinal };
                    request.Items.Add(item);
                }
                if (!item.PublishedLessonId.HasValue)
                {
                    item.StartDate = start;
                    item.EndDate = end;
                }
            }
        }
        foreach (var item in available.Values.Where(i => !i.PublishedLessonId.HasValue)) item.IsRetired = true;
    }

    private static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private IQueryable<SchedulingRequest> Requests() => db.SchedulingRequests.AsNoTracking().Include(r => r.Student)
        .Include(r => r.TeacherProfile).ThenInclude(profile => profile!.Teacher).Include(r => r.Items);

    private async Task<SchedulingRequest> RequireAsync(int id, CancellationToken ct) =>
        await db.SchedulingRequests.Include(r => r.Items).SingleOrDefaultAsync(r => r.Id == id, ct)
        ?? throw RuleViolation.Missing("排课需求");

    private static SchedulingRequestDto ToDto(SchedulingRequest row) => new(row.Id, row.Version, row.StudentId,
        row.Student.Name, row.Student.StudentNumber, row.Subject, row.StartDate, row.EndDate, row.LessonsPerWeek, row.Minutes,
        row.TeacherId, row.TeacherProfile?.Teacher.Name, row.TeacherProfile?.TeacherNumber, row.Location, row.Notes,
        Enum.GetValues<DayOfWeek>().Where(row.Excludes).ToArray(), row.Earliest, row.Latest, row.PreferAfternoon,
        row.IsArchived, row.Items.Where(i => !i.IsRetired || i.PublishedLessonId.HasValue)
            .OrderBy(i => i.WeekStart).ThenBy(i => i.Ordinal)
            .Select(i => new SchedulingItemDto(i.Id, i.RequestId, i.WeekStart, i.StartDate, i.EndDate, i.Ordinal,
                i.PublishedLessonId, i.IsRetired)).ToArray());
}
