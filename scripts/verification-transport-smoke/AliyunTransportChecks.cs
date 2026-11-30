using System.Net;
using System.Text;
using System.Text.Json;
using LessonRelay.Api;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

internal static class AliyunTransportChecks
{
    public static async Task RunAsync()
    {
        // Fixed vector from Alibaba Cloud's OpenAPI V3 signing documentation.
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = "ecs.cn-shanghai.aliyuncs.com",
            ["x-acs-action"] = "RunInstances",
            ["x-acs-content-sha256"] = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            ["x-acs-date"] = "2023-10-26T10:22:32Z",
            ["x-acs-signature-nonce"] = "3156853299f313e23d1673dc12e1703d",
            ["x-acs-version"] = "2014-05-26"
        };
        var reference = AliyunSmsSender.Authorize("YourAccessKeyId", "YourAccessKeySecret",
            "ImageId=win2019_1809_x64_dtc_zh-cn_40G_alibase_20230811.vhd&RegionId=cn-shanghai", headers);
        Check(reference.EndsWith(",Signature=06563a9e1b43f5dfe96b81484da74bceab24a1d853912eee15083a6f0f3283c0", StringComparison.Ordinal),
            "阿里云 ACS3 签名与官方固定样例不一致。");

        const string phone = "+8613800138000";
        const string code = "042913";
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ALIBABA_CLOUD_ACCESS_KEY_ID"] = "fixture-id",
            ["ALIBABA_CLOUD_ACCESS_KEY_SECRET"] = "fixture-secret",
            ["ContactVerification:Aliyun:SignName"] = "合成测试",
            ["ContactVerification:Aliyun:TemplateCode"] = "100001"
        }).Build();
        var handler = new AliyunFixtureHandler();
        using var http = new HttpClient(handler);
        var sender = new AliyunSmsSender(http, settings, new FixtureClock(), NullLogger<AliyunSmsSender>.Instance);
        var result = await sender.SendAsync(phone, code, ContactKind.Phone, default);
        Check(result is null && handler.Scheme is null, "阿里云真实渠道不得回显验证码，默认方案应由平台选择。");
        var nonce = handler.Nonce;
        settings["ContactVerification:Aliyun:SchemeName"] = "验收方案";
        result = await sender.SendAsync(phone, code, ContactKind.SmsLogin, default);
        Check(result is null && handler.Calls == 2 && handler.Nonce != nonce && handler.Scheme == "验收方案",
            "登录请求未使用新 nonce 或未使用已配置方案。");

        foreach (var response in new[]
        {
            """{"Code":"TemplateNotExist","Success":false}""", """{"Code":"OK","Success":false}""",
            """{"Code":"OK"}""", "null", "not-json"
        })
        {
            handler.Response = response;
            await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.Phone, default));
        }
        handler.Status = HttpStatusCode.Forbidden;
        handler.Response = """{"Code":"Forbidden.RAM","Success":false}""";
        await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.SmsLogin, default), "Forbidden.RAM", "RAM 发送权限");
        handler.Status = HttpStatusCode.BadRequest;
        handler.Response = """{"Code":"FUNCTION_NOT_OPENED","Success":false}""";
        await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.Phone, default), "FUNCTION_NOT_OPENED", "开通短信认证");

        var calls = handler.Calls;
        await ExpectUnavailable(() => sender.SendAsync("+15555550100", code, ContactKind.Phone, default));
        settings["ALIBABA_CLOUD_ACCESS_KEY_SECRET"] = null;
        await ExpectUnavailable(() => sender.SendAsync(phone, code, ContactKind.SmsLogin, default));
        Check(handler.Calls == calls, "不支持的号码或缺少凭据时仍尝试调用网络。");
        Console.WriteLine("阿里云 PNVS 通过官方签名样例、短信参数、两个用途、受理、拒绝和缺配置检查。");
    }

    private static async Task ExpectUnavailable(Func<Task> operation, params string[] expectedMessageParts)
    {
        try { await operation(); }
        catch (RuleViolation error) when (error.Status == 503)
        {
            Check(expectedMessageParts.All(part => error.Message.Contains(part, StringComparison.Ordinal)), "发送失败提示缺少阿里云错误码或操作指引。");
            return;
        }
        throw new InvalidOperationException("阿里云短信发送失败应返回可重试的 503。");
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    private sealed class AliyunFixtureHandler : HttpMessageHandler
    {
        public string Response { get; set; } = """{"Code":"OK","Success":true,"Model":{"VerifyCode":"042913"}}""";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string? Nonce { get; private set; }
        public string? Scheme { get; private set; }
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var uri = request.RequestUri!;
            var query = QueryHelpers.ParseQuery(uri.Query);
            Scheme = query.TryGetValue("SchemeName", out var scheme) ? scheme.ToString() : null;
            Nonce = request.Headers.GetValues("x-acs-signature-nonce").Single();
            using var parameters = JsonDocument.Parse(query["TemplateParam"].ToString());
            Check(request.Method == HttpMethod.Post && uri.Scheme == "https" && uri.Host == "dypnsapi.aliyuncs.com" &&
                request.Headers.GetValues("x-acs-action").Single() == "SendSmsVerifyCode" &&
                request.Headers.GetValues("x-acs-version").Single() == "2017-05-25" && request.Content is null,
                "阿里云 HTTPS 地址、版本或请求方式不正确。");
            Check(query["PhoneNumber"] == "13800138000" && query["CountryCode"] == "86" &&
                query["SignName"] == "合成测试" && query["TemplateCode"] == "100001" &&
                query["CodeLength"] == "6" && query["ValidTime"] == "300" && query["ReturnVerifyCode"] == "false" &&
                parameters.RootElement.GetProperty("code").GetString() == "042913" &&
                parameters.RootElement.GetProperty("min").GetString() == "5", "阿里云请求模板参数不正确。");
            var signature = request.Headers.GetValues("Authorization").Single();
            Check(signature.StartsWith("ACS3-HMAC-SHA256 Credential=fixture-id,", StringComparison.Ordinal) &&
                !signature.Contains("fixture-secret", StringComparison.Ordinal) && !uri.Query.Contains("fixture-id", StringComparison.Ordinal),
                "阿里云凭据没有按签名协议封装。");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Response, Encoding.UTF8, "application/json") });
        }
    }
}
