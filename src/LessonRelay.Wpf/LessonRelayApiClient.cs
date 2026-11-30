using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed class ApiFailure(HttpStatusCode status, string message, IReadOnlyList<DraftIssueDto>? draftIssues = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public IReadOnlyList<DraftIssueDto>? DraftIssues { get; } = draftIssues;
}

internal sealed partial class LessonRelayApiClient : IDisposable
{
    private readonly HttpClient client = new()
    {
        BaseAddress = App.ServiceAddress,
        Timeout = TimeSpan.FromSeconds(20)
    };

    public async Task<LoginResponse> SignInAsync(string username, string password)
    {
        var account = await SendAsync<LoginResponse>(HttpMethod.Post, "api/auth/login", new LoginRequest(username, password));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        return account;
    }

    public void SignOut() => client.DefaultRequestHeaders.Authorization = null;
    public Task<LessonDetailDto> LessonAsync(int id) => GetAsync<LessonDetailDto>($"api/lessons/{id}");
    public Task<List<StudentDto>> StudentsAsync() => GetAsync<List<StudentDto>>("api/students");
    public Task<List<TeacherDto>> TeachersAsync() => GetAsync<List<TeacherDto>>("api/teachers");
    public Task<LessonDto> CreateLessonAsync(CreateLessonRequest request) =>
        SendAsync<LessonDto>(HttpMethod.Post, "api/lessons", request);
    public Task CreateStudentAsync(StudentRequest request) => PostAsync("api/students", request);
    public Task EditStudentAsync(int id, StudentRequest request) => PutAsync($"api/students/{id}", request);
    public Task DeactivateStudentAsync(int id) => PostAsync($"api/students/{id}/deactivate");
    public Task DeleteStudentAsync(int id) => DeleteAsync($"api/students/{id}");
    public Task EditLessonAsync(int id, EditLessonRequest request) => PutAsync($"api/lessons/{id}", request);
    public Task CancelLessonAsync(int id, VersionRequest request) => PostAsync($"api/lessons/{id}/cancel", request);
    public Task ConfirmAsync(int id, VersionRequest request) => PostAsync($"api/lessons/{id}/confirm", request);
    public Task ProposeAsync(int id, RescheduleRequest request) => PostAsync($"api/lessons/{id}/reschedules", request);
    public Task DecideAsync(int id, bool approve) => PostAsync($"api/reschedules/{id}/{(approve ? "approve" : "reject")}");
    public Task AttendanceAsync(int id, AttendanceRequest request) => PostAsync($"api/lessons/{id}/attendance", request);
    public Task SaveFeedbackAsync(int id, FeedbackRequest request, bool create) =>
        SendAsync(create ? HttpMethod.Post : HttpMethod.Put, $"api/lessons/{id}/feedback", request);
    public Task DeleteFeedbackAsync(int id) => DeleteAsync($"api/lessons/{id}/feedback");
    public Task SubmitFeedbackAsync(int id) => PostAsync($"api/lessons/{id}/feedback/submit");
    public Task<MonthlyReportDto> ReportAsync(string month, int? teacherId, MonthlyReportFilter? filter = null) =>
        GetAsync<MonthlyReportDto>("api/monthly-reports" + ReportParameters(month, teacherId, filter));

    public async Task<byte[]> ExportAsync(string month, int? teacherId, MonthlyReportFilter? filter = null)
    {
        using var response = await RequestAsync(HttpMethod.Get, "api/monthly-reports/export" + ReportParameters(month, teacherId, filter), null);
        return await response.Content.ReadAsByteArrayAsync();
    }

    public void Dispose() => client.Dispose();

    private static string ReportParameters(string month, int? teacherId, MonthlyReportFilter? filter) =>
        $"?month={Uri.EscapeDataString(month)}" + (teacherId is int id ? $"&teacherId={id}" : "") +
        (filter?.StudentSearch is { Length: > 0 } term ? $"&studentSearch={Uri.EscapeDataString(term)}" : "") +
        (filter?.LessonId is int lessonId ? $"&lessonId={lessonId}" : "") +
        (filter?.NeedsCheck == true ? "&needsCheck=true" : "");

    private Task<T> GetAsync<T>(string path) => SendAsync<T>(HttpMethod.Get, path);
    private Task PostAsync(string path, object? data = null) => SendAsync(HttpMethod.Post, path, data);
    private Task PutAsync(string path, object data) => SendAsync(HttpMethod.Put, path, data);
    private Task DeleteAsync(string path) => SendAsync(HttpMethod.Delete, path, null);

    private async Task SendAsync(HttpMethod method, string path, object? data)
    {
        using var response = await RequestAsync(method, path, data);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? data = null)
    {
        using var response = await RequestAsync(method, path, data);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException("服务器未返回数据。");
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, object? data)
    {
        using var request = new HttpRequestMessage(method, path);
        if (data is HttpContent content) request.Content = content;
        else if (data is not null) request.Content = JsonContent.Create(data);
        var response = await client.SendAsync(request);
        if (response.IsSuccessStatusCode) return response;

        using (response)
        {
            IReadOnlyList<DraftIssueDto>? draftIssues = null;
            var message = response.StatusCode switch
            {
                HttpStatusCode.Forbidden => "当前账号没有执行此操作的权限。",
                HttpStatusCode.Unauthorized => "账号或密码错误，或登录已过期。",
                HttpStatusCode.BadRequest => "输入有误，请检查必填字段、格式和长度。",
                _ => $"请求失败（HTTP {(int)response.StatusCode}）。"
            };
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (json.RootElement.TryGetProperty("title", out var title) &&
                    title.GetString() is { } text && text.Any(c => c is >= '\u4e00' and <= '\u9fff'))
                    message = text;
                if (json.RootElement.TryGetProperty("conflicts", out var conflicts))
                    draftIssues = conflicts.Deserialize<DraftIssueDto[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException) { }
            throw new ApiFailure(response.StatusCode, message, draftIssues);
        }
    }
}
