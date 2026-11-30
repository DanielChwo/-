using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class StoredMedia
{
    public int Id { get; set; }
    public int? AvatarAccountId { get; set; }
    public int? FeedbackLessonId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int Bytes { get; set; }
    public byte[] Content { get; set; } = [];
    public DateTime UploadedAt { get; set; }
}

public sealed partial class LessonDb
{
    public DbSet<StoredMedia> StoredMediaFiles => Set<StoredMedia>();

    private static void ConfigureMedia(ModelBuilder model)
    {
        var media = model.Entity<StoredMedia>();
        media.Property(f => f.FileName).HasMaxLength(160);
        media.Property(f => f.ContentType).HasMaxLength(24);
        media.Property(f => f.Content).HasColumnType("longblob");
        media.HasIndex(f => f.AvatarAccountId).IsUnique();
        media.HasOne<Account>().WithMany().HasForeignKey(f => f.AvatarAccountId).OnDelete(DeleteBehavior.Cascade);
        media.HasOne<Feedback>().WithMany().HasForeignKey(f => f.FeedbackLessonId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class MediaValidator
{
    public const int AvatarLimit = 2 * 1024 * 1024;
    public const int AttachmentLimit = 5 * 1024 * 1024;

    internal async Task<StoredMedia> ReadAsync(IFormFile file, bool avatar, CancellationToken ct)
    {
        var limit = avatar ? AvatarLimit : AttachmentLimit;
        if (file.Length < 1 || file.Length > limit)
            throw RuleViolation.Invalid(avatar ? "头像上限 2 MB。" : "单个附件上限 5 MB。");
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || name.Any(char.IsControl))
            throw RuleViolation.Invalid("文件名无效或过长。");
        await using var input = file.OpenReadStream();
        using var buffer = new MemoryStream((int)file.Length);
        var chunk = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit) throw RuleViolation.Invalid("文件超出大小限制。");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var type = ext switch
        {
            ".pdf" when !avatar && ValidPdf(bytes) => "application/pdf",
            ".png" when ImageSize(bytes, true, avatar) => "image/png",
            ".jpg" or ".jpeg" when ImageSize(bytes, false, avatar) => "image/jpeg",
            _ => throw RuleViolation.Invalid(avatar ? "请选择可解码的 JPG 或 PNG 图片。" : "请选择有效的 PDF、JPG 或 PNG 文件。")
        };
        if (type.StartsWith("image/", StringComparison.Ordinal))
        {
            if (!OperatingSystem.IsWindows())
                throw new RuleViolation(503, "图片解码服务需要 Windows API 主机。");
            Decode(bytes, type);
        }
        return new() { FileName = name, ContentType = type, Bytes = bytes.Length, Content = bytes };
    }

    private static bool ValidPdf(byte[] bytes) => bytes.Length >= 16 && bytes.AsSpan().StartsWith("%PDF-"u8) &&
        bytes.AsSpan(Math.Max(0, bytes.Length - 1024)).LastIndexOf("%%EOF"u8) >= 0;

    private static bool ImageSize(ReadOnlySpan<byte> bytes, bool png, bool avatar)
    {
        var limit = avatar ? 2048 : 4096;
        if (png)
        {
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (bytes.Length < 33 || !bytes.StartsWith(signature) || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
                return false;
            var w = BinaryPrimitives.ReadInt32BigEndian(bytes[16..20]);
            var h = BinaryPrimitives.ReadInt32BigEndian(bytes[20..24]);
            return w > 0 && w <= limit && h > 0 && h <= limit;
        }
        if (bytes.Length < 12 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[^2] != 0xFF || bytes[^1] != 0xD9) return false;
        var pos = 2;
        while (pos + 4 < bytes.Length && bytes[pos++] == 0xFF)
        {
            while (pos < bytes.Length && bytes[pos] == 0xFF) pos++;
            if (pos + 2 >= bytes.Length) return false;
            var marker = bytes[pos++];
            if (marker is 0xD9 or 0xDA || marker == 0) return false;
            if (marker is >= 0xD0 and <= 0xD7 or 0x01) continue;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[pos..]);
            if (length < 2 || pos + length > bytes.Length) return false;
            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
            {
                if (length < 7) return false;
                var h = BinaryPrimitives.ReadUInt16BigEndian(bytes[(pos + 3)..]);
                var w = BinaryPrimitives.ReadUInt16BigEndian(bytes[(pos + 5)..]);
                return w > 0 && w <= limit && h > 0 && h <= limit;
            }
            pos += length;
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static void Decode(byte[] bytes, string type)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            if (image.RawFormat.Guid != (type == "image/png" ? ImageFormat.Png.Guid : ImageFormat.Jpeg.Guid))
                throw RuleViolation.Invalid("图片格式和扩展名不一致。");
            using var decoded = new Bitmap(image);
            _ = decoded.GetPixel(decoded.Width - 1, decoded.Height - 1);
        }
        catch (Exception error) when (error is ArgumentException or ExternalException or OutOfMemoryException)
        {
            throw RuleViolation.Invalid("图片无法解码，请重新导出为 JPG 或 PNG。");
        }
    }
}

public sealed class MediaService(LessonDb db, LessonService lessons, SchoolClock clock, MediaValidator validator)
{
    public async Task<IReadOnlyList<FeedbackAttachmentDto>> ListAsync(int id, Actor actor)
    {
        await RequireFeedbackAsync(id, actor, false);
        return await db.StoredMediaFiles.AsNoTracking().Where(f => f.FeedbackLessonId == id)
            .OrderBy(f => f.Id).Select(f => new FeedbackAttachmentDto(f.Id, f.FileName, f.ContentType, f.Bytes, f.UploadedAt)).ToListAsync();
    }

