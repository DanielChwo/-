using System.Globalization;
using System.Net.Http;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public Task<List<StudentDto>> FindStudentsAsync(string? search = null, bool? isActive = null, bool schedulableOnly = false) =>
        GetAsync<List<StudentDto>>($"api/students?search={Uri.EscapeDataString(search ?? "")}" +
            (isActive is bool active ? $"&isActive={active}" : "") + $"&schedulableOnly={schedulableOnly}");

    public Task<List<TeacherDto>> FindTeachersAsync(string? search = null, bool schedulableOnly = false, string? subject = null) =>
        GetAsync<List<TeacherDto>>($"api/teachers?search={Uri.EscapeDataString(search ?? "")}" +
            $"&schedulableOnly={schedulableOnly}&subject={Uri.EscapeDataString(subject ?? "")}");

    public Task<StudentDto> StudentAsync(int id) => GetAsync<StudentDto>($"api/students/{id}");
    public Task<StudentDto> AddStudentAsync(StudentRequest data) => SendAsync<StudentDto>(HttpMethod.Post, "api/students", data);
    public Task RestoreStudentAsync(int id) => PostAsync($"api/students/{id}/restore");

    public Task<TeacherProfileDto> TeachingProfileAsync(int id) => GetAsync<TeacherProfileDto>($"api/teachers/{id}");
    public Task UpdateTeachingProfileAsync(int id, TeacherProfileRequest data) => PutAsync($"api/teachers/{id}", data);

    public Task<List<RelatedLessonDto>> RelatedLessonsAsync(bool teacher, int id) =>
        GetAsync<List<RelatedLessonDto>>($"{CatalogPath(teacher, id)}/lessons");

    public Task<List<AvailabilityWindowDto>> AvailabilityAsync(bool teacher, int id, DateOnly weekStart) =>
        GetAsync<List<AvailabilityWindowDto>>($"{CatalogPath(teacher, id)}/availability?weekStart={weekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");

    public Task AddAvailabilityAsync(bool teacher, int id, AvailabilityRequest request) =>
        PostAsync($"{CatalogPath(teacher, id)}/availability", request);

    public Task<List<RelatedLessonDto>> PreviewAvailabilityAsync(bool teacher, int id, int slotId, AvailabilityRequest? replacement) =>
        SendAsync<List<RelatedLessonDto>>(HttpMethod.Post, $"{CatalogPath(teacher, id)}/availability/preview",
            new AvailabilityPreviewRequest(slotId, replacement));

    public Task<AvailabilityChangeDto> ChangeAvailabilityAsync(bool teacher, int id, int slotId, AvailabilityRequest? replacement)
    {
        var path = $"{CatalogPath(teacher, id)}/availability/{slotId}";
        return replacement is null ? SendAsync<AvailabilityChangeDto>(HttpMethod.Delete, path)
            : SendAsync<AvailabilityChangeDto>(HttpMethod.Put, path, replacement);
    }

    private static string CatalogPath(bool teacher, int id) => $"api/{(teacher ? "teachers" : "students")}/{id}";
}
