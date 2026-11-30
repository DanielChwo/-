using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public Task<VerificationDeliveryDto> SendSmsLoginAsync(string phone) =>
        SendAsync<VerificationDeliveryDto>(HttpMethod.Post, "api/auth/sms/send", new SendPhoneCodeRequest(phone));

    public async Task<LoginResponse> SignInWithSmsAsync(string phone, string code)
    {
        var account = await SendAsync<LoginResponse>(HttpMethod.Post, "api/auth/sms/login", new SmsLoginRequest(phone, code));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        return account;
    }

    public Task<RescheduleMessageSuggestion> ExtractRescheduleAsync(int id, string text, bool external) =>
        SendAsync<RescheduleMessageSuggestion>(HttpMethod.Post, $"api/lessons/{id}/reschedule-suggestions/extract",
            new IntakeText(text, external));

    public Task<RescheduleCandidatesDto> ConstrainedCandidatesAsync(int id, RescheduleCandidateQuery query) =>
        SendAsync<RescheduleCandidatesDto>(HttpMethod.Post, $"api/lessons/{id}/reschedule-suggestions/candidates", query);

    public Task<List<FeedbackAttachmentDto>> AttachmentsAsync(int id) =>
        GetAsync<List<FeedbackAttachmentDto>>($"api/lessons/{id}/feedback/attachments");

    public Task<FeedbackAttachmentDto> UploadAttachmentAsync(int id, string file, byte[] content) =>
        UploadAsync<FeedbackAttachmentDto>(HttpMethod.Post, $"api/lessons/{id}/feedback/attachments", file, content);

    public Task DeleteAttachmentAsync(int lessonId, int fileId) => DeleteAsync($"api/lessons/{lessonId}/feedback/attachments/{fileId}");
    public async Task<byte[]> AttachmentBytesAsync(int lessonId, int fileId) =>
        await MediaBytesAsync($"api/lessons/{lessonId}/feedback/attachments/{fileId}") ??
            throw new InvalidOperationException("附件内容为空。");

    public Task<byte[]?> AvatarBytesAsync(int? author = null) =>
        MediaBytesAsync(author is int id ? $"api/feedback-templates/authors/{id}/avatar" : "api/me/avatar");

    public Task<AvatarDto> ReplaceAvatarAsync(string name, byte[] content) =>
        UploadAsync<AvatarDto>(HttpMethod.Put, "api/me/avatar", name, content);

    public Task RemoveAvatarAsync() => DeleteAsync("api/me/avatar");

    public Task<List<FeedbackTemplateDto>> FeedbackTemplatesAsync(string search, string subject, bool favorites) =>
        GetAsync<List<FeedbackTemplateDto>>($"api/feedback-templates?search={Uri.EscapeDataString(search)}&subject={Uri.EscapeDataString(subject)}&favorites={favorites}");

    public Task<FeedbackTemplateDto> CreateTemplateAsync(FeedbackTemplateInput input) =>
        SendAsync<FeedbackTemplateDto>(HttpMethod.Post, "api/feedback-templates", input);

    public Task SetTemplateFavoriteAsync(int id, bool favorite) =>
        SendAsync(favorite ? HttpMethod.Put : HttpMethod.Delete, $"api/feedback-templates/{id}/favorite", null);

    private async Task<T> UploadAsync<T>(HttpMethod method, string path, string file, byte[] content)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "file", file);
        return await SendAsync<T>(method, path, form);
    }

    private async Task<byte[]?> MediaBytesAsync(string path)
    {
        using var response = await RequestAsync(HttpMethod.Get, path, null);
        return response.StatusCode == HttpStatusCode.NoContent ? null : await response.Content.ReadAsByteArrayAsync();
    }
}
