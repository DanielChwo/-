using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public record Actor(int Id, bool IsTeacher)
{
    public void RequireTeacher(int teacherId)
    {
        if (!IsTeacher || Id != teacherId) throw RuleViolation.Forbidden();
    }

    public void RequireAccess(int teacherId)
    {
        if (IsTeacher) RequireTeacher(teacherId);
    }
}

public sealed partial class LessonService(LessonDb db, SchoolClock clock, CatalogService catalog)
{
    public async Task<List<LessonDto>> ListAsync(Actor actor, ScheduleSearch? filters = null)
    {
        var query = db.Lessons.AsNoTracking().Where(l => !actor.IsTeacher || l.TeacherId == actor.Id);
        if (filters?.WeekStart is { } week)
        {
            if (week.Year is < 2000 or > 9998) throw RuleViolation.Invalid("周起始日期无效。");
            var from = week.ToDateTime(TimeOnly.MinValue);
            var to = from.AddDays(7);
            query = query.Where(l => l.Start < to && l.End > from);
        }
        if (filters?.TeacherId is int teacherId) query = query.Where(l => l.TeacherId == teacherId);
        if (filters?.Subject?.Trim() is { Length: > 0 } subject) query = query.Where(l => l.Subject.Contains(subject));
        if (filters?.StudentSearch?.Trim() is { Length: > 0 } student)
            query = query.Where(l => l.Student.Name.Contains(student) || l.Student.StudentNumber.Contains(student));
        if (filters?.Search?.Trim() is { Length: > 0 } search)
            query = query.Where(l => l.Student.Name.Contains(search) || l.Student.StudentNumber.Contains(search) ||
                l.Teacher.Name.Contains(search) || db.TeacherProfiles.Any(p =>
                    p.TeacherId == l.TeacherId && p.TeacherNumber.Contains(search)));
        query = filters?.Status switch
        {
            ScheduleFilter.Cancelled => query.Where(l => l.IsCancelled),
            ScheduleFilter.LeavePending => query.Where(l => !l.IsCancelled && l.IsLeavePending),
            ScheduleFilter.ReschedulePending => query.Where(l => l.Reschedules.Any(r => r.Status == RescheduleStatus.Pending)),
            ScheduleFilter.Confirmed => query.Where(l => !l.IsCancelled && l.Confirmations.Any(c => c.ScheduleVersion == l.ScheduleVersion)),
            ScheduleFilter.AwaitingConfirmation => query.Where(l => !l.IsCancelled && !l.Confirmations.Any(c => c.ScheduleVersion == l.ScheduleVersion)),
            _ => query
        };
        var rows = await ScheduleRows(query.OrderBy(l => l.Start).ThenBy(l => l.Id)).ToListAsync();
        var unavailable = await catalog.FindUnavailableLessonIdsAsync(rows);
        return rows.Where(l => filters?.Status != ScheduleFilter.AvailabilityMismatch || unavailable.Contains(l.LessonId))
            .Select(l => l with { AvailabilityMismatch = unavailable.Contains(l.LessonId) }).ToList();
    }

    private IQueryable<LessonDto> ScheduleRows(IQueryable<Lesson> query) =>
        query.Select(l => new LessonDto(l.Id, l.ScheduleVersion, l.StudentId, l.Student.Name, l.TeacherId,
                l.Teacher.Name, l.Subject, l.Start, l.End, l.Location, l.Notes, l.IsCancelled,
                l.Confirmations.Any(c => c.ScheduleVersion == l.ScheduleVersion),
                l.Reschedules.Where(r => r.Status == RescheduleStatus.Pending).Select(r => (int?)r.Id).FirstOrDefault(),
                l.Student.StudentNumber,
                db.Set<TeacherProfile>().Where(p => p.TeacherId == l.TeacherId).Select(p => p.TeacherNumber).FirstOrDefault() ?? "",
                l.IsLeavePending, false));

