using LessonRelay.Contracts;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class CatalogService(LessonDb db, SchoolClock clock, IConfiguration configuration)
{
    private readonly bool legacyDemo = configuration.GetValue<bool>("Demo:SeedLegacyFixtures");

    public async Task<List<StudentDto>> StudentsAsync(string? search, bool? isActive, bool schedulableOnly)
    {
        var term = (search ?? "").Trim();
        var records = await db.Students.AsNoTracking()
            .Where(s => term == "" || s.Name.Contains(term) || s.StudentNumber.Contains(term))
            .Where(s => isActive == null || s.IsActive == isActive)
            .Where(s => !schedulableOnly || (s.IsActive && s.StudyStatus == StudentStudyStatus.Enrolled))

            .Select(s => new StudentDto(s.Id, s.Name, s.Notes, s.IsActive, s.StudentNumber, s.StudyStatus)).ToListAsync();
        return records.OrderBy(s => StudentNumberOrder.Key(s.StudentNumber))
            .ThenBy(s => s.StudentNumber, StringComparer.Ordinal).ThenBy(s => s.Id).ToList();
    }

    public async Task<StudentDto> StudentAsync(int id) => ToDto(await RequiredStudentAsync(id));

    public async Task<StudentDto> CreateStudentAsync(StudentRequest request) => ToDto(await ScheduleWrite.RunAsync(db, async () =>
    {
        ValidateStudyStatus(request.StudyStatus);
        var number = NormalizeStudentNumber(request.StudentNumber, null);
        await CheckStudentNumberAsync(number, null);
        var student = new Student { StudentNumber = number, StudyStatus = request.StudyStatus,
            Name = request.Name.Trim(), Notes = request.Notes?.Trim() ?? "" };
        db.Students.Add(student);
        return student;
    }));

    public async Task<StudentDto> UpdateStudentAsync(int id, StudentRequest request) => ToDto(await ScheduleWrite.RunAsync(db, async () =>
    {
        ValidateStudyStatus(request.StudyStatus);
        var student = await RequiredStudentAsync(id);
        var number = NormalizeStudentNumber(request.StudentNumber, student.StudentNumber);
        await CheckStudentNumberAsync(number, id);
        if (!legacyDemo && student.IsActive && student.StudyStatus == StudentStudyStatus.Enrolled &&
            request.StudyStatus != StudentStudyStatus.Enrolled)
            await RequireNoFutureLessonsAsync(id);
        student.StudentNumber = number;
        student.Name = request.Name.Trim();
        student.Notes = request.Notes?.Trim() ?? "";
        student.StudyStatus = request.StudyStatus;
        return student;
    }));

    public async Task<StudentDto> SetStudentActiveAsync(int id, bool active) => ToDto(await ScheduleWrite.RunAsync(db, async () =>
    {
        var student = await RequiredStudentAsync(id);
        if (!legacyDemo && !active && student.IsActive) await RequireNoFutureLessonsAsync(id);
        student.IsActive = active;
        return student;
    }));

    public Task DeleteStudentAsync(int id) => ScheduleWrite.RunAsync(db, async () =>
    {
        var student = await RequiredStudentAsync(id);
        var lessons = await db.Lessons.CountAsync(l => l.StudentId == id);
        if (lessons != 0) throw RuleViolation.Conflict($"该学生已有 {lessons} 节课记录，可使用停用。");
        if (await db.SchedulingRequests.AnyAsync(r => r.StudentId == id))
            throw RuleViolation.Conflict("该学生已有排课需求，可使用停用。");
        var windows = await db.AvailabilityWindows.CountAsync(w => w.StudentId == id);
        if (windows != 0) throw RuleViolation.Conflict($"该学生已有 {windows} 条可用时段，请先删除时段或停用档案。");
        db.Students.Remove(student);
        return student;
    });

    public async Task<List<TeacherDto>> TeachersAsync(string? search, bool schedulableOnly, string? subject)
    {
        var term = (search ?? "").Trim();
        var topic = (subject ?? "").Trim();
        var profiles = await db.TeacherProfiles.AsNoTracking().Include(p => p.Teacher).Include(p => p.Subjects)
            .Where(p => p.Teacher.Role == Roles.Teacher && (term == "" ||
                p.Teacher.Name.Contains(term) || p.TeacherNumber.Contains(term) || (p.Teacher.Email != null && p.Teacher.Email.Contains(term))))
            .OrderBy(p => p.Teacher.Name).ThenBy(p => p.TeacherNumber).ToListAsync();
        return profiles.Where(p => !schedulableOnly || IsSchedulable(p))
            .Where(p => topic == "" || CanTeach(p, topic))
            .Select(p => new TeacherDto(p.TeacherId, p.Teacher.Name, p.TeacherNumber,
                IsSchedulable(p), SubjectNames(p))).ToList();
    }

    public async Task<TeacherProfileDto> TeacherAsync(int id, Actor actor)
    {
        actor.RequireAccess(id);
        return ToDto(await RequiredTeacherAsync(id));
    }

    public async Task<TeacherProfileDto> UpdateTeacherAsync(int id, TeacherProfileRequest request) =>
        ToDto(await ScheduleWrite.RunAsync(db, async () =>
        {
            var names = request.Subjects.Select(s => (s ?? "").Trim()).ToArray();
            if (names.Any(s => s.Length is < 1 or > 80))
                throw RuleViolation.Invalid("每个可授科目须填写 1 至 80 个字符。");
            var desired = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var profile = await RequiredTeacherAsync(id);
            foreach (var existing in profile.Subjects.Where(s => !desired.Contains(s.Name)).ToArray())
            {
                profile.Subjects.Remove(existing);
                db.TeacherSubjects.Remove(existing);
            }
            var existingNames = profile.Subjects.Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in desired.Where(s => !existingNames.Contains(s)))
                profile.Subjects.Add(new TeacherSubject { TeacherId = id, Name = name });
            profile.SchedulingNotes = request.SchedulingNotes?.Trim() ?? "";
            return profile;
        }));

    public async Task<List<RelatedLessonDto>> RelatedAsync(int id, bool teacher, Actor actor)
    {
        if (teacher)
        {
            actor.RequireAccess(id);
            await RequiredTeacherAsync(id);
        }
        else
        {
            if (actor.IsTeacher) throw RuleViolation.Forbidden();
            await RequiredStudentAsync(id);
        }
        return await RelatedQuery(id, teacher).OrderByDescending(l => l.Start).ThenBy(l => l.Id)
            .Select(l => new RelatedLessonDto(l.Id, l.Subject, l.Start, l.End, l.Student.Name, l.Teacher.Name, l.IsCancelled))
            .ToListAsync();
    }

    public async Task<IReadOnlyList<AvailabilityWindowDto>> AvailabilityAsync(int id, bool teacher, Actor actor, DateOnly? weekStart)
    {
        await RequireOwnerAsync(id, teacher, actor, write: false);
        var query = Windows(id, teacher);
        if (weekStart is DateOnly week)
        {
            ValidateDate(week);
            var start = week.ToDateTime(TimeOnly.MinValue);
            var end = start.AddDays(7);
            query = query.Where(w => w.Start < end && w.End > start);
        }
        var windows = await query.OrderBy(w => w.Start).ThenBy(w => w.Id).ToListAsync();
        if (!teacher && actor.IsTeacher)
        {
            var lessons = await db.Lessons.AsNoTracking().Where(l => l.StudentId == id && l.TeacherId == actor.Id && !l.IsCancelled)
                .Select(l => new { l.Start, l.End }).ToListAsync();
            // A teacher sees only availability relevant to a lesson they teach.
            windows = windows.Where(w => lessons.Any(l => w.Start < l.End && w.End > l.Start)).ToList();
        }
        return windows.Select(ToDto).ToArray();
    }

    public async Task<AvailabilityWindowDto> AddWindowAsync(int id, bool teacher, Actor actor, AvailabilityRequest request) =>
        ToDto(await ScheduleWrite.RunAsync(db, async () =>
        {
            await RequireOwnerAsync(id, teacher, actor, write: true);
            var interval = Interval(request);
            var window = new AvailabilityWindow { Start = interval.Start, End = interval.End,
                StudentId = teacher ? null : id, TeacherId = teacher ? id : null };
            db.AvailabilityWindows.Add(window);
            return window;
        }));

    public async Task<IReadOnlyList<RelatedLessonDto>> PreviewWindowAsync(int id, bool teacher, Actor actor, AvailabilityPreviewRequest request)
    {
        await RequireOwnerAsync(id, teacher, actor, write: true);
        var window = await RequiredWindowAsync(id, teacher, request.SlotId);
        var interval = request.Replacement is { } replacement ? Interval(replacement) : ((DateTime Start, DateTime End)?)null;
        return await AffectedAsync(id, teacher, window, interval);
    }

    public Task<AvailabilityChangeDto> ChangeWindowAsync(int id, bool teacher, Actor actor, int slotId, AvailabilityRequest? replacement) =>
        ScheduleWrite.RunAsync(db, async () =>
        {
            await RequireOwnerAsync(id, teacher, actor, write: true);
            var window = await RequiredWindowAsync(id, teacher, slotId);
            var interval = replacement is not null ? Interval(replacement) : ((DateTime Start, DateTime End)?)null;
            var affected = await AffectedAsync(id, teacher, window, interval);
            if (interval is { } next)
            {
                window.Start = next.Start;
                window.End = next.End;
            }
            else
            {
                db.AvailabilityWindows.Remove(window);
            }
            return new AvailabilityChangeDto(interval is null ? null : ToDto(window), affected);
        });

    public async Task CheckSchedulingAsync(int studentId, int teacherId, string subject, DateTime start, DateTime end,
        bool validateSubject = true, bool strict = false)
    {
        var student = await RequiredStudentAsync(studentId);
        if (!student.IsActive || student.StudyStatus != StudentStudyStatus.Enrolled)
            throw RuleViolation.Conflict("该学生档案当前无法排课。");
        var teacher = await RequiredTeacherAsync(teacherId);
        if (!teacher.Teacher.IsActive || !teacher.Teacher.EmailVerifiedAt.HasValue)
            throw RuleViolation.Conflict("该教师账号已停用或尚未验证邮箱。");
        if (validateSubject && !(strict ? SchedulingEngine.Teaches(teacher, subject.Trim()) : CanTeach(teacher, subject.Trim())))
            throw RuleViolation.Conflict("该教师的教学档案中没有此科目。");
        if ((!legacyDemo || strict) && !await OwnerAvailableAsync(studentId, false, start, end, strict))
            throw RuleViolation.Conflict("课程时间超出该学生的可用时段。");
        if ((!legacyDemo || strict) && !await OwnerAvailableAsync(teacherId, true, start, end, strict))
            throw RuleViolation.Conflict("课程时间超出该教师的可用时段。");
    }

    public async Task<bool> IsAvailableAsync(int studentId, int teacherId, DateTime start, DateTime end) =>
        await OwnerAvailableAsync(studentId, false, start, end) && await OwnerAvailableAsync(teacherId, true, start, end);

    public async Task<HashSet<int>> FindUnavailableLessonIdsAsync(IReadOnlyList<LessonDto> lessons)
    {
        var scheduled = lessons.Where(l => !l.IsCancelled && l.End > clock.Now).ToArray();
        if (scheduled.Length == 0) return [];
        var studentIds = scheduled.Select(l => (int?)l.StudentId).Distinct().ToArray();
        var teacherIds = scheduled.Select(l => (int?)l.TeacherId).Distinct().ToArray();
        var min = scheduled.Min(l => l.Start);
        var max = scheduled.Max(l => l.End);
        var windows = await db.AvailabilityWindows.AsNoTracking()
            .Where(w => w.Start < max && w.End > min &&
                ((w.StudentId != null && studentIds.Contains(w.StudentId)) || (w.TeacherId != null && teacherIds.Contains(w.TeacherId))))
            .OrderBy(w => w.Start).ToListAsync();
        var byStudent = windows.ToLookup(w => w.StudentId);
        var byTeacher = windows.ToLookup(w => w.TeacherId);
        return scheduled.Where(l => !Covers(byStudent[l.StudentId].Select(w => (w.Start, w.End)), l.Start, l.End, legacyDemo)
                || !Covers(byTeacher[l.TeacherId].Select(w => (w.Start, w.End)), l.Start, l.End, legacyDemo))
            .Select(l => l.LessonId).ToHashSet();
    }

    private async Task<IReadOnlyList<RelatedLessonDto>> AffectedAsync(int id, bool teacher, AvailabilityWindow window,
        (DateTime Start, DateTime End)? replacement)
    {
        var now = clock.Now;
        var lessons = await RelatedQuery(id, teacher)
            .Where(l => !l.IsCancelled && l.End > now && l.Start < window.End && l.End > window.Start)
            .OrderBy(l => l.Start).ThenBy(l => l.Id)
            .Select(l => new RelatedLessonDto(l.Id, l.Subject, l.Start, l.End, l.Student.Name, l.Teacher.Name, l.IsCancelled))
            .ToListAsync();
        if (lessons.Count == 0) return [];

        var min = lessons.Min(l => l.Start);
        var max = lessons.Max(l => l.End);
        var records = await Windows(id, teacher).Where(w => w.Start < max && w.End > min)
            .OrderBy(w => w.Start).ToListAsync();
        var before = records.Select(w => (w.Start, w.End)).ToArray();
        var remaining = records.Where(w => w.Id != window.Id).Select(w => (w.Start, w.End));
        if (replacement is { } next) remaining = remaining.Append(next).OrderBy(w => w.Start);
        var after = remaining.ToArray();
        return lessons.Where(l => Covers(before, l.Start, l.End, legacyDemo) &&
            !Covers(after, l.Start, l.End, legacyDemo)).ToArray();
    }

    private async Task<bool> OwnerAvailableAsync(int id, bool teacher, DateTime start, DateTime end, bool strict = false)
    {
        var windows = await Windows(id, teacher).Where(w => w.Start < end && w.End > start)
            .OrderBy(w => w.Start).ToListAsync();
        return Covers(windows.Select(w => (w.Start, w.End)), start, end, legacyDemo && !strict);
    }

    private static bool Covers(IEnumerable<(DateTime Start, DateTime End)> windows, DateTime start, DateTime end, bool allowEmpty)
    {
        var cursor = start;
        var hasOverlappingWindow = false;
        foreach (var window in windows)
        {
            if (window.End <= start) continue;
            if (window.Start >= end) break;
            hasOverlappingWindow = true;
            if (window.Start > cursor) return false;
            if (window.End > cursor) cursor = window.End;
            if (cursor >= end) return true;
        }
        return !hasOverlappingWindow && allowEmpty;
    }

    private async Task RequireOwnerAsync(int id, bool teacher, Actor actor, bool write)
    {
        if (teacher)
        {
            actor.RequireAccess(id);
            await RequiredTeacherAsync(id);
            return;
        }
        if (actor.IsTeacher && (write || !await db.Lessons.AnyAsync(l => l.StudentId == id && l.TeacherId == actor.Id && !l.IsCancelled)))
            throw RuleViolation.Forbidden();
        await RequiredStudentAsync(id);
    }

    private IQueryable<Lesson> RelatedQuery(int id, bool teacher) =>
        db.Lessons.AsNoTracking().Where(l => teacher ? l.TeacherId == id : l.StudentId == id);

    private IQueryable<AvailabilityWindow> Windows(int id, bool teacher) =>
        db.AvailabilityWindows.Where(w => teacher ? w.TeacherId == id : w.StudentId == id);

    private async Task<AvailabilityWindow> RequiredWindowAsync(int id, bool teacher, int slotId) =>
        await Windows(id, teacher).SingleOrDefaultAsync(w => w.Id == slotId) ?? throw RuleViolation.Missing("可用时段");

    private async Task<Student> RequiredStudentAsync(int id) =>
        await db.Students.FindAsync(id) ?? throw RuleViolation.Missing("学生");

    private async Task<TeacherProfile> RequiredTeacherAsync(int id) =>
        await db.TeacherProfiles.Include(p => p.Teacher).Include(p => p.Subjects)
            .SingleOrDefaultAsync(p => p.TeacherId == id && p.Teacher.Role == Roles.Teacher)
            ?? throw RuleViolation.Missing("教师教学档案");

    private async Task RequireNoFutureLessonsAsync(int id)
    {
        var now = clock.Now;
        var upcoming = await RelatedQuery(id, false).Where(l => !l.IsCancelled && l.End > now)
            .OrderBy(l => l.Start).Select(l => new { l.Id, l.Start }).ToListAsync();
        if (upcoming.Count == 0) return;
        var samples = string.Join("、", upcoming.Take(5).Select(l => $"#{l.Id}（{l.Start:MM-dd HH:mm}）"));
        throw RuleViolation.Conflict($"该学生仍有 {upcoming.Count} 节生效课节，请先处理 {samples}。");
    }

    private async Task CheckStudentNumberAsync(string number, int? id)
    {
        if (await db.Students.AnyAsync(s => s.StudentNumber == number && s.Id != id))
            throw RuleViolation.Conflict("该学生编号已使用，请填写另一编号。");
    }

    private string NormalizeStudentNumber(string? value, string? previous)
    {
        if (string.IsNullOrWhiteSpace(value) && legacyDemo)
            return previous ?? "S-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var number = (value ?? "").Trim().ToUpperInvariant();
        if (number.Length is < 1 or > 32 || number.Any(c => !char.IsLetterOrDigit(c) && c is not '-' and not '_'))
            throw RuleViolation.Invalid("请填写学生编号，可使用字母、数字、短横线或下划线。");
        return number;
    }

    private static void ValidateStudyStatus(StudentStudyStatus status)
    {
        if (!Enum.IsDefined(status)) throw RuleViolation.Invalid("请选择有效的就读状态。");
    }

    private static (DateTime Start, DateTime End) Interval(AvailabilityRequest request)
    {
        ValidateDate(request.Date);
        var endDate = request.End == TimeOnly.MinValue && request.Start != TimeOnly.MinValue
            ? request.Date.AddDays(1) : request.Date;
        var start = request.Date.ToDateTime(request.Start);
        var end = endDate.ToDateTime(request.End);
        if (start >= end) throw RuleViolation.Invalid("可用时段的结束时间须晚于开始时间。");
        return (start, end);
    }

    private static void ValidateDate(DateOnly date)
    {
        if (date.Year is < 2000 or > 9998) throw RuleViolation.Invalid("请填写有效的北京时间日期。");
    }

    private bool IsSchedulable(TeacherProfile p) =>
        p.Teacher.IsActive && p.Teacher.EmailVerifiedAt.HasValue && (p.Subjects.Count != 0 || legacyDemo);

    private bool CanTeach(TeacherProfile p, string topic) =>
        legacyDemo || p.Subjects.Any(s => string.Equals(s.Name, topic, StringComparison.OrdinalIgnoreCase));

    private static string[] SubjectNames(TeacherProfile p) =>
        p.Subjects.Select(s => s.Name).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();

    private TeacherProfileDto ToDto(TeacherProfile p) =>
        new(p.TeacherId, p.Teacher.Name, p.TeacherNumber, IsSchedulable(p), SubjectNames(p), p.SchedulingNotes);

    private static StudentDto ToDto(Student s) => new(s.Id, s.Name, s.Notes, s.IsActive, s.StudentNumber, s.StudyStatus);
    private static AvailabilityWindowDto ToDto(AvailabilityWindow w) =>
        new(w.Id, DateOnly.FromDateTime(w.Start), TimeOnly.FromDateTime(w.Start), TimeOnly.FromDateTime(w.End));
}
