using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed partial class PeopleService(LessonDb db, LessonService lessons, IPasswordHasher<Account> passwords,
    SchoolClock clock, TokenIssuer tokens, IEmailCodeSender emailSender, ISmsSender sms)
{
    private static readonly TimeSpan Validity = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ResendDelay = TimeSpan.FromSeconds(60);
    private const int AttemptLimit = 5;

    public Task<List<PersonAccountDto>> ListAsync(string? role, string? search, string? status)
    {
        var term = search?.Trim() ?? "";
        var query =
            from account in db.Accounts.AsNoTracking()
            where account.Role == Roles.Teacher || account.Role == Roles.Academic
            join profile in db.TeacherProfiles.AsNoTracking() on account.Id equals profile.TeacherId into profiles
            from profile in profiles.DefaultIfEmpty()
            select new { Account = account, Number = profile == null ? null : profile.TeacherNumber };

        if (!string.IsNullOrEmpty(role))
        {
            CheckRole(role);
            query = query.Where(row => row.Account.Role == role);
        }
        if (!string.IsNullOrEmpty(term))
            query = query.Where(row => row.Account.Name.Contains(term) || row.Account.Username.Contains(term) ||
                (row.Account.Email != null && row.Account.Email.Contains(term)) || (row.Number != null && row.Number.Contains(term)));

        query = status switch
        {
            "enabled" => query.Where(row => row.Account.IsActive && row.Account.EmailVerifiedAt != null),
            "disabled" => query.Where(row => !row.Account.IsActive),
            "pending" => query.Where(row => row.Account.IsActive && row.Account.EmailVerifiedAt == null),
            null or "" => query,
            _ => throw RuleViolation.Invalid("未知的人员状态。")
        };

        return query.OrderBy(row => row.Account.Name).ThenBy(row => row.Account.Id)
            .Select(row => new PersonAccountDto(row.Account.Id, row.Account.Name, row.Account.Username,
                row.Account.Email, row.Account.Role, row.Account.IsActive, row.Account.EmailVerifiedAt, row.Number)).ToListAsync();
    }

    public async Task<PersonAccountDto> GetAsync(int id)
    {
        var account = await RequiredAsync(id);
        return ToDto(account, await TeacherNumberAsync(id));
    }

    public Task<PersonAccountChangeDto> CreateAsync(PersonAccountRequest request, CancellationToken ct = default) => SaveAccountAsync(async () =>
    {
        CheckRole(request.Role);
        if (string.IsNullOrWhiteSpace(request.Password)) throw RuleViolation.Invalid("请输入至少 8 位的初始密码。");
        var username = NormalizeUsername(request.Username);
        var email = NormalizeEmail(request.Email);
        var number = TeacherNumber(request.Role, request.TeacherNumber);
        await CheckUniqueAsync(null, username, email, number);

        var account = new Account { Name = request.Name.Trim(), Username = username, Email = email, Role = request.Role };
        account.PasswordHash = passwords.HashPassword(account, request.Password);
        db.Accounts.Add(account);
        if (number is not null) db.TeacherProfiles.Add(new TeacherProfile { Teacher = account, TeacherNumber = number });

        // Allocate the user ID inside this transaction before signing its challenge.
        await db.SaveChangesAsync();
        var challenge = await PrepareCodeAsync(account.Id, ContactKind.Email, email, allowReplacement: true);
        return (ToDto(account, number), challenge);
    }, ct);

    public Task<PersonAccountChangeDto> UpdateAsync(int id, PersonAccountRequest request, CancellationToken ct = default) => SaveAccountAsync(async () =>
    {
        var account = await RequiredAsync(id);
        CheckRole(request.Role);
        var username = NormalizeUsername(request.Username);
        var email = NormalizeEmail(request.Email);
        var number = TeacherNumber(request.Role, request.TeacherNumber);
        var roleChanged = account.Role != request.Role;
        var emailChanged = account.Email != email;
        var passwordChanged = !string.IsNullOrWhiteSpace(request.Password);
        if (roleChanged) await EnsureNoHistoryAsync(id, "变更角色");
        await CheckUniqueAsync(id, username, email, number);

        var profile = await db.TeacherProfiles.FindAsync(id);
        if (number is null && profile is not null)
            db.TeacherProfiles.Remove(profile);
        else if (number is not null)
        {
            if (profile is null)
                db.TeacherProfiles.Add(new TeacherProfile { TeacherId = id, TeacherNumber = number });
            else
                profile.TeacherNumber = number;
        }

        if (roleChanged || emailChanged || passwordChanged || account.Username != username) account.AuthVersion++;
        account.Name = request.Name.Trim();
        account.Username = username;
        account.Role = request.Role;
        account.Email = email;
        if (passwordChanged) account.PasswordHash = passwords.HashPassword(account, request.Password!);
        if (emailChanged) account.EmailVerifiedAt = null;
        if (roleChanged)
        {
            account.Phone = null;
            account.PhoneVerifiedAt = null;
            var oldPhone = await db.ContactChallenges.FindAsync(id, ContactKind.Phone);
            if (oldPhone is not null) db.ContactChallenges.Remove(oldPhone);
        }

        var challenge = emailChanged && account.IsActive
            ? await PrepareCodeAsync(account.Id, ContactKind.Email, email, allowReplacement: true) : null;
        return (ToDto(account, number), challenge);
    }, ct);

    private async Task<PersonAccountChangeDto> SaveAccountAsync(
        Func<Task<(PersonAccountDto Account, PendingCode? Challenge)>> save, CancellationToken ct)
    {
        var (account, challenge) = await lessons.WriteAsync(save);
        if (challenge is null) return new(account, null);

        try { return new(account, await DeliverCodeAsync(challenge, ct)); }
        catch (RuleViolation ex) when (ex.Status == 503)
        {
            return new(account, null, ex.Message);
        }
    }

    public async Task<List<RelatedLessonDto>> FutureLessonsAsync(int id)
    {
        await RequiredAsync(id);
        return await FutureAsync(id);
    }

    public Task<PersonAccountDto> SetActiveAsync(int id, bool activate) => lessons.WriteAsync(async () =>
    {
        var account = await RequiredAsync(id);
        if (account.IsActive != activate)
        {
            if (!activate)
            {
                var future = await FutureAsync(id);
                if (future.Count != 0)
                    throw RuleViolation.Conflict(PendingLessonsMessage(future));
            }
            account.IsActive = activate;
            account.AuthVersion++;
        }

        return ToDto(account, await TeacherNumberAsync(id));
    });

    public Task DeleteAsync(int id) => lessons.WriteAsync(async () =>
    {
        var account = await RequiredAsync(id);
        await EnsureNoHistoryAsync(id, "删除");
        db.Accounts.Remove(account);
        return account;
    });

    public Task<VerificationDeliveryDto> ResendEmailAsync(int id, CancellationToken ct = default) => IssueCodeAsync(async () =>
    {
        var account = await RequiredAsync(id);
        if (!account.IsActive) throw RuleViolation.Conflict("账号已停用，请先恢复。");
        return await PrepareAccountEmailCodeAsync(account);
    }, ct);

    public async Task<VerificationDeliveryDto> SendEmailCodeAsync(LoginRequest request, CancellationToken ct)
    {
        var authenticated = await AuthenticateAsync(request.Username, request.Password);
        if (authenticated is null) throw new RuleViolation(401, "账号或密码错误。");

        return await IssueCodeAsync(async () =>
        {
            var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(
                a => a.Id == authenticated.Id && a.AuthVersion == authenticated.AuthVersion, ct);
            if (account is null) throw new RuleViolation(401, "账号或密码已变更，请重新填写。");
            if (!account.IsActive) throw new RuleViolation(403, "账号已停用，请联系管理员。");
            return await PrepareAccountEmailCodeAsync(account);
        }, ct);
    }

    private Task<PendingCode> PrepareAccountEmailCodeAsync(Account account)
    {
        if (account.EmailVerifiedAt is not null) throw RuleViolation.Conflict("当前邮箱已验证。");
        if (account.Email is not { } email) throw RuleViolation.Invalid("请先填写账号的邮箱。");
        return PrepareCodeAsync(account.Id, ContactKind.Email, email);
    }

    public async Task<Account?> AuthenticateAsync(string username, string password)
    {
        var normalized = NormalizeUsername(username);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Username == normalized);
        return account is not null &&
            passwords.VerifyHashedPassword(account, account.PasswordHash, password) != PasswordVerificationResult.Failed
                ? account : null;
    }

    public async Task VerifyEmailAsync(VerifyEmailRequest request)
    {
        var outcome = await lessons.WriteAsync(async () =>
        {
            var account = await AuthenticateAsync(request.Username, request.Password);
            if (account is null) throw new RuleViolation(401, "账号或密码错误。");
            if (!account.IsActive) throw new RuleViolation(403, "账号已停用，请联系管理员。");
            if (account.EmailVerifiedAt is not null) return VerificationCheck.Accepted;
            if (account.Email is null) throw RuleViolation.Invalid("账号尚未配置验证邮箱。");

            var challenge = await db.ContactChallenges.FindAsync(account.Id, ContactKind.Email);
            var result = CheckCode(challenge, request.Code, account.Email);
            if (result != VerificationCheck.Accepted) return result;

            account.EmailVerifiedAt = clock.Now;
            challenge!.IsUsed = true;
            return result;
        });

        RequireAccepted(outcome);
    }

    public async Task<UserProfileDto> ProfileAsync(int id)
    {
        var account = await RequiredTeacherAsync(id);
        return ToProfile(account, await TeacherNumberAsync(id));
    }

    public Task<VerificationDeliveryDto> SendPhoneAsync(int id, SendPhoneCodeRequest request, CancellationToken ct = default) => IssueCodeAsync(async () =>
    {
        var account = await RequiredTeacherAsync(id);
        var phone = NormalizePhone(request.Phone);
        if (account.Phone == phone && account.PhoneVerifiedAt.HasValue)
            throw RuleViolation.Conflict("此手机号已经绑定。");
        await EnsurePhoneUnusedAsync(phone, id);
        return await PrepareCodeAsync(id, ContactKind.Phone, phone);
    }, ct);

    public async Task<UserProfileDto> VerifyPhoneAsync(int id, VerifyPhoneRequest request)
    {
        var transition = await lessons.WriteAsync(async () =>
        {
            var account = await RequiredTeacherAsync(id);
            var challenge = await db.ContactChallenges.FindAsync(id, ContactKind.Phone);
            var outcome = CheckCode(challenge, request.Code, challenge?.Target);
            if (outcome != VerificationCheck.Accepted) return (outcome, Profile: (UserProfileDto?)null);

            await EnsurePhoneUnusedAsync(challenge!.Target, id);
            var previousLogin = await db.ContactChallenges.FindAsync(id, ContactKind.SmsLogin);
            if (previousLogin is not null) db.ContactChallenges.Remove(previousLogin);
            account.Phone = challenge.Target;
            account.PhoneVerifiedAt = clock.Now;
            challenge.IsUsed = true;
            return (outcome, Profile: ToProfile(account, await TeacherNumberAsync(id)));
        });
        RequireAccepted(transition.outcome);
        return transition.Profile!;
    }

    private async Task<PendingCode> PrepareCodeAsync(int id, ContactKind kind, string target,
        bool allowReplacement = false, int? issuedAuthVersion = null)
    {
        var challenge = await db.ContactChallenges.FindAsync(id, kind);
        var now = clock.Now;
        if (!allowReplacement && challenge is not null && challenge.SentAt + ResendDelay > now)
            throw new RuleViolation(429, $"请在 {Math.Ceiling((challenge.SentAt + ResendDelay - now).TotalSeconds)} 秒后重发。");

        if (challenge is null)
        {
            challenge = new ContactChallenge { AccountId = id, Kind = kind };
            db.ContactChallenges.Add(challenge);
        }

        string code;
        byte[] hash;
        do
        {
            code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            hash = Hash(id, kind, target, code);
        } while (CryptographicOperations.FixedTimeEquals(challenge.CodeHash, hash));
        challenge.Target = target;
        challenge.CodeHash = hash;
        challenge.SentAt = now;
        challenge.FailedAttempts = 0;
        challenge.IsUsed = false;
        challenge.IssuedAuthVersion = issuedAuthVersion;

        return new(id, kind, target, code, hash, now);
    }

    private async Task<VerificationDeliveryDto> IssueCodeAsync(Func<Task<PendingCode>> prepare, CancellationToken ct) =>
        await DeliverCodeAsync(await lessons.WriteAsync(prepare), ct);

    private async Task<VerificationDeliveryDto> DeliverCodeAsync(PendingCode pending, CancellationToken ct)
    {
        // Commit the challenge before transport so slow providers do not hold the scheduling write lock.
        try
        {
            var demoCode = pending.Kind == ContactKind.Email
                ? await emailSender.SendAsync(pending.Target, pending.Code, ct)
                : await sms.SendAsync(pending.Target, pending.Code, pending.Kind, ct);
            return new(pending.Kind == ContactKind.Email ? "邮箱" : "短信", pending.Target,
                pending.SentAt, pending.SentAt + Validity, pending.SentAt + ResendDelay, demoCode);
        }
        catch (Exception ex) when (ex is OperationCanceledException || ex is RuleViolation { Status: 503 })
        {
            // Invalidate only this attempt, even if a newer code was issued while the provider was responding.
            db.ChangeTracker.Clear();
            await lessons.WriteAsync(async () =>
            {
                var current = await db.ContactChallenges.FindAsync(pending.AccountId, pending.Kind);
                if (current is not null && CryptographicOperations.FixedTimeEquals(current.CodeHash, pending.Hash))
                    current.IsUsed = true;
                return true;
            });
            throw;
        }
    }

    private sealed record PendingCode(int AccountId, ContactKind Kind, string Target, string Code, byte[] Hash, DateTime SentAt);

    private enum VerificationCheck { Accepted, Missing, Expired, Locked, Incorrect }

    private VerificationCheck CheckCode(ContactChallenge? challenge, string code, string? target)
    {
        if (challenge is null || challenge.IsUsed || challenge.Target != target) return VerificationCheck.Missing;
        if (challenge.SentAt + Validity <= clock.Now) return VerificationCheck.Expired;
        if (challenge.FailedAttempts >= AttemptLimit) return VerificationCheck.Locked;

        if (CryptographicOperations.FixedTimeEquals(challenge.CodeHash, Hash(challenge.AccountId, challenge.Kind, target!, code)))
            return VerificationCheck.Accepted;

        challenge.FailedAttempts++;
        return challenge.FailedAttempts >= AttemptLimit ? VerificationCheck.Locked : VerificationCheck.Incorrect;
    }

    private static void RequireAccepted(VerificationCheck outcome)
    {
        if (outcome == VerificationCheck.Accepted) return;
        throw RuleViolation.Invalid(outcome switch
        {
            VerificationCheck.Missing => "请先发送验证码。",
            VerificationCheck.Expired => "验证码已超过 5 分钟，请重发。",
            VerificationCheck.Locked => "验证码错误已达 5 次，请重发。",
            _ => "验证码错误。"
        });
    }

    private byte[] Hash(int id, ContactKind kind, string target, string code) =>
        HMACSHA256.HashData(tokens.Key.Key, Encoding.UTF8.GetBytes($"{id}:{kind}:{target}:{code}"));

    private async Task CheckUniqueAsync(int? id, string username, string email, string? number)
    {
        if (await db.Accounts.AnyAsync(a => a.Id != id && a.Username == username))
            throw RuleViolation.Conflict("登录名已存在。");
        if (await db.Accounts.AnyAsync(a => a.Id != id && a.Email == email))
            throw RuleViolation.Conflict("邮箱已被其他账号使用。");
        if (number is not null && await db.TeacherProfiles.AnyAsync(t => t.TeacherId != id && t.TeacherNumber == number))
            throw RuleViolation.Conflict("教师编号已存在。");
    }

    private async Task EnsurePhoneUnusedAsync(string phone, int id)
    {
        if (await db.Accounts.AnyAsync(a => a.Id != id && a.Phone == phone))
            throw RuleViolation.Conflict("该手机号已绑定其他账号。");
    }

    private async Task EnsureNoHistoryAsync(int id, string operation)
    {
        var lessonsCount = await db.Lessons.CountAsync(l => l.TeacherId == id || l.CreatedById == id || l.CancelledById == id);
        var changes = await db.Reschedules.CountAsync(r => r.RequestedById == id || r.HandledById == id || r.Lesson.TeacherId == id);
        var leaves = await db.Set<LeaveRecord>().CountAsync(l => l.HandledById == id);
        if (lessonsCount + changes + leaves != 0)
            throw RuleViolation.Conflict($"该账号关联 {lessonsCount} 节课、{changes} 条改期和 {leaves} 条请假记录，无法{operation}，可使用停用。");
        if (await db.SchedulingRequests.AnyAsync(r => r.TeacherId == id) ||
            await db.Set<DraftLesson>().AnyAsync(l => l.TeacherId == id))
            throw RuleViolation.Conflict($"该账号关联排课需求或草案，无法{operation}，可使用停用。");
    }

    private Task<List<RelatedLessonDto>> FutureAsync(int id)
    {
        var now = clock.Now;
        return db.Lessons.AsNoTracking()
            .Where(l => l.TeacherId == id && !l.IsCancelled && l.End > now && l.Attendance == null)
            .OrderBy(l => l.Start).ThenBy(l => l.Id)
            .Select(l => new RelatedLessonDto(l.Id, l.Subject, l.Start, l.End, l.Student.Name, l.Teacher.Name, l.IsCancelled))
            .ToListAsync();
    }

    public static string PendingLessonsMessage(IReadOnlyList<RelatedLessonDto> future)
    {
        var numbers = string.Join("、", future.Take(10).Select(l => $"#{l.LessonId}"));
        return $"该老师还有 {future.Count} 节生效课节（{numbers}{(future.Count > 10 ? " 等" : "")}），请先由教务处理这些课节。";
    }

    private async Task<Account> RequiredAsync(int id) =>
        await db.Accounts.FindAsync(id) is { Role: Roles.Academic or Roles.Teacher } account
            ? account : throw RuleViolation.Missing("人员账号");

    private async Task<Account> RequiredTeacherAsync(int id)
    {
        var account = await RequiredAsync(id);
        if (account.Role != Roles.Teacher || !account.IsActive || account.EmailVerifiedAt is null)
            throw RuleViolation.Forbidden();
        return account;
    }

    private Task<string?> TeacherNumberAsync(int id) =>
        db.TeacherProfiles.AsNoTracking().Where(t => t.TeacherId == id).Select(t => (string?)t.TeacherNumber).SingleOrDefaultAsync();

    private static PersonAccountDto ToDto(Account a, string? number) =>
        new(a.Id, a.Name, a.Username, a.Email, a.Role, a.IsActive, a.EmailVerifiedAt, number);

    private static UserProfileDto ToProfile(Account a, string? number) =>
        new(a.Id, a.Name, a.Username, a.Email, a.EmailVerifiedAt, a.Phone, a.PhoneVerifiedAt, number);

    private static void CheckRole(string role)
    {
        if (role is not (Roles.Teacher or Roles.Academic)) throw RuleViolation.Invalid("请选择授课教师或教务角色。");
    }

    private static string? TeacherNumber(string role, string? number)
    {
        if (role != Roles.Teacher) return null;
        if (string.IsNullOrWhiteSpace(number)) throw RuleViolation.Invalid("请填写教师编号。");
        return number.Trim().ToUpperInvariant();
    }

    private static string NormalizeUsername(string value) => value.Trim().ToLowerInvariant();
    private static string NormalizeEmail(string value) => value.Trim().ToLowerInvariant();

    private static string NormalizePhone(string input)
    {
        var value = input.Trim();
        if (Regex.IsMatch(value, @"^1[0-9]{10}$")) return "+86" + value;
        if (Regex.IsMatch(value, @"^\+[1-9][0-9]{7,14}$")) return value;
        throw RuleViolation.Invalid("请输入 11 位中国大陆手机号，或以 + 开头的国际手机号。");
    }
}
