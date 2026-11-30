using System.Globalization;
using System.Net.Http;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public Task<List<LessonDto>> LessonsAsync(ScheduleSearch? filters = null)
    {
        var parameters = new List<string>();
        if (filters?.WeekStart is { } week) parameters.Add("weekStart=" + Display.Day(week));
        if (filters?.TeacherId is int teacher) parameters.Add("teacherId=" + teacher.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(filters?.Subject)) parameters.Add("subject=" + Uri.EscapeDataString(filters.Subject));
        if (!string.IsNullOrWhiteSpace(filters?.StudentSearch)) parameters.Add("studentSearch=" + Uri.EscapeDataString(filters.StudentSearch));
        if (!string.IsNullOrWhiteSpace(filters?.Search)) parameters.Add("search=" + Uri.EscapeDataString(filters.Search));
        if (filters?.Status is { } status) parameters.Add("status=" + status);
        var query = parameters.Count == 0 ? "" : "?" + string.Join("&", parameters);
        return GetAsync<List<LessonDto>>("api/lessons" + query);
    }

    public Task<List<StudentDto>> SchedulableStudentsAsync() => GetAsync<List<StudentDto>>("api/students?schedulableOnly=true");
    public Task<List<TeacherDto>> SchedulableTeachersAsync() => GetAsync<List<TeacherDto>>("api/teachers?schedulableOnly=true");
    public Task<TeacherScheduleDto> TeacherScheduleAsync() => GetAsync<TeacherScheduleDto>("api/teacher-workbench/schedule");
    public Task<List<ConfirmLessonResult>> ConfirmTomorrowAsync(ConfirmTomorrowRequest request) =>
        SendAsync<List<ConfirmLessonResult>>(HttpMethod.Post, "api/teacher-workbench/schedule/confirm", request);
    public Task RecordLeaveAsync(int id, LeaveRequest request) => PostAsync($"api/lessons/{id}/leaves", request);
    public Task DeleteLessonAsync(int id, int version) => DeleteAsync($"api/lessons/{id}?scheduleVersion={version}");
    public Task WithdrawAsync(int id) => PostAsync($"api/reschedules/{id}/withdraw");
    public Task ReadChangeAsync(int id) => PostAsync($"api/reschedules/{id}/read");
}
