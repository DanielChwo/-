using System.Windows;
using LessonRelay.Contracts;

namespace LessonRelay.Wpf;

internal static class StudentEditor
{
    public static StudentDto? Show(Window owner, LessonRelayApiClient api, StudentDto? existing = null)
    {
        var editor = new FormDialog(owner, existing is null ? "新增学生" : "编辑学生档案");
        var number = editor.TextField("学生编号", existing?.StudentNumber ?? "", 32);
        var name = editor.TextField("姓名", existing?.Name ?? "", 80);
        var states = Enum.GetValues<StudentStudyStatus>().Select(s => new StudyChoice(s, StatusText(s))).ToArray();
        var selected = Array.FindIndex(states, s => s.Value == (existing?.StudyStatus ?? StudentStudyStatus.Enrolled));
        var state = editor.Choice("就读状态", states, nameof(StudyChoice.Text), selected);
        var notes = editor.TextField("备注（选填）", existing?.Notes ?? "", multiline: true);
        StudentRequest? request = null;
        editor.Validate = () => request = new(FormDialog.Required(name, "姓名"), notes.Text,
            FormDialog.Required(number, "学生编号"), ((StudyChoice)state.SelectedItem).Value);
        StudentDto? result = null;
        editor.SaveAsync = async () =>
        {
            if (existing is null) result = await api.AddStudentAsync(request!);
            else
            {
                await api.EditStudentAsync(existing.Id, request!);
                result = existing;
            }
            return true;
        };
        return editor.ShowDialog() == true ? result : null;
    }
    public static Task<StudentDto?> CreateAsync(Window owner, LessonRelayApiClient api) => Task.FromResult(Show(owner, api));

    public static string StatusText(StudentStudyStatus status) => status switch
    {
        StudentStudyStatus.Paused => "暂停就读",
        StudentStudyStatus.Completed => "已结业",
        _ => "在读"
    };

    private sealed record StudyChoice(StudentStudyStatus Value, string Text);
}
