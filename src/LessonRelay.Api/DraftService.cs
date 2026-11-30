using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class DraftService(LessonDb db, CatalogService catalog, SchedulingEngine engine, SchoolClock clock)
{
    private const int MaxItems = 180;

    public Task<List<ScheduleDraftSummaryDto>> ListAsync() => db.Set<ScheduleDraft>().AsNoTracking()
        .OrderByDescending(d => d.UpdatedAt).ThenByDescending(d => d.Id)
        .Select(d => new ScheduleDraftSummaryDto(d.Id, d.Title, d.Version, d.Algorithm, d.CreatedAt,
            d.UpdatedAt, d.PublishedAt, d.Items.Count(i => i.TeacherId != null), d.Items.Count(i => i.TeacherId == null)))
        .ToListAsync();

    public async Task<ScheduleDraftDto> GetAsync(int id) => await ProjectAsync(await LoadAsync(id, track: false));

    public async Task<ScheduleDraftDto> CreateAsync(CreateScheduleDraft request, CancellationToken cancellationToken)
    {
        ValidateAlgorithm(request.Algorithm);
        var draft = await ScheduleWrite.RunAsync(db, async () =>
        {
            var demands = await ReadRequestsAsync(request.RequestIds);
            var now = clock.Now;
            var newDraft = new ScheduleDraft
            {
                Title = string.IsNullOrWhiteSpace(request.Title) ? $"暑期课表 {now:MM-dd HH:mm}" : request.Title.Trim(),
                CreatedAt = now, UpdatedAt = now,
                Requests = demands.Select(r => new DraftRequest { Request = r, RequestVersion = r.Version }).ToList()
            };
            await SetPlanAsync(newDraft, demands, request.Algorithm, cancellationToken);
            db.Add(newDraft);
            return newDraft;
        });
        return await ProjectAsync(draft);
    }

    public async Task<List<ScheduleComparisonDto>> CompareAsync(CompareScheduleRequest request, CancellationToken cancellationToken)
    {
        var demands = await ReadRequestsAsync(request.RequestIds);
        var items = UnpublishedItems(demands);
        var sets = await engine.GenerateAsync(items, ct: cancellationToken);
        var comparisons = new List<ScheduleComparisonDto>();
        foreach (var algorithm in Enum.GetValues<SchedulingAlgorithm>())
        {
            var solution = engine.Solve(sets, [], algorithm);
            var wait = await engine.TotalWaitingMinutesAsync(solution.Selected, cancellationToken);
            comparisons.Add(new(algorithm, Metrics(solution.Selected, items.Length, wait,
                solution.ElapsedMs, solution.TimeLimitReached)));
        }
        return comparisons;
    }

    public async Task<ScheduleDraftDto> SolveAsync(int id, SolveScheduleDraft request, CancellationToken cancellationToken)
    {
        ValidateAlgorithm(request.Algorithm);
        var draft = await ScheduleWrite.RunAsync(db, async () =>
        {
            var current = await LoadAsync(id);
            RequireEditable(current, request.Version);
            await db.Entry(current).Collection(d => d.Requests).Query()
                .Include(r => r.Request).ThenInclude(r => r.Items)
                .Include(r => r.Request).ThenInclude(r => r.Student).LoadAsync(cancellationToken);
            var active = current.Requests.Select(r => r.Request).Where(r => !r.IsArchived).ToArray();
            await SetPlanAsync(current, active, request.Algorithm, cancellationToken);
            foreach (var link in current.Requests.ToArray())
            {
                if (link.Request.IsArchived) db.Remove(link);
                else link.RequestVersion = link.Request.Version;
            }
            Touch(current);
            return current;
        });
        return await ProjectAsync(draft);
    }

    public Task DeleteAsync(int id, int version) => ScheduleWrite.RunAsync(db, async () =>
    {
        var draft = await LoadAsync(id);
        RequireEditable(draft, version);
        db.Remove(draft);
        return draft;
    });

    public async Task<IReadOnlyList<DraftOptionDto>> OptionsAsync(int id, int draftLessonId, CancellationToken cancellationToken)
    {
        var draft = await LoadAsync(id, track: false);
        if (draft.PublishedAt.HasValue) throw RuleViolation.Conflict("已发布草案保留原安排。");
        var row = RequireRow(draft, draftLessonId);
        RequireCurrent(draft, row);
        var candidates = await OptionsForRowAsync(draft, row, cancellationToken);
        return candidates.Select(c => new DraftOptionDto(c.TeacherId, c.TeacherName ?? "", c.TeacherNumber ?? "",
            c.Start, c.End, c.TeacherWaitMinutes, c.StudentWaitMinutes, c.Preferred)).ToArray();
    }

    public async Task<ScheduleDraftDto> UpdateItemAsync(int id, int draftLessonId, UpdateDraftLesson request,
        CancellationToken cancellationToken)
    {
        var draft = await ScheduleWrite.RunAsync(db, async () =>
        {
            var current = await LoadAsync(id);
            RequireEditable(current, request.Version);
            var row = RequireRow(current, draftLessonId);
            switch (request.Action)
            {
                case DraftLessonAction.Remove:
                    Clear(row, "教务移出了本节，可重新添加候选。");
                    break;
                case DraftLessonAction.SetLock:
                    if (request.IsLocked is null) throw RuleViolation.Invalid("请选择锁定或解锁。");
                    if (request.IsLocked.Value && !row.Assigned) throw RuleViolation.Conflict("请先为这一节选择时段。");
                    if (request.IsLocked.Value) RequireCurrent(current, row);
                    row.IsLocked = request.IsLocked.Value;
                    break;
                case DraftLessonAction.Assign:
                    RequireCurrent(current, row);
                    if (request.TeacherId is not int teacher || request.Start is not DateTime start ||
                        start.Kind != DateTimeKind.Unspecified)
                        throw RuleViolation.Invalid("请选择候选教师和北京时间。");
                    var duration = row.RequestItem.Request.Minutes;
                    if (start.Year is < 2000 or > 9998) throw RuleViolation.Invalid("请选择有效的开始日期。");
                    var target = new ScheduleCandidate(row.RequestItemId, teacher, row.RequestItem.Request.StudentId, start,
                        start.AddMinutes(duration), 0, 0, false);
                    var invalid = await ValidateSlotAsync(row, target, ExistingSelections(current, row.Id));
                    if (invalid is not null) throw new DraftConflict([new(row.Id, invalid)]);

                    var available = await OptionsForRowAsync(current, row, cancellationToken);
                    var chosen = available.FirstOrDefault(c => c.TeacherId == teacher && c.Start == start)
                        ?? throw new DraftConflict([new(row.Id, "这条候选已变化，请刷新时段列表。")]);
                    Assign(row, chosen);
                    if (request.IsLocked.HasValue) row.IsLocked = request.IsLocked.Value;
                    break;
                default:
                    throw RuleViolation.Invalid("请选择有效的草案操作。");
            }
            if (request.Action != DraftLessonAction.SetLock)
                current.TotalWaitingMinutes = await engine.TotalWaitingMinutesAsync(ExistingSelections(current), cancellationToken);
            Touch(current);
            return current;
        });
        return await ProjectAsync(draft);
    }

    public Task<DraftRecheckDto> RecheckAsync(int id, int version) => ScheduleWrite.RunAsync(db, async () =>
    {
        var draft = await LoadAsync(id);
        if (draft.PublishedAt.HasValue) return new DraftRecheckDto(draft.Version, []);
        RequireEditable(draft, version);
        return new DraftRecheckDto(draft.Version, await CollectIssuesAsync(draft));
    });

    public async Task<ScheduleDraftDto> PublishAsync(int id, int version, Actor actor)
    {
        var draft = await ScheduleWrite.RunAsync(db, async () =>
        {
            var current = await LoadAsync(id);
            if (current.PublishedAt.HasValue) return current;
            RequireEditable(current, version);
            var assignments = current.Items.Where(r => r.Assigned).ToArray();
            if (assignments.Length == 0) throw RuleViolation.Conflict("草案里至少需要一节已安排的课。");
            var issues = await CollectIssuesAsync(current);
            if (issues.Count != 0) throw new DraftConflict(issues);

            current.TotalWaitingMinutes = await engine.TotalWaitingMinutesAsync(ExistingSelections(current));
            foreach (var row in assignments)
            {
                var demand = row.RequestItem.Request;
                var lesson = new Lesson
                {
                    StudentId = demand.StudentId, TeacherId = row.TeacherId!.Value, Subject = row.Subject,
                    Location = row.Location, Notes = demand.Notes ?? "", Start = row.Start!.Value, End = row.End!.Value,
                    CreatedById = actor.Id
                };
                db.Lessons.Add(lesson);
                row.PublishedLesson = lesson;
                row.RequestItem.PublishedLesson = lesson;
            }
            current.PublishedAt = clock.Now;
            Touch(current);
            return current;
        });
        return await ProjectAsync(draft);
    }

    private async Task SetPlanAsync(ScheduleDraft draft, IReadOnlyList<SchedulingRequest> demands, SchedulingAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        var items = UnpublishedItems(demands);
        var itemMap = items.ToDictionary(i => i.Id);
        var lockedRows = draft.Items.Where(r => r.IsLocked && r.Assigned).ToArray();
        var locked = lockedRows.Select(Selection).ToArray();
        var invalidLocks = new List<DraftIssueDto>();
        foreach (var row in lockedRows)
        {
            if (!itemMap.ContainsKey(row.RequestItemId))
            {
                invalidLocks.Add(new(row.Id, "锁定项的需求已归档或课项已变化。请先解锁。"));
                continue;
            }
            var slot = Selection(row);
            var issue = await ValidateSlotAsync(row, slot, locked.Where(l => l.ItemId != row.RequestItemId).ToArray());
            if (issue is not null) invalidLocks.Add(new(row.Id, $"锁定项需要处理：{issue}"));
        }
        if (invalidLocks.Count > 0) throw new DraftConflict(invalidLocks);
        var lockedIds = locked.Select(l => l.ItemId).ToHashSet();
        var sets = await engine.GenerateAsync(items.Where(i => !lockedIds.Contains(i.Id)).ToArray(), locked,
            ct: cancellationToken);
        var solution = engine.Solve(sets, locked, algorithm);
        var selections = solution.Selected.Where(s => !lockedIds.Contains(s.ItemId)).ToDictionary(s => s.ItemId);
        var reasons = sets.ToDictionary(s => s.ItemId, s => s.EmptyReason);
        foreach (var obsolete in draft.Items.Where(i => !itemMap.ContainsKey(i.RequestItemId)).ToArray())
        {
            draft.Items.Remove(obsolete);
            db.Remove(obsolete);
        }
        var rows = draft.Items.ToDictionary(i => i.RequestItemId);
        foreach (var item in items)
        {
            if (!rows.TryGetValue(item.Id, out var row))
            {
                row = new DraftLesson { RequestItem = item, RequestItemId = item.Id };
                draft.Items.Add(row);
            }
            Snapshot(row, item);
            if (row.IsLocked) continue;
            if (selections.TryGetValue(item.Id, out var candidate)) Assign(row, candidate);
            else Clear(row, reasons.GetValueOrDefault(item.Id) ??
                (solution.TimeLimitReached ? "求解已到时限，此课项仍有候选，可手动调整。" : "候选与本方案其他安排竞争。"));
        }
        draft.Algorithm = algorithm;
        draft.ElapsedMs = solution.ElapsedMs;
        draft.TimeLimitReached = solution.TimeLimitReached;
        draft.TotalWaitingMinutes = await engine.TotalWaitingMinutesAsync(solution.Selected, cancellationToken);
    }

    private async Task<IReadOnlyList<ScheduleCandidate>> OptionsForRowAsync(ScheduleDraft draft, DraftLesson row,
        CancellationToken cancellationToken)
    {
        var sets = await engine.GenerateAsync([row.RequestItem], ExistingSelections(draft, row.Id),
            ct: cancellationToken);
        return sets.Single().Candidates.OrderByDescending(c => c.Preferred)
            .ThenBy(c => c.TeacherWaitMinutes + c.StudentWaitMinutes).ThenBy(c => c.Start).ThenBy(c => c.TeacherId).ToArray();
    }

    private async Task<List<DraftIssueDto>> CollectIssuesAsync(ScheduleDraft draft)
    {
        var issues = new List<DraftIssueDto>();
        var stale = draft.Requests.Where(r => r.Request.IsArchived || r.Request.Version != r.RequestVersion)
            .Select(r => r.RequestId).ToHashSet();
        foreach (var requestId in stale.Order())
            issues.Add(new(null, $"需求 #{requestId} 的资料已调整或归档，请重新求解。"));

        var assigned = draft.Items.Where(r => r.Assigned).ToArray();
        var slots = assigned.Select(Selection).ToArray();
        foreach (var row in assigned)
        {
            if (stale.Contains(row.RequestItem.RequestId))
            {
                issues.Add(new(row.Id, "本行关联的需求已变化。"));
                continue;
            }
            var issue = await ValidateSlotAsync(row, Selection(row), slots.Where(s => s.ItemId != row.RequestItemId).ToArray());
            if (issue is not null) issues.Add(new(row.Id, issue));
        }
        return issues;
    }

    private async Task<string?> ValidateSlotAsync(DraftLesson row, ScheduleCandidate slot, IReadOnlyList<ScheduleCandidate> otherSelections)
    {
        var item = row.RequestItem;
        var demand = item.Request;
        if (item.IsRetired || item.PublishedLessonId is not null) return item.PublishedLessonId is int linked
            ? $"这项需求已经发布为课节 #{linked}。" : "这项需求已被移出，请重新求解。";
        if (slot.Start <= clock.Now) return "所选时段已开始，请改选未来时段。";
        if (!SchedulingEngine.FitsRequest(item, slot.Start, slot.End))
            return "所选时段须按 15 分钟对齐，并符合需求日期范围、时长和硬限制。";
        if (demand.TeacherId is int requiredTeacher && slot.TeacherId != requiredTeacher)
            return "此需求已指定教师。";
        try { await catalog.CheckSchedulingAsync(demand.StudentId, slot.TeacherId, demand.Subject, slot.Start, slot.End, strict: true); }
        catch (RuleViolation issue) { return issue.Message; }
        var occupied = await ScheduleConflicts.FindAsync(db, null, slot.TeacherId, demand.StudentId, slot.Start, slot.End);
        if (occupied is not null) return $"师生时段与正式课节 #{occupied.LessonId} 重叠。";
        var overlap = otherSelections.FirstOrDefault(c => InConflict(c, slot));
        return overlap is null ? null : $"师生时段与草案课项 #{overlap.ItemId} 重叠。";
    }

    private async Task<List<SchedulingRequest>> ReadRequestsAsync(int[] ids)
    {
        var keys = ids.Distinct().ToArray();
        var demands = await db.Set<SchedulingRequest>().Where(r => keys.Contains(r.Id))
            .Include(r => r.Items).Include(r => r.Student).ToListAsync();
        if (demands.Count != keys.Length) throw RuleViolation.Missing("部分排课需求");
        if (demands.Any(r => r.IsArchived)) throw RuleViolation.Conflict("请选择仍有效的排课需求。");
        return demands;
    }

    private static SchedulingItem[] UnpublishedItems(IReadOnlyList<SchedulingRequest> demands)
    {
        var items = demands.SelectMany(r => r.Items).Where(i => !i.IsRetired && i.PublishedLessonId == null).ToArray();
        if (items.Length == 0) throw RuleViolation.Conflict("这些需求已经排完或已归档。");
        if (items.Length > MaxItems) throw RuleViolation.Invalid($"每份草案最多 {MaxItems} 个待排课项，请分批选择需求。");
        return items;
    }

    private async Task<ScheduleDraft> LoadAsync(int id, bool track = true)
    {
        var query = db.Set<ScheduleDraft>().AsSplitQuery()
            .Include(d => d.Requests).ThenInclude(r => r.Request)
            .Include(d => d.Items).ThenInclude(i => i.RequestItem).ThenInclude(i => i.Request)
            .Include(d => d.Items).ThenInclude(i => i.Teacher)
            .AsQueryable();
        if (!track) query = query.AsNoTracking();
        return await query.SingleOrDefaultAsync(d => d.Id == id) ?? throw RuleViolation.Missing("排课草案");
    }

    private async Task<ScheduleDraftDto> ProjectAsync(ScheduleDraft draft)
    {
        var teacherIds = draft.Items.Where(i => i.TeacherId.HasValue).Select(i => i.TeacherId!.Value).Distinct().ToArray();
        var teachers = await db.TeacherProfiles.AsNoTracking().Where(t => teacherIds.Contains(t.TeacherId))
            .Select(t => new { t.TeacherId, t.TeacherNumber, t.Teacher.Name }).ToDictionaryAsync(t => t.TeacherId);
        var items = draft.Items.OrderBy(i => i.Start ?? i.WeekStart.ToDateTime(TimeOnly.MaxValue))
            .ThenBy(i => i.RequestItem.RequestId).ThenBy(i => i.Ordinal)
            .Select(i =>
            {
                var teacher = i.TeacherId is int teacherId ? teachers.GetValueOrDefault(teacherId) : null;
                return new DraftLessonDto(i.Id, i.RequestItemId, i.RequestItem.RequestId, i.RequestItem.Request.StudentId,
                    i.StudentName, i.StudentNumber, i.Subject, i.WeekStart, i.Ordinal, i.TeacherId,
                    teacher?.Name, teacher?.TeacherNumber, i.Start, i.End, i.Location, i.IsLocked,
                    i.UnscheduledReason, i.PublishedLessonId, i.TeacherWaitMinutes, i.StudentWaitMinutes);
            }).ToArray();
        var links = draft.Requests.OrderBy(r => r.RequestId)
            .Select(r => new DraftRequestDto(r.RequestId, r.RequestVersion, r.Request.Version, r.Request.IsArchived)).ToArray();
        return new ScheduleDraftDto(draft.Id, draft.Title, draft.Version, draft.Algorithm, draft.CreatedAt, draft.UpdatedAt,
            draft.PublishedAt, links, items, Metrics(ExistingSelections(draft), items.Length, draft.TotalWaitingMinutes,
                draft.ElapsedMs, draft.TimeLimitReached));
    }

    private static DraftMetricsDto Metrics(IReadOnlyList<ScheduleCandidate> choices, int total, int waits, long elapsedMs, bool timedOut)
    {
        var conflicts = 0;
        for (var i = 0; i < choices.Count; i++)
            for (var j = i + 1; j < choices.Count; j++)
                if (InConflict(choices[i], choices[j])) conflicts++;
        return new(choices.Count, total - choices.Count, conflicts, waits, elapsedMs, timedOut);
    }

    private static ScheduleCandidate Selection(DraftLesson r) => new(r.RequestItemId, r.TeacherId!.Value,
        r.RequestItem.Request.StudentId, r.Start!.Value, r.End!.Value, r.TeacherWaitMinutes, r.StudentWaitMinutes, false);

    private static IReadOnlyList<ScheduleCandidate> ExistingSelections(ScheduleDraft draft, int? exceptId = null) =>
        draft.Items.Where(i => i.Assigned && i.Id != exceptId).Select(Selection).ToArray();

    private static bool InConflict(ScheduleCandidate left, ScheduleCandidate right) =>
        SchedulingEngine.AreConflicting(left, right);

    private static void Snapshot(DraftLesson row, SchedulingItem item)
    {
        row.StudentName = item.Request.Student.Name;
        row.StudentNumber = item.Request.Student.StudentNumber;
        row.Subject = item.Request.Subject;
        row.Location = item.Request.Location;
        row.WeekStart = item.WeekStart;
        row.Ordinal = item.Ordinal;
    }

    private static void Assign(DraftLesson row, ScheduleCandidate c)
    {
        row.TeacherId = c.TeacherId;
        row.Start = c.Start;
        row.End = c.End;
        row.TeacherWaitMinutes = c.TeacherWaitMinutes;
        row.StudentWaitMinutes = c.StudentWaitMinutes;
        row.UnscheduledReason = null;
    }

    private static void Clear(DraftLesson row, string reason)
    {
        row.TeacherId = null;
        row.Start = row.End = null;
        row.IsLocked = false;
        row.TeacherWaitMinutes = row.StudentWaitMinutes = 0;
        row.UnscheduledReason = reason;
    }

    private static DraftLesson RequireRow(ScheduleDraft draft, int id) =>
        draft.Items.SingleOrDefault(i => i.Id == id) ?? throw RuleViolation.Missing("草案课节");

    private static void RequireCurrent(ScheduleDraft draft, DraftLesson row)
    {
        var link = draft.Requests.Single(r => r.RequestId == row.RequestItem.RequestId);
        if (link.Request.IsArchived || link.RequestVersion != link.Request.Version || row.RequestItem.IsRetired ||
            row.RequestItem.PublishedLessonId.HasValue)
            throw new DraftConflict([new(row.Id, "需求或发布状态已有变更，请重新求解。")]);
    }

    private static void RequireEditable(ScheduleDraft draft, int version)
    {
        if (draft.PublishedAt.HasValue) throw RuleViolation.Conflict("草案已发布，历史安排已保留。");
        if (draft.Version != version) throw RuleViolation.Conflict("草案版本已变化，请刷新后重试。");
    }

    private static void ValidateAlgorithm(SchedulingAlgorithm algorithm)
    {
        if (!Enum.IsDefined(algorithm)) throw RuleViolation.Invalid("请选择有效的求解算法。");
    }

    private void Touch(ScheduleDraft draft)
    {
        draft.Version++;
        draft.UpdatedAt = clock.Now;
    }
}

internal sealed class DraftConflict(IReadOnlyList<DraftIssueDto> issues)
    : Exception(string.Join("；", issues.Take(5).Select(i => i.DraftLessonId is int id ? $"草案行 #{id} {i.Message}" : i.Message)))
{
    public IReadOnlyList<DraftIssueDto> Issues { get; } = issues;
}
