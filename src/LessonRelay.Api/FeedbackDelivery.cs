using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed partial class LessonDb
{
    private static void ConfigureFeedback(ModelBuilder model)
    {
        model.Entity<Feedback>().HasIndex(f => f.DeliveredAt);
        model.Entity<Feedback>().Property(f => f.NextFocus).HasMaxLength(3000);
        model.Entity<Feedback>().HasOne(f => f.DeliveredBy).WithMany().OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class FeedbackService
{
    internal static FeedbackDto ToDto(Feedback feedback) => new(feedback.Content, feedback.Performance, feedback.Homework,
        feedback.Status, feedback.SubmittedAt, feedback.DeliveredAt, feedback.DeliveredBy?.Name, feedback.NextFocus);
}

[Route("api/lessons/{id:int}/feedback")]
[Authorize(Roles = Roles.Teacher)]
public sealed class FeedbackDeliveryController(LessonDb db, LessonService lessons, SchoolClock clock) : RelayController
{
    [HttpGet("previous")]
    public async Task<ActionResult<PreviousFeedbackDto>> Previous(int id)
    {
        var lesson = await db.Lessons.AsNoTracking().Where(l => l.Id == id)
            .Select(l => new
            {
                l.Id, l.StudentId, l.TeacherId, l.Subject, l.Start,
                ActualDate = l.Attendance == null ? null : (DateOnly?)l.Attendance.ActualDate
            }).SingleOrDefaultAsync() ?? throw RuleViolation.Missing("课节");
        CurrentActor.RequireTeacher(lesson.TeacherId);

        var anchorDate = lesson.ActualDate ?? DateOnly.FromDateTime(lesson.Start);
        var candidate = await db.Lessons.AsNoTracking()
            .Where(l => l.Id != lesson.Id && l.TeacherId == lesson.TeacherId && l.StudentId == lesson.StudentId &&
                        l.Subject == lesson.Subject && !l.IsCancelled &&
                        l.Feedback != null && l.Feedback.Status == FeedbackStatus.Submitted &&
                        l.Attendance != null && l.Attendance.Result == AttendanceResult.Held &&
                        (l.Attendance.ActualDate < anchorDate ||
                         (l.Attendance.ActualDate == anchorDate && (l.Start < lesson.Start || l.Start == lesson.Start && l.Id < lesson.Id))))
            .OrderByDescending(l => l.Attendance!.ActualDate).ThenByDescending(l => l.Start).ThenByDescending(l => l.Id)
            .Select(l => new PreviousFeedbackDto(l.Id, l.Subject, l.Attendance!.ActualDate, l.Teacher.Name,
                new FeedbackDto(l.Feedback!.Content, l.Feedback.Performance, l.Feedback.Homework, l.Feedback.Status,
                    l.Feedback.SubmittedAt, l.Feedback.DeliveredAt, l.Feedback.DeliveredBy == null ? null : l.Feedback.DeliveredBy.Name,
                    l.Feedback.NextFocus)))
            .FirstOrDefaultAsync();
        if (candidate is null) return NoContent();
        return candidate;
    }

    [HttpPost("deliver")]
    public Task<FeedbackDto> Deliver(int id) => lessons.WriteAsync(async () =>
    {
        var actor = CurrentActor;
        var lesson = await db.Lessons.Include(l => l.Feedback).ThenInclude(f => f!.DeliveredBy)
            .Include(l => l.Teacher).SingleOrDefaultAsync(l => l.Id == id) ?? throw RuleViolation.Missing("课节");
        actor.RequireTeacher(lesson.TeacherId);
        var feedback = lesson.Feedback;
        if (lesson.IsCancelled || feedback?.Status != FeedbackStatus.Submitted)
            throw RuleViolation.Conflict("请先提交此课节的反馈。");
        if (feedback.DeliveredAt is null)
        {
            var now = clock.Now;
            feedback.DeliveredAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
            feedback.DeliveredBy = lesson.Teacher;
        }
        return FeedbackService.ToDto(feedback);
    });
}

[Route("api/teacher-workbench/feedback")]
[Authorize(Roles = Roles.Teacher)]
public sealed class FeedbackTodoController(LessonDb db, SchoolClock clock) : RelayController
{
    [HttpGet("delivered")]
    public Task<List<FeedbackTodoDto>> Delivered()
    {
        var teacherId = CurrentActor.Id;
        return db.Lessons.AsNoTracking()
            .Where(l => l.TeacherId == teacherId && l.Feedback != null && l.Feedback.DeliveredAt != null)
            .OrderByDescending(l => l.Feedback!.DeliveredAt).ThenByDescending(l => l.Id)
            .Select(l => new FeedbackTodoDto(l.Id, l.Student.Name, l.Subject, l.Start,
                l.Attendance == null ? null : l.Attendance.ActualDate, FeedbackTodoStep.Delivered, l.Feedback!.DeliveredAt))
            .ToListAsync();
    }

    [HttpGet]
    public Task<List<FeedbackTodoDto>> List()
    {
        var teacherId = CurrentActor.Id;
        var now = clock.Now;
        return db.Lessons.AsNoTracking()
            .Where(l => l.TeacherId == teacherId && !l.IsCancelled && l.End <= now)
            .Where(l => l.Attendance == null
                ? !l.IsLeavePending && !l.Reschedules.Any(r => r.Status == RescheduleStatus.Pending)
                : l.Attendance.Result == AttendanceResult.Held && (l.Feedback == null || l.Feedback.DeliveredAt == null))
            .OrderByDescending(l => l.Start).ThenByDescending(l => l.Id)
            .Select(l => new FeedbackTodoDto(l.Id, l.Student.Name, l.Subject, l.Start,
                l.Attendance == null ? null : l.Attendance.ActualDate,
                l.Attendance == null ? FeedbackTodoStep.RegisterAttendance
                    : l.Feedback == null ? FeedbackTodoStep.WriteFeedback
                    : l.Feedback.Status == FeedbackStatus.Draft ? FeedbackTodoStep.ContinueDraft : FeedbackTodoStep.Deliver))
            .ToListAsync();
    }
}