    public async Task<LessonDetailDto> DetailAsync(int id, Actor actor)
    {
        var lesson = await db.Lessons.AsNoTracking().AsSingleQuery()
            .Include(l => l.Student).Include(l => l.Teacher).Include(l => l.CancelledBy)
            .Include(l => l.Confirmations).ThenInclude(c => c.ConfirmedBy)
            .Include(l => l.Reschedules).ThenInclude(r => r.RequestedBy)
            .Include(l => l.Reschedules).ThenInclude(r => r.HandledBy)
            .Include(l => l.Leaves).ThenInclude(r => r.HandledBy)
            .Include(l => l.Attendance).Include(l => l.Feedback).ThenInclude(f => f!.DeliveredBy)
            .SingleOrDefaultAsync(l => l.Id == id) ?? throw RuleViolation.Missing("课节");
        actor.RequireAccess(lesson.TeacherId);
        var item = await ProjectAsync(lesson);
        return new LessonDetailDto(item,
            lesson.Attendance is { } a ? new(a.ActualDate, a.Minutes, a.Result) : null,
            lesson.Feedback is { } f && (actor.IsTeacher || f.Status == FeedbackStatus.Submitted)
                ? FeedbackService.ToDto(f) : null,
            lesson.Confirmations.OrderBy(c => c.ScheduleVersion)
                .Select(c => new ConfirmationDto(c.ScheduleVersion, c.ConfirmedBy.Name, c.ConfirmedAt)).ToArray(),
            lesson.Reschedules.OrderByDescending(r => r.Id).Select(ToDto).ToArray(),
            lesson.Leaves.OrderByDescending(r => r.Id).Select(r => new LeaveDto(r.Id, r.LessonId,
                r.Party, r.Disposition, r.LeaveAt, r.Reason, r.HandledBy.Name, r.RecordedAt)).ToArray(),
            CanDelete(lesson) && !await WasPublishedFromDraftAsync(lesson.Id),
            lesson.IsCancelled ? new CancellationDto(lesson.CancelledBy?.Name, lesson.CancelledAt) : null);
    }

