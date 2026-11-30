using System.ComponentModel.DataAnnotations;
using LessonRelay.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LessonRelay.Api;

public sealed class FeedbackTemplate
{
    public int Id { get; set; }
    public int? AuthorId { get; set; }
    public string AuthorName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Content { get; set; } = "";
    public string Performance { get; set; } = "";
    public string Homework { get; set; } = "";
    public string? NextFocus { get; set; }
}

public sealed class TemplateFavorite
{
    public int TemplateId { get; set; }
    public int AccountId { get; set; }
}

public sealed partial class LessonDb
{
    private static void ConfigureTemplates(ModelBuilder model)
    {
        var template = model.Entity<FeedbackTemplate>();
        template.ToTable("FeedbackTemplates");
        template.Property(t => t.Title).HasMaxLength(100);
        template.Property(t => t.Scenario).HasMaxLength(200);
        template.Property(t => t.Subject).HasMaxLength(80);
        template.HasIndex(t => t.Subject);
        template.HasOne<Account>().WithMany().HasForeignKey(t => t.AuthorId).OnDelete(DeleteBehavior.SetNull);

        var favorite = model.Entity<TemplateFavorite>();
        favorite.ToTable("TemplateFavorites");
        favorite.HasKey(f => new { f.AccountId, f.TemplateId });
        favorite.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Cascade);
        favorite.HasOne<FeedbackTemplate>().WithMany().HasForeignKey(f => f.TemplateId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal static class FeedbackTemplateDefaults
{
    public static async Task SeedAsync(LessonDb db)
    {
        if (await db.Set<FeedbackTemplate>().AnyAsync(t => t.Id == -1)) return;
        db.AddRange(
            new FeedbackTemplate
            {
                Id = -1, Title = "雅思写作 Task 2 论证反馈", Scenario = "议论文观点、段落论证与例证复盘",
                Subject = "雅思写作", AuthorName = "课有回响",
                Content = "## 课堂内容\n- 识别题目立场\n- 练习主题句与例证衔接",
                Performance = "已完成观点清单。请补充本节具体表现与原句。",
                Homework = "- 重写一段论证\n- 标注主题句、解释和例证",
                NextFocus = "复查段落逻辑和例证是否回应题意"
            },
            new FeedbackTemplate
            {
                Id = -2, Title = "雅思口语 Part 2 模拟反馈", Scenario = "个人陈述、流利度与发音练习",
                Subject = "雅思口语", AuthorName = "课有回响",
                Content = "## 课堂内容\n- 准备话题提纲\n- 进行两分钟模拟陈述",
                Performance = "请记录本节的停顿、词汇选择和发音例子。",
                Homework = "录制一次两分钟回答并自查长停顿。",
                NextFocus = "练习细节展开与连接词"
            },
            new FeedbackTemplate
            {
                Id = -3, Title = "雅思阅读定位反馈", Scenario = "同义替换、扫描定位及错题归因",
                Subject = "雅思阅读", AuthorName = "课有回响",
                Content = "## 课堂内容\n- 圈出题干关键词\n- 复盘证据句与同义替换",
                Performance = "请补充已掌握的方法和需要复练的题型。",
                Homework = "完成一篇阅读并为错题标注证据句。"
            });
        await db.SaveChangesAsync();
    }
}

[Route("api/feedback-templates")]
[Authorize(Roles = Roles.Teacher)]
public sealed class FeedbackTemplatesController(LessonDb db, LessonService lessons, MediaService media) : RelayController
{
    [HttpGet]
    public async Task<IReadOnlyList<FeedbackTemplateDto>> List([MaxLength(100)] string? search,
        [MaxLength(80)] string? subject, bool favorites = false)
    {
        var user = CurrentActor.Id;
        var term = search?.Trim() ?? "";
        var topic = subject?.Trim() ?? "";
        var records = db.Set<FeedbackTemplate>().AsNoTracking()
            .Where(t => term == "" || t.Title.Contains(term) || t.Scenario.Contains(term))
            .Where(t => topic == "" || t.Subject == topic);
        if (favorites)
            records = records.Where(t => db.Set<TemplateFavorite>().Any(f => f.AccountId == user && f.TemplateId == t.Id));
        return await records.OrderBy(t => t.AuthorId != null).ThenBy(t => t.Title).ThenBy(t => t.Id)
            .Select(t => new FeedbackTemplateDto(t.Id, t.Title, t.Scenario, t.Subject, t.Content, t.Performance, t.Homework,
                t.NextFocus, t.AuthorId, t.AuthorName, db.Set<TemplateFavorite>().Any(f => f.AccountId == user && f.TemplateId == t.Id)))
            .ToListAsync();
    }

    [HttpPost]
    public async Task<ActionResult<FeedbackTemplateDto>> Create(FeedbackTemplateInput input)
    {
        var id = CurrentActor.Id;
        var template = await lessons.WriteAsync(async () =>
        {
            var author = await db.Accounts.SingleAsync(a => a.Id == id);
            var record = new FeedbackTemplate
            {
                AuthorId = author.Id, AuthorName = author.Name, Title = input.Title.Trim(), Scenario = input.Scenario.Trim(),
                Subject = input.Subject.Trim(), Content = input.Content.Trim(), Performance = input.Performance.Trim(),
                Homework = input.Homework.Trim(), NextFocus = input.NextFocus?.Trim()
            };
            db.Add(record);
            return record;
        });
        return StatusCode(201, new FeedbackTemplateDto(template.Id, template.Title, template.Scenario, template.Subject,
            template.Content, template.Performance, template.Homework, template.NextFocus, template.AuthorId, template.AuthorName, false));
    }

    [HttpPut("{id:int}/favorite")]
    public Task<IActionResult> Favorite(int id) => SetFavoriteAsync(id, true);

    [HttpDelete("{id:int}/favorite")]
    public Task<IActionResult> Unfavorite(int id) => SetFavoriteAsync(id, false);

    [HttpGet("authors/{id:int}/avatar")]
    public async Task<IActionResult> AuthorAvatar(int id)
    {
        var file = await media.AuthorAvatarAsync(id);
        Response.Headers.CacheControl = "no-store";
        return file is null ? NoContent() : File(file.Content, file.ContentType);
    }

    private async Task<IActionResult> SetFavoriteAsync(int id, bool add)
    {
        var user = CurrentActor.Id;
        await lessons.WriteAsync(async () =>
        {
            if (!await db.Set<FeedbackTemplate>().AnyAsync(t => t.Id == id)) throw RuleViolation.Missing("模板");
            var favorite = await db.Set<TemplateFavorite>().FindAsync(user, id);
            if (add && favorite is null) db.Add(new TemplateFavorite { AccountId = user, TemplateId = id });
            else if (!add && favorite is not null) db.Remove(favorite);
            return add;
        });
        return NoContent();
    }
}
