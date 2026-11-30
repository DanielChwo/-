using System.Data;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class TeacherProfile
{
    public int TeacherId { get; set; }
    public Account Teacher { get; set; } = null!;
    public string TeacherNumber { get; set; } = "";
    public string SchedulingNotes { get; set; } = "";
    public List<TeacherSubject> Subjects { get; set; } = [];
}

public sealed class TeacherSubject
{
    public int TeacherId { get; set; }
    public string Name { get; set; } = "";
}

public sealed class AvailabilityWindow
{
    public int Id { get; set; }
    public int? StudentId { get; set; }
    public int? TeacherId { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
}

internal static class ScheduleWrite
{
    public static async Task<T> RunAsync<T>(LessonDb db, Func<Task<T>> operation)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        // Serialize scheduling and personnel changes across API processes.
        var rows = await db.Database.SqlQueryRaw<int>("SELECT Id AS Value FROM WriteLocks WHERE Id = 1 FOR UPDATE").ToListAsync();
        if (rows.Count != 1) throw new InvalidOperationException("排期写入锁未初始化。");
        var result = await operation();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return result;
    }
}

public sealed partial class LessonDb
{
    public DbSet<TeacherProfile> TeacherProfiles => Set<TeacherProfile>();
    public DbSet<TeacherSubject> TeacherSubjects => Set<TeacherSubject>();
    public DbSet<AvailabilityWindow> AvailabilityWindows => Set<AvailabilityWindow>();

    private static void ConfigureCatalog(ModelBuilder model)
    {
        model.Entity<Student>(student =>
        {
            student.Property(s => s.StudentNumber).HasMaxLength(32);
            student.HasIndex(s => s.StudentNumber).IsUnique();
        });
        model.Entity<TeacherProfile>(profile =>
        {
            profile.HasKey(p => p.TeacherId);
            profile.HasOne(p => p.Teacher).WithOne().HasForeignKey<TeacherProfile>(p => p.TeacherId)
                .OnDelete(DeleteBehavior.Cascade);
            profile.Property(p => p.TeacherNumber).HasMaxLength(32);
            profile.Property(p => p.SchedulingNotes).HasMaxLength(500);
            profile.HasIndex(p => p.TeacherNumber).IsUnique();
        });
        model.Entity<TeacherSubject>(subject =>
        {
            subject.HasKey(s => new { s.TeacherId, s.Name });
            subject.Property(s => s.Name).HasMaxLength(80);
            subject.HasOne<TeacherProfile>().WithMany(p => p.Subjects).HasForeignKey(s => s.TeacherId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AvailabilityWindow>(window =>
        {
            window.HasOne<Student>().WithMany().HasForeignKey(w => w.StudentId).OnDelete(DeleteBehavior.Cascade);
            window.HasOne<Account>().WithMany().HasForeignKey(w => w.TeacherId).OnDelete(DeleteBehavior.Cascade);
            window.HasIndex(w => new { w.StudentId, w.Start });
            window.HasIndex(w => new { w.TeacherId, w.Start });
        });
    }
}
