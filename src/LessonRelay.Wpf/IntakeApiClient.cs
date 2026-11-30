using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal sealed partial class LessonRelayApiClient
{
    public async Task<byte[]> DownloadDemandTemplateAsync()
    {
        using var response = await RequestAsync(HttpMethod.Get, "api/scheduling-requests/import-template", null);
        return await response.Content.ReadAsByteArrayAsync();
    }

    public async Task<ExcelDemandPreview> PreviewDemandFileAsync(string path)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > 4 * 1024 * 1024) throw new InvalidOperationException("请选择不大于 4 MB 的 .xlsx 文件。");
        using var content = new MultipartFormDataContent();
        var workbook = new StreamContent(file);
        workbook.Headers.ContentType = MediaTypeHeaderValue.Parse("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(workbook, "file", Path.GetFileName(path));
        using var response = await RequestAsync(HttpMethod.Post, "api/scheduling-requests/import-preview", content);
        return await response.Content.ReadFromJsonAsync<ExcelDemandPreview>()
            ?? throw new InvalidOperationException("未收到导入预览。");
    }

    public Task<List<SchedulingRequestDto>> SaveDemandImportAsync(SchedulingRequestInput[] rows) =>
        SendAsync<List<SchedulingRequestDto>>(HttpMethod.Post, "api/scheduling-requests/import", new ConfirmExcelDemandImport(rows));

    public Task<DemandMessageSuggestion> PreviewDemandMessageAsync(string text, bool allowExternal = false) =>
        SendAsync<DemandMessageSuggestion>(HttpMethod.Post, "api/scheduling-requests/message-preview", new IntakeText(text, allowExternal));

    public Task<SchedulingRequestDto> SaveReviewedDemandAsync(SchedulingRequestInput input) =>
        SendAsync<SchedulingRequestDto>(HttpMethod.Post, "api/scheduling-requests", input);

    public Task<FeedbackAiSuggestion> SuggestFeedbackAsync(int lessonId, string notes, bool allowExternal = false) =>
        SendAsync<FeedbackAiSuggestion>(HttpMethod.Post, $"api/lessons/{lessonId}/feedback/suggest", new IntakeText(notes, allowExternal));
}
