using System.IdentityModel.Tokens.Jwt;
using System.ComponentModel.DataAnnotations;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(PeopleService people, TokenIssuer tokens) : ControllerBase
{
    [HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request)
    {
        var account = await people.AuthenticateAsync(request.Username, request.Password);
        if (account is null)
            return Unauthorized(new ProblemDetails { Status = 401, Title = "账号或密码错误。" });
        if (!account.IsActive)
            throw new RuleViolation(403, "账号已停用，请联系管理员。");
        if (!account.EmailVerifiedAt.HasValue)
            throw new RuleViolation(403, "请先验证账号邮箱，再登录。");
        return new LoginResponse(tokens.Issue(account), account.Id, account.Name, account.Role);
    }

    [HttpPost("email/send")]
    [EnableRateLimiting("email-verification-send")]
    public Task<VerificationDeliveryDto> SendEmail(LoginRequest request, CancellationToken ct) =>
        people.SendEmailCodeAsync(request, ct);

    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest request)
    {
        await people.VerifyEmailAsync(request);
        return NoContent();
    }
}

[ApiController]
[Authorize(Roles = Roles.Academic + "," + Roles.Teacher)]
public abstract class RelayController : ControllerBase
{
    protected Actor CurrentActor => new(int.Parse(User.FindFirst(JwtRegisteredClaimNames.Sub)!.Value), User.IsInRole(Roles.Teacher));
}

[Route("api/lessons")]
public sealed class LessonsController(LessonService service) : RelayController
{
    [HttpGet]
    public Task<List<LessonDto>> List([FromQuery] ScheduleSearch filters) => service.ListAsync(CurrentActor, filters);

    [HttpGet("{id:int}")]
    public Task<LessonDetailDto> Get(int id) => service.DetailAsync(id, CurrentActor);

    [HttpPost]
    [Authorize(Roles = Roles.Administrator)]
    public async Task<ActionResult<LessonDto>> Create(CreateLessonRequest request)
    {
        var lesson = await service.CreateAsync(request, CurrentActor);
        return CreatedAtAction(nameof(Get), new { id = lesson.LessonId }, lesson);
    }

    [HttpDelete("{id:int}")]
    [Authorize(Roles = Roles.Academic)]
    public async Task<IActionResult> Delete(int id, [FromQuery, Range(1, int.MaxValue)] int scheduleVersion)
    {
        await service.DeleteAsync(id, new VersionRequest(scheduleVersion));
        return NoContent();
    }

    [HttpPost("{id:int}/leaves")]
    [Authorize(Roles = Roles.Academic)]
    public async Task<IActionResult> RecordLeave(int id, LeaveRequest request)
    {
        await service.RecordLeaveAsync(id, CurrentActor, request);
        return NoContent();
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.Administrator)]
    public async Task<IActionResult> Edit(int id, EditLessonRequest request)
    {
        await service.EditAsync(id, request);
        return NoContent();
    }

    [HttpPost("{id:int}/cancel")]
    [Authorize(Roles = Roles.Administrator)]
    public async Task<IActionResult> Cancel(int id, VersionRequest request)
    {
        await service.CancelAsync(id, CurrentActor, request);
        return NoContent();
    }

    [HttpPost("{id:int}/confirm")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Confirm(int id, VersionRequest request)
    {
        await service.ConfirmAsync(id, CurrentActor, request);
        return NoContent();
    }

    [HttpPost("{id:int}/reschedules")]
    [Authorize(Roles = Roles.Administrator)]
    public async Task<IActionResult> Propose(int id, RescheduleRequest request)
    {
        var proposed = await service.ProposeAsync(id, CurrentActor, request);
        return StatusCode(201, new { proposed.Id, proposed.LessonId, proposed.Status });
    }

    [HttpPost("{id:int}/attendance")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Attendance(int id, AttendanceRequest request)
    {
        await service.RecordAttendanceAsync(id, CurrentActor, request);
        return NoContent();
    }

    [HttpGet("{id:int}/feedback")]
    public async Task<FeedbackDto> GetFeedback(int id) =>
        (await service.DetailAsync(id, CurrentActor)).Feedback ?? throw RuleViolation.Missing("反馈");

    [HttpPost("{id:int}/feedback")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> CreateFeedback(int id, FeedbackRequest request)
    {
        await service.SaveFeedbackAsync(id, CurrentActor, request, true);
        return CreatedAtAction(nameof(GetFeedback), new { id }, await GetFeedback(id));
    }

    [HttpPut("{id:int}/feedback")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> UpdateFeedback(int id, FeedbackRequest request)
    {
        await service.SaveFeedbackAsync(id, CurrentActor, request, false);
        return NoContent();
    }

    [HttpPost("{id:int}/feedback/submit")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> SubmitFeedback(int id)
    {
        await service.SubmitFeedbackAsync(id, CurrentActor);
        return NoContent();
    }

    [HttpDelete("{id:int}/feedback")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> DeleteFeedback(int id)
    {
        await service.DeleteFeedbackAsync(id, CurrentActor);
        return NoContent();
    }
}

[Route("api/reschedules")]
public sealed class ReschedulesController(LessonService service) : RelayController
{
    [HttpPost("{id:int}/withdraw")]
    [Authorize(Roles = Roles.Academic)]
    public async Task<IActionResult> Withdraw(int id)
    {
        await service.WithdrawAsync(id, CurrentActor);
        return NoContent();
    }

    [HttpPost("{id:int}/read")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Read(int id)
    {
        await service.MarkChangeReadAsync(id, CurrentActor);
        return NoContent();
    }

    [HttpPost("{id:int}/approve")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Approve(int id)
    {
        await service.HandleAsync(id, CurrentActor, true);
        return NoContent();
    }

    [HttpPost("{id:int}/reject")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Reject(int id)
    {
        await service.HandleAsync(id, CurrentActor, false);
        return NoContent();
    }
}

[Route("api/monthly-reports")]
public sealed class MonthlyReportsController(MonthlyReportQuery query) : RelayController
{
    [HttpGet]
    public Task<MonthlyReportDto> Get(string month, int? teacherId, [FromQuery] MonthlyReportFilter filter) =>
        query.RunAsync(month, teacherId, CurrentActor, filter);

    [HttpGet("export")]
    public async Task<IActionResult> Export(string month, int? teacherId, [FromQuery] MonthlyReportFilter filter)
    {
        var report = await query.RunAsync(month, teacherId, CurrentActor, filter);
        return File(MonthlyWorkbookWriter.Create(report),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"课有回响-{report.Month}-月报.xlsx");
    }
}
