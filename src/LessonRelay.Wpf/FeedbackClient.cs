using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public async Task<PreviousFeedbackDto?> PreviousFeedbackAsync(int id)
    {
        using var response = await RequestAsync(HttpMethod.Get, $"api/lessons/{id}/feedback/previous", null);
        if (response.StatusCode == HttpStatusCode.NoContent) return null;
        return await response.Content.ReadFromJsonAsync<PreviousFeedbackDto>();
    }

    public Task<FeedbackDto> DeliverFeedbackAsync(int id) =>
        SendAsync<FeedbackDto>(HttpMethod.Post, $"api/lessons/{id}/feedback/deliver");

    public Task<List<FeedbackTodoDto>> FeedbackTodosAsync() =>
        GetAsync<List<FeedbackTodoDto>>("api/teacher-workbench/feedback");

    public Task<List<FeedbackTodoDto>> DeliveredFeedbackAsync() =>
        GetAsync<List<FeedbackTodoDto>>("api/teacher-workbench/feedback/delivered");
}

internal static class FeedbackDisplay
{
    public static string Status(FeedbackDeliveryStatus? status) => status switch
    {
        FeedbackDeliveryStatus.Draft => "草稿",
        FeedbackDeliveryStatus.AwaitingDelivery => "已提交待发放",
        FeedbackDeliveryStatus.Delivered => "已登记发放",
        _ => "暂无已提交反馈"
    };

    public static string Step(FeedbackTodoStep step) => step switch
    {
        FeedbackTodoStep.RegisterAttendance => "登记授课",
        FeedbackTodoStep.WriteFeedback => "填写反馈",
        FeedbackTodoStep.ContinueDraft => "继续填写",
        FeedbackTodoStep.Delivered => "已登记发放",
        _ => "复制文本 / 登记发放"
    };

    public static string DeliveryText(LessonDetailDto detail)
    {
        if (detail.Feedback is not { Status: FeedbackStatus.Submitted } feedback || detail.Attendance is not { } attendance)
            throw new InvalidOperationException("请先提交课后反馈。");

        return string.Join(Environment.NewLine,
            $"{detail.Lesson.StudentName}同学家长您好，以下是本次课程反馈。",
            $"授课日期：{Display.Day(attendance.ActualDate)}",
            $"授课科目：{detail.Lesson.Subject}",
            $"课堂内容：{feedback.Content}",
            $"学生表现：{feedback.Performance}",
            $"课后作业：{feedback.Homework}",
            $"授课老师：{detail.Lesson.TeacherName}") +
            (string.IsNullOrWhiteSpace(feedback.NextFocus) ? "" : $"{Environment.NewLine}下次重点：{feedback.NextFocus}");
    }
}
