using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LessonRelay.Api;

[Route("api/students")]
[Authorize(Roles = Roles.Academic)]
public sealed class StudentsController(CatalogService catalog) : RelayController
{
    [HttpGet]
    public Task<List<StudentDto>> List(string? search, bool? isActive, bool schedulableOnly = false) =>
        catalog.StudentsAsync(search, isActive, schedulableOnly);

    [HttpGet("{id:int}")]
    public Task<StudentDto> Get(int id) => catalog.StudentAsync(id);

    [HttpGet("{id:int}/lessons")]
    public Task<List<RelatedLessonDto>> Related(int id) => catalog.RelatedAsync(id, teacher: false, CurrentActor);

    [HttpPost]
    public async Task<ActionResult<StudentDto>> Create(StudentRequest request)
    {
        var student = await catalog.CreateStudentAsync(request);
        return CreatedAtAction(nameof(Get), new { id = student.Id }, student);
    }

    [HttpPut("{id:int}")]
    public Task<StudentDto> Update(int id, StudentRequest request) => catalog.UpdateStudentAsync(id, request);

    [HttpPost("{id:int}/deactivate")]
    public Task<StudentDto> Deactivate(int id) => catalog.SetStudentActiveAsync(id, false);

    [HttpPost("{id:int}/restore")]
    public Task<StudentDto> Restore(int id) => catalog.SetStudentActiveAsync(id, true);

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        await catalog.DeleteStudentAsync(id);
        return NoContent();
    }
}

[Route("api/teachers")]
public sealed class TeachersController(CatalogService catalog) : RelayController
{
    [HttpGet]
    [Authorize(Roles = Roles.Academic)]
    public Task<List<TeacherDto>> List(string? search, bool schedulableOnly = false, string? subject = null) =>
        catalog.TeachersAsync(search, schedulableOnly, subject);

    [HttpGet("{id:int}")]
    public Task<TeacherProfileDto> Get(int id) => catalog.TeacherAsync(id, CurrentActor);

    [HttpPut("{id:int}")]
    [Authorize(Roles = Roles.Academic)]
    public Task<TeacherProfileDto> Update(int id, TeacherProfileRequest request) => catalog.UpdateTeacherAsync(id, request);

    [HttpGet("{id:int}/lessons")]
    public Task<List<RelatedLessonDto>> Related(int id) => catalog.RelatedAsync(id, teacher: true, CurrentActor);
}

[Route("api/{collection:regex(^(students|teachers)$)}/{id:int}/availability")]
public sealed class AvailabilityController(CatalogService catalog) : RelayController
{
    [HttpGet]
    public Task<IReadOnlyList<AvailabilityWindowDto>> List(string collection, int id, DateOnly? weekStart) =>
        catalog.AvailabilityAsync(id, IsTeacherCollection(collection), CurrentActor, weekStart);

    [HttpPost]
    public async Task<IActionResult> Add(string collection, int id, AvailabilityRequest request) =>
        StatusCode(201, await catalog.AddWindowAsync(id, IsTeacherCollection(collection), CurrentActor, request));

    [HttpPost("preview")]
    public Task<IReadOnlyList<RelatedLessonDto>> Preview(string collection, int id, AvailabilityPreviewRequest request) =>
        catalog.PreviewWindowAsync(id, IsTeacherCollection(collection), CurrentActor, request);

    [HttpPut("{slotId:int}")]
    public Task<AvailabilityChangeDto> Update(string collection, int id, int slotId, AvailabilityRequest request) =>
        catalog.ChangeWindowAsync(id, IsTeacherCollection(collection), CurrentActor, slotId, request);

    [HttpDelete("{slotId:int}")]
    public Task<AvailabilityChangeDto> Delete(string collection, int id, int slotId) =>
        catalog.ChangeWindowAsync(id, IsTeacherCollection(collection), CurrentActor, slotId, null);

    private static bool IsTeacherCollection(string collection) => collection.Equals("teachers", StringComparison.OrdinalIgnoreCase);
}
