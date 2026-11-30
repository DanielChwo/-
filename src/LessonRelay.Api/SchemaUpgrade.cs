using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace LessonRelay.Api;

internal static class SchemaUpgrade
{
    // The V0.1 database was created with EnsureCreated and has no EF migration history.
    // Run this upgrade under the same MySQL advisory lock as startup seeding.
    public static async Task ApplyAsync(LessonDb db)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS `LessonRelaySchema` (`Version` int NOT NULL PRIMARY KEY)
            """);
        var revisions = await db.Database.SqlQueryRaw<int>("SELECT Version AS Value FROM LessonRelaySchema").ToListAsync();
        if (revisions.Contains(4)) return;

        var upgradeLegacy = !revisions.Contains(2);
        if (upgradeLegacy) await UpgradeLegacyColumnsAsync(db);
        await AddColumnsAsync(db, "Feedback", ("NextFocus", "varchar(3000) NOT NULL DEFAULT ''"));
        await SyncStructureAsync(db);
        await AddColumnsAsync(db, "ContactChallenges", ("IssuedAuthVersion", "int NULL"));
        await FeedbackTemplateDefaults.SeedAsync(db);
        if (upgradeLegacy)
        {
            await BackfillCatalogAsync(db, copyAvailability: true);
            await db.Database.ExecuteSqlRawAsync("INSERT INTO LessonRelaySchema (Version) VALUES (2)");
        }
        if (!revisions.Contains(3)) await db.Database.ExecuteSqlRawAsync("INSERT INTO LessonRelaySchema (Version) VALUES (3)");
        await db.Database.ExecuteSqlRawAsync("INSERT INTO LessonRelaySchema (Version) VALUES (4)");
    }

    private static async Task UpgradeLegacyColumnsAsync(LessonDb db)
    {
        await AddColumnsAsync(db, "Accounts",
            ("Email", "varchar(254) NULL"), ("IsActive", "tinyint(1) NOT NULL DEFAULT 1"),
            ("EmailVerifiedAt", "datetime(6) NULL"), ("Phone", "varchar(16) NULL"),
            ("PhoneVerifiedAt", "datetime(6) NULL"), ("AuthVersion", "int NOT NULL DEFAULT 1"));
        await AddColumnsAsync(db, "Students", ("StudentNumber", "varchar(32) NULL"),
            ("StudyStatus", "int NOT NULL DEFAULT 0"));
        await AddColumnsAsync(db, "Lessons", ("IsLeavePending", "tinyint(1) NOT NULL DEFAULT 0"),
            ("CreatedById", "int NULL"), ("CancelledById", "int NULL"), ("CancelledAt", "datetime(6) NULL"));
        await AddColumnsAsync(db, "Reschedules", ("TeacherReadAt", "datetime(6) NULL"));
        await AddColumnsAsync(db, "Feedback", ("DeliveredAt", "datetime(6) NULL"), ("DeliveredById", "int NULL"));

        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Accounts SET Email = CONCAT(Username, '@lessonrelay.example'), EmailVerifiedAt = UTC_TIMESTAMP() + INTERVAL 8 HOUR
            WHERE Email IS NULL
            """);
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Students SET StudentNumber = CONCAT('S-', Id) WHERE StudentNumber IS NULL OR StudentNumber = ''
            """);
        if (await ExistsAsync(db, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @name AND IS_NULLABLE = 'YES'",
            "Students", "StudentNumber"))
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Students MODIFY COLUMN StudentNumber varchar(32) NOT NULL");
    }

    private static async Task SyncStructureAsync(LessonDb db)
    {
        var model = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());
        var generator = db.GetService<IMigrationsSqlGenerator>();
        foreach (var operation in operations.OfType<CreateTableOperation>())
        {
            if (!await ExistsAsync(db, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table",
                operation.Name))
                await ExecuteAsync(db, generator, model, operation);
        }

        foreach (var operation in operations.OfType<CreateIndexOperation>())
        {
            if (!await ExistsAsync(db, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND INDEX_NAME = @name",
                operation.Table, operation.Name))
                await ExecuteAsync(db, generator, model, operation);
        }

        foreach (var table in operations.OfType<CreateTableOperation>())
        {
            foreach (var foreignKey in table.ForeignKeys)
            {
                if (!await ExistsAsync(db, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME = @table AND CONSTRAINT_NAME = @name",
                    table.Name, foreignKey.Name))
                    await ExecuteAsync(db, generator, model, foreignKey);
            }
        }

    }

    public static async Task BackfillCatalogAsync(LessonDb db, bool copyAvailability)
    {
        if (copyAvailability)
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO AvailabilityWindows (TeacherId, `Start`, `End`)
                SELECT DISTINCT l.TeacherId, l.`Start`, l.`End` FROM Lessons l
                WHERE l.IsCancelled = 0 AND NOT EXISTS
                    (SELECT 1 FROM AvailabilityWindows a WHERE a.TeacherId = l.TeacherId
                     AND a.`Start` <= l.`Start` AND a.`End` >= l.`End`)
                """);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO AvailabilityWindows (StudentId, `Start`, `End`)
                SELECT DISTINCT l.StudentId, l.`Start`, l.`End` FROM Lessons l
                WHERE l.IsCancelled = 0 AND NOT EXISTS
                    (SELECT 1 FROM AvailabilityWindows a WHERE a.StudentId = l.StudentId
                     AND a.`Start` <= l.`Start` AND a.`End` >= l.`End`)
                """);
        }
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO TeacherProfiles (TeacherId, TeacherNumber, SchedulingNotes)
            SELECT a.Id, CONCAT('T-', a.Id), '' FROM Accounts a
            WHERE a.Role = 'Teacher' AND NOT EXISTS (SELECT 1 FROM TeacherProfiles p WHERE p.TeacherId = a.Id)
            """);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO TeacherSubjects (TeacherId, Name)
            SELECT DISTINCT l.TeacherId, l.Subject FROM Lessons l
            WHERE NOT EXISTS (SELECT 1 FROM TeacherSubjects s WHERE s.TeacherId = l.TeacherId AND s.Name = l.Subject)
            """);
    }

    private static async Task AddColumnsAsync(LessonDb db, string table, params (string Name, string Definition)[] columns)
    {
        foreach (var (name, definition) in columns)
        {
            if (await ExistsAsync(db, "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @table AND COLUMN_NAME = @name",
                table, name)) continue;
            // Identifiers and SQL types are supplied only by the upgrade definitions above.
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"ALTER TABLE `{table}` ADD COLUMN `{name}` {definition}";
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task ExecuteAsync(LessonDb db, IMigrationsSqlGenerator generator, IModel model, MigrationOperation operation)
    {
        foreach (var migrationCommand in generator.Generate([operation], model))
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = migrationCommand.CommandText;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<bool> ExistsAsync(LessonDb db, string sql, string table, string? name = null)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        AddParameter(command, "@table", table);
        if (name is not null) AddParameter(command, "@name", name);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) != 0;
    }

    private static void AddParameter(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
