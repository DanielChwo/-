using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed partial class LessonService
{
    public Task DeleteAsync(int id, VersionRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        CheckVersion(lesson, request.ScheduleVersion);
        if (!CanDelete(lesson))
            throw RuleViolation.Conflict("课节已有确认、请假、调课、取消、授课或反馈记录，请保留历史或使用取消。");
        if (await WasPublishedFromDraftAsync(id))
            throw RuleViolation.Conflict("课节来自已发布草案，请使用取消来保留排课记录。");
        db.Lessons.Remove(lesson);
        return lesson;
    });

    public Task RecordLeaveAsync(int id, Actor actor, LeaveRequest request) => WriteAsync(async () =>
    {
        var lesson = await LoadAsync(id);
        CheckVersion(lesson, request.ScheduleVersion);
        RequireActive(lesson);
        if (lesson.Attendance is not null) throw RuleViolation.Conflict("已登记授课结果的课节不能登记请假。");
        if (request.LeaveAt.Kind != DateTimeKind.Unspecified || request.LeaveAt.Year is < 2000 or > 9998 ||
            !Enum.IsDefined(request.Party) || !Enum.IsDefined(request.Disposition))
            throw RuleViolation.Invalid("请填写有效的北京时间、请假方和处理方式。");

        var record = new LeaveRecord
        {
            Party = request.Party, Disposition = request.Disposition, LeaveAt = request.LeaveAt,
            Reason = request.Reason.Trim(), HandledById = actor.Id, RecordedAt = clock.Now
        };
        lesson.Leaves.Add(record);
        if (request.Disposition == LeaveDisposition.Cancelled) Cancel(lesson, actor.Id);
        else lesson.IsLeavePending = true;
        return record;
    });

    public Task WithdrawAsync(int requestId, Actor actor) => WriteAsync(async () =>
    {
        var item = await db.Reschedules.FindAsync(requestId) ?? throw RuleViolation.Missing("调课申请");
        if (item.Status == RescheduleStatus.Withdrawn) return item;
        if (item.Status != RescheduleStatus.Pending) throw RuleViolation.Conflict("只有待审批申请可以撤回。");
        Handle(item, RescheduleStatus.Withdrawn, actor.Id);
        return item;
    });

    public Task MarkChangeReadAsync(int requestId, Actor actor) => WriteAsync(async () =>
    {
        var item = await db.Reschedules.Include(r => r.Lesson).SingleOrDefaultAsync(r => r.Id == requestId)
            ?? throw RuleViolation.Missing("调课申请");
        actor.RequireTeacher(item.Lesson.TeacherId);
        item.TeacherReadAt ??= clock.Now;
        return item;
    });

    public async Task<TeacherScheduleDto> TomorrowAsync(Actor actor)
    {
        actor.RequireTeacher(actor.Id);
        var tomorrow = DateOnly.FromDateTime(clock.Now.Date.AddDays(1));
        var lessons = (await ListAsync(actor, new ScheduleSearch { WeekStart = tomorrow }))
            .Where(l => DateOnly.FromDateTime(l.Start) == tomorrow && !l.IsCancelled && !l.IsConfirmed).ToArray();
        var changes = await db.Reschedules.AsNoTracking()
            .Where(r => r.Lesson.TeacherId == actor.Id && (r.Status == RescheduleStatus.Pending ||
                r.TeacherReadAt == null && r.HandledAt >= clock.Now.Date.AddDays(-7)))
            .OrderBy(r => r.Status != RescheduleStatus.Pending).ThenByDescending(r => r.RequestedAt)
            .Include(r => r.Lesson).ThenInclude(l => l.Teacher)
            .Include(r => r.Lesson).ThenInclude(l => l.Student)
            .Include(r => r.RequestedBy).Include(r => r.HandledBy)
            .ToListAsync();
        var now = clock.Now;
        var nextQuery = db.Lessons.AsNoTracking()
            .Where(l => l.TeacherId == actor.Id && !l.IsCancelled && l.Start >= now && l.Attendance == null)
            .OrderBy(l => l.Start).ThenBy(l => l.Id).Take(1);
        var next = await ScheduleRows(nextQuery).FirstOrDefaultAsync();
        if (next is not null)
            next = next with { AvailabilityMismatch = (await catalog.FindUnavailableLessonIdsAsync([next])).Contains(next.LessonId) };
        return new(tomorrow, lessons, changes.Select(ToDto).ToArray(), next);
    }

    public Task<List<ConfirmLessonResult>> ConfirmTomorrowAsync(Actor actor, ConfirmTomorrowRequest request) => WriteAsync(async () =>
    {
        var tomorrow = clock.Now.Date.AddDays(1);
        var results = new List<ConfirmLessonResult>(request.Lessons.Length);
        foreach (var item in request.Lessons)
        {
            if (item is null || item.LessonId <= 0 || item.ScheduleVersion <= 0)
            {
                results.Add(new(item?.LessonId ?? 0, item?.ScheduleVersion ?? 0, false, "课节编号或排期版本无效。"));
                continue;
            }

            try
            {
                var lesson = await LoadAsync(item.LessonId);
                actor.RequireTeacher(lesson.TeacherId);
                if (lesson.Start.Date != tomorrow) throw RuleViolation.Conflict("该课节不属于北京时间明日。");
                CheckVersion(lesson, item.ScheduleVersion);
                RequireActive(lesson);
                Confirm(lesson, actor.Id);
                results.Add(new(item.LessonId, item.ScheduleVersion, true, "当前版本已确认。"));
            }
            catch (RuleViolation error)
            {
                results.Add(new(item.LessonId, item.ScheduleVersion, false, error.Message));
            }
        }
        return results;
    });

    private static bool CanDelete(Lesson lesson) => !lesson.IsCancelled && lesson.Confirmations.Count == 0 &&
        lesson.Leaves.Count == 0 && lesson.Reschedules.Count == 0 && lesson.Attendance is null && lesson.Feedback is null;

    private Task<bool> WasPublishedFromDraftAsync(int lessonId) =>
        db.SchedulingItems.AnyAsync(i => i.PublishedLessonId == lessonId);

    private void Cancel(Lesson lesson, int userId)
    {
        lesson.IsCancelled = true;
        lesson.IsLeavePending = false;
        lesson.CancelledById = userId;
        lesson.CancelledAt = clock.Now;
        if (Pending(lesson) is { } pending) Handle(pending, RescheduleStatus.Cancelled, userId);
    }
}

[Route("api/teacher-workbench/schedule")]
[Authorize(Roles = Roles.Teacher)]
public sealed class TeacherScheduleController(LessonService service) : RelayController
{
    [HttpGet]
    public Task<TeacherScheduleDto> Get() => service.TomorrowAsync(CurrentActor);

    [HttpPost("confirm")]
    public Task<List<ConfirmLessonResult>> Confirm(ConfirmTomorrowRequest request) =>
        service.ConfirmTomorrowAsync(CurrentActor, request);
}