    public async Task<StoredMedia> ReadAttachmentAsync(int id, int fileId, Actor actor)
    {
        await RequireFeedbackAsync(id, actor, false);
        return await FindAttachmentAsync(id, fileId);
    }

    public async Task<FeedbackAttachmentDto> UploadAsync(int id, Actor actor, IFormFile input, CancellationToken ct)
    {
        await RequireFeedbackAsync(id, actor, true);
        var file = await validator.ReadAsync(input, false, ct);
        await lessons.WriteAsync(async () =>
        {
            await RequireFeedbackAsync(id, actor, true);
            if (await db.StoredMediaFiles.CountAsync(f => f.FeedbackLessonId == id, ct) >= 8)
                throw RuleViolation.Conflict("每份反馈最多上传 8 个附件。");
            file.FeedbackLessonId = id;
            file.UploadedAt = clock.Now;
            db.StoredMediaFiles.Add(file);
            return file;
        });
        return new(file.Id, file.FileName, file.ContentType, file.Bytes, file.UploadedAt);
    }

    public Task DeleteAttachmentAsync(int id, int fileId, Actor actor) => lessons.WriteAsync(async () =>
    {
        await RequireFeedbackAsync(id, actor, true);
        var file = await FindAttachmentAsync(id, fileId);
        db.StoredMediaFiles.Remove(file);
        return file;
    });

    public Task<StoredMedia?> AvatarAsync(int ownerId) => db.StoredMediaFiles.AsNoTracking()
        .SingleOrDefaultAsync(f => f.AvatarAccountId == ownerId);

    public async Task<StoredMedia?> AuthorAvatarAsync(int ownerId)
    {
        if (!await db.Set<FeedbackTemplate>().AnyAsync(t => t.AuthorId == ownerId))
            throw RuleViolation.Missing("模板作者");
        return await AvatarAsync(ownerId);
    }

