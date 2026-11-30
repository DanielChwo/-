using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public enum ContactKind { Email, Phone, SmsLogin }

public sealed class ContactChallenge
{
    public int AccountId { get; set; }
    public ContactKind Kind { get; set; }
    public string Target { get; set; } = "";
    public byte[] CodeHash { get; set; } = [];
    public DateTime SentAt { get; set; }
    public int FailedAttempts { get; set; }
    public bool IsUsed { get; set; }
    public int? IssuedAuthVersion { get; set; }
}

public sealed partial class LessonDb
{
    public DbSet<ContactChallenge> ContactChallenges => Set<ContactChallenge>();

    private static void ConfigurePeople(ModelBuilder model)
    {
        var account = model.Entity<Account>();
        account.Property(a => a.Email).HasMaxLength(254);
        account.Property(a => a.Phone).HasMaxLength(16);
        account.HasIndex(a => a.Email).IsUnique();
        account.HasIndex(a => a.Phone).IsUnique();

        var challenge = model.Entity<ContactChallenge>();
        challenge.HasKey(c => new { c.AccountId, c.Kind });
        challenge.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
        challenge.Property(c => c.Target).HasMaxLength(254);
        challenge.Property(c => c.CodeHash).HasMaxLength(32);
    }
}
