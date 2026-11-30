using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LessonRelay.Api;

[ApiController]
[Route("api/people")]
[Authorize(Roles = Roles.SystemAdministrator)]
public sealed class PeopleController(PeopleService service) : ControllerBase
{
    [HttpGet]
    public Task<List<PersonAccountDto>> List(string? role, string? search, string? status) =>
        service.ListAsync(role, search, status);

    [HttpGet("{id:int}")]
    public Task<PersonAccountDto> Get(int id) => service.GetAsync(id);

    [HttpPost]
    public async Task<ActionResult<PersonAccountChangeDto>> Create(PersonAccountRequest request, CancellationToken ct)
    {
        var result = await service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = result.Account.UserId }, result);
    }

    [HttpPut("{id:int}")]
    public Task<PersonAccountChangeDto> Update(int id, PersonAccountRequest request, CancellationToken ct) => service.UpdateAsync(id, request, ct);

    [HttpGet("{id:int}/future-lessons")]
    public Task<List<RelatedLessonDto>> Future(int id) => service.FutureLessonsAsync(id);

    [HttpPost("{id:int}/deactivate")]
    public Task<PersonAccountDto> Deactivate(int id) => service.SetActiveAsync(id, false);

    [HttpPost("{id:int}/restore")]
    public Task<PersonAccountDto> Restore(int id) => service.SetActiveAsync(id, true);

    [HttpPost("{id:int}/email/resend")]
    public Task<VerificationDeliveryDto> Resend(int id, CancellationToken ct) => service.ResendEmailAsync(id, ct);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await service.DeleteAsync(id);
        return NoContent();
    }
}

[ApiController]
[Route("api/me")]
[Authorize(Roles = Roles.Teacher)]
public sealed class PeopleProfileController(PeopleService service) : ControllerBase
{
    private int UserId => int.Parse(User.FindFirst(JwtRegisteredClaimNames.Sub)!.Value, CultureInfo.InvariantCulture);

    [HttpGet]
    public Task<UserProfileDto> Profile() => service.ProfileAsync(UserId);

    [HttpPost("phone/send")]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("sms-login")]
    public Task<VerificationDeliveryDto> SendPhone(SendPhoneCodeRequest request, CancellationToken ct) => service.SendPhoneAsync(UserId, request, ct);

    [HttpPost("phone/verify")]
    public Task<UserProfileDto> VerifyPhone(VerifyPhoneRequest request) => service.VerifyPhoneAsync(UserId, request);
}
