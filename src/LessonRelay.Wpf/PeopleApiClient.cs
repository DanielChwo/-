using System.Net.Http;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public Task<List<PersonAccountDto>> PeopleAsync(string role, string search, string status) =>
        GetAsync<List<PersonAccountDto>>($"api/people?role={Uri.EscapeDataString(role)}&search={Uri.EscapeDataString(search)}&status={Uri.EscapeDataString(status)}");

    public Task<PersonAccountChangeDto> SavePersonAsync(int? id, PersonAccountRequest request) => id.HasValue
        ? SendAsync<PersonAccountChangeDto>(HttpMethod.Put, $"api/people/{id.Value}", request)
        : SendAsync<PersonAccountChangeDto>(HttpMethod.Post, "api/people", request);

    public Task<PersonAccountDto> SetPersonActiveAsync(int id, bool active) =>
        SendAsync<PersonAccountDto>(HttpMethod.Post, $"api/people/{id}/{(active ? "restore" : "deactivate")}");

    public Task<List<RelatedLessonDto>> PersonFutureLessonsAsync(int id) =>
        GetAsync<List<RelatedLessonDto>>($"api/people/{id}/future-lessons");

    public Task DeletePersonAsync(int id) => DeleteAsync($"api/people/{id}");
    public Task<VerificationDeliveryDto> ResendEmailAsync(int id) =>
        SendAsync<VerificationDeliveryDto>(HttpMethod.Post, $"api/people/{id}/email/resend");

    public Task<VerificationDeliveryDto> SendEmailCodeAsync(LoginRequest request) =>
        SendAsync<VerificationDeliveryDto>(HttpMethod.Post, "api/auth/email/send", request);
    public Task VerifyEmailAsync(VerifyEmailRequest request) => PostAsync("api/auth/verify-email", request);
    public Task<UserProfileDto> ProfileAsync() => GetAsync<UserProfileDto>("api/me");
    public Task<VerificationDeliveryDto> SendPhoneAsync(string phone) =>
        SendAsync<VerificationDeliveryDto>(HttpMethod.Post, "api/me/phone/send", new SendPhoneCodeRequest(phone));
    public Task<UserProfileDto> VerifyPhoneAsync(string code) =>
        SendAsync<UserProfileDto>(HttpMethod.Post, "api/me/phone/verify", new VerifyPhoneRequest(code));
}
