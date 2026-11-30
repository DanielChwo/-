using System.Net;
using System.Text;
using System.Text.Json;
using LessonRelay.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["ContactVerification:Tencent:SecretId"] = "fixture-id",
    ["ContactVerification:Tencent:SecretKey"] = "fixture-key",
    ["ContactVerification:Tencent:AppId"] = "1400000999",
    ["ContactVerification:Tencent:SignName"] = "LessonRelay",
    ["ContactVerification:Tencent:TemplateId"] = "98765",
    ["ContactVerification:Tencent:LoginTemplateId"] = "76543"
}).Build();
var handler = new FixtureHandler();
using var http = new HttpClient(handler);
var sender = new TencentSmsSender(http, settings, new FixtureClock(), NullLogger<TencentSmsSender>.Instance);

const string phone = "+8613800138000";
const string code = "042913";
var result = await sender.SendAsync(phone, code, ContactKind.Phone, default);
Check(result is null, "真实渠道不得回显验证码。");
Check(handler.Signature == "TC3-HMAC-SHA256 Credential=fixture-id/2025-10-09/sms/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature=df9331422ce36143d0e6112906469e42ffdfd84fe1c945b88c134971d7c7811d",
    "短信 TC3 签名与 Web4 合成样例不一致。");
Check(handler.Template == "98765" && handler.Phone == phone && handler.Code == code,
    "发送请求的手机号、绑定模板或验证码不正确。");
Check(handler.Endpoint == "https://sms.tencentcloudapi.com/" && handler.Action == "SendSms" && handler.Version == "2021-01-11",
    "腾讯云 HTTPS 接口或版本不正确。");

await sender.SendAsync(phone, code, ContactKind.SmsLogin, default);
Check(handler.Template == "76543", "登录没有使用专用模板。");

foreach (var payload in new[]
{
    """{"Response":{"Error":{"Code":"FailedOperation"}}}""",
    """{"Response":{"SendStatusSet":[{"Code":"TemplateIncorrectOrUnapproved"}]}}""",
    """{"Response":{"SendStatusSet":[]}}""",
    """{"Response":{"SendStatusSet":[{"Code":"Ok"},{"Code":"Ok"}]}}""",
    """{"Response":null}""",
    "not-json"
})
{
    handler.Response = payload;
    await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.Phone, default));
}
handler.Status = HttpStatusCode.TooManyRequests;
await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.Phone, default));

settings["ContactVerification:Tencent:SecretKey"] = null;
var calls = handler.Calls;
await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.Phone, default));
Check(handler.Calls == calls, "缺少腾讯云凭据时仍尝试调用网络。");

Console.WriteLine("腾讯云短信通过签名对照、两个用途模板、受理、拒绝、限流和缺配置检查。");
await AliyunTransportChecks.RunAsync();

static async Task ExpectUnavailable(Func<Task> operation)
{
    try { await operation(); }
    catch (RuleViolation error) when (error.Status == 503) { return; }
    throw new InvalidOperationException("发送失败必须映射为可重试的服务错误。");
}

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}

sealed class FixtureClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeSeconds(1760000000);
}

sealed class FixtureHandler : HttpMessageHandler
{
    public string Response { get; set; } = """{"Response":{"SendStatusSet":[{"Code":"Ok"}]}}""";
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public string? Endpoint { get; private set; }
    public string? Signature { get; private set; }
    public string? Template { get; private set; }
    public string? Phone { get; private set; }
    public string? Code { get; private set; }
    public string? Action { get; private set; }
    public string? Version { get; private set; }
    public int Calls { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        Endpoint = request.RequestUri?.AbsoluteUri;
        Signature = request.Headers.GetValues("Authorization").Single();
        Action = request.Headers.GetValues("X-TC-Action").Single();
        Version = request.Headers.GetValues("X-TC-Version").Single();
        using var body = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
        Template = body.RootElement.GetProperty("TemplateId").GetString();
        Phone = body.RootElement.GetProperty("PhoneNumberSet")[0].GetString();
        Code = body.RootElement.GetProperty("TemplateParamSet")[0].GetString();
        return new HttpResponseMessage(Status) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
    }
}
