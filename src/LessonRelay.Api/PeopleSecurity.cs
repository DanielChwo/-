using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public static class PeopleSecurity
{
    public const string TokenVersionClaim = "auth_version";

    public static async Task ValidateTokenAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (!int.TryParse(principal?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            !int.TryParse(principal?.FindFirst(TokenVersionClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
            principal?.FindFirst("role")?.Value is not string role)
        {
            context.Fail("账号会话无效。");
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<LessonDb>();
        var valid = await db.Accounts.AsNoTracking().AnyAsync(a =>
            a.Id == id && a.AuthVersion == version && a.Role == role && a.IsActive && a.EmailVerifiedAt != null,
            context.HttpContext.RequestAborted);
        if (!valid) context.Fail("账号状态已变化，请重新登录。");
    }
}
