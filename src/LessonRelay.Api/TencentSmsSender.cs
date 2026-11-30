using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LessonRelay.Api;

internal sealed class TencentSmsSender(HttpClient client, IConfiguration settings, TimeProvider clock,
    ILogger<TencentSmsSender> logger) : ISmsSender
{
    private const string Host = "sms.tencentcloudapi.com";
    private const string ContentType = "application/json; charset=utf-8";
    private const string SignedHeaders = "content-type;host;x-tc-action";
    private static readonly JsonSerializerOptions RequestJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task<string?> SendAsync(string phone, string code, ContactKind purpose, CancellationToken cancellationToken)
    {
        var sms = settings.GetSection("ContactVerification:Tencent");
        var secretId = sms["SecretId"];
        var secretKey = sms["SecretKey"];
        var appId = sms["AppId"];
        var signName = sms["SignName"];
        var templateId = (purpose == ContactKind.SmsLogin ? sms["LoginTemplateId"] : sms["BindTemplateId"]) ?? sms["TemplateId"];
        if (string.IsNullOrWhiteSpace(secretId) || string.IsNullOrWhiteSpace(secretKey) ||
            string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(signName) || string.IsNullOrWhiteSpace(templateId))
        {
            logger.LogWarning("Tencent SMS verification configuration is missing.");
            throw new RuleViolation(503, "短信服务尚未配置，请联系管理员或使用账号密码登录。");
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            PhoneNumberSet = new[] { phone },
            SmsSdkAppId = appId,
            SignName = signName,
            TemplateId = templateId,
            TemplateParamSet = new[] { code }
        }, RequestJson);
        var time = clock.GetUtcNow();
        var timestamp = time.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var date = time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var scope = $"{date}/sms/tc3_request";
        var canonical = $"POST\n/\n\ncontent-type:{ContentType}\nhost:{Host}\nx-tc-action:sendsms\n\n{SignedHeaders}\n{Sha256(body)}";
        var stringToSign = $"TC3-HMAC-SHA256\n{timestamp}\n{scope}\n{Sha256(Encoding.UTF8.GetBytes(canonical))}";
        var dateKey = Sign(Encoding.UTF8.GetBytes("TC3" + secretKey), date);
        var serviceKey = Sign(dateKey, "sms");
        var signingKey = Sign(serviceKey, "tc3_request");
        var signature = Convert.ToHexStringLower(Sign(signingKey, stringToSign));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{Host}/") { Content = new ByteArrayContent(body) };
        request.Headers.Host = Host;
        request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(ContentType);
        request.Headers.Add("X-TC-Action", "SendSms");
        request.Headers.Add("X-TC-Version", "2021-01-11");
        request.Headers.TryAddWithoutValidation("X-TC-Region", sms["Region"] ?? "ap-guangzhou");
        request.Headers.Add("X-TC-Timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("Authorization",
            $"TC3-HMAC-SHA256 Credential={secretId}/{scope}, SignedHeaders={SignedHeaders}, Signature={signature}");

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            var providerCode = json is null ? "EmptyResponse" : ProviderCode(json.RootElement);
            if (providerCode == "Ok") return null;
            logger.LogWarning("Tencent SMS did not accept the verification request ({ProviderCode}).", providerCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            logger.LogWarning("Tencent SMS verification request failed ({FailureType}).", ex.GetType().Name);
        }
        throw new RuleViolation(503, "短信验证码未能发送，请稍后重试或使用账号密码。");
    }

    private static string ProviderCode(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("Response", out var response) ||
            response.ValueKind != JsonValueKind.Object)
            return "UnexpectedResponse";
        if (response.TryGetProperty("Error", out var error))
            return "ApiError." + ReadCode(error);
        if (response.TryGetProperty("SendStatusSet", out var statuses) && statuses.ValueKind == JsonValueKind.Array &&
            statuses.GetArrayLength() == 1)
            return ReadCode(statuses[0]);
        return "MissingSendStatus";

        static string ReadCode(JsonElement status)
        {
            if (status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("Code", out var value) ||
                value.ValueKind != JsonValueKind.String)
                return "MissingCode";
            var code = value.GetString();
            return code is { Length: > 0 and <= 80 } && char.IsAsciiLetter(code[0]) &&
                code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-')
                ? code : "UnexpectedCode";
        }
    }

    private static string Sha256(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static byte[] Sign(byte[] key, string value) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value));
}
