using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using LessonRelay.Api;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);
var connectionString = builder.Configuration.GetConnectionString("LessonRelay")
    ?? throw new InvalidOperationException("请设置 ConnectionStrings__LessonRelay，详见 README。");
var signing = new TokenIssuer(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)));
builder.Services.AddSingleton(signing);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SchoolClock>();
builder.Services.AddScoped<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.AddDbContext<LessonDb>(options => options.UseMySql(connectionString,
    new MySqlServerVersion(Version.Parse(builder.Configuration["Database:ServerVersion"] ?? "8.4.0"))));
builder.Services.AddScoped<LessonService>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<PeopleService>();
builder.Services.AddSingleton<DemoEmailCodeSender>();
builder.Services.AddSingleton<SmtpEmailCodeSender>();
builder.Services.AddSingleton<DemoSmsSender>();
builder.Services.AddHttpClient<TencentSmsSender>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.MaxResponseContentBufferSize = 65536;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
  .RedactLoggedHeaders(_ => true);
builder.Services.AddHttpClient<AliyunSmsSender>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.MaxResponseContentBufferSize = 65536;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
  // The PNVS API carries the phone number and template variables in the HTTPS query.
  .RemoveAllLoggers();
builder.Services.AddScoped<IEmailCodeSender>(services =>
    string.Equals(builder.Configuration["ContactVerification:EmailMode"], "Smtp", StringComparison.OrdinalIgnoreCase)
        ? services.GetRequiredService<SmtpEmailCodeSender>() : services.GetRequiredService<DemoEmailCodeSender>());
builder.Services.AddScoped<ISmsSender>(services => builder.Configuration["LessonRelay:SmsMode"]?.ToUpperInvariant() switch
{
    "TENCENT" => services.GetRequiredService<TencentSmsSender>(),
    "ALIYUN" => services.GetRequiredService<AliyunSmsSender>(),
    _ => services.GetRequiredService<DemoSmsSender>()
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("sms-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("email-verification-send", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddScoped<MonthlyReportQuery>();
builder.Services.AddSingleton<MediaValidator>();
builder.Services.AddScoped<MediaService>();
builder.Services.AddScoped<SchedulingRequestService>();
builder.Services.AddScoped<SchedulingEngine>();
builder.Services.AddScoped<DraftService>();
builder.Services.AddScoped<ExcelDemandImport>();
builder.Services.AddScoped<AiDraftService>();
builder.Services.AddControllers(options => options.Filters.Add<ApiErrorFilter>());
builder.Services.AddProblemDetails();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.Events = new JwtBearerEvents { OnTokenValidated = PeopleSecurity.ValidateTokenAsync };
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = TokenIssuer.ServiceName,
        ValidAudience = TokenIssuer.ServiceName,
        IssuerSigningKey = signing.Key,
        ValidateIssuerSigningKey = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        RoleClaimType = "role"
    };
});
builder.Services.AddAuthorization();

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var services = scope.ServiceProvider;
    await DemoData.InitializeAsync(services.GetRequiredService<LessonDb>(),
        services.GetRequiredService<IPasswordHasher<Account>>(), services.GetRequiredService<SchoolClock>(), builder.Configuration);
}

app.UseExceptionHandler();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (LessonDb db, CancellationToken ct) => await db.Database.CanConnectAsync(ct)
    ? Results.Ok(new { status = "ready" })
    : Results.Json(new { status = "unavailable" }, statusCode: 503)).AllowAnonymous();
app.MapControllers();
await app.RunAsync();

namespace LessonRelay.Api
{
    public sealed class TokenIssuer(SymmetricSecurityKey key)
    {
        public const string ServiceName = "LessonRelay";
        public SymmetricSecurityKey Key { get; } = key;

        public string Issue(Account account)
        {
            var now = DateTime.UtcNow;
            var token = new JwtSecurityToken(ServiceName, ServiceName,
                [new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()), new Claim("role", account.Role),
                 new Claim("auth_version", account.AuthVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))],
                now, now.AddHours(8), new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}
