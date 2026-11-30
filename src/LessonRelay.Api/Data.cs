using LessonRelay.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class Account
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? Email { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime? EmailVerifiedAt { get; set; }
    public string? Phone { get; set; }
    public DateTime? PhoneVerifiedAt { get; set; }
    public int AuthVersion { get; set; } = 1;
}

public sealed class Student
{
    public int Id { get; set; }
    public string StudentNumber { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public StudentStudyStatus StudyStatus { get; set; }
}

public sealed class Lesson
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public int TeacherId { get; set; }
    public Account Teacher { get; set; } = null!;
    public string Subject { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public string Location { get; set; } = "";
    public string Notes { get; set; } = "";
    public int ScheduleVersion { get; set; } = 1;
    public bool IsCancelled { get; set; }
    public bool IsLeavePending { get; set; }
    public int? CreatedById { get; set; }
    public int? CancelledById { get; set; }
    public Account? CancelledBy { get; set; }
    public DateTime? CancelledAt { get; set; }
    public List<Confirmation> Confirmations { get; set; } = [];
    public List<Reschedule> Reschedules { get; set; } = [];
    public List<LeaveRecord> Leaves { get; set; } = [];
    public Attendance? Attendance { get; set; }
    public Feedback? Feedback { get; set; }
}

public sealed class Confirmation
{
    public int LessonId { get; set; }
    public int ScheduleVersion { get; set; }
    public int ConfirmedById { get; set; }
    public Account ConfirmedBy { get; set; } = null!;
    public DateTime ConfirmedAt { get; set; }
}

public sealed class Reschedule
{
    public int Id { get; set; }
    public int LessonId { get; set; }
    public Lesson Lesson { get; set; } = null!;
    public int OriginalVersion { get; set; }
    public DateTime OriginalStart { get; set; }
    public DateTime OriginalEnd { get; set; }
    public DateTime NewStart { get; set; }
    public DateTime NewEnd { get; set; }
    public string Reason { get; set; } = "";
    public RescheduleStatus Status { get; set; }
    public int RequestedById { get; set; }
    public Account RequestedBy { get; set; } = null!;
    public DateTime RequestedAt { get; set; }
    public int? HandledById { get; set; }
    public Account? HandledBy { get; set; }
    public DateTime? HandledAt { get; set; }
    public int? AppliedVersion { get; set; }
    public DateTime? TeacherReadAt { get; set; }
}

public sealed class Attendance
{
    public int LessonId { get; set; }
    public DateOnly ActualDate { get; set; }
    public int Minutes { get; set; }
    public AttendanceResult Result { get; set; }
}

public sealed class Feedback
{
    public int LessonId { get; set; }
    public string Content { get; set; } = "";
    public string Performance { get; set; } = "";
    public string Homework { get; set; } = "";
    public string NextFocus { get; set; } = "";
    public FeedbackStatus Status { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public int? DeliveredById { get; set; }
    public Account? DeliveredBy { get; set; }
}

public sealed class WriteLock
{
    public int Id { get; set; }
}

public sealed partial class LessonDb(DbContextOptions<LessonDb> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<Lesson> Lessons => Set<Lesson>();
    public DbSet<Reschedule> Reschedules => Set<Reschedule>();
    public DbSet<Feedback> Feedback => Set<Feedback>();
    public DbSet<WriteLock> WriteLocks => Set<WriteLock>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>().Property(a => a.Username).HasMaxLength(64);
        model.Entity<Account>().HasIndex(a => a.Username).IsUnique();
        model.Entity<Lesson>().HasOne(l => l.Student).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Lesson>().HasOne(l => l.Teacher).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Lesson>().HasOne<Account>().WithMany().HasForeignKey(l => l.CreatedById).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Lesson>().HasOne(l => l.CancelledBy).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Lesson>().HasIndex(l => new { l.TeacherId, l.IsCancelled, l.Start });
        model.Entity<Lesson>().HasIndex(l => new { l.StudentId, l.IsCancelled, l.Start });
        model.Entity<Confirmation>().HasKey(c => new { c.LessonId, c.ScheduleVersion });
        model.Entity<Confirmation>().HasOne(c => c.ConfirmedBy).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Reschedule>().HasOne(r => r.RequestedBy).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Reschedule>().HasOne(r => r.HandledBy).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<Reschedule>().HasIndex(r => r.HandledAt);
        model.Entity<Attendance>().HasKey(a => a.LessonId);
        model.Entity<Attendance>().HasIndex(a => a.ActualDate);
        model.Entity<Feedback>().HasKey(f => f.LessonId);
        model.Entity<Lesson>().HasOne(l => l.Attendance).WithOne().HasForeignKey<Attendance>(a => a.LessonId);
        model.Entity<Lesson>().HasOne(l => l.Feedback).WithOne().HasForeignKey<Feedback>(f => f.LessonId);
        model.Entity<WriteLock>().HasData(new WriteLock { Id = 1 });
        model.Entity<LeaveRecord>().ToTable("LeaveRecords");
        model.Entity<LeaveRecord>().HasOne(r => r.HandledBy).WithMany().OnDelete(DeleteBehavior.Restrict);
        model.Entity<LeaveRecord>().HasIndex(r => r.LeaveAt);
        ConfigureCatalog(model);
        ConfigurePeople(model);
        ConfigureFeedback(model);
        ConfigureDemands(model);
        ConfigureDrafts(model);
        ConfigureMedia(model);
        ConfigureTemplates(model);
    }
}

public sealed class SchoolClock(TimeProvider timeProvider)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    public DateTime Now => TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), Zone).DateTime;
}

