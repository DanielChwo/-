using System.Diagnostics;
using Google.OrTools.Sat;
using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed record CandidateSet(int ItemId, IReadOnlyList<ScheduleCandidate> Candidates, string? EmptyReason);
public sealed record SchedulingSolution(IReadOnlyList<ScheduleCandidate> Selected, bool TimeLimitReached, long ElapsedMs);

public sealed class SchedulingEngine(LessonDb db, SchoolClock clock)
{
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(15);
    private static readonly TimeOnly Afternoon = new(12, 0);

    public Task<IReadOnlyList<CandidateSet>> GenerateAsync(IReadOnlyList<SchedulingItem> items,
        IReadOnlyList<ScheduleCandidate>? locked = null, int? excludeLessonId = null, CancellationToken ct = default) =>
        GenerateCoreAsync(items, locked, excludeLessonId, null, ct);

    private async Task<IReadOnlyList<CandidateSet>> GenerateCoreAsync(IReadOnlyList<SchedulingItem> items,
        IReadOnlyList<ScheduleCandidate>? locked, int? excludeLessonId, TimeSpan? durationOverride, CancellationToken ct)
    {
        if (items.Count == 0) return [];
        var now = clock.Now;
        var studentIds = items.Select(i => i.Request.StudentId).Distinct().ToArray();
        var profiles = await db.TeacherProfiles.AsNoTracking().Include(p => p.Teacher).Include(p => p.Subjects)
            .Where(p => p.Teacher.Role == Roles.Teacher && p.Teacher.IsActive && p.Teacher.EmailVerifiedAt.HasValue)
            .OrderBy(p => p.TeacherId).ToListAsync(ct);
        var teachersBySubject = profiles.SelectMany(p => p.Subjects.Select(s => (s.Name, Profile: p)))
            .ToLookup(s => s.Name, s => s.Profile, StringComparer.OrdinalIgnoreCase);
        var teacherIds = items.SelectMany(item => teachersBySubject[item.Request.Subject]
                .Where(p => item.Request.TeacherId is not int id || p.TeacherId == id))
            .Select(p => p.TeacherId).Distinct().ToArray();
        var activeStudents = (await db.Students.AsNoTracking().Where(s => studentIds.Contains(s.Id) && s.IsActive &&
            s.StudyStatus == StudentStudyStatus.Enrolled).Select(s => s.Id).ToListAsync(ct)).ToHashSet();

        var from = items.Min(i => i.StartDate).ToDateTime(TimeOnly.MinValue);
        var through = items.Max(i => i.EndDate).AddDays(1).ToDateTime(TimeOnly.MinValue);
        var windows = await db.AvailabilityWindows.AsNoTracking()
            .Where(w => w.Start < through && w.End > from &&
                ((w.StudentId.HasValue && studentIds.Contains(w.StudentId.Value)) ||
                 (w.TeacherId.HasValue && teacherIds.Contains(w.TeacherId.Value))))
            .OrderBy(w => w.Start).ToListAsync(ct);
        var byStudent = windows.Where(w => w.StudentId.HasValue).GroupBy(w => w.StudentId!.Value)
            .ToDictionary(g => g.Key, g => Merge(g.Select(w => new Interval(w.Start, w.End))));
        var byTeacher = windows.Where(w => w.TeacherId.HasValue).GroupBy(w => w.TeacherId!.Value)
            .ToDictionary(g => g.Key, g => Merge(g.Select(w => new Interval(w.Start, w.End))));
        var booked = await BookingsAsync(studentIds, teacherIds, from, through, excludeLessonId, ct);
        var bookedStudents = booked.ToLookup(l => l.StudentId, l => l.Slot);
        var bookedTeachers = booked.ToLookup(l => l.TeacherId, l => l.Slot);
        var held = locked ?? [];

        var result = new List<CandidateSet>(items.Count);
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var request = item.Request;
            var eligible = teachersBySubject[request.Subject].Where(p => request.TeacherId is not int id || p.TeacherId == id).ToArray();
            var studentWindows = byStudent.GetValueOrDefault(request.StudentId) ?? [];
            var studentBookings = bookedStudents[request.StudentId].ToArray();
            result.Add(!activeStudents.Contains(request.StudentId)
                ? new CandidateSet(item.Id, [], "学生档案已停用或当前不可排课。")
                : BuildCandidates(item, now, durationOverride ?? TimeSpan.FromMinutes(request.Minutes), eligible,
                    studentWindows, byTeacher, studentBookings, bookedTeachers, held, ct));
        }
        return result;
    }

    public SchedulingSolution Solve(IReadOnlyList<CandidateSet> sets, IReadOnlyList<ScheduleCandidate> locked,
        SchedulingAlgorithm algorithm)
    {
        if (!Enum.IsDefined(algorithm)) throw RuleViolation.Invalid("请选择有效的排课算法。");
        var stopwatch = Stopwatch.StartNew();
        EnsureLocks(locked);
        var lockedIds = locked.Select(c => c.ItemId).ToHashSet();
        var eligible = sets.Where(set => !lockedIds.Contains(set.ItemId))
            .Select(set => new CandidateSet(set.ItemId, set.Candidates.Where(candidate => !locked.Any(l => AreConflicting(l, candidate)))
                .OrderByDescending(c => c.Preferred).ThenBy(c => c.TeacherWaitMinutes + c.StudentWaitMinutes)
                .ThenBy(c => c.Start).ThenBy(c => c.TeacherId).ToArray(), set.EmptyReason))
            .Where(set => set.Candidates.Count != 0).OrderBy(set => set.Candidates.Count).ThenBy(set => set.ItemId).ToArray();

        var baseline = new List<ScheduleCandidate>();
        foreach (var set in eligible)
        {
            var candidate = set.Candidates.FirstOrDefault(next => !baseline.Any(p => AreConflicting(p, next)));
            if (candidate is not null) baseline.Add(candidate);
        }
        var result = algorithm == SchedulingAlgorithm.OrTools && eligible.Length > 0
            ? SolveModel(eligible, baseline)
            : (Selected: (IReadOnlyList<ScheduleCandidate>)baseline, TimedOut: false);
        return new SchedulingSolution(locked.Concat(result.Selected).OrderBy(c => c.Start).ThenBy(c => c.ItemId).ToArray(),
            result.TimedOut, stopwatch.ElapsedMilliseconds);
    }

    public async Task<int> TotalWaitingMinutesAsync(IReadOnlyList<ScheduleCandidate> selected, CancellationToken ct = default)
    {
        if (selected.Count == 0) return 0;
        var first = selected.Min(c => c.Start).Date;
        var through = selected.Max(c => c.End).Date.AddDays(1);
        var existing = await BookingsAsync(selected.Select(c => c.StudentId).Distinct().ToArray(),
            selected.Select(c => c.TeacherId).Distinct().ToArray(), first, through, null, ct);
        var projected = selected.Select(c => new Booking(c.TeacherId, c.StudentId, new(c.Start, c.End))).ToArray();
        return WaitingForDays(projected, existing, b => b.TeacherId) + WaitingForDays(projected, existing, b => b.StudentId);
    }

    public async Task<IReadOnlyList<RescheduleSuggestionDto>> SuggestAsync(int lessonId, DateOnly? startDate, DateOnly? endDate,
        CancellationToken ct)
    {
        var start = startDate ?? DateOnly.FromDateTime(clock.Now);
        if (start.Year is < 2000 or > 9998) throw RuleViolation.Invalid("请填写有效的日期范围。");
        var results = await SuggestCoreAsync(lessonId, new(start, endDate ?? start.AddDays(6)), showUnknown: false, ct);
        return results.Options.Select(o => new RescheduleSuggestionDto(o.Start, o.End,
            o.TeacherWaitDeltaMinutes!.Value, o.StudentWaitDeltaMinutes!.Value)).ToArray();
    }

    public Task<RescheduleCandidatesDto> SuggestConstrainedAsync(int lessonId, RescheduleCandidateQuery query, CancellationToken ct) =>
        SuggestCoreAsync(lessonId, query, showUnknown: true, ct);

    private async Task<RescheduleCandidatesDto> SuggestCoreAsync(int lessonId, RescheduleCandidateQuery query, bool showUnknown,
        CancellationToken ct)
    {
        var lesson = await db.Lessons.AsNoTracking().Include(l => l.Attendance).Include(l => l.Reschedules)
            .SingleOrDefaultAsync(l => l.Id == lessonId, ct) ?? throw RuleViolation.Missing("课节");
        if (lesson.IsCancelled || lesson.Attendance is not null)
            throw RuleViolation.Conflict("该课节已取消或已经登记授课，不能申请改期。");
        if (lesson.Reschedules.Any(r => r.Status == RescheduleStatus.Pending))
            throw RuleViolation.Conflict("课节已有待审批的调课申请。");

        var (start, end) = (query.StartDate, query.EndDate);
        SchedulingRequestService.ValidateRange(start, end);
        var excluded = query.ExcludedDays ?? [];
        if (excluded.Any(d => !Enum.IsDefined(d)) || query.Earliest >= query.Latest || query.PreferredAfter >= query.PreferredBefore)
            throw RuleViolation.Invalid("请核对星期及时间上下限。");
        // Formal lesson durations created in V0.2 need not be exact minute multiples.
        var duration = lesson.End - lesson.Start;
        var item = new SchedulingItem
        {
            StartDate = start, EndDate = end,
            Request = new SchedulingRequest
            {
                StudentId = lesson.StudentId, TeacherId = lesson.TeacherId,
                Subject = lesson.Subject, Earliest = query.Earliest, Latest = query.Latest,
                ExcludedDaysMask = excluded.Aggregate(0, (mask, day) => mask | (1 << (int)day))
            }
        };
        var generated = (await GenerateCoreAsync([item], null, lessonId, duration, ct))[0];
        if (generated.Candidates.Count == 0) return new([], generated.EmptyReason);

        var from = Earlier(lesson.Start.Date, start.ToDateTime(TimeOnly.MinValue));
        var through = Later(lesson.End.Date.AddDays(1), end.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var existing = await BookingsAsync([lesson.StudentId], [lesson.TeacherId], from, through, lessonId, ct);
        var teacherBookings = existing.Where(b => b.TeacherId == lesson.TeacherId).Select(b => b.Slot).ToArray();
        var studentBookings = existing.Where(b => b.StudentId == lesson.StudentId).Select(b => b.Slot).ToArray();
        var beforeTeacher = WaitingImpact(teacherBookings, lesson.Start, lesson.End);
        var beforeStudent = WaitingImpact(studentBookings, lesson.Start, lesson.End);
        var options = generated.Candidates.Where(c => c.Start != lesson.Start)
            .Select(c => new
            {
                MatchesPreference = (!query.PreferredAfter.HasValue || TimeOnly.FromDateTime(c.Start) >= query.PreferredAfter)
                    && (!query.PreferredBefore.HasValue || TimeOnly.FromDateTime(c.End) <= query.PreferredBefore),
                Option = new RescheduleCandidateDto(c.Start, c.End,
                    Delta(teacherBookings, lesson.Start, c.Start, c.End, beforeTeacher, showUnknown),
                    Delta(studentBookings, lesson.Start, c.Start, c.End, beforeStudent, showUnknown))
            }).OrderByDescending(c => c.MatchesPreference)
            .ThenBy(c => (c.Option.TeacherWaitDeltaMinutes ?? 0) + (c.Option.StudentWaitDeltaMinutes ?? 0))
            .ThenBy(c => c.Option.Start).Take(3).Select(c => c.Option).ToArray();
        return new(options, options.Length == 0 ? "在当前筛选下没有其他可行时段。" : null);
    }

    private static int? Delta(Interval[] booked, DateTime original, DateTime start, DateTime end, int baseline, bool showUnknown)
    {
        if (showUnknown && !booked.Any(b => b.Start.Date == original.Date && b.End.Date == original.Date) &&
            !booked.Any(b => b.Start.Date == start.Date && b.End.Date == start.Date))
            return null;
        return WaitingImpact(booked, start, end) - baseline;
    }

    public static bool AreConflicting(ScheduleCandidate first, ScheduleCandidate second) =>
        (first.TeacherId == second.TeacherId || first.StudentId == second.StudentId) &&
        ScheduleConflicts.Overlaps(first.Start, first.End, second.Start, second.End);

    public static bool FitsRequest(SchedulingItem item, DateTime start, DateTime end) =>
        FitsRequest(item, start, end, TimeSpan.FromMinutes(item.Request.Minutes));

    private static bool FitsRequest(SchedulingItem item, DateTime start, DateTime end, TimeSpan duration)
    {
        var startsOn = DateOnly.FromDateTime(start);
        return start.Kind == DateTimeKind.Unspecified && end.Kind == DateTimeKind.Unspecified &&
            start < end && end - start == duration && start.Ticks % Step.Ticks == 0 &&
            startsOn >= item.StartDate && startsOn <= item.EndDate &&
            DateOnly.FromDateTime(end.AddTicks(-1)) <= item.EndDate && Permitted(item.Request, start, end);
    }

    internal static bool IsActiveTeacher(TeacherProfile profile) => profile.Teacher.Role == Roles.Teacher &&
        profile.Teacher.IsActive && profile.Teacher.EmailVerifiedAt.HasValue;

    internal static bool Teaches(TeacherProfile profile, string subject) =>
        profile.Subjects.Any(s => s.Name.Equals(subject, StringComparison.OrdinalIgnoreCase));

    private static CandidateSet BuildCandidates(SchedulingItem item, DateTime now, TimeSpan duration, TeacherProfile[] eligible, Interval[] studentWindows,
        IReadOnlyDictionary<int, Interval[]> teacherWindows, Interval[] studentBookings, ILookup<int, Interval> bookedTeachers,
        IReadOnlyList<ScheduleCandidate> locked, CancellationToken ct)
    {
        if (eligible.Length == 0) return new(item.Id, [], "没有启用且具备该科目资格的教师。");
        var begin = item.StartDate.ToDateTime(TimeOnly.MinValue);
        var through = item.EndDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
        if (through <= now) return new(item.Id, [], "该课项的排课日期已过。");
        if (!studentWindows.Any(w => w.Start < through && w.End > begin))
            return new(item.Id, [], "学生未录入该课项日期范围内的可用时间。");

        var anyTeacherWindow = false;
        var anyIntersection = false;
        var anyLongEnough = false;
        var anyPermitted = false;
        var anyFree = false;
        var candidates = new List<ScheduleCandidate>();
        foreach (var teacher in eligible)
        {
            ct.ThrowIfCancellationRequested();
            var windows = teacherWindows.GetValueOrDefault(teacher.TeacherId) ?? [];
            if (!windows.Any(w => w.Start < through && w.End > begin)) continue;
            anyTeacherWindow = true;
            var teacherBookings = bookedTeachers[teacher.TeacherId].ToArray();
            foreach (var common in Intersect(studentWindows, windows, begin, through))
            {
                anyIntersection = true;
                if (common.End - common.Start < duration) continue;
                anyLongEnough = true;
                var limit = common.End - duration;
                var first = RoundUp(Later(common.Start, now.AddTicks(1)));
                for (var start = first; start <= limit; start += Step)
                {
                    var end = start + duration;
                    if (!FitsRequest(item, start, end, duration)) continue;
                    anyPermitted = true;
                    if (OverlapsAny(studentBookings, start, end) || OverlapsAny(teacherBookings, start, end)) continue;
                    anyFree = true;
                    var candidate = new ScheduleCandidate(item.Id, teacher.TeacherId, item.Request.StudentId, start, end,
                        NeighborWait(teacherBookings, start, end), NeighborWait(studentBookings, start, end),
                        item.Request.PreferAfternoon && TimeOnly.FromDateTime(start) >= Afternoon, teacher.Teacher.Name, teacher.TeacherNumber);
                    if (!locked.Any(other => other.ItemId != item.Id && AreConflicting(other, candidate))) candidates.Add(candidate);
                }
            }
        }
        var reason = candidates.Count > 0 ? null
            : !anyTeacherWindow ? "合资格教师未录入该课项日期范围内的可用时间。"
            : !anyIntersection ? "师生可用时间没有交集。"
            : !anyLongEnough ? "师生共有时段短于所需课时。"
            : !anyPermitted ? "共有时段不满足日期、15 分钟起点或硬限制。"
            : !anyFree ? "可用候选已被正式课表占用。"
            : "候选与锁定草案冲突。";
        return new(item.Id, candidates.OrderByDescending(c => c.Preferred).ThenBy(c => c.TeacherWaitMinutes + c.StudentWaitMinutes)
            .ThenBy(c => c.Start).ThenBy(c => c.TeacherId).ToArray(), reason);
    }

    private async Task<List<Booking>> BookingsAsync(int[] studentIds, int[] teacherIds, DateTime from, DateTime through,
        int? excludeId, CancellationToken ct)
    {
        var booked = await ScheduleConflicts.ActiveBetween(db, from, through, excludeId)
            .Where(l => teacherIds.Contains(l.TeacherId) || studentIds.Contains(l.StudentId))
            .OrderBy(l => l.Start).Select(l => new { l.TeacherId, l.StudentId, l.Start, l.End }).ToListAsync(ct);
        return booked.Select(l => new Booking(l.TeacherId, l.StudentId, new Interval(l.Start, l.End))).ToList();
    }

    private static void EnsureLocks(IReadOnlyList<ScheduleCandidate> locked)
    {
        for (var i = 0; i < locked.Count; i++)
            for (var j = 0; j < i; j++)
                if (locked[i].ItemId == locked[j].ItemId || AreConflicting(locked[i], locked[j]))
                    throw RuleViolation.Conflict("锁定的草案课节互相冲突，请先调整。");
    }

    private static (IReadOnlyList<ScheduleCandidate> Selected, bool TimedOut) SolveModel(IReadOnlyList<CandidateSet> sets,
        IReadOnlyList<ScheduleCandidate> baseline)
    {
        var model = new CpModel();
        var hint = baseline.ToHashSet();
        var variables = new List<(ScheduleCandidate Candidate, BoolVar Select)>();
        var teachers = new Dictionary<int, List<IntervalVar>>();
        var students = new Dictionary<int, List<IntervalVar>>();
        var origin = sets.Min(set => set.Candidates.Min(c => c.Start));
        foreach (var set in sets)
        {
            var choices = new List<BoolVar>(set.Candidates.Count);
            foreach (var candidate in set.Candidates)
            {
                var label = $"item{set.ItemId}_{choices.Count}";
                var select = model.NewBoolVar(label);
                var start = (long)(candidate.Start - origin).TotalMinutes;
                var duration = (long)(candidate.End - candidate.Start).TotalMinutes;
                var interval = model.NewOptionalFixedSizeIntervalVar(start, duration, select, label + "_time");
                choices.Add(select);
                variables.Add((candidate, select));
                AddInterval(teachers, candidate.TeacherId, interval);
                AddInterval(students, candidate.StudentId, interval);
                model.AddHint(select, hint.Contains(candidate) ? 1L : 0L);
            }
            model.AddAtMostOne(choices);
        }
        foreach (var resource in teachers.Values.Concat(students.Values))
            model.AddNoOverlap(resource);
        var count = LinearExpr.Sum(variables.Select(x => x.Select));
        model.Add(count >= baseline.Count);
        model.Maximize(count);

        var solver = new CpSolver { StringParameters = "max_time_in_seconds:8 num_search_workers:4 random_seed:42" };
        var status = solver.Solve(model);
        if (status == CpSolverStatus.Unknown) return (baseline, true);
        if (status is not (CpSolverStatus.Optimal or CpSolverStatus.Feasible))
            throw new RuleViolation(503, "OR-Tools 无法求解此方案，可切换基线算法或拆分需求。");
        var selected = variables.Where(x => solver.Value(x.Select) == 1).Select(x => x.Candidate).ToArray();
        return (selected, status != CpSolverStatus.Optimal);
    }

    private static void AddInterval(Dictionary<int, List<IntervalVar>> resources, int id, IntervalVar interval)
    {
        if (!resources.TryGetValue(id, out var intervals)) resources[id] = intervals = [];
        intervals.Add(interval);
    }

    private static bool Permitted(SchedulingRequest request, DateTime start, DateTime end)
    {
        var lastInstant = end.AddTicks(-1);
        if (request.Excludes(start.DayOfWeek) || request.Excludes(lastInstant.DayOfWeek)) return false;
        if (request.Earliest is TimeOnly earliest && TimeOnly.FromDateTime(start) < earliest) return false;
        return request.Latest is not TimeOnly latest || (start.Date == end.Date && TimeOnly.FromDateTime(end) <= latest);
    }

    private static bool OverlapsAny(IEnumerable<Interval> occupied, DateTime start, DateTime end) =>
        occupied.Any(l => ScheduleConflicts.Overlaps(start, end, l.Start, l.End));

    private static Interval[] Merge(IEnumerable<Interval> ordered)
    {
        var merged = new List<Interval>();
        foreach (var interval in ordered)
        {
            if (merged.Count == 0 || merged[^1].End < interval.Start) merged.Add(interval);
            else if (merged[^1].End < interval.End) merged[^1] = merged[^1] with { End = interval.End };
        }
        return merged.ToArray();
    }

    private static IEnumerable<Interval> Intersect(Interval[] first, Interval[] second, DateTime begin, DateTime through)
    {
        var i = 0;
        var j = 0;
        while (i < first.Length && j < second.Length)
        {
            var a = first[i];
            var b = second[j];
            var start = Later(begin, Later(a.Start, b.Start));
            var end = Earlier(through, Earlier(a.End, b.End));
            if (start < end) yield return new Interval(start, end);
            if (a.End < b.End) i++; else j++;
        }
    }

    private static int NeighborWait(Interval[] booked, DateTime start, DateTime end)
    {
        var (previous, next) = Neighbors(booked, start, end);
        return (previous is DateTime p ? (int)(start - p).TotalMinutes : 0) +
            (next is DateTime n ? (int)(n - end).TotalMinutes : 0);
    }

    private static int WaitingImpact(Interval[] booked, DateTime start, DateTime end)
    {
        var (previous, next) = Neighbors(booked, start, end);
        if (previous.HasValue && next.HasValue && start.Date == end.Date) return -(int)(end - start).TotalMinutes;
        return (previous is DateTime p ? (int)(start - p).TotalMinutes : 0) +
            (next is DateTime n ? (int)(n - end).TotalMinutes : 0);
    }

    private static (DateTime? Previous, DateTime? Next) Neighbors(Interval[] booked, DateTime start, DateTime end)
    {
        DateTime? previous = null;
        DateTime? next = null;
        foreach (var slot in booked)
        {
            if (slot.End <= start && slot.End.Date == start.Date && (!previous.HasValue || slot.End > previous))
                previous = slot.End;
            else if (slot.Start >= end && slot.Start.Date == end.AddTicks(-1).Date && (!next.HasValue || slot.Start < next))
                next = slot.Start;
        }
        return (previous, next);
    }

    private static int WaitingForDays(Booking[] selected, List<Booking> existing, Func<Booking, int> resource)
    {
        var byResource = selected.Concat(existing).ToLookup(resource, b => b.Slot);
        var days = selected.SelectMany(b => b.Slot.Start.Date == b.Slot.End.AddTicks(-1).Date
            ? new[] { (resource(b), b.Slot.Start.Date) }
            : new[] { (resource(b), b.Slot.Start.Date), (resource(b), b.Slot.End.AddTicks(-1).Date) }).Distinct();
        var total = 0;
        foreach (var (id, day) in days)
        {
            var dayEnd = day.AddDays(1);
            var intervals = Merge(byResource[id].Where(b => b.Start < dayEnd && b.End > day)
                .Select(b => new Interval(Later(b.Start, day), Earlier(b.End, dayEnd))).OrderBy(i => i.Start));
            for (var i = 1; i < intervals.Length; i++)
                total += (int)(intervals[i].Start - intervals[i - 1].End).TotalMinutes;
        }
        return total;
    }

    private static DateTime RoundUp(DateTime at) =>
        new(at.Ticks + (Step.Ticks - at.Ticks % Step.Ticks) % Step.Ticks, DateTimeKind.Unspecified);

    private static DateTime Earlier(DateTime first, DateTime second) => first < second ? first : second;
    private static DateTime Later(DateTime first, DateTime second) => first > second ? first : second;
    private readonly record struct Interval(DateTime Start, DateTime End);
    private readonly record struct Booking(int TeacherId, int StudentId, Interval Slot);
}
