using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using StoryPlatform.Application.Features.CreatorAssistance.DTOs;
using StoryPlatform.Contracts.AI.CreatorAssistance;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Enums;
using StoryPlatform.UnitTests.Features.ListeningInteractions;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class SeedDataAlignmentTests
{
    [Fact]
    public void ChildRoadmapEnrollmentSeed_MatchesTheStatusOfItsCopiedSteps_AndTheRunnerAcceptsThreeDigitOrders()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var database = Path.Combine(root!.FullName, "Database");

        var runner = File.ReadAllText(Path.Combine(database, "Seed-Database.ps1"));
        Assert.Contains(@"(?<order>\d{2,3})", runner);

        var sql = File.ReadAllText(Path.Combine(database, "Seed", "96_child_roadmap_enrollments.sql"));
        Assert.Contains("INSERT INTO child_roadmap_enrollments", sql);
        // Bé An (1) có bước chờ chép từ bộ 5 trong khi đang đọc truyện khác: NotStarted. Bé Chi (3) có bước mở chép từ bộ 5: InProgress.
        Assert.Matches(@"\(1, 1, 5, 'NotStarted'", sql);
        Assert.Matches(@"\(2, 3, 5, 'InProgress'", sql);
        Assert.Contains(@"UPDATE child_roadmap_items SET ""EnrollmentId"" = 1 WHERE ""Id"" = 4", sql);
        Assert.Contains(@"UPDATE child_roadmap_items SET ""EnrollmentId"" = 2 WHERE ""Id"" = 5", sql);
    }
    // Kỹ năng seed của bộ mẫu phải có trong danh mục, đúng tuổi + lĩnh vực của bộ; tương tác trọng tâm thuộc kỹ năng của bộ.
    [Fact]
    public void RoadmapSkillSeed_UsesCatalogSkillsOfEachRoadmapsAgeAndDomain_AndFocusBelongsToThoseSkills()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var seed = Path.Combine(root!.FullName, "Database", "Seed");

        var roadmaps = Regex.Matches(File.ReadAllText(Path.Combine(seed, "40_reading_roadmaps.sql")),
                @"\n\s*\((\d+), '[^']*', '[^']*', '[^']*', \d+,[\s\S]*?(\d+), '(\w+)', '[^']*'\)")
            .ToDictionary(m => int.Parse(m.Groups[1].Value),
                m => (Age: int.Parse(m.Groups[2].Value), Domain: Enum.Parse<SkillDomain>(m.Groups[3].Value)));
        Assert.Equal(14, roadmaps.Count);

        var skillRows = Regex.Matches(File.ReadAllText(Path.Combine(seed, "95_reading_roadmap_skills.sql")),
            @"\(\d+, (\d+), '(\w+)'").Select(m => (Roadmap: int.Parse(m.Groups[1].Value), Code: m.Groups[2].Value)).ToList();
        Assert.Equal(16, skillRows.Count);
        foreach (var (roadmapId, code) in skillRows)
        {
            var skill = StoryPlatform.Application.Features.RoadmapTemplates.RoadmapSkillCatalog.Find(code);
            Assert.NotNull(skill);
            Assert.Equal(roadmaps[roadmapId], (skill!.Age, skill.Domain));
        }

        var itemRows = Regex.Matches(File.ReadAllText(Path.Combine(seed, "41_reading_roadmap_items.sql")),
            @"\(\d+, (\d+), \d+, \d+, \d+, NOW\(\) - INTERVAL '[^']*', false, (NULL|'\w+'), (NULL|'(\w+)')\)");
        Assert.Equal(13, itemRows.Count);
        foreach (System.Text.RegularExpressions.Match row in itemRows.Where(m => m.Groups[4].Success))
        {
            var allowed = StoryPlatform.Application.Features.RoadmapTemplates.RoadmapSkillCatalog.TypesFor(
                skillRows.Where(s => s.Roadmap == int.Parse(row.Groups[1].Value)).Select(s => s.Code));
            Assert.Contains(Enum.Parse<ListeningInteractionType>(row.Groups[4].Value), allowed);
        }

        var fixtureRows = Regex.Matches(File.ReadAllText(Path.Combine(seed, "41_reading_roadmap_items.sql")),
                @"\((8|9|10|11|12|13|14),\s*(\d+),\s*([123]),\s*'(\w+)'\)")
            .Select(m => (Roadmap: int.Parse(m.Groups[1].Value), Story: int.Parse(m.Groups[2].Value),
                Position: int.Parse(m.Groups[3].Value), Focus: Enum.Parse<ListeningInteractionType>(m.Groups[4].Value)))
            .ToList();
        Assert.Equal(21, fixtureRows.Count);
        foreach (var group in fixtureRows.GroupBy(row => row.Roadmap))
        {
            Assert.Equal([1, 2, 3], group.OrderBy(row => row.Position).Select(row => row.Position));
            Assert.Equal(3, group.Select(row => row.Story).Distinct().Count());
            var allowed = StoryPlatform.Application.Features.RoadmapTemplates.RoadmapSkillCatalog.TypesFor(
                skillRows.Where(s => s.Roadmap == group.Key).Select(s => s.Code));
            Assert.All(group, row => Assert.Contains(row.Focus, allowed));
        }
    }

    // Seed của truyện 900 phải qua đúng luật mà bộ sinh dùng (cùng văn bản truyện với ListeningTestStory).
    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void ListeningSeed_PassesTheRulesOfItsAge(int age)
    {
        var inserts = ReadInserts();
        var content = ListeningTestStory.Content;
        if (age is 9 or 10)
        {
            var raw = Rows(inserts, "story_versions").Single(row => row["Id"] == (age == 10 ? "903" : "902"))["Content"];
            Assert.StartsWith("E'", raw);
            content = raw[2..^1].Replace("\\n", "\n", StringComparison.Ordinal).Replace("''", "'", StringComparison.Ordinal);
        }
        var blocks = new StoryBlockParser().Parse(content);
        Assert.Equal(age == 9 ? [98, 201, 341, 442, 529, 611] : age == 10 ? [187, 331, 468, 606, 730, 801] : [44, 148, 197, 231, 256, 296],
            blocks.Select(b => b.EndOffset));
        var optionRows = Rows(inserts, "listening_interaction_options");
        string? Text(Dictionary<string, string> row, string column) => row.TryGetValue(column, out var raw) ? StringLiteral(raw) : null;
        int? Number(Dictionary<string, string> row, string column) =>
            row.TryGetValue(column, out var raw) && int.TryParse(raw, out var value) ? value : null;
        var interactions = Rows(inserts, "listening_interactions")
            .Where(row => row.TryGetValue("TargetAge", out var value) && value == age.ToString()).ToArray();
        Assert.Equal(5, interactions.Length);
        foreach (var row in interactions)
        {
            var id = int.Parse(row["Id"]);
            var type = Enum.Parse<ListeningInteractionType>(Text(row, "Type")!);
            var anchor = Number(row, "AnchorOffset")!.Value;
            var options = optionRows.Where(option => int.Parse(option["ListeningInteractionId"]) == id)
                .OrderBy(option => int.Parse(option["SortOrder"])).Select(option => new ListeningOptionDraft
                {
                    Text = Text(option, "Text")!, Feedback = Text(option, "Feedback"), Counterpoint = Text(option, "Counterpoint"), IsMatch = option["IsMatch"] == "true",
                    CorrectOrder = Number(option, "CorrectOrder"), SourceQuote = Text(option, "SourceQuote"),
                    SourceStart = Number(option, "SourceStart"), SourceEnd = Number(option, "SourceEnd"),
                    ImageDescription = Text(option, "ImageDescription"),
                    Speaker = Text(option, "Speaker"), Emotion = Text(option, "Emotion"),
                    Role = option.TryGetValue("Role", out var role) ? Enum.Parse<ListeningOptionRole>(StringLiteral(role)!) : ListeningOptionRole.None,
                    BlockId = Number(option, "SourceStart") is { } start
                        ? blocks.Last(block => block.EndOffset - block.Text.Length <= start).BlockId : null
                }).ToArray();
            var draft = new ListeningInteractionDraft
            {
                Type = type, TargetAge = age, AnchorBlockId = blocks.Single(b => b.EndOffset == anchor).BlockId,
                Kind = Text(row, "Kind") is { } kind ? Enum.Parse<CheckpointKind>(kind) : null,
                Prompt = Text(row, "Prompt"), SourceQuote = Text(row, "SourceQuote"), CharacterName = Text(row, "CharacterName"),
                Explanation = Text(row, "Explanation"), HiddenWord = Text(row, "HiddenWord"),
                RelationsJson = Text(row, "RelationsJson"), LayoutJson = Text(row, "LayoutJson"),
                BlankIndex = Number(row, "BlankIndex"), TargetLabel = Text(row, "TargetLabel"),
                AcceptedOrdersJson = Text(row, "AcceptedOrdersJson"), MatchFeedback = Text(row, "MatchFeedback"),
                NoMatchFeedback = Text(row, "NoMatchFeedback"), WaitFeedback = Text(row, "WaitFeedback"), Options = options
            };
            var mapped = ListeningInteractionMapper.Resolve([draft], content, blocks);
            var context = ListeningTestStory.Context(type, 1, age >= 9 ? AgeBand.Age_9_10 : AgeBand.Age_6_8)
                with { TargetAge = age, Content = content, Blocks = blocks, GroundingSource = content, Zones = [] };
            var errors = mapped.Errors.Concat(ListeningInteractionRules.Validate(mapped.Items, context)).Select(e => $"{e.Code}@{e.Field}").ToArray();
            Assert.True(errors.Length == 0, $"seed interaction {id} ({type}, age {age}) violates: {string.Join(", ", errors)}");
        }
    }

    [Fact]
    public void Age7Seed_HasFiveInteractionsAndTwelveOptions()
    {
        var inserts = ReadInserts();
        var interactions = Rows(inserts, "listening_interactions")
            .Where(row => row.TryGetValue("TargetAge", out var age) && age == "7").OrderBy(row => int.Parse(row["Id"])).ToArray();
        Assert.Equal(["930", "931", "932", "933", "934"], interactions.Select(row => row["Id"]));
        Assert.Equal(["PictureSearch", "TrueFalse", "SentenceBuilder", "FollowAction", "EventOrdering"],
            interactions.Select(row => StringLiteral(row["Type"])));
        Assert.Equal(["44", "148", "197", "231", "256"], interactions.Select(row => row["AnchorOffset"]));
        var options = Rows(inserts, "listening_interaction_options")
            .Where(row => int.TryParse(row["Id"], out var id) && id is >= 930 and <= 941).ToArray();
        Assert.Equal(12, options.Length);
        Assert.Equal(["Item", "Item", "Target"], options.Where(row => row["ListeningInteractionId"] == "933")
            .OrderBy(row => int.Parse(row["Id"])).Select(row => StringLiteral(row["Role"])));
    }

    [Fact]
    public void Age8Seed_HasTheFivePlannedInteractionsInTheirZones()
    {
        var inserts = ReadInserts();
        var interactions = Rows(inserts, "listening_interactions")
            .Where(row => row.TryGetValue("TargetAge", out var age) && age == "8").OrderBy(row => int.Parse(row["Id"])).ToArray();
        Assert.Equal(["935", "936", "937", "938", "939"], interactions.Select(row => row["Id"]));
        Assert.Equal(["InferenceQuestion", "AlternateReading", "SceneTitle", "ThoughtBubble", "CauseEffect"],
            interactions.Select(row => StringLiteral(row["Type"])));
        // Đúng vùng của planner: suy luận P1, đọc luân phiên P2 (đoạn thoại), đặt tên P3, bong bóng P5 (muộn nhất), nối nguyên nhân P4.
        Assert.Equal(["44", "148", "197", "256", "231"], interactions.Select(row => row["AnchorOffset"]));
        var plan = ListeningInteractionPlanner.Create(8, ListeningTestStory.Blocks);
        Assert.Equal(["AlternateReading", "InferenceQuestion", "SceneTitle", "ThoughtBubble", "CauseEffect"], plan.Items.Select(x => x.Type.ToString()));
        var options = Rows(inserts, "listening_interaction_options")
            .Where(row => int.TryParse(row["Id"], out var id) && id is >= 942 and <= 961).ToArray();
        Assert.Equal(20, options.Length);
        Assert.Equal(["Clue", "Clue", "Clue"], options.Where(row => row["ListeningInteractionId"] == "935" && StringLiteral(row["Role"]) == "Clue")
            .Select(row => StringLiteral(row["Role"])));
        Assert.Equal(["Thỏ", "Bác Gấu"], options.Where(row => row["ListeningInteractionId"] == "936").OrderBy(row => int.Parse(row["Id"]))
            .Select(row => StringLiteral(row["Speaker"])));
        Assert.Equal(["vui", "sợ", "háo hức"], options.Where(row => row["ListeningInteractionId"] == "938").OrderBy(row => int.Parse(row["Id"]))
            .Select(row => StringLiteral(row["Emotion"])));
    }

    [Fact]
    public void SeedExplicitIds_AreUniqueAcrossAllInsertsForEachTable()
    {
        // ON CONFLICT DO NOTHING must not silently discard another feature's fixture.
        foreach (var table in ReadInserts().GroupBy(insert => insert.Table))
        {
            var duplicates = table.SelectMany(insert => insert.Rows.Select(row =>
                    (Id: row.GetValueOrDefault("Id", row.GetValueOrDefault("StoryVersionId", "derived")), File: insert.File)))
                .GroupBy(row => row.Id)
                .Where(group => group.Count() > 1)
                .Select(group => $"Id={group.Key} in [{string.Join(", ", group.Select(row => row.File))}]");
            Assert.True(!duplicates.Any(), $"{table.Key}: duplicate seed IDs: {string.Join("; ", duplicates)}");
        }
    }

    [Fact]
    public void SeedParentOperations_ReferencePrivateParentStoryAndMatchingVersion()
    {
        var inserts = ReadInserts();
        foreach (var operation in Rows(inserts, "parent_story_operations"))
        {
            var story = Assert.Single(Rows(inserts, "stories"), row => row["Id"] == operation["StoryId"]);
            var version = Assert.Single(Rows(inserts, "story_versions"), row => row["Id"] == operation["StoryVersionId"]);
            Assert.Equal("Parent", StringLiteral(story["Scope"]));
            Assert.Equal("Manual", StringLiteral(story["Source"]));
            Assert.Equal("false", story["IsPublished"]);
            Assert.Equal(story["AuthorUserId"], operation["ActorUserId"]);
            Assert.Equal(story["ChildProfileId"], operation["ChildProfileId"]);
            Assert.Equal(story["Id"], version["StoryId"]);
            Assert.Equal(story["Content"], version["Content"]);
            Assert.Equal("true", version["IsCurrent"]);
            using var result = JsonDocument.Parse(StringLiteral(operation["ResultJson"])!);
            Assert.Equal(int.Parse(version["Id"]), result.RootElement.GetProperty("storyVersionId").GetInt32());
            Assert.False(result.RootElement.GetProperty("canPrepare").GetBoolean());
        }
    }

    [Fact]
    public void SeedManifest_has_one_target_table_per_file_matching_runner_contract()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.GetFiles(Path.Combine(root.FullName, "Database", "Seed"), "*.sql")
            .OrderBy(x => int.Parse(Path.GetFileName(x).Split('_')[0])).ToArray();
        for (var index = 0; index < files.Length; index++)
        {
            var name = Path.GetFileName(files[index]);
            var match = Regex.Match(name, @"^(?<order>\d{2,3})_(?<table>[a-z][a-z0-9_]*)\.sql$");
            Assert.True(match.Success, name);
            Assert.Equal(index + 1, int.Parse(match.Groups["order"].Value));
            // Same pattern as Seed-Database.ps1:Get-SeedTableName, including quoted identifiers.
            var inserts = Regex.Matches(File.ReadAllText(files[index]),
                "(?im)^\\s*INSERT\\s+INTO\\s+(?:\"(?<quoted>[a-z][a-z0-9_]*)\"|(?<plain>[a-z][a-z0-9_]*))");
            var tables = inserts.Select(x => x.Groups["quoted"].Success ? x.Groups["quoted"].Value : x.Groups["plain"].Value)
                .Distinct(StringComparer.Ordinal).ToArray();
            Assert.Equal(match.Groups["table"].Value, Assert.Single(tables));
        }
    }

    [Fact]
    public void SeedAssistance_ClosedTaskKeepsSourceContextAndReplayReceiptsConsistent()
    {
        var inserts = ReadInserts();
        var task = Assert.Single(Rows(inserts, "story_assistance_tasks"));
        var step = Assert.Single(Rows(inserts, "story_assistance_steps"));
        var sourceStory = Assert.Single(Rows(inserts, "stories"), s => s["Id"] == task["StoryId"]);
        var sourceVersion = Assert.Single(Rows(inserts, "story_versions"), v => v["Id"] == task["SourceVersionId"]);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        T Read<T>(Dictionary<string, string> row, string key) => JsonSerializer.Deserialize<T>(StringLiteral(row[key])!, json)!;
        string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, json))));
        var context = Read<CreateAssistanceTaskRequest>(task, "ContextJson");
        var creation = Read<AssistanceTaskDto>(task, "CreateResponseJson");
        var command = Read<AssistanceCommand>(step, "InputJson");
        var receipt = Read<AssistanceCommandResult>(step, "ResponseJson");

        Assert.Equal("Creator", StringLiteral(sourceStory["Scope"]));
        Assert.Equal(sourceStory["AuthorUserId"], task["OwnerUserId"]);
        Assert.Equal(task["StoryId"], sourceVersion["StoryId"]);
        Assert.Equal("true", sourceVersion["IsCurrent"]);
        Assert.Equal(int.Parse(sourceVersion["Id"]), context.BaseVersionId);
        Assert.Equal(StringLiteral(sourceVersion["Title"]), context.EditorSnapshot.Title);
        Assert.Equal(StringLiteral(sourceVersion["Content"]), context.EditorSnapshot.Content);
        var revisionExpression = Regex.Match(sourceStory["AuthoringRevisionToken"], @"^md5\('([^']+)'\)$");
        Assert.True(revisionExpression.Success);
        var revision = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(revisionExpression.Groups[1].Value))).ToLowerInvariant();
        Assert.Equal(revision, context.RevisionToken);
        Assert.Equal(revision, StringLiteral(task["SourceRevisionToken"]));
        Assert.Equal(context.OperationId, StringLiteral(task["CreateOperationId"]));
        Assert.Equal(Hash(context), StringLiteral(task["CreateRequestHash"]));
        var snapshotHash = Hash(new[] { context.EditorSnapshot.Title, context.EditorSnapshot.Content });
        Assert.Equal(snapshotHash, StringLiteral(task["SnapshotHash"]));
        AssistanceValidation.ValidateTarget(context.EntryPoint, context.EditorSnapshot, context.Target);
        AssistanceValidation.ValidateConstraints(context.Constraints);

        Assert.Equal(int.Parse(task["Id"]), creation.TaskId);
        Assert.Equal(context.EditorSnapshot, creation.Snapshot);
        Assert.Equal(context.Target, creation.Target);
        Assert.Equal("Open", creation.Status); // A create replay returns its original historical receipt.
        Assert.Equal(command.ExpectedTaskRevision, creation.TaskRevision);
        Assert.Equal(snapshotHash, creation.SnapshotHash);
        Assert.Equal("Closed", StringLiteral(task["Status"]));
        Assert.Equal("NULL", task.GetValueOrDefault("ActiveOperationId", "NULL"));
        Assert.Equal("NULL", task.GetValueOrDefault("LeaseExpiresAt", "NULL"));
        Assert.Equal(task["Id"], step["TaskId"]);
        Assert.Equal(task["LastSequence"], step["Sequence"]);
        Assert.Equal(Hash(new { kind = "Close", request = (object)command }), StringLiteral(step["RequestHash"]));
        Assert.Equal(command.OperationId, StringLiteral(step["OperationId"]));
        Assert.Equal(command.ExpectedTaskRevision + 1, int.Parse(task["TaskRevision"]));
        Assert.Equal(int.Parse(task["TaskRevision"]), receipt.TaskRevision);
        Assert.Equal(receipt.TaskRevision, receipt.Step.ResultingTaskRevision);
        Assert.Equal(int.Parse(step["Id"]), receipt.StepId);
        Assert.Equal(creation.TaskId, receipt.TaskId);
        Assert.Equal("Closed", receipt.Status);
        Assert.False(receipt.IsRunning);
        Assert.Equal("Close", receipt.Step.Kind);
        Assert.Equal("Succeeded", receipt.Step.Status);
        Assert.Null(receipt.Step.Result);
        Assert.Equal("NULL", step["OutputJson"]);
        Assert.Equal("NULL", step.GetValueOrDefault("Provider", "NULL"));
        Assert.Equal(snapshotHash, receipt.SnapshotHash);
    }
    private sealed record Insert(string File, string Table, string[] Columns, List<Dictionary<string, string>> Rows, bool Derived);

    [Fact]
    public void SeedInserts_MatchCurrentColumnsRequiredValuesEnumsAndForeignKeys()
    {
        // Metadata and SQL text only: this test never connects to or seeds a database.
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=metadata_only;Username=unused;Password=unused").Options);
        var model = db.GetService<IDesignTimeModel>().Model.GetRelationalModel();
        var inserts = ReadInserts();
        // Seeded at application startup by AuthoringGuideCatalogSeeder, PermissionCatalogSeeder and SystemSettingSeeder, not by SQL seed files.
        string[] seededByCode = ["authoring_guide_catalog_versions", "authoring_guide_catalogs",
            "authoring_guide_items", "authoring_guide_placeholders", "roles", "permissions", "role_permissions",
            "system_settings", "system_setting_histories"];
        // Khóa Data Protection do ứng dụng tự sinh lúc chạy; seed khóa vào SQL sẽ đưa khóa vào mã nguồn.
        // Suggestions are created only on a creator request and count towards the finding limit.
        string[] generatedAtRuntime = ["data_protection_keys", "moderation_finding_suggestions"];
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var runner = File.ReadAllText(Path.Combine(root!.FullName, "Database", "Seed-Database.ps1"));
        var runtimeExclusions = Regex.Match(runner, @"\$generatedAtRuntime\s*=\s*@\((?<tables>[^)]*)\)");
        Assert.True(runtimeExclusions.Success, "Seed runner must declare its runtime-generated table exclusions.");
        var runnerRuntimeTables = Regex.Matches(runtimeExclusions.Groups["tables"].Value, "'([^']+)'")
            .Select(match => match.Groups[1].Value).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(generatedAtRuntime.OrderBy(name => name, StringComparer.Ordinal).ToArray(), runnerRuntimeTables);
        var modelTables = model.Tables.Select(t => t.Name)
            .Where(name => !seededByCode.Contains(name) && !generatedAtRuntime.Contains(name))
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var seedTables = inserts.Select(i => i.Table).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var missingInserts = modelTables.Except(seedTables, StringComparer.Ordinal).ToArray();
        var extraInserts = seedTables.Except(modelTables, StringComparer.Ordinal).ToArray();
        Assert.True(modelTables.SequenceEqual(seedTables, StringComparer.Ordinal),
            $"Seed coverage mismatch. Missing seed INSERTs: [{string.Join(", ", missingInserts)}]. " +
            $"Seed INSERTs for unknown tables: [{string.Join(", ", extraInserts)}]. " +
            $"Model tables ({modelTables.Length}): [{string.Join(", ", modelTables)}]. " +
            $"Seed tables ({seedTables.Length}): [{string.Join(", ", seedTables)}].");
        foreach (var insert in inserts)
        {
            var table = model.Tables.Single(t => t.Name == insert.Table);
            foreach (var name in insert.Columns)
                Assert.NotNull(table.FindColumn(name));
            foreach (var column in table.Columns)
            {
                var properties = column.PropertyMappings.Select(m => m.Property).ToArray();
                var needsValue = !column.IsNullable && properties.All(p => p.ValueGenerated == ValueGenerated.Never &&
                    p.FindAnnotation("Relational:DefaultValue") is null && p.GetDefaultValueSql() is null);
                if (needsValue) Assert.True(insert.Columns.Contains(column.Name), $"{insert.File}: missing {column.Name}");
                foreach (var row in insert.Rows)
                {
                    if (!row.TryGetValue(column.Name, out var raw)) continue;
                    Assert.False(raw == "NULL" && !column.IsNullable, $"{insert.File}: NULL {column.Name}");
                    var literal = StringLiteral(raw);
                    if (literal is null) continue;
                    var type = Nullable.GetUnderlyingType(properties[0].ClrType) ?? properties[0].ClrType;
                    if (type.IsEnum) Assert.True(Enum.GetNames(type).Contains(literal), $"{insert.File}: invalid enum {column.Name}");
                    if (properties[0].GetMaxLength() is int maximum) Assert.True(literal.Length <= maximum, $"{insert.File}: overlong {column.Name}");
                    if (column.StoreType.Contains("json")) using (JsonDocument.Parse(literal)) { }
                }
            }
            foreach (var fk in table.ForeignKeyConstraints)
            foreach (var row in insert.Rows)
            {
                var values = fk.Columns.Select(c => row.GetValueOrDefault(c.Name, "NULL")).ToArray();
                if (values.Contains("NULL")) continue;
                // INSERT ... SELECT rows require SQL execution; this static check
                // verifies their columns, but cannot materialize derived IDs.
                if (inserts.Any(i => i.Table == fk.PrincipalTable.Name && i.Derived)) continue;
                var parentRows = inserts.Where(i => i.Table == fk.PrincipalTable.Name).SelectMany(i => i.Rows);
                Assert.True(parentRows.Any(p => fk.PrincipalColumns.Select((c, index) => p[c.Name] == values[index]).All(x => x)),
                    $"{insert.File}: missing parent for {fk.Name}, Id={row.GetValueOrDefault("Id", row.GetValueOrDefault("StoryVersionId", "derived"))}");
            }
        }
    }

    [Fact]
    public void SeedStories_HaveConsistentScopesVersionsAndCurrentAgeBands()
    {
        var inserts = ReadInserts();
        var stories = Rows(inserts, "stories");
        var versions = VersionRows(inserts);
        var jobs = Rows(inserts, "story_generation_jobs");
        Assert.Contains(stories, s => StringLiteral(s["Scope"]) == "Creator");
        foreach (var story in stories)
        {
            var id = story["Id"];
            var storyVersions = versions.Where(v => v["StoryId"] == id).ToArray();
            Assert.Contains(StringLiteral(story["AgeBand"]), new[] { "6-8", "9-10" });
            Assert.Equal("1", story["AudienceRevision"]);
            Assert.Equal(storyVersions.Max(v => int.Parse(v["VersionNo"])), int.Parse(story["AuthoringLastVersionNo"]));
            Assert.True(storyVersions.Count(v => v["IsCurrent"] == "true") <= 1);
            if (StringLiteral(story["Scope"]) == "Creator")
            {
                Assert.Equal("NULL", story["ChildProfileId"]);
                Assert.Equal("Manual", StringLiteral(story["Source"]));
                Assert.Equal("ReadingMediaOnly", StringLiteral(story["OutputMode"]));
                if (story["IsPublished"] == "true")
                    Assert.NotEqual("NULL", story["ChildVisibleAt"]);
                Assert.DoesNotContain(jobs, j => j["StoryId"] == id);
                var current = Assert.Single(storyVersions, v => v["IsCurrent"] == "true");
                Assert.Equal(story["Content"], current["Content"]);
                foreach (var version in storyVersions)
                {
                    Assert.Contains(StringLiteral(version["AuthoringOrigin"]), new[] { "Write", "Import", "Restore" });
                    Assert.False(string.IsNullOrWhiteSpace(StringLiteral(version["RightsDeclaration"])));
                    if (version.GetValueOrDefault("BaseVersionId", "NULL") != "NULL")
                        Assert.Contains(storyVersions, v => v["Id"] == version["BaseVersionId"] && int.Parse(v["VersionNo"]) < int.Parse(version["VersionNo"]));
                }
            }
            else Assert.NotEqual("NULL", story["ChildProfileId"]);
        }
        foreach (var row in Rows(inserts, "story_generation_requests"))
        {
            using var snapshot = JsonDocument.Parse(StringLiteral(row["ContextSnapshotJson"])!);
            Assert.Contains(snapshot.RootElement.GetProperty("ageBand").GetString(), new[] { "6-8", "9-10" });
        }
    }

    [Fact]
    public void SeedPublicStoryReview_CoversSubmitResubmitQueueHistoryAndComparisonScenarios()
    {
        var inserts = ReadInserts();
        var users = Rows(inserts, "user_accounts");
        var stories = Rows(inserts, "stories");
        var versions = VersionRows(inserts);
        var items = Rows(inserts, "moderation_items");

        var creator = users.Single(user => user["Id"] == "13");
        Assert.Equal("ContentCreator", StringLiteral(creator["Role"]));
        Assert.Equal("Active", StringLiteral(creator["Status"]));

        // First submit/withdraw: ready creator story, current version defaults to ReviewStatus=None,
        // and there is no pre-existing open PublicStoryReview item.
        var firstSubmitStory = stories.Single(story => story["Id"] == "11");
        var firstSubmitVersion = versions.Single(version => version["Id"] == "12");
        Assert.Equal("Creator", StringLiteral(firstSubmitStory["Scope"]));
        Assert.Equal("Ready", StringLiteral(firstSubmitStory["Status"]));
        Assert.Equal("13", firstSubmitStory["AuthorUserId"]);
        Assert.Equal("true", firstSubmitVersion["IsCurrent"]);
        Assert.Equal("None", StringLiteral(firstSubmitVersion["ReviewStatus"]));
        Assert.DoesNotContain(items, item => item.GetValueOrDefault("ItemType") == "'PublicStoryReview'"
                                              && item.GetValueOrDefault("StoryId") == "11");

        // Creator resubmit: public v1 -> returned v2 -> genuinely changed current v3 (not yet queued).
        AssertVersion(14, 13, "Approved", isCurrent: false);
        AssertVersion(15, 13, "ChangesRequested", isCurrent: false);
        AssertVersion(16, 13, "None", isCurrent: true);
        var returnedForCreator = items.Single(item => item["Id"] == "18");
        Assert.Equal("ChangesRequested", StringLiteral(returnedForCreator["Status"]));
        Assert.Equal("17", returnedForCreator["PreviousItemId"]);
        Assert.Equal("true", returnedForCreator["IsResubmission"]);
        Assert.DoesNotContain(items, item => item.GetValueOrDefault("StoryId") == "13"
                                              && StringLiteral(item.GetValueOrDefault("Status", ""))
                                                  is "Pending" or "Claimed");

        // Moderator path: a recent pending resubmission linked to two completed review rounds.
        AssertVersion(17, 14, "Approved", isCurrent: false);
        AssertVersion(18, 14, "ChangesRequested", isCurrent: false);
        AssertVersion(19, 14, "Pending", isCurrent: true);
        var pendingResubmission = items.Single(item => item["Id"] == "21");
        Assert.Equal("PublicStoryReview", StringLiteral(pendingResubmission["ItemType"]));
        Assert.Equal("Pending", StringLiteral(pendingResubmission["Status"]));
        Assert.Equal("20", pendingResubmission["PreviousItemId"]);
        Assert.Equal("true", pendingResubmission["IsResubmission"]);
        Assert.Contains("INTERVAL '1 hour'", pendingResubmission["CreatedAt"]);
        Assert.Equal("11", items.Single(item => item["Id"] == "20")["DecidedByUserId"]);

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln")))
            root = root.Parent;
        Assert.NotNull(root);
        var scenesSql = File.ReadAllText(Path.Combine(root!.FullName, "Database", "Seed", "15_story_scenes.sql"));
        var mediaSql = File.ReadAllText(Path.Combine(root.FullName, "Database", "Seed", "19_media_assets.sql"));
        Assert.Contains("1, 3, 6, 10, 12, 14, 15, 16, 17, 18, 19", scenesSql);
        foreach (var versionId in new[] { 12, 14, 15, 16, 17, 18, 19 })
        {
            Assert.Contains($", {versionId}, {versionId}, NULL, 'Illustration'", mediaSql);
            Assert.Contains($", {versionId}, {versionId}, {versionId}, 'TtsAudio'", mediaSql);
        }

        void AssertVersion(int id, int storyId, string reviewStatus, bool isCurrent)
        {
            var version = versions.Single(candidate => candidate["Id"] == id.ToString());
            Assert.Equal(storyId.ToString(), version["StoryId"]);
            Assert.Equal(reviewStatus, StringLiteral(version["ReviewStatus"]));
            Assert.Equal(isCurrent.ToString().ToLowerInvariant(), version["IsCurrent"]);
        }
    }

    [Fact]
    public void SeedDerivedStoryVersions_HaveOwnedStateRows()
    {
        // Phiên bản thêm bằng INSERT … SELECT (bộ đọc VALUES bỏ qua) vẫn cần một dòng ở mỗi bảng owned: EF luôn join cả ba.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "Database", "Seed", "13_story_versions.sql"));
        var ids = Regex.Matches(sql, @"INSERT\s+INTO\s+story_versions\b[\s\S]*?ON\s+CONFLICT", RegexOptions.IgnoreCase)
            .Select(insert => Regex.Match(insert.Value, @"FROM\s*\(\s*VALUES\s*([\s\S]*?)\)\s*AS\s+fixture\s*\(\s*id\b", RegexOptions.IgnoreCase))
            .Where(fixture => fixture.Success)
            .SelectMany(fixture => Regex.Matches(fixture.Groups[1].Value, @"\(\s*(\d+)\s*,").Select(tuple => tuple.Groups[1].Value))
            .ToList();
        Assert.NotEmpty(ids);

        var inserts = ReadInserts();
        var missing = (from id in ids
                       from table in new[] { "story_version_authoring_metadata", "story_version_moderation_states", "story_version_media_states" }
                       where Rows(inserts, table).Count(row => row["StoryVersionId"] == id) != 1
                       select $"{table}:{id}").ToList();
        Assert.True(missing.Count == 0, "Thiếu (hoặc trùng) dòng trạng thái phiên bản: " + string.Join(", ", missing));
    }

    private static Dictionary<string, string>[] Rows(List<Insert> inserts, string table) =>
        inserts.Where(i => i.Table == table).SelectMany(i => i.Rows).ToArray();

    private static List<Insert> ReadInserts()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var result = new List<Insert>();
        foreach (var file in Directory.GetFiles(Path.Combine(root!.FullName, "Database", "Seed"), "*.sql").OrderBy(x => x))
        {
            var sql = File.ReadAllText(file);
            var matches = Regex.Matches(sql, @"INSERT\s+INTO\s+(\w+)\s*\(([^)]*)\)\s*(VALUES|SELECT)\s*([\s\S]*?)ON\s+CONFLICT", RegexOptions.IgnoreCase);
            Assert.Equal(Regex.Matches(sql, @"(?m)^\s*INSERT\s+INTO", RegexOptions.IgnoreCase).Count, matches.Count);
            foreach (Match match in matches)
            {
                var columns = Split(match.Groups[2].Value).Select(s => s.Trim('"')).ToArray();
                var rows = new List<Dictionary<string, string>>();
                var derived = match.Groups[3].Value.Equals("SELECT", StringComparison.OrdinalIgnoreCase);
                foreach (var row in derived ? new List<string>() : Split(match.Groups[4].Value))
                {
                    Assert.StartsWith("(", row);
                    Assert.EndsWith(")", row);
                    var values = Split(row[1..^1]);
                    Assert.Equal(columns.Length, values.Count);
                    rows.Add(columns.Select((c, i) => (c, values[i])).ToDictionary(x => x.c, x => x.Item2));
                }
                result.Add(new Insert(Path.GetFileName(file), match.Groups[1].Value, columns, rows, derived));
            }
        }
        return result;
    }

    private static Dictionary<string, string>[] VersionRows(List<Insert> inserts)
    {
        var versions = Rows(inserts, "story_versions");
        foreach (var version in versions)
        foreach (var table in new[] { "story_version_authoring_metadata", "story_version_moderation_states", "story_version_media_states" })
        {
            var metadata = Assert.Single(Rows(inserts, table), row => row["StoryVersionId"] == version["Id"]);
            foreach (var pair in metadata.Where(x => x.Key is not ("Id" or "StoryVersionId" or "StoryId"))) version[pair.Key] = pair.Value;
        }
        return versions.ToArray();
    }

    private static string? StringLiteral(string raw)
    {
        var match = Regex.Match(raw, @"^'((?:[^']|'')*)'(?:\s*::\s*\w+)?$");
        return match.Success ? match.Groups[1].Value.Replace("''", "'") : null;
    }

    private static List<string> Split(string sql)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        var quoted = false;
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '\'')
            {
                if (quoted && i + 1 < sql.Length && sql[i + 1] == '\'') { i++; continue; }
                quoted = !quoted;
            }
            if (quoted) continue;
            if (c is '(' or '[') depth++;
            if (c is ')' or ']') depth--;
            if (c == ',' && depth == 0) { result.Add(sql[start..i].Trim()); start = i + 1; }
        }
        var last = sql[start..].Trim();
        if (last.Length > 0) result.Add(last);
        return result;
    }
}
