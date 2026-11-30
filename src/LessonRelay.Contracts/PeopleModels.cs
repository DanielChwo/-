using System.ComponentModel.DataAnnotations;

namespace LessonRelay.Contracts;

public sealed record PersonAccountDto(int UserId, string Name, string Username, string? Email, string Role,
    bool IsActive, DateTime? EmailVerifiedAt, string? TeacherNumber)
{
    public string RoleText => Role == Roles.Teacher ? "授课教师" : "教务";
    public string AccountStatus => !IsActive ? "已停用" : EmailVerifiedAt.HasValue ? "已启用" : "待验证";
}

public sealed record PersonAccountRequest(
    [Required, MaxLength(80)] string Name,
    [Required, RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9._-]{2,63}$")] string Username,
    [Required, EmailAddress, MaxLength(254)] string Email,
    [Required, MaxLength(32)] string Role,
    [MaxLength(40)] string? TeacherNumber,
    [StringLength(128, MinimumLength = 8)] string? Password);

public sealed record PersonAccountChangeDto(PersonAccountDto Account, VerificationDeliveryDto? Delivery, string? DeliveryError = null);
public sealed record VerificationDeliveryDto(string Channel, string Target, DateTime SentAt,
    DateTime ExpiresAt, DateTime ResendAt, string? DemoCode);

public sealed record VerifyEmailRequest(
    [Required, MaxLength(64)] string Username,
    [Required, MaxLength(128)] string Password,
    [Required, RegularExpression(@"^[0-9]{6}$")] string Code);

public sealed record UserProfileDto(int UserId, string Name, string Username, string? Email, DateTime? EmailVerifiedAt,
    string? Phone, DateTime? PhoneVerifiedAt, string? TeacherNumber);

public sealed record SendPhoneCodeRequest([Required, MaxLength(16)] string Phone);
public sealed record VerifyPhoneRequest([Required, RegularExpression(@"^[0-9]{6}$")] string Code);
