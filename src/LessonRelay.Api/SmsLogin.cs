using LessonRelay.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public interface ISmsSender
{
    Task<string?> SendAsync(string phone, string code, ContactKind purpose, CancellationToken cancellationToken);
}

public sealed class DemoSmsSender(IConfiguration settings) : ISmsSender
{
    public Task<string?> SendAsync(string phone, string code, ContactKind purpose, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mode = settings["LessonRelay:SmsMode"] ?? "Demo";
        if (mode.Equals("Demo", StringComparison.OrdinalIgnoreCase) &&
            settings.GetValue("ContactVerification:ShowDemoCode", true))
            return Task.FromResult<string?>(code);
        throw new RuleViolation(503, "短信服务当前不可用，请使用原有账号密码登录。");
    }
}

[ApiController]
[Route("api/auth/sms")]
[EnableRateLimiting("sms-login")]
public sealed class SmsLoginController(PeopleService people, TokenIssuer issuer) : ControllerBase
{
    [HttpPost("send")]
    public Task<VerificationDeliveryDto> Send(SendPhoneCodeRequest request, CancellationToken ct) =>
        people.SendLoginCodeAsync(request.Phone, ct);

    [HttpPost("login")]
    public async Task<LoginResponse> Login(SmsLoginRequest request)
    {
        var account = await people.VerifySmsLoginAsync(request);
        return new LoginResponse(issuer.Issue(account), account.Id, account.Name, account.Role);
    }
}

public sealed partial class PeopleService
{
    public Task<VerificationDeliveryDto> SendLoginCodeAsync(string number, CancellationToken ct) => IssueCodeAsync(async () =>
    {
        var phone = NormalizePhone(number);
        var account = await RequireSmsAccountAsync(phone);
        return await PrepareCodeAsync(account.Id, ContactKind.SmsLogin, phone, issuedAuthVersion: account.AuthVersion);
    }, ct);

    public async Task<Account> VerifySmsLoginAsync(SmsLoginRequest request)
    {
        var transition = await lessons.WriteAsync(async () =>
        {
            var phone = NormalizePhone(request.Phone);
            var account = await RequireSmsAccountAsync(phone);
            var challenge = await db.ContactChallenges.FindAsync(account.Id, ContactKind.SmsLogin);
            var result = challenge?.IssuedAuthVersion == account.AuthVersion
                ? CheckCode(challenge, request.Code, phone) : VerificationCheck.Missing;
            if (result == VerificationCheck.Accepted) challenge!.IsUsed = true;
            return (Result: result, Account: account);
        });
        RequireAccepted(transition.Result);
        return transition.Account;
    }

    private async Task<Account> RequireSmsAccountAsync(string phone)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Phone == phone && a.PhoneVerifiedAt != null &&
            a.EmailVerifiedAt != null && a.IsActive);
        return account ?? throw new RuleViolation(403, "该手机号无法用于登录，请核对绑定状态或使用账号密码。");
    }
}
