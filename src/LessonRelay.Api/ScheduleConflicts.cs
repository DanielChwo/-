using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed record LessonConflict(int LessonId, int TeacherId, int StudentId);

public static class ScheduleConflicts
{
    public static bool Overlaps(DateTime start, DateTime end, DateTime otherStart, DateTime otherEnd) =>
        start < otherEnd && end > otherStart;

    internal static IQueryable<Lesson> ActiveBetween(LessonDb db, DateTime start, DateTime end,
        int? excludeLessonId = null)
    {
        var lessons = db.Lessons.AsNoTracking().Where(l => !l.IsCancelled && l.Start < end && l.End > start);
        return excludeLessonId.HasValue ? lessons.Where(l => l.Id != excludeLessonId.Value) : lessons;
    }

    public static Task<LessonConflict?> FindAsync(LessonDb db, int? excludeLessonId, int teacherId, int studentId,
        DateTime start, DateTime end) => ActiveBetween(db, start, end, excludeLessonId)
        .Where(l => l.TeacherId == teacherId || l.StudentId == studentId)
        .OrderBy(l => l.Start).ThenBy(l => l.Id)
        .Select(l => new LessonConflict(l.Id, l.TeacherId, l.StudentId)).FirstOrDefaultAsync();
}
