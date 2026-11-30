using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class ScheduleDraft
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public int Version { get; set; } = 1;
    public SchedulingAlgorithm Algorithm { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public long ElapsedMs { get; set; }
    public bool TimeLimitReached { get; set; }
    public int TotalWaitingMinutes { get; set; }
    public List<DraftRequest> Requests { get; set; } = [];
    public List<DraftLesson> Items { get; set; } = [];
}

public sealed class DraftRequest
{
    public int DraftId { get; set; }
    public int RequestId { get; set; }
    public int RequestVersion { get; set; }
    public SchedulingRequest Request { get; set; } = null!;
}

public sealed class DraftLesson
{
    public int Id { get; set; }
    public int DraftId { get; set; }
    public int RequestItemId { get; set; }
    public SchedulingItem RequestItem { get; set; } = null!;
    public int? TeacherId { get; set; }
    public Account? Teacher { get; set; }
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }
    public bool IsLocked { get; set; }
    public string? UnscheduledReason { get; set; }
    public Lesson? PublishedLesson { get; set; }
    public int? PublishedLessonId { get; set; }
    public int TeacherWaitMinutes { get; set; }
    public int StudentWaitMinutes { get; set; }
    public string StudentName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Location { get; set; } = "";
    public DateOnly WeekStart { get; set; }
    public int Ordinal { get; set; }

    public bool Assigned => TeacherId.HasValue && Start.HasValue && End.HasValue;
}

public sealed partial class LessonDb
{
    private static void ConfigureDrafts(ModelBuilder model)
    {
        model.Entity<ScheduleDraft>(draft =>
        {
            draft.ToTable("ScheduleDrafts");
            draft.Property(d => d.Title).HasMaxLength(80);
            draft.HasMany(d => d.Requests).WithOne().HasForeignKey(d => d.DraftId).OnDelete(DeleteBehavior.Cascade);
            draft.HasMany(d => d.Items).WithOne().HasForeignKey(d => d.DraftId).OnDelete(DeleteBehavior.Cascade);
            draft.HasIndex(d => d.UpdatedAt);
        });
        model.Entity<DraftRequest>(request =>
        {
            request.ToTable("DraftRequests");
            request.HasKey(r => new { r.DraftId, r.RequestId });
            request.HasOne(r => r.Request).WithMany().HasForeignKey(r => r.RequestId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<DraftLesson>(lesson =>
        {
            lesson.ToTable("DraftLessons");
            lesson.HasOne(r => r.RequestItem).WithMany().HasForeignKey(r => r.RequestItemId).OnDelete(DeleteBehavior.Restrict);
            lesson.HasOne(l => l.Teacher).WithMany().OnDelete(DeleteBehavior.Restrict);
            lesson.HasOne(l => l.PublishedLesson).WithMany().OnDelete(DeleteBehavior.Restrict);
            lesson.HasIndex(l => new { l.DraftId, l.RequestItemId }).IsUnique();
            lesson.HasIndex(l => l.PublishedLessonId).IsUnique();
            lesson.Ignore(l => l.Assigned);
        });
    }
}