    public async Task<AvatarDto> ReplaceAvatarAsync(int owner, IFormFile input, CancellationToken ct)
    {
        var file = await validator.ReadAsync(input, true, ct);
        await lessons.WriteAsync(async () =>
        {
            if (!await db.Accounts.AnyAsync(a => a.Id == owner && a.Role == Roles.Teacher && a.IsActive, ct))
                throw RuleViolation.Forbidden();
            var old = await db.StoredMediaFiles.SingleOrDefaultAsync(f => f.AvatarAccountId == owner, ct);
            if (old is not null)
            {
                db.Remove(old);
                await db.SaveChangesAsync(ct);
            }
            file.AvatarAccountId = owner;
            file.UploadedAt = clock.Now;
            db.Add(file);
            return file;
        });
        return new(file.Id, file.UploadedAt);
    }

    public Task ClearAvatarAsync(int owner) => lessons.WriteAsync(async () =>
    {
        var old = await db.StoredMediaFiles.SingleOrDefaultAsync(f => f.AvatarAccountId == owner);
        if (old is not null) db.Remove(old);
        return old;
    });

    private async Task<StoredMedia> FindAttachmentAsync(int id, int fileId) =>
        await db.StoredMediaFiles.SingleOrDefaultAsync(f => f.FeedbackLessonId == id && f.Id == fileId)
            ?? throw RuleViolation.Missing("附件");

    private async Task RequireFeedbackAsync(int id, Actor actor, bool write)
    {
        var row = await db.Lessons.AsNoTracking().Where(l => l.Id == id)
            .Select(l => new { l.TeacherId, Status = l.Feedback == null ? (FeedbackStatus?)null : l.Feedback.Status })
            .SingleOrDefaultAsync() ?? throw RuleViolation.Missing("课节");
        if (write) actor.RequireTeacher(row.TeacherId);
        else actor.RequireAccess(row.TeacherId);
        if (row.Status is null || !actor.IsTeacher && row.Status != FeedbackStatus.Submitted)
            throw RuleViolation.Missing("反馈");
        if (write && row.Status != FeedbackStatus.Draft) throw RuleViolation.Conflict("已提交反馈的附件为只读。");
    }
}

[Route("api/lessons/{lessonId:int}/feedback/attachments")]
public sealed class FeedbackAttachmentsController(MediaService media) : RelayController
{
    [HttpGet]
    public Task<IReadOnlyList<FeedbackAttachmentDto>> List(int lessonId) => media.ListAsync(lessonId, CurrentActor);

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MediaValidator.AttachmentLimit + 16384)]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Upload(int lessonId, IFormFile file, CancellationToken ct)
    {
        var saved = await media.UploadAsync(lessonId, CurrentActor, file, ct);
        return CreatedAtAction(nameof(Download), new { lessonId, fileId = saved.Id }, saved);
    }

    [HttpGet("{fileId:int}")]
    public async Task<IActionResult> Download(int lessonId, int fileId)
    {
        var file = await media.ReadAttachmentAsync(lessonId, fileId, CurrentActor);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpDelete("{fileId:int}")]
    [Authorize(Roles = Roles.Teacher)]
    public async Task<IActionResult> Delete(int lessonId, int fileId)
    {
        await media.DeleteAttachmentAsync(lessonId, fileId, CurrentActor);
        return NoContent();
    }
}

[Route("api/me/avatar")]
[Authorize(Roles = Roles.Teacher)]
public sealed class TeacherAvatarController(MediaService media) : RelayController
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var file = await media.AvatarAsync(CurrentActor.Id);
        Response.Headers.CacheControl = "no-store";
        return file is null ? NoContent() : File(file.Content, file.ContentType);
    }

    [HttpPut]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MediaValidator.AvatarLimit + 16384)]
    public Task<AvatarDto> Replace(IFormFile file, CancellationToken ct) => media.ReplaceAvatarAsync(CurrentActor.Id, file, ct);

    [HttpDelete]
    public async Task<IActionResult> Clear()
    {
        await media.ClearAvatarAsync(CurrentActor.Id);
        return NoContent();
    }
}