internal static class DemoData
{
    public static async Task InitializeAsync(LessonDb db, IPasswordHasher<Account> hasher, SchoolClock clock, IConfiguration settings)
    {
        await db.Database.OpenConnectionAsync();
        var seedLock = "SELECT GET_LOCK(CONCAT('lesson-relay:', SHA1(DATABASE())), 20) AS Value";
        if ((await db.Database.SqlQueryRaw<int>(seedLock).ToListAsync()).Single() != 1)
            throw new InvalidOperationException("未获得演示数据初始化锁。");

        try
        {
            await db.Database.EnsureCreatedAsync();
            await SchemaUpgrade.ApplyAsync(db);
            var useFixtures = settings.GetValue<bool>("Demo:SeedLegacyFixtures");
            var hasPersonnel = await db.Accounts.AnyAsync(a => a.Role != Roles.SystemAdministrator);
            if (!await db.Accounts.AnyAsync(a => a.Role == Roles.SystemAdministrator))
            {
                var username = (settings["Demo:AdminUsername"] ?? "sysadmin").Trim().ToLowerInvariant();
                if (username.Length is 0 or > 64 || await db.Accounts.AnyAsync(a => a.Username == username))
                    throw new InvalidOperationException("请通过 Demo__AdminUsername 设置一个未占用的管理员登录名。");
                db.Accounts.Add(VerifiedAccount(username, "系统管理员", Roles.SystemAdministrator,
                    settings["Demo:AdminPassword"] ?? "RelayAdmin!26"));
                await db.SaveChangesAsync();
            }
            if (!useFixtures || hasPersonnel) return;

            var admin = VerifiedAccount("admin", "周教务", Roles.Academic, "RelayDemo!26");
            var teacher = VerifiedAccount("teacher1", "林老师", Roles.Teacher, "RelayDemo!26");
            var teacher2 = VerifiedAccount("teacher2", "陈老师", Roles.Teacher, "RelayDemo!26");
            var student = new Student { StudentNumber = "S-101", Name = "许安然", Notes = "周末上午方便上课" };
            var student2 = new Student { StudentNumber = "S-102", Name = "沈一诺", Notes = "英语阅读进阶" };
            var student3 = new Student { StudentNumber = "S-103", Name = "宋小满", Notes = "跨月统计演示" };
            var tomorrow = clock.Now.Date.AddDays(1);
            var future = Lesson(student, teacher, "数学 · 函数复习", tomorrow.AddHours(10), "教学楼 201");
            var finished = Lesson(student2, teacher2, "英语 · 阅读理解", tomorrow.AddDays(-2).AddHours(14), "教学楼 305");
            var crossMonth = Lesson(student3, teacher, "科学 · 实验回顾", new DateTime(2026, 8, 2, 10, 0, 0), "实验室 102");
            crossMonth.ScheduleVersion = 3;
            crossMonth.Attendance = new Attendance { ActualDate = new DateOnly(2026, 8, 2), Minutes = 90 };
            var july28 = new DateTime(2026, 7, 28, 10, 0, 0);
            var july30 = july28.AddDays(2);
            var firstApproval = july28.Date.AddDays(-1).AddHours(13);
            var secondApproval = new DateTime(2026, 8, 1, 9, 30, 0);

            crossMonth.Confirmations.AddRange([
                new() { ScheduleVersion = 1, ConfirmedBy = teacher, ConfirmedAt = firstApproval.AddDays(-1) },
                new() { ScheduleVersion = 2, ConfirmedBy = teacher, ConfirmedAt = firstApproval },
                new() { ScheduleVersion = 3, ConfirmedBy = teacher, ConfirmedAt = secondApproval }
            ]);
            crossMonth.Reschedules.AddRange([
                History(1, july28, july30, firstApproval, "学生参加校内活动"),
                History(2, july30, crossMonth.Start, secondApproval, "补录双方商定的改期")
            ]);

            db.Accounts.AddRange(admin, teacher, teacher2);
            db.Lessons.AddRange(future, finished, crossMonth);
            await db.SaveChangesAsync();
            await SchemaUpgrade.BackfillCatalogAsync(db, copyAvailability: false);

            Account VerifiedAccount(string username, string name, string role, string password)
            {
                var account = new Account
                {
                    Username = username, Name = name, Role = role, Email = $"{username}@lessonrelay.example",
                    EmailVerifiedAt = clock.Now
                };
                account.PasswordHash = hasher.HashPassword(account, password);
                return account;
            }

            static Lesson Lesson(Student student, Account teacher, string subject, DateTime start, string location) =>
                new() { Student = student, Teacher = teacher, Subject = subject, Start = start, End = start.AddMinutes(90), Location = location };

            Reschedule History(int version, DateTime original, DateTime proposed, DateTime handled, string reason) =>
                new()
                {
                    OriginalVersion = version, OriginalStart = original, OriginalEnd = original.AddMinutes(90),
                    NewStart = proposed, NewEnd = proposed.AddMinutes(90), Reason = reason,
                    Status = RescheduleStatus.Approved, RequestedBy = admin, RequestedAt = handled.AddHours(-1),
                    HandledBy = teacher, HandledAt = handled, AppliedVersion = version + 1
                };
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("DO RELEASE_LOCK(CONCAT('lesson-relay:', SHA1(DATABASE())))");
            await db.Database.CloseConnectionAsync();
        }
    }
}

public sealed class LeaveRecord
{
    public int Id { get; set; }
    public int LessonId { get; set; }
    public Lesson Lesson { get; set; } = null!;
    public LeaveParty Party { get; set; }
    public LeaveDisposition Disposition { get; set; }
    public DateTime LeaveAt { get; set; }
    public string Reason { get; set; } = "";
    public int HandledById { get; set; }
    public Account HandledBy { get; set; } = null!;
    public DateTime RecordedAt { get; set; }
}