    public async Task<LessonDto> CreateAsync(CreateLessonRequest request, Actor actor)
    {
        var lesson = await WriteAsync(async () =>
        {
            ValidateTime(request.Start, request.End);
            var student = await db.Students.FindAsync(request.StudentId) ?? throw RuleViolation.Missing("学生");
            if (!student.IsActive) throw RuleViolation.Conflict("学生档案已停用。");
            var teacher = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.TeacherId && a.Role == Roles.Teacher)
                ?? throw RuleViolation.Missing("教师");
            await CheckOverlapAsync(0, teacher.Id, student.Id, request.Start, request.End);
            await catalog.CheckSchedulingAsync(student.Id, teacher.Id, request.Subject.Trim(), request.Start, request.End);
            var item = new Lesson
            {
                Student = student, Teacher = teacher, Subject = request.Subject.Trim(),
                Start = request.Start, End = request.End, Location = request.Location.Trim(),
                Notes = request.Notes?.Trim() ?? "", CreatedById = actor.Id
            };
            db.Lessons.Add(item);
            return item;
        });
        return await ProjectAsync(lesson);
    }

    public Task EditAsync(int id, EditLessonRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        CheckVersion(lesson, request.ScheduleVersion);
        RequireActive(lesson);
        var location = request.Location.Trim();
        if (lesson.Location != location)
        {
            RequireOpenSchedule(lesson);
            lesson.Location = location;
            lesson.ScheduleVersion++;
        }
        lesson.Notes = request.Notes?.Trim() ?? "";
        return lesson;
    });

    public Task CancelAsync(int id, Actor actor, VersionRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        CheckVersion(lesson, request.ScheduleVersion);
        if (lesson.IsCancelled) return lesson;
        if (lesson.Attendance is not null) throw RuleViolation.Conflict("已登记授课结果的课节不能取消。");
        Cancel(lesson, actor.Id);
        return lesson;
    });

    public Task ConfirmAsync(int id, Actor actor, VersionRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        actor.RequireTeacher(lesson.TeacherId);
        CheckVersion(lesson, request.ScheduleVersion);
        RequireActive(lesson);
        Confirm(lesson, actor.Id);
        return lesson;
    });

    public Task<Reschedule> ProposeAsync(int id, Actor actor, RescheduleRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        CheckVersion(lesson, request.ScheduleVersion);
        RequireActive(lesson);
        RequireOpenSchedule(lesson);
        ValidateTime(request.NewStart, request.NewEnd);
        if (request.NewStart == lesson.Start && request.NewEnd == lesson.End)
            throw RuleViolation.Invalid("拟改时间和当前安排相同。");
        if (request.NewStart <= clock.Now) throw RuleViolation.Invalid("拟改开始时间须晚于当前时间。");
        await CheckOverlapAsync(id, lesson.TeacherId, lesson.StudentId, request.NewStart, request.NewEnd);
        await catalog.CheckSchedulingAsync(lesson.StudentId, lesson.TeacherId, lesson.Subject,
            request.NewStart, request.NewEnd, validateSubject: false);
        var item = new Reschedule
        {
            OriginalVersion = lesson.ScheduleVersion, OriginalStart = lesson.Start, OriginalEnd = lesson.End,
            NewStart = request.NewStart, NewEnd = request.NewEnd, Reason = request.Reason.Trim(),
            RequestedById = actor.Id, RequestedAt = clock.Now
        };
        lesson.Reschedules.Add(item);
        return item;
    });

    public Task HandleAsync(int requestId, Actor actor, bool approve) => WriteAsync(async () =>
    {
        var lessonId = await db.Reschedules.Where(r => r.Id == requestId).Select(r => (int?)r.LessonId)
            .SingleOrDefaultAsync() ?? throw RuleViolation.Missing("调课申请");
        var lesson = await LoadAsync(lessonId);
        actor.RequireTeacher(lesson.TeacherId);
        var item = lesson.Reschedules.Single(r => r.Id == requestId);
        var status = approve ? RescheduleStatus.Approved : RescheduleStatus.Rejected;
        if (item.Status == status) return item;
        if (item.Status != RescheduleStatus.Pending) throw RuleViolation.Conflict("这条申请已经处理。");
        RequireActive(lesson);
        CheckVersion(lesson, item.OriginalVersion);
        if (approve)
        {
            if (lesson.Attendance is not null) throw RuleViolation.Conflict("该课节已经登记授课结果。");
            if (item.NewStart <= clock.Now) throw RuleViolation.Conflict("拟改时间已过，请拒绝后重新申请。");
            await CheckOverlapAsync(lesson.Id, lesson.TeacherId, lesson.StudentId, item.NewStart, item.NewEnd);
            await catalog.CheckSchedulingAsync(lesson.StudentId, lesson.TeacherId, lesson.Subject,
                item.NewStart, item.NewEnd, validateSubject: false);
            lesson.Start = item.NewStart;
            lesson.End = item.NewEnd;
            item.AppliedVersion = ++lesson.ScheduleVersion;
            lesson.IsLeavePending = false;
            Confirm(lesson, actor.Id);
        }
        Handle(item, status, actor.Id);
        return item;
    });

    public Task RecordAttendanceAsync(int id, Actor actor, AttendanceRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        actor.RequireTeacher(lesson.TeacherId);
        CheckVersion(lesson, request.ScheduleVersion);
        RequireActive(lesson);
        if (Pending(lesson) is not null) throw RuleViolation.Conflict("请先处理待审批的调课。");
        if (lesson.IsLeavePending) throw RuleViolation.Conflict("请先处理本次请假。");
        if (lesson.Feedback?.Status == FeedbackStatus.Submitted) throw RuleViolation.Conflict("已提交反馈，授课记录已锁定。");
        if (lesson.End > clock.Now) throw RuleViolation.Conflict("请在排期结束后登记授课结果。");
        if (request.ActualDate.Year < 2000 || request.ActualDate.ToDateTime(TimeOnly.MinValue) > clock.Now.Date)
            throw RuleViolation.Invalid("实际授课日期须有效且不能晚于今天。");
        if (request.Result is not AttendanceResult.Held and not AttendanceResult.NoShow ||
            (request.Result == AttendanceResult.Held ? request.Minutes == 0 : request.Minutes != 0))
            throw RuleViolation.Invalid("已授课须填写正分钟数，未到课须填写 0 分钟。");
        if (request.Result == AttendanceResult.NoShow && lesson.Feedback is not null)
            throw RuleViolation.Conflict("请删除反馈草稿后再登记未到课。");

        var attendance = lesson.Attendance ??= new Attendance();
        attendance.ActualDate = request.ActualDate;
        attendance.Minutes = request.Minutes;
        attendance.Result = request.Result;
        return attendance;
    });

    public Task SaveFeedbackAsync(int id, Actor actor, FeedbackRequest request, bool create) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        actor.RequireTeacher(lesson.TeacherId);
        RequireActive(lesson);
        if (lesson.Attendance?.Result != AttendanceResult.Held)
            throw RuleViolation.Conflict("请先登记已授课。");
        if (create && lesson.Feedback is not null) throw RuleViolation.Conflict("该课节已有反馈。");
        var feedback = create ? lesson.Feedback = new Feedback() : RequireDraft(lesson);
        feedback.Content = request.Content.Trim();
        feedback.Performance = request.Performance.Trim();
        feedback.Homework = request.Homework.Trim();
        if (request.NextFocus is not null) feedback.NextFocus = request.NextFocus.Trim();
        return feedback;
    });

    public Task SubmitFeedbackAsync(int id, Actor actor) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        actor.RequireTeacher(lesson.TeacherId);
        if (lesson.Feedback?.Status == FeedbackStatus.Submitted) return lesson.Feedback;
        var feedback = RequireDraft(lesson);
        feedback.Status = FeedbackStatus.Submitted;
        feedback.SubmittedAt = clock.Now;
        return feedback;
    });

    public Task DeleteFeedbackAsync(int id, Actor actor) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        actor.RequireTeacher(lesson.TeacherId);
        var feedback = RequireDraft(lesson);
        db.Feedback.Remove(feedback);
        return feedback;
    });

    public Task<T> WriteAsync<T>(Func<Task<T>> operation) => ScheduleWrite.RunAsync(db, operation);

    private async Task<Lesson> LoadAsync(int id) => await db.Lessons.AsSingleQuery()
        .Include(l => l.Confirmations).Include(l => l.Reschedules).Include(l => l.Leaves)
        .Include(l => l.Attendance).Include(l => l.Feedback)
        .SingleOrDefaultAsync(l => l.Id == id) ?? throw RuleViolation.Missing("课节");

    private async Task CheckOverlapAsync(int id, int teacherId, int studentId, DateTime start, DateTime end)
    {
        var collision = await ScheduleConflicts.FindAsync(db, id == 0 ? null : id, teacherId, studentId, start, end);
        if (collision is not null) throw RuleViolation.Conflict(collision.TeacherId == teacherId
            ? "该教师在此时段已有课节。" : "该学生在此时段已有课节。");
    }

    private static void ValidateTime(DateTime start, DateTime end)
    {
        if (start.Kind != DateTimeKind.Unspecified || end.Kind != DateTimeKind.Unspecified ||
            start.Year < 2000 || end.Year > 9998 || start >= end)
            throw RuleViolation.Invalid("请填写有效的北京时间，结束时间须晚于开始时间。");
    }

    private static Reschedule? Pending(Lesson lesson) => lesson.Reschedules.SingleOrDefault(r => r.Status == RescheduleStatus.Pending);

    private static void CheckVersion(Lesson lesson, int version)
    {
        if (lesson.ScheduleVersion != version) throw RuleViolation.Conflict("排期版本已变化，请刷新课表后重试。");
    }

    private static void RequireActive(Lesson lesson)
    {
        if (lesson.IsCancelled) throw RuleViolation.Conflict("此课节已取消。");
    }

    private static void RequireOpenSchedule(Lesson lesson)
    {
        if (lesson.Attendance is not null) throw RuleViolation.Conflict("已登记授课结果的课节不能改变排期。");
        if (Pending(lesson) is not null) throw RuleViolation.Conflict("已有待审批的调课申请。");
    }

    private static Feedback RequireDraft(Lesson lesson)
    {
        var feedback = lesson.Feedback ?? throw RuleViolation.Missing("反馈草稿");
        if (feedback.Status != FeedbackStatus.Draft) throw RuleViolation.Conflict("已提交的反馈不能修改或删除。");
        return feedback;
    }

    private void Confirm(Lesson lesson, int userId)
    {
        if (lesson.Confirmations.Any(c => c.ScheduleVersion == lesson.ScheduleVersion)) return;
        lesson.Confirmations.Add(new()
        {
            ScheduleVersion = lesson.ScheduleVersion, ConfirmedById = userId, ConfirmedAt = clock.Now
        });
    }

    private void Handle(Reschedule item, RescheduleStatus status, int userId)
    {
        item.Status = status;
        item.HandledById = userId;
        item.HandledAt = clock.Now;
    }

    private async Task<LessonDto> ProjectAsync(Lesson l)
    {
        var number = await db.Set<TeacherProfile>().Where(p => p.TeacherId == l.TeacherId)
            .Select(p => p.TeacherNumber).SingleOrDefaultAsync() ?? "";
        var mismatch = !l.IsCancelled && !await catalog.IsAvailableAsync(l.StudentId, l.TeacherId, l.Start, l.End);
        return new(l.Id, l.ScheduleVersion, l.StudentId, l.Student.Name, l.TeacherId, l.Teacher.Name,
            l.Subject, l.Start, l.End, l.Location, l.Notes, l.IsCancelled,
            l.Confirmations.Any(c => c.ScheduleVersion == l.ScheduleVersion), Pending(l)?.Id,
            l.Student.StudentNumber, number, l.IsLeavePending, mismatch);
    }

    internal static RescheduleDto ToDto(Reschedule r) =>
        new(r.Id, r.LessonId, r.Lesson.Teacher.Name, r.Lesson.Student.Name, r.OriginalVersion,
            r.OriginalStart, r.OriginalEnd, r.NewStart, r.NewEnd, r.Reason, r.Status, r.RequestedBy.Name,
            r.RequestedAt, r.HandledBy?.Name, r.HandledAt, r.AppliedVersion, r.TeacherReadAt);
}
