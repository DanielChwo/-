using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class SchedulingRequest
{
    public int Id { get; set; }
    public int Version { get; set; } = 1;
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public int? TeacherId { get; set; }
    public TeacherProfile? TeacherProfile { get; set; }
    public string Subject { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int LessonsPerWeek { get; set; }
    public int Minutes { get; set; }
    public string Location { get; set; } = "";
    public string Notes { get; set; } = "";
    public int ExcludedDaysMask { get; set; }
    public TimeOnly? Earliest { get; set; }
    public TimeOnly? Latest { get; set; }
    public bool PreferAfternoon { get; set; }
    public bool IsArchived { get; set; }
    public List<SchedulingItem> Items { get; set; } = [];

    public bool Excludes(DayOfWeek day) => (ExcludedDaysMask & (1 << (int)day)) != 0;
}

public sealed class SchedulingItem
{
    public int Id { get; set; }
    public int RequestId { get; set; }
    public SchedulingRequest Request { get; set; } = null!;
    public DateOnly WeekStart { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int Ordinal { get; set; }
    public bool IsRetired { get; set; }
    public int? PublishedLessonId { get; set; }
    public Lesson? PublishedLesson { get; set; }
}

public sealed partial class LessonDb
{
    public DbSet<SchedulingRequest> SchedulingRequests => Set<SchedulingRequest>();
    public DbSet<SchedulingItem> SchedulingItems => Set<SchedulingItem>();

    private static void ConfigureDemands(ModelBuilder model)
    {
        model.Entity<SchedulingRequest>(request =>
        {
            request.Property(r => r.Subject).HasMaxLength(80);
            request.Property(r => r.Location).HasMaxLength(120);
            request.Property(r => r.Notes).HasMaxLength(500);
            request.HasOne(r => r.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
            request.HasOne(r => r.TeacherProfile).WithMany().HasForeignKey(r => r.TeacherId).OnDelete(DeleteBehavior.Restrict);
            request.HasIndex(r => new { r.IsArchived, r.StartDate, r.EndDate });
        });
        model.Entity<SchedulingItem>(item =>
        {
            item.HasOne(i => i.Request).WithMany(r => r.Items).OnDelete(DeleteBehavior.Cascade);
            item.HasOne(i => i.PublishedLesson).WithMany().OnDelete(DeleteBehavior.Restrict);
            item.HasIndex(i => i.PublishedLessonId).IsUnique();
            item.HasIndex(i => new { i.RequestId, i.WeekStart, i.Ordinal });
        });
    }
}
