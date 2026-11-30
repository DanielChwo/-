using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LessonRelay.Api;

internal sealed class AliyunSmsSender(HttpClient client, IConfiguration settings, TimeProvider clock,
    ILogger<AliyunSmsSender> logger) : ISmsSender
{
    private const string Host = "dypnsapi.aliyuncs.com";
    private const string SignatureAlgorithm = "ACS3-HMAC-SHA256";
    private static readonly string EmptyBodyHash = Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>()));

    public async Task<string?> SendAsync(string phone, string code, ContactKind purpose, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var accessKeyId = settings["ALIBABA_CLOUD_ACCESS_KEY_ID"]?.Trim();
        var accessKeySecret = settings["ALIBABA_CLOUD_ACCESS_KEY_SECRET"]?.Trim();
        var sms = settings.GetSection("ContactVerification:Aliyun");
        var signName = sms["SignName"]?.Trim();
        var templateCode = sms["TemplateCode"]?.Trim();
        if (string.IsNullOrEmpty(accessKeyId) || string.IsNullOrEmpty(accessKeySecret) ||
            string.IsNullOrEmpty(signName) || string.IsNullOrEmpty(templateCode))
        {
            logger.LogWarning("Aliyun PNVS verification configuration is missing.");
            throw new RuleViolation(503, "阿里云短信服务尚未配置，请联系管理员或使用账号密码登录。");
        }
        if (phone.Length != 14 || !phone.StartsWith("+861", StringComparison.Ordinal) || !phone[3..].All(char.IsAsciiDigit))
            throw new RuleViolation(503, "当前阿里云短信服务仅支持中国大陆手机号。");

        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["CodeLength"] = "6",
            ["CountryCode"] = "86",
            ["PhoneNumber"] = phone[3..],
            ["ReturnVerifyCode"] = "false",
            ["SignName"] = signName,
            ["TemplateCode"] = templateCode,
            ["TemplateParam"] = JsonSerializer.Serialize(new { code, min = "5" }),
            ["ValidTime"] = "300"
        };
        if (sms["SchemeName"]?.Trim() is { Length: > 0 } schemeName)
            parameters["SchemeName"] = schemeName;
        var query = string.Join('&', parameters.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = Host,
            ["x-acs-action"] = "SendSmsVerifyCode",
            ["x-acs-content-sha256"] = EmptyBodyHash,
            ["x-acs-date"] = clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["x-acs-signature-nonce"] = Guid.NewGuid().ToString("N"),
            ["x-acs-version"] = "2017-05-25"
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{Host}/?{query}");
        foreach (var header in headers)
            request.Headers.Add(header.Key, header.Value);
        request.Headers.Add("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("Authorization", Authorize(accessKeyId, accessKeySecret, query, headers));

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
            var providerCode = ReadProviderCode(body?.RootElement);
            if (response.IsSuccessStatusCode && providerCode == "OK" &&
                body!.RootElement.TryGetProperty("Success", out var success) && success.ValueKind == JsonValueKind.True)
                return null;
            logger.LogWarning("Aliyun PNVS did not accept the verification request ({Status}, {ProviderCode}).",
                (int)response.StatusCode, providerCode);
            var reason = providerCode switch
            {
                "FUNCTION_NOT_OPENED" => "请在阿里云号码认证服务开通短信认证。",
                "INVALID_PARAMETERS" => "请核对控制台的可用签名、模板编号及模板变量。",
                "MOBILE_NUMBER_ILLEGAL" => "请核对接收短信的 11 位手机号。",
                "BUSINESS_LIMIT_CONTROL" => "该手机号已达到阿里云当天发送上限。",
                "FREQUENCY_FAIL" => "阿里云限制了发送频率，请稍后重试。",
                _ when (int)response.StatusCode is 401 or 403 => "请核对服务端 AccessKey 和 RAM 发送权限。",
                _ => "请核对阿里云短信认证配置。"
            };
            if (providerCode is "OK" or "MissingCode" or "UnexpectedCode")
                throw new RuleViolation(503, $"阿里云短信返回异常（HTTP {(int)response.StatusCode}）。{reason}");
            throw new RuleViolation(503, $"阿里云未受理短信（{providerCode}）。{reason}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            logger.LogWarning("Aliyun PNVS verification request failed ({FailureType}).", ex.GetType().Name);
            throw new RuleViolation(503, "无法确认阿里云已受理短信。请检查 API 主机的网络，稍后重试。");
        }
    }

    // ACS3 signs the sorted RPC query and the hash of the empty request body.
    internal static string Authorize(string id, string secret, string query, SortedDictionary<string, string> headers)
    {
        var canonicalHeaders = string.Concat(headers.Select(header => $"{header.Key}:{header.Value}\n"));
        var signedHeaders = string.Join(';', headers.Keys);
        var canonical = $"POST\n/\n{query}\n{canonicalHeaders}\n{signedHeaders}\n{EmptyBodyHash}";
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{SignatureAlgorithm}\n{digest}")));
        return $"{SignatureAlgorithm} Credential={id},SignedHeaders={signedHeaders},Signature={signature}";
    }

    private static string ReadProviderCode(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } body || !body.TryGetProperty("Code", out var field) ||
            field.ValueKind != JsonValueKind.String)
            return "MissingCode";
        var code = field.GetString();
        return code is { Length: > 0 and <= 80 } && char.IsAsciiLetter(code[0]) &&
            code.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-') ? code : "UnexpectedCode";
    }
}
