# 2A — Lộ trình mẫu theo tuổi, lĩnh vực và kỹ năng — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Lộ trình mẫu có tuổi đích, lĩnh vực, kỹ năng mục tiêu, mục tiêu đầu ra; mỗi truyện có giai đoạn và tương tác trọng tâm; gửi duyệt bị chặn khi truyện thiếu tương tác dùng được cho đúng tuổi; phụ huynh lọc Kho theo tuổi / lĩnh vực / kỹ năng.

**Architecture:** Danh mục kỹ năng là lớp tĩnh trong Application (giống `ListeningAgeCatalog`), không có bảng. DB thêm 3 cột cho `reading_roadmaps`, 2 cột cho `reading_roadmap_items`, bảng con `reading_roadmap_skills`, bỏ unique index `(AgeBand, MainCategoryId)`. "Tương tác dùng được" là một helper truy vấn dùng chung cho tìm ứng viên và `RoadmapSubmissionChecker`.

**Tech Stack:** .NET 8, EF Core + PostgreSQL (Npgsql), xUnit + Moq.

**Spec:** `docs/superpowers/specs/2026-11-29-roadmap-skill-templates-design.md`

## Global Constraints

- Tuổi đích: số nguyên 6–10. `AgeBand` suy ra: 6–8 → `Age_6_8`, 9–10 → `Age_9_10`.
- Enum lưu DB dạng chuỗi (`HasConversion<string>()`), như các enum hiện có.
- Mã kỹ năng: đúng 25 mã trong bảng mục 2 của spec, viết y nguyên (`DetailRecall`, …, `StorylineLinking`).
- Thông báo lỗi tiếng Việt viết đúng nguyên văn trong spec mục 4.1, 4.2, 5.
- Mã kiểm mới: `skills_valid`, `phases_complete`, `focus_ready`, `skills_covered`, `enough_evidence` (cảnh báo).
- "Tương tác dùng được": phiên bản `IsCurrent && !IsDeleted`; `ParentStoryPackageId == null`; `TargetAge == tuổi`; `StorySceneId != null`; `!IsDeleted`; `Type != ReadAloud`.
- Không đổi luồng duyệt (claim, checklist, quyết định), không đổi logic chép vào `child_roadmap_items`.
- Không tạo file ngoài danh sách trong từng task. Không commit (user tự commit).
- Không in nội dung `appsettings.*.json` / connection string.

---

### Task 1: Danh mục lĩnh vực, giai đoạn và kỹ năng

**Việc này làm gì (nói dễ hiểu):**
Tạo "từ điển" cố định cho hệ thống biết mỗi tuổi có những kỹ năng nào, mỗi kỹ năng thuộc lĩnh vực nào, đo bằng tương tác nào và chấm theo chế độ nào. Mọi phần sau (lưu mẫu, kiểm gửi duyệt, lọc Kho) đều tra từ điển này nên không ai phải nhớ bảng ánh xạ bằng tay.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningInteractionType` (27 loại), bộ 5 loại mỗi tuổi trong `ListeningInteractionPlanner.SetTypes`, `ListeningAgeCatalog.BuiltAges`.
- Cần thêm: enum `SkillDomain`, `RoadmapPhase`; enum `SkillScoringMode`; lớp `RoadmapSkillCatalog` với 25 kỹ năng.
- Còn thiếu / ngoài phạm vi: dùng chế độ chấm để tính điểm (spec 3).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/SkillDomain.cs`
- Create: `src/Core/StoryPlatform.Domain/Enums/RoadmapPhase.cs`
- Create: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapSkillCatalog.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapSkillCatalogTests.cs` (create)

**Interfaces:**
- Produces:
  - `enum SkillDomain { Cognition = 1, Language = 2, Thinking = 3, SocialEmotional = 4, ProblemSolving = 5 }`
  - `enum RoadmapPhase { Familiarize = 1, Practice = 2, Apply = 3 }`
  - `enum SkillScoringMode { A = 1, B = 2, C = 3, D = 4 }`
  - `sealed record RoadmapSkill(string Code, string Name, int Age, SkillDomain Domain, IReadOnlyList<ListeningInteractionType> InteractionTypes, SkillScoringMode Mode)`
  - `static class RoadmapSkillCatalog`: `IReadOnlyList<RoadmapSkill> All`; `RoadmapSkill? Find(string code)`; `IReadOnlyList<RoadmapSkill> ForAge(int age)`; `IReadOnlyList<SkillDomain> DomainsForAge(int age)`; `string DomainName(SkillDomain d)`; `bool TryParseDomain(string? value, out SkillDomain d)`; `IReadOnlySet<ListeningInteractionType> TypesFor(IEnumerable<string> codes)`; `AgeBand BandFor(int age)`; `const int MinAge = 6, MaxAge = 10`.

- [ ] **Step 1: Write the failing test**

```csharp
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapSkillCatalogTests
{
    private static readonly Dictionary<int, ListeningInteractionType[]> AgeSets = new()
    {
        [6] = [ListeningInteractionType.Checkpoint, ListeningInteractionType.RolePlay, ListeningInteractionType.CharacterLetter,
            ListeningInteractionType.PicturePrediction, ListeningInteractionType.WhoSaidIt],
        [7] = [ListeningInteractionType.PictureSearch, ListeningInteractionType.TrueFalse, ListeningInteractionType.SentenceBuilder,
            ListeningInteractionType.FollowAction, ListeningInteractionType.EventOrdering],
        [8] = [ListeningInteractionType.AlternateReading, ListeningInteractionType.InferenceQuestion, ListeningInteractionType.SceneTitle,
            ListeningInteractionType.ThoughtBubble, ListeningInteractionType.CauseEffect],
        [9] = [ListeningInteractionType.FindWrongDetail, ListeningInteractionType.RelationshipMap, ListeningInteractionType.StoryEditor,
            ListeningInteractionType.CharacterTrial, ListeningInteractionType.WhatIf],
        [10] = [ListeningInteractionType.LogicPuzzle, ListeningInteractionType.ConsequenceChain, ListeningInteractionType.CompareTable,
            ListeningInteractionType.ProblemPlan, ListeningInteractionType.ParallelTracks]
    };

    [Fact]
    public void All_Has25UniqueSkills()
    {
        Assert.Equal(25, RoadmapSkillCatalog.All.Count);
        Assert.Equal(25, RoadmapSkillCatalog.All.Select(s => s.Code).Distinct().Count());
    }

    [Theory]
    [InlineData(6, 5)] [InlineData(7, 6)] [InlineData(8, 5)] [InlineData(9, 4)] [InlineData(10, 5)]
    public void ForAge_ReturnsSkillsOnlyUsingThatAgesInteractionSet(int age, int count)
    {
        var skills = RoadmapSkillCatalog.ForAge(age);
        Assert.Equal(count, skills.Count);
        Assert.All(skills.SelectMany(s => s.InteractionTypes), type => Assert.Contains(type, AgeSets[age]));
    }

    [Fact]
    public void Find_InferenceIsAge8ThinkingModeA()
    {
        var skill = RoadmapSkillCatalog.Find("Inference")!;
        Assert.Equal(8, skill.Age);
        Assert.Equal(SkillDomain.Thinking, skill.Domain);
        Assert.Equal(SkillScoringMode.A, skill.Mode);
        Assert.Equal([ListeningInteractionType.InferenceQuestion], skill.InteractionTypes);
        Assert.Null(RoadmapSkillCatalog.Find("Nope"));
    }

    [Fact]
    public void DomainsForAge_Age6HasNoProblemSolving()
    {
        Assert.Equal([SkillDomain.Cognition, SkillDomain.Language, SkillDomain.Thinking],
            RoadmapSkillCatalog.DomainsForAge(6));
        Assert.Contains(SkillDomain.ProblemSolving, RoadmapSkillCatalog.DomainsForAge(10));
    }

    [Fact]
    public void SentenceBuilderMeasuresTwoAge7Skills()
    {
        var codes = RoadmapSkillCatalog.ForAge(7)
            .Where(s => s.InteractionTypes.Contains(ListeningInteractionType.SentenceBuilder))
            .Select(s => (s.Code, s.Mode)).ToList();
        Assert.Equal([("SentenceBuilding", SkillScoringMode.B), ("SentenceReadAloud", SkillScoringMode.C)], codes);
    }

    [Theory]
    [InlineData(6, AgeBand.Age_6_8)] [InlineData(8, AgeBand.Age_6_8)] [InlineData(9, AgeBand.Age_9_10)]
    public void BandFor_MapsAge(int age, AgeBand band) => Assert.Equal(band, RoadmapSkillCatalog.BandFor(age));

    [Theory]
    [InlineData("Thinking", true)] [InlineData("thinking", true)] [InlineData("TD", false)] [InlineData(null, false)]
    public void TryParseDomain_AcceptsEnumNamesIgnoringCase(string? value, bool ok) =>
        Assert.Equal(ok, RoadmapSkillCatalog.TryParseDomain(value, out _));
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapSkillCatalogTests"`
Expected: FAIL — build error, `RoadmapSkillCatalog` / `SkillDomain` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`src/Core/StoryPlatform.Domain/Enums/SkillDomain.cs`:
```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Lĩnh vực trọng tâm của lộ trình mẫu: NT, NN, TD, XH, GQ.</summary>
public enum SkillDomain
{
    Cognition = 1,
    Language = 2,
    Thinking = 3,
    SocialEmotional = 4,
    ProblemSolving = 5
}
```

`src/Core/StoryPlatform.Domain/Enums/RoadmapPhase.cs`:
```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Giai đoạn sư phạm của một truyện trong lộ trình mẫu (khác "chặng" trên bản đồ của bé).</summary>
public enum RoadmapPhase
{
    Familiarize = 1,
    Practice = 2,
    Apply = 3
}
```

`src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapSkillCatalog.cs`:
```csharp
using StoryPlatform.Domain.Enums;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

/// <summary>A đáp án xác định · B rubric · C chấm mềm giọng nói · D chỉ ghi nhận.</summary>
public enum SkillScoringMode { A = 1, B = 2, C = 3, D = 4 }

public sealed record RoadmapSkill(
    string Code, string Name, int Age, SkillDomain Domain,
    IReadOnlyList<ListeningInteractionType> InteractionTypes, SkillScoringMode Mode);

/// <summary>Kỹ năng theo tuổi của lộ trình mẫu (Plan lộ trình Tớ Kể Chuyện, mục 3). Không lưu bảng.</summary>
public static class RoadmapSkillCatalog
{
    public const int MinAge = 6;
    public const int MaxAge = 10;

    public static IReadOnlyList<RoadmapSkill> All { get; } =
    [
        S("DetailRecall", "Hiểu chi tiết", 6, SkillDomain.Cognition, SkillScoringMode.A, T.Checkpoint),
        S("DialogueMemory", "Ghi nhớ lời thoại", 6, SkillDomain.Cognition, SkillScoringMode.A, T.WhoSaidIt),
        S("Pronunciation", "Phát âm", 6, SkillDomain.Language, SkillScoringMode.C, T.RolePlay),
        S("LetterRecognition", "Nhận diện chữ", 6, SkillDomain.Language, SkillScoringMode.A, T.CharacterLetter),
        S("Prediction", "Dự đoán", 6, SkillDomain.Thinking, SkillScoringMode.D, T.PicturePrediction),
        S("Observation", "Quan sát", 7, SkillDomain.Cognition, SkillScoringMode.A, T.PictureSearch),
        S("Verification", "Kiểm chứng", 7, SkillDomain.Cognition, SkillScoringMode.A, T.TrueFalse),
        S("FollowInstructions", "Thực hiện chỉ dẫn", 7, SkillDomain.Thinking, SkillScoringMode.A, T.FollowAction),
        S("Sequencing", "Trình tự", 7, SkillDomain.Thinking, SkillScoringMode.A, T.EventOrdering),
        S("SentenceBuilding", "Xây dựng câu", 7, SkillDomain.Language, SkillScoringMode.B, T.SentenceBuilder),
        S("SentenceReadAloud", "Đọc to câu", 7, SkillDomain.Language, SkillScoringMode.C, T.SentenceBuilder),
        S("OralReading", "Đọc thành tiếng", 8, SkillDomain.Language, SkillScoringMode.C, T.AlternateReading),
        S("Inference", "Suy luận", 8, SkillDomain.Thinking, SkillScoringMode.A, T.InferenceQuestion),
        S("CauseEffect", "Nhân quả", 8, SkillDomain.Thinking, SkillScoringMode.A, T.CauseEffect),
        S("MainIdea", "Ý chính", 8, SkillDomain.Thinking, SkillScoringMode.A, T.SceneTitle),
        S("CharacterThought", "Hiểu suy nghĩ nhân vật", 8, SkillDomain.SocialEmotional, SkillScoringMode.B, T.ThoughtBubble),
        S("Reasoning", "Lập luận, suy luận giả định", 9, SkillDomain.Thinking, SkillScoringMode.D, T.CharacterTrial, T.WhatIf),
        S("Inconsistency", "Phát hiện bất nhất", 9, SkillDomain.Thinking, SkillScoringMode.A, T.FindWrongDetail),
        S("MainIdeaSelection", "Chọn lọc ý chính", 9, SkillDomain.Thinking, SkillScoringMode.B, T.StoryEditor),
        S("Relationships", "Hiểu quan hệ có hướng", 9, SkillDomain.SocialEmotional, SkillScoringMode.B, T.RelationshipMap),
        S("Logic", "Logic", 10, SkillDomain.Thinking, SkillScoringMode.A, T.LogicPuzzle),
        S("Comparison", "So sánh", 10, SkillDomain.Thinking, SkillScoringMode.A, T.CompareTable),
        S("Planning", "Tính khả thi, trình tự", 10, SkillDomain.ProblemSolving, SkillScoringMode.B, T.ProblemPlan),
        S("MultiStepCause", "Nhân quả nhiều bước", 10, SkillDomain.Thinking, SkillScoringMode.A, T.ConsequenceChain),
        S("StorylineLinking", "Liên kết tuyến truyện", 10, SkillDomain.Thinking, SkillScoringMode.A, T.ParallelTracks)
    ];

    private static readonly Dictionary<string, RoadmapSkill> ByCode = All.ToDictionary(s => s.Code);

    private static readonly Dictionary<SkillDomain, string> DomainNames = new()
    {
        [SkillDomain.Cognition] = "Nhận thức và ghi nhớ",
        [SkillDomain.Language] = "Ngôn ngữ và diễn đạt",
        [SkillDomain.Thinking] = "Tư duy và suy luận",
        [SkillDomain.SocialEmotional] = "Cảm xúc và xã hội",
        [SkillDomain.ProblemSolving] = "Giải quyết vấn đề"
    };

    public static RoadmapSkill? Find(string? code) =>
        code is not null && ByCode.TryGetValue(code, out var skill) ? skill : null;

    public static IReadOnlyList<RoadmapSkill> ForAge(int age) => All.Where(s => s.Age == age).ToList();

    public static IReadOnlyList<SkillDomain> DomainsForAge(int age) =>
        ForAge(age).Select(s => s.Domain).Distinct().Order().ToList();

    public static string DomainName(SkillDomain domain) => DomainNames[domain];

    public static bool TryParseDomain(string? value, out SkillDomain domain) =>
        Enum.TryParse(value?.Trim(), ignoreCase: true, out domain)
        && Enum.IsDefined(domain) && !int.TryParse(value, out _);

    public static IReadOnlySet<ListeningInteractionType> TypesFor(IEnumerable<string> codes) =>
        codes.Select(Find).Where(s => s is not null).SelectMany(s => s!.InteractionTypes).ToHashSet();

    public static AgeBand BandFor(int age) => age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10;

    private static RoadmapSkill S(string code, string name, int age, SkillDomain domain,
        SkillScoringMode mode, params ListeningInteractionType[] types) =>
        new(code, name, age, domain, types, mode);
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapSkillCatalogTests"`
Expected: PASS (all).

---

### Task 2: Cột và bảng mới cho lộ trình mẫu + migration

**Việc này làm gì (nói dễ hiểu):**
Cho cơ sở dữ liệu chỗ để lưu tuổi, lĩnh vực, mục tiêu đầu ra và các kỹ năng của mỗi lộ trình mẫu, cùng giai đoạn và tương tác trọng tâm của từng truyện. Đồng thời gỡ "khóa" trong DB đang chỉ cho một lộ trình công khai mỗi cặp nhóm tuổi + chủ đề — chính khóa này làm các lộ trình giống nhau.

**Cần thêm / còn thiếu:**
- Đã có: bảng `reading_roadmaps`, `reading_roadmap_items`; `ReadingRoadmapConfiguration`, `ReadingRoadmapItemConfiguration`; DbSet trong `ApplicationDbContext`.
- Cần thêm: `TargetAge`, `Domain`, `OutcomeGoal`; bảng `reading_roadmap_skills`; `Phase`, `FocusInteractionType`; migration bỏ unique `(AgeBand, MainCategoryId)`.
- Còn thiếu / ngoài phạm vi: dữ liệu seed (Task 8).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/ReadingRoadmap.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/ReadingRoadmapItem.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/ReadingRoadmapSkill.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingRoadmapConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingRoadmapItemConfiguration.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ReadingRoadmapSkillConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs:76-78`
- Create (generated): `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddRoadmapSkills.cs` (+ `.Designer.cs`, snapshot cập nhật)
- Test: `tests/StoryPlatform.IntegrationTests/Luong5ModeratorSchemaModelTests.cs:140-155`

**Interfaces:**
- Consumes: `SkillDomain`, `RoadmapPhase` (Task 1).
- Produces: `ReadingRoadmap.TargetAge (int?)`, `.Domain (SkillDomain?)`, `.OutcomeGoal (string?)`, `.Skills (ICollection<ReadingRoadmapSkill>)`; `ReadingRoadmapItem.Phase (RoadmapPhase?)`, `.FocusInteractionType (ListeningInteractionType?)`; entity `ReadingRoadmapSkill { int ReadingRoadmapId; ReadingRoadmap? ReadingRoadmap; string SkillCode }`; `DbSet<ReadingRoadmapSkill> ReadingRoadmapSkills`.

- [ ] **Step 1: Write the failing test** — sửa `Luong5ModeratorSchemaModelTests` (khối kiểm `ReadingRoadmap`, dòng ~147–149):

```csharp
        Assert.DoesNotContain(entity.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "AgeBand", "MainCategoryId" }));
        Assert.Equal(500, entity.FindProperty(nameof(ReadingRoadmap.OutcomeGoal))!.GetMaxLength());

        var skills = context.Model.FindEntityType(typeof(ReadingRoadmapSkill))!;
        Assert.Equal("reading_roadmap_skills", skills.GetTableName());
        Assert.Single(skills.GetIndexes(), i => i.IsUnique &&
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ReadingRoadmapId", "SkillCode" }));
```
(xóa hai dòng cũ `var published = Assert.Single(...)` và `Assert.Contains("Published", published.GetFilter());`)

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~Luong5ModeratorSchemaModelTests"`
Expected: FAIL — build error, `OutcomeGoal` / `ReadingRoadmapSkill` không tồn tại.

- [ ] **Step 3: Implement entities and configuration**

`ReadingRoadmap.cs` — thêm sau `DefaultDaysPerStory`:
```csharp
    /// <summary>Tuổi đích 6–10 của lộ trình theo kỹ năng; null với bộ mẫu cũ.</summary>
    public int? TargetAge { get; set; }
    public SkillDomain? Domain { get; set; }
    /// <summary>Mục tiêu đầu ra hiển thị cho phụ huynh, tối đa 500 ký tự.</summary>
    public string? OutcomeGoal { get; set; }
```
và sau `Items`:
```csharp
    public virtual ICollection<ReadingRoadmapSkill> Skills { get; set; } = new List<ReadingRoadmapSkill>();
```

`ReadingRoadmapItem.cs` — thêm sau `Days`:
```csharp
    public RoadmapPhase? Phase { get; set; }
    /// <summary>Tương tác trọng tâm của truyện trong lộ trình; phải thuộc kỹ năng của bộ.</summary>
    public ListeningInteractionType? FocusInteractionType { get; set; }
```
(thêm `using StoryPlatform.Domain.Enums;` nếu chưa có)

`ReadingRoadmapSkill.cs`:
```csharp
namespace StoryPlatform.Domain.Entities;

/// <summary>Một kỹ năng mục tiêu của lộ trình mẫu; mã lấy từ RoadmapSkillCatalog.</summary>
public class ReadingRoadmapSkill : BaseEntity
{
    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }

    public string SkillCode { get; set; } = string.Empty;
}
```

`ReadingRoadmapConfiguration.cs` — thêm sau dòng `ArchiveNote`:
```csharp
        builder.Property(x => x.Domain).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.OutcomeGoal).HasMaxLength(500);
        builder.HasMany(x => x.Skills).WithOne(x => x.ReadingRoadmap)
            .HasForeignKey(x => x.ReadingRoadmapId).OnDelete(DeleteBehavior.Cascade);
```
và **xóa** khối:
```csharp
        builder.HasIndex(x => new { x.AgeBand, x.MainCategoryId })
            .IsUnique()
            .HasFilter("\"Status\" = 'Published' AND NOT \"IsDeleted\"");
```

`ReadingRoadmapItemConfiguration.cs` — thêm trong `Configure`:
```csharp
        builder.Property(x => x.Phase).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.FocusInteractionType).HasConversion<string>().HasMaxLength(40);
```

`ReadingRoadmapSkillConfiguration.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ReadingRoadmapSkillConfiguration : IEntityTypeConfiguration<ReadingRoadmapSkill>
{
    public void Configure(EntityTypeBuilder<ReadingRoadmapSkill> builder)
    {
        builder.ToTable("reading_roadmap_skills");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SkillCode).HasMaxLength(50).IsRequired();
        builder.HasIndex(x => new { x.ReadingRoadmapId, x.SkillCode }).IsUnique();
    }
}
```
(Đối chiếu namespace / `using` với `ReadingRoadmapItemConfiguration.cs` cùng thư mục và chép y nguyên.)

`ApplicationDbContext.cs` — sau `ReadingRoadmapItems`:
```csharp
    public DbSet<ReadingRoadmapSkill> ReadingRoadmapSkills => Set<ReadingRoadmapSkill>();
```

- [ ] **Step 4: Generate migration**

Run: `dotnet ef migrations add AddRoadmapSkills --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: migration tạo 3 cột `reading_roadmaps`, 2 cột `reading_roadmap_items`, bảng `reading_roadmap_skills`, `DropIndex` của index `(AgeBand, MainCategoryId)`.
Mở file migration, thêm comment đầu `Down`:
```csharp
        // Tạo lại unique (AgeBand, MainCategoryId) sẽ thất bại nếu đã có hai bộ Published cùng cặp.
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet build` rồi `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~Luong5ModeratorSchemaModelTests"`
Expected: PASS.

---

### Task 3: Xác định tương tác dùng được của truyện

**Việc này làm gì (nói dễ hiểu):**
Viết một chỗ duy nhất trả lời câu hỏi "truyện này đã có tương tác loại X sẵn sàng cho bé Y tuổi chưa?" — dùng đúng điều kiện mà màn đọc của bé đang dùng, để lộ trình không hứa một tương tác mà bé thực ra không nhận được.

**Cần thêm / còn thiếu:**
- Đã có: điều kiện lọc trong `ChildListeningContent.Build` và `ChildStoryLookup` (phiên bản `IsCurrent`).
- Cần thêm: helper `RoadmapInteractionReadiness.LoadAsync`.
- Còn thiếu / ngoài phạm vi: kiểm media của tương tác đã sẵn sàng (màn bé tự ẩn phần thiếu media, không thuộc 2A).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapInteractionReadiness.cs`
- Modify: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapHarness.cs` (thêm list `Versions`, `Interactions`, `RoadmapSkills` + `Back(...)` + helper)
- Test: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapInteractionReadinessTests.cs` (create)

**Interfaces:**
- Produces: `static Task<IReadOnlyDictionary<int, IReadOnlySet<ListeningInteractionType>>> RoadmapInteractionReadiness.LoadAsync(IUnitOfWork unitOfWork, IReadOnlyCollection<int> storyIds, int age, CancellationToken ct)` — key là `StoryId`, truyện không có tương tác vẫn có key với tập rỗng.
- Harness: `List<StoryVersion> Versions`, `List<ListeningInteraction> Interactions`, `List<ReadingRoadmapSkill> RoadmapSkills`; `ListeningInteraction AddReadyInteraction(int storyId, ListeningInteractionType type, int age)` (tạo phiên bản `IsCurrent` Id = storyId nếu chưa có, `StorySceneId = 1`).

- [ ] **Step 1: Extend harness**

Trong `RoadmapHarness`: thêm
```csharp
    public readonly List<StoryVersion> Versions = new();
    public readonly List<ListeningInteraction> Interactions = new();
    public readonly List<ReadingRoadmapSkill> RoadmapSkills = new();
```
gọi `Back(Versions); Back(Interactions); Back(RoadmapSkills);` trong constructor, và thêm:
```csharp
    public ListeningInteraction AddReadyInteraction(int storyId, ListeningInteractionType type, int age)
    {
        if (Versions.All(v => v.Id != storyId))
            Versions.Add(new StoryVersion { Id = storyId, StoryId = storyId, IsCurrent = true });
        var interaction = new ListeningInteraction
        {
            Id = Interactions.Count + 1, StoryVersionId = storyId, Type = type, TargetAge = age, StorySceneId = 1
        };
        Interactions.Add(interaction);
        return interaction;
    }
```

- [ ] **Step 2: Write the failing test**

```csharp
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.RoadmapTemplates;

public class RoadmapInteractionReadinessTests
{
    private readonly RoadmapHarness _h = new();

    [Fact]
    public async Task LoadAsync_KeepsOnlyInteractionsAChildOfThatAgeReceives()
    {
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddReadyInteraction(10, ListeningInteractionType.SceneTitle, 7);               // tuổi khác
        _h.AddReadyInteraction(10, ListeningInteractionType.CauseEffect, 8).StorySceneId = null; // chưa gắn cảnh
        _h.AddReadyInteraction(10, ListeningInteractionType.ThoughtBubble, 8).IsDeleted = true;
        _h.AddReadyInteraction(10, ListeningInteractionType.ReadAloud, 8);
        _h.AddReadyInteraction(10, ListeningInteractionType.AlternateReading, 8).ParentStoryPackageId = 3;
        _h.Versions.Add(new StoryVersion { Id = 99, StoryId = 10, IsCurrent = false });
        _h.Interactions.Add(new ListeningInteraction
            { Id = 50, StoryVersionId = 99, Type = ListeningInteractionType.SceneTitle, TargetAge = 8, StorySceneId = 1 });

        var ready = await RoadmapInteractionReadiness.LoadAsync(_h.UnitOfWork.Object, [10, 11], 8, default);

        Assert.Equal([ListeningInteractionType.InferenceQuestion], ready[10]);
        Assert.Empty(ready[11]);
    }
}
```

- [ ] **Step 3: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapInteractionReadinessTests"`
Expected: FAIL — `RoadmapInteractionReadiness` không tồn tại.

- [ ] **Step 4: Write minimal implementation**

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.RoadmapTemplates;

/// <summary>Loại tương tác bé đúng tuổi thực sự nhận được trên phiên bản hiện tại (cùng điều kiện ChildListeningContent).</summary>
public static class RoadmapInteractionReadiness
{
    public static async Task<IReadOnlyDictionary<int, IReadOnlySet<ListeningInteractionType>>> LoadAsync(
        IUnitOfWork unitOfWork, IReadOnlyCollection<int> storyIds, int age, CancellationToken ct)
    {
        var ids = storyIds.Distinct().ToList();
        var versions = await unitOfWork.Repository<StoryVersion>().FindAsync(
            v => ids.Contains(v.StoryId) && v.IsCurrent && !v.IsDeleted, cancellationToken: ct);
        var storyByVersion = versions.ToDictionary(v => v.Id, v => v.StoryId);
        var versionIds = storyByVersion.Keys.ToList();
        var interactions = versionIds.Count == 0 ? [] : await unitOfWork.Repository<ListeningInteraction>().FindAsync(
            x => versionIds.Contains(x.StoryVersionId) && x.ParentStoryPackageId == null && x.TargetAge == age
                 && x.StorySceneId != null && !x.IsDeleted && x.Type != ListeningInteractionType.ReadAloud,
            cancellationToken: ct);
        return ids.ToDictionary(
            id => id,
            id => (IReadOnlySet<ListeningInteractionType>)interactions
                .Where(x => storyByVersion[x.StoryVersionId] == id).Select(x => x.Type).ToHashSet());
    }
}
```

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapInteractionReadinessTests"`
Expected: PASS.

---

### Task 4: Moderator lưu tuổi, lĩnh vực, kỹ năng; nhân bản; API danh mục

**Việc này làm gì (nói dễ hiểu):**
Khi moderator tạo hoặc sửa một lộ trình mẫu, giờ phải chọn bé mấy tuổi, lĩnh vực nào, rèn những kỹ năng nào và ghi mục tiêu đầu ra. Hệ thống từ chối nếu chọn kỹ năng không có ở tuổi đó. Màn hình có một API để biết tuổi nào có những kỹ năng gì. Nhân bản lộ trình cũng mang theo các thông tin này.

**Cần thêm / còn thiếu:**
- Đã có: `RoadmapTemplateService.CreateAsync/UpdateAsync/ValidateAsync/BuildDetailAsync`, `CloneAsync`, `RoadmapTemplateController`.
- Cần thêm: trường mới trong `SaveRoadmapRequestDto` và các DTO hiển thị; kiểm 4.1; lưu `reading_roadmap_skills`; `GET /api/v1/RoadmapTemplate/skills?age=`; clone sao chép.
- Còn thiếu / ngoài phạm vi: truyện trong mẫu (Task 5), kiểm gửi duyệt (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/DTOs/RoadmapTemplateDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/DTOs/RoadmapReviewDtos.cs` (`RoadmapReviewInfoDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapTemplateService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapTemplateService.List.cs` (map trường mới vào `RoadmapListItemDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapTemplateService.Lifecycle.cs:50-80`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapReviewService.cs:61` (map vào `RoadmapReviewInfoDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Interfaces/IRoadmapTemplateService.cs` (thêm `GetSkillsAsync`)
- Modify: `src/Core/StoryPlatform.Api/Controllers/RoadmapTemplateController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapTemplateServiceTests.cs`, `RoadmapLifecycleTests.cs`

**Interfaces:**
- Consumes: `RoadmapSkillCatalog` (Task 1), entity fields (Task 2).
- Produces:
  - `SaveRoadmapRequestDto`: `int? TargetAge`, `string? Domain`, `List<string> SkillCodes`, `string? OutcomeGoal`; `AgeBand` thành `string?`.
  - `RoadmapSkillDto { string Code; string Name; string ScoringMode; List<string> InteractionTypes }`, `RoadmapDomainDto { string Code; string Name; List<RoadmapSkillDto> Skills }`, `RoadmapSkillCatalogDto { int Age; List<RoadmapDomainDto> Domains }`.
  - Trên `RoadmapDetailDto`, `RoadmapListItemDto`, `RoadmapReviewInfoDto`: `int? TargetAge`, `RoadmapDomainDto? Domain` (Skills rỗng), `string? OutcomeGoal`, `List<RoadmapSkillDto> Skills`.
  - `static RoadmapSkillDto RoadmapSkillDtos.From(RoadmapSkill)` và `static RoadmapDomainDto RoadmapSkillDtos.Domain(SkillDomain)` (đặt trong `RoadmapTemplateDtos.cs`).
  - `Task<RoadmapSkillCatalogDto> IRoadmapTemplateService.GetSkillsAsync(int actorUserId, int age, CancellationToken ct)`.
  - Harness: `RoadmapHarness.AddRoadmap` thêm tham số tùy chọn `int? targetAge = null, SkillDomain? domain = null, string[]? skills = null` (ghi vào `RoadmapSkills`).

- [ ] **Step 1: Write the failing tests** (thêm vào `RoadmapTemplateServiceTests`; dùng cách tạo `_sut` sẵn có trong file)

```csharp
    private static SaveRoadmapRequestDto SkillRequest(int? age = 8, string? domain = "Thinking",
        params string[] skills) => new()
    {
        Name = "Thám tử nhí", MainCategoryId = 5, ReadingLevelMin = 1, ReadingLevelMax = 3, DefaultDaysPerStory = 2,
        TargetAge = age, Domain = domain, SkillCodes = skills.Length == 0 ? ["Inference", "CauseEffect"] : skills.ToList(),
        OutcomeGoal = "Bé tìm được manh mối"
    };

    [Fact]
    public async Task CreateAsync_SkillRoadmap_SavesAgeDomainSkillsAndDerivesBand()
    {
        var dto = await _sut.CreateAsync(RoadmapHarness.ModeratorId, SkillRequest());

        var saved = _h.Roadmaps.Single(r => r.Id == dto.Id);
        Assert.Equal(8, saved.TargetAge);
        Assert.Equal(SkillDomain.Thinking, saved.Domain);
        Assert.Equal(AgeBand.Age_6_8, saved.AgeBand);
        Assert.Equal(["CauseEffect", "Inference"], _h.RoadmapSkills.Where(s => s.ReadingRoadmapId == dto.Id)
            .Select(s => s.SkillCode).Order());
        Assert.Equal("6-8", dto.AgeBand);
        Assert.Equal(["Inference", "CauseEffect"], dto.Skills.Select(s => s.Code));
        Assert.Equal("Thinking", dto.Domain!.Code);
    }

    [Theory]
    [InlineData(null, "Thinking", "Inference", "Phải chọn tuổi mục tiêu từ 6 đến 10.")]
    [InlineData(11, "Thinking", "Inference", "Phải chọn tuổi mục tiêu từ 6 đến 10.")]
    [InlineData(6, "ProblemSolving", "Inference", "Lĩnh vực không có kỹ năng cho bé 6 tuổi.")]
    [InlineData(8, "Bogus", "Inference", "Lĩnh vực không có kỹ năng cho bé 8 tuổi.")]
    [InlineData(8, "Thinking", "Logic", "Kỹ năng không thuộc tuổi 8 và lĩnh vực Thinking: Logic.")]
    [InlineData(8, "Thinking", "CharacterThought", "Kỹ năng không thuộc tuổi 8 và lĩnh vực Thinking: CharacterThought.")]
    public async Task CreateAsync_InvalidSkillInput_Returns400(int? age, string domain, string skill, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.CreateAsync(RoadmapHarness.ModeratorId, SkillRequest(age, domain, skill)));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task CreateAsync_NoSkills_Returns400()
    {
        var request = SkillRequest();
        request.SkillCodes = [];
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(RoadmapHarness.ModeratorId, request));
        Assert.Equal("Phải chọn ít nhất một kỹ năng mục tiêu.", ex.Message);
    }

    [Fact]
    public async Task CreateAsync_AgeBandDisagreesWithTargetAge_Returns400()
    {
        var request = SkillRequest();
        request.AgeBand = "9-10";
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(RoadmapHarness.ModeratorId, request));
        Assert.Equal("Độ tuổi không khớp tuổi mục tiêu.", ex.Message);
    }

    [Fact]
    public async Task CreateAsync_OutcomeGoalTooLong_Returns400()
    {
        var request = SkillRequest();
        request.OutcomeGoal = new string('a', 501);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(RoadmapHarness.ModeratorId, request));
        Assert.Equal("Mục tiêu đầu ra tối đa 500 ký tự.", ex.Message);
    }

    [Fact]
    public async Task UpdateAsync_ReplacesSkills()
    {
        var created = await _sut.CreateAsync(RoadmapHarness.ModeratorId, SkillRequest());
        await _sut.UpdateAsync(RoadmapHarness.ModeratorId, created.Id, SkillRequest(8, "Thinking", "MainIdea", "MainIdea"));
        Assert.Equal(["MainIdea"], _h.RoadmapSkills.Where(s => s.ReadingRoadmapId == created.Id).Select(s => s.SkillCode));
    }

    [Fact]
    public async Task GetSkillsAsync_Age8_GroupsByDomain()
    {
        var dto = await _sut.GetSkillsAsync(RoadmapHarness.ModeratorId, 8);
        Assert.Equal(["Language", "Thinking", "SocialEmotional"], dto.Domains.Select(d => d.Code));
        Assert.Equal(["Inference", "CauseEffect", "MainIdea"], dto.Domains[1].Skills.Select(s => s.Code));
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetSkillsAsync(RoadmapHarness.ModeratorId, 5));
    }
```
Thêm vào `RoadmapLifecycleTests`:
```csharp
    [Fact]
    public async Task CloneAsync_CopiesSkillFieldsAndItemFocus()
    {
        var source = _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published,
            RoadmapHarness.ModeratorId, [10], targetAge: 8, domain: SkillDomain.Thinking, skills: ["Inference"]);
        source.OutcomeGoal = "Mục tiêu";
        var item = _h.RoadmapItems.Single(i => i.ReadingRoadmapId == 1);
        item.Phase = RoadmapPhase.Practice;
        item.FocusInteractionType = ListeningInteractionType.InferenceQuestion;

        var result = await _sut.CloneAsync(RoadmapHarness.ModeratorId, 1);

        var clone = _h.Roadmaps.Single(r => r.Id == result.RoadmapId);
        Assert.Equal((8, SkillDomain.Thinking, "Mục tiêu"), (clone.TargetAge!.Value, clone.Domain!.Value, clone.OutcomeGoal));
        Assert.Equal(["Inference"], _h.RoadmapSkills.Where(s => s.ReadingRoadmapId == clone.Id).Select(s => s.SkillCode));
        var copied = _h.RoadmapItems.Single(i => i.ReadingRoadmapId == clone.Id);
        Assert.Equal((RoadmapPhase.Practice, ListeningInteractionType.InferenceQuestion),
            (copied.Phase!.Value, copied.FocusInteractionType!.Value));
    }
```
(Nếu `CloneAsync` trong `RoadmapLifecycleTests` có chữ ký khác, dùng đúng chữ ký đang được gọi trong file đó.) Đổi `AddRoadmap(..., params int[] storyIds)` thành `AddRoadmap(int id, AgeBand ageBand, int categoryId, RoadmapTemplateStatus status, int createdBy, int[]? storyIds = null, int? targetAge = null, SkillDomain? domain = null, string[]? skills = null)` **chỉ khi** cần; cách gọi cũ dạng `params` vẫn phải biên dịch — vì vậy giữ overload cũ `AddRoadmap(int, AgeBand, int, RoadmapTemplateStatus, int, params int[])` gọi sang overload mới.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplates"`
Expected: FAIL — build error (`TargetAge`, `SkillCodes`, `GetSkillsAsync` chưa có).

- [ ] **Step 3: DTOs** — trong `RoadmapTemplateDtos.cs`:

`SaveRoadmapRequestDto`: đổi `public string AgeBand { get; set; } = string.Empty;` thành `public string? AgeBand { get; set; }` và thêm
```csharp
    public int? TargetAge { get; set; }
    public string? Domain { get; set; }
    public List<string> SkillCodes { get; set; } = new();
    public string? OutcomeGoal { get; set; }
```
Thêm cuối file:
```csharp
public class RoadmapSkillDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ScoringMode { get; set; } = string.Empty;
    public List<string> InteractionTypes { get; set; } = new();
}

public class RoadmapDomainDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<RoadmapSkillDto> Skills { get; set; } = new();
}

public class RoadmapSkillCatalogDto
{
    public int Age { get; set; }
    public List<RoadmapDomainDto> Domains { get; set; } = new();
}

public static class RoadmapSkillDtos
{
    public static RoadmapSkillDto From(RoadmapSkill skill) => new()
    {
        Code = skill.Code, Name = skill.Name, ScoringMode = skill.Mode.ToString(),
        InteractionTypes = skill.InteractionTypes.Select(t => t.ToString()).ToList()
    };

    public static RoadmapDomainDto Domain(SkillDomain domain) =>
        new() { Code = domain.ToString(), Name = RoadmapSkillCatalog.DomainName(domain) };

    /// <summary>Kỹ năng theo thứ tự danh mục; mã không còn trong danh mục bị bỏ.</summary>
    public static List<RoadmapSkillDto> ForCodes(IEnumerable<string> codes)
    {
        var set = codes.ToHashSet();
        return RoadmapSkillCatalog.All.Where(s => set.Contains(s.Code)).Select(From).ToList();
    }
}
```
(`using StoryPlatform.Domain.Enums;`). Thêm vào `RoadmapDetailDto`, `RoadmapListItemDto` (trong file này) và `RoadmapReviewInfoDto` (`RoadmapReviewDtos.cs`):
```csharp
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public string? OutcomeGoal { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
```

- [ ] **Step 4: Validate and save** — `RoadmapTemplateService.cs`:

`ValidatedInput` thêm `int TargetAge, SkillDomain Domain, IReadOnlyList<string> SkillCodes, string? OutcomeGoal`. Trong `ValidateAsync`, thay đoạn `var ageBand = RoadmapAge.Parse(...) ?? throw ...` bằng:
```csharp
        if (request.TargetAge is not int age || age < RoadmapSkillCatalog.MinAge || age > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Phải chọn tuổi mục tiêu từ 6 đến 10.");
        }

        var ageBand = RoadmapSkillCatalog.BandFor(age);
        var sentBand = RoadmapAge.Parse(request.AgeBand);
        if (sentBand.HasValue && sentBand.Value != ageBand)
        {
            throw new BadRequestException("Độ tuổi không khớp tuổi mục tiêu.");
        }
```
và trước `return`:
```csharp
        if (!RoadmapSkillCatalog.TryParseDomain(request.Domain, out var domain)
            || !RoadmapSkillCatalog.DomainsForAge(age).Contains(domain))
        {
            throw new BadRequestException($"Lĩnh vực không có kỹ năng cho bé {age} tuổi.");
        }

        var codes = (request.SkillCodes ?? new List<string>()).Select(c => c?.Trim() ?? string.Empty)
            .Where(c => c.Length > 0).Distinct().ToList();
        if (codes.Count == 0)
        {
            throw new BadRequestException("Phải chọn ít nhất một kỹ năng mục tiêu.");
        }

        var wrong = codes.Where(c => RoadmapSkillCatalog.Find(c) is not { } s || s.Age != age || s.Domain != domain).ToList();
        if (wrong.Count > 0)
        {
            throw new BadRequestException($"Kỹ năng không thuộc tuổi {age} và lĩnh vực {domain}: {string.Join(", ", wrong)}.");
        }

        var outcome = string.IsNullOrWhiteSpace(request.OutcomeGoal) ? null : request.OutcomeGoal.Trim();
        if (outcome?.Length > 500)
        {
            throw new BadRequestException("Mục tiêu đầu ra tối đa 500 ký tự.");
        }
```
Truyền các giá trị mới vào `ValidatedInput`. Trong `CreateAsync` gán `TargetAge = input.TargetAge, Domain = input.Domain, OutcomeGoal = input.OutcomeGoal`; trong `UpdateAsync` gán 3 trường tương tự. Sau khi `SaveChangesAsync` tạo / cập nhật bộ (trong cùng transaction hiện có, nếu không có transaction thì ngay sau `SaveChangesAsync`), gọi:
```csharp
    private async Task ReplaceSkillsAsync(int roadmapId, IReadOnlyList<string> codes, CancellationToken ct)
    {
        var repository = _unitOfWork.Repository<ReadingRoadmapSkill>();
        var existing = await repository.FindAsync(s => s.ReadingRoadmapId == roadmapId, cancellationToken: ct);
        if (existing.Count > 0) repository.DeleteRange(existing);
        await repository.AddRangeAsync(codes.Select(code => new ReadingRoadmapSkill
            { ReadingRoadmapId = roadmapId, SkillCode = code }), ct);
        await _unitOfWork.SaveChangesAsync(ct);
    }
```
Audit `RoadmapTemplateCreated` / `RoadmapTemplateUpdated`: thêm `targetAge`, `domain = x.Domain?.ToString()`, `skills = codes` vào `afterState` (và `beforeState` của Updated: giá trị cũ + mã kỹ năng cũ).

`BuildDetailAsync`: nạp kỹ năng và gán:
```csharp
        var skillCodes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            s => s.ReadingRoadmapId == roadmap.Id, cancellationToken: cancellationToken)).Select(s => s.SkillCode);
        dto.TargetAge = roadmap.TargetAge;
        dto.Domain = roadmap.Domain is { } d ? RoadmapSkillDtos.Domain(d) : null;
        dto.OutcomeGoal = roadmap.OutcomeGoal;
        dto.Skills = RoadmapSkillDtos.ForCodes(skillCodes);
```
(Ghép vào cách khởi tạo DTO đang dùng trong hàm.) Làm tương tự cho `RoadmapTemplateService.List.cs` (nạp kỹ năng một lần cho các `roadmapIds` của trang) và `RoadmapReviewService.cs:61`.

Thêm:
```csharp
    public async Task<RoadmapSkillCatalogDto> GetSkillsAsync(int actorUserId, int age, CancellationToken cancellationToken = default)
    {
        await RequireStaffAsync(actorUserId, cancellationToken);
        if (age < RoadmapSkillCatalog.MinAge || age > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        }

        var skills = RoadmapSkillCatalog.ForAge(age);
        return new RoadmapSkillCatalogDto
        {
            Age = age,
            Domains = RoadmapSkillCatalog.DomainsForAge(age).Select(domain =>
            {
                var dto = RoadmapSkillDtos.Domain(domain);
                dto.Skills = skills.Where(s => s.Domain == domain).Select(RoadmapSkillDtos.From).ToList();
                return dto;
            }).ToList()
        };
    }
```
Khai báo trong `IRoadmapTemplateService`. Controller — đặt **trước** `[HttpGet("{id:int}")]`, theo cùng cách lấy userId / trả `ApiResponse` của action `candidates`:
```csharp
    [HttpGet("skills")]
    public async Task<IActionResult> GetSkills([FromQuery] int age, CancellationToken cancellationToken)
    {
        // Chép y khuôn action GetCandidates: lấy userId, gọi service, bọc kết quả.
    }
```
Thân hàm: chép nguyên khuôn của action `candidates` trong cùng controller, chỉ đổi lời gọi thành `_service.GetSkillsAsync(userId, age, cancellationToken)`.

`RoadmapTemplateService.Lifecycle.cs` (clone): thêm `TargetAge = source.TargetAge, Domain = source.Domain, OutcomeGoal = source.OutcomeGoal` vào `new ReadingRoadmap`; vào `new ReadingRoadmapItem` thêm `Phase = item.Phase, FocusInteractionType = item.FocusInteractionType`; sau khi thêm item:
```csharp
            var sourceSkills = await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                s => s.ReadingRoadmapId == source.Id, cancellationToken: cancellationToken);
            await _unitOfWork.Repository<ReadingRoadmapSkill>().AddRangeAsync(sourceSkills.Select(s =>
                new ReadingRoadmapSkill { ReadingRoadmapId = clone.Id, SkillCode = s.SkillCode }), cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
```

- [ ] **Step 5: Update existing tests that build `SaveRoadmapRequestDto`**

Mọi test cũ tạo `SaveRoadmapRequestDto` hợp lệ (tìm `new SaveRoadmapRequestDto` trong `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates`) thêm `TargetAge = 7, Domain = "Thinking", SkillCodes = ["Sequencing"]` (giữ `AgeBand = "6-8"`). Test cũ nào kiểm "thiếu AgeBand → 400 'Phải chọn độ tuổi mục tiêu (6-8 hoặc 9-10).'" đổi thành thiếu `TargetAge` → `"Phải chọn tuổi mục tiêu từ 6 đến 10."`.

- [ ] **Step 6: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplates"`
Expected: PASS, trừ các test của checker sẽ sửa ở Task 6 (nếu fail chỉ vì số kiểm — chưa đổi ở task này nên phải PASS).

---

### Task 5: Truyện trong mẫu — giai đoạn, tương tác trọng tâm, ứng viên

**Việc này làm gì (nói dễ hiểu):**
Khi xếp truyện vào lộ trình, moderator đánh dấu mỗi truyện là Làm quen, Rèn luyện hay Vận dụng, và chọn tương tác chính của truyện đó. Ô tìm truyện cho biết mỗi truyện đã có sẵn những tương tác nào cho đúng tuổi, và lọc được truyện có tương tác mình cần.

**Cần thêm / còn thiếu:**
- Đã có: `SetItemsAsync`, `ListCandidatesAsync`, `RoadmapStoryLoader` (dựng `RoadmapStoryDto`).
- Cần thêm: `Phase` / `FocusInteractionType` trong input + DTO; kiểm 4.2; `ReadyInteractionTypes` và lọc theo loại ở ứng viên; `FocusReady` trong `RoadmapStoryDto`.
- Còn thiếu / ngoài phạm vi: chặn gửi duyệt khi thiếu (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/DTOs/RoadmapTemplateDtos.cs` (`RoadmapItemInputDto`, `RoadmapStoryDto`, `CandidateQueryDto`, `CandidateStoryDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapTemplateService.Items.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapStoryLoader.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapTemplateServiceTests.cs`

**Interfaces:**
- Consumes: `RoadmapInteractionReadiness.LoadAsync` (Task 3), `RoadmapSkillCatalog.TypesFor` (Task 1), harness `AddRoadmap(..., targetAge, domain, skills)` (Task 4).
- Produces: `RoadmapItemInputDto.Phase/FocusInteractionType (string?)`; `RoadmapStoryDto.Phase/FocusInteractionType (string?)`, `.FocusReady (bool)`; `CandidateQueryDto.TargetAge (int?)`, `.InteractionType (string?)`; `CandidateStoryDto.ReadyInteractionTypes (List<string>)`.

- [ ] **Step 1: Write the failing tests**

```csharp
    private ReadingRoadmap SkillDraft() => _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft,
        RoadmapHarness.ModeratorId, [], targetAge: 8, domain: SkillDomain.Thinking, skills: ["Inference", "CauseEffect"]);

    [Fact]
    public async Task SetItemsAsync_SavesPhaseAndFocus()
    {
        SkillDraft();
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        var dto = await _sut.SetItemsAsync(RoadmapHarness.ModeratorId, 1, new SetRoadmapItemsRequestDto
        {
            Items = [new() { StoryId = 10, Phase = "Familiarize", FocusInteractionType = "InferenceQuestion" },
                     new() { StoryId = 11 }]
        });
        var saved = _h.RoadmapItems.Where(i => i.ReadingRoadmapId == 1).OrderBy(i => i.Position).ToList();
        Assert.Equal(RoadmapPhase.Familiarize, saved[0].Phase);
        Assert.Equal(ListeningInteractionType.InferenceQuestion, saved[0].FocusInteractionType);
        Assert.Null(saved[1].Phase);
        Assert.True(dto.Stories[0].FocusReady);
        Assert.False(dto.Stories[1].FocusReady);
    }

    [Fact]
    public async Task SetItemsAsync_BadPhaseOrFocusOutsideSkills_Returns400()
    {
        SkillDraft();
        var bad = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(RoadmapHarness.ModeratorId, 1,
            new SetRoadmapItemsRequestDto { Items = [new() { StoryId = 10, Phase = "Later" }] }));
        Assert.Equal("Giai đoạn hoặc tương tác trọng tâm không hợp lệ: 10.", bad.Message);

        var outside = await Assert.ThrowsAsync<BadRequestException>(() => _sut.SetItemsAsync(RoadmapHarness.ModeratorId, 1,
            new SetRoadmapItemsRequestDto { Items = [new() { StoryId = 10, FocusInteractionType = "SceneTitle" }] }));
        Assert.Equal("Tương tác trọng tâm không thuộc kỹ năng của bộ: 10.", outside.Message);
    }

    [Fact]
    public async Task ListCandidatesAsync_WithAgeAndType_ReturnsReadyTypesAndFilters()
    {
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddReadyInteraction(11, ListeningInteractionType.SceneTitle, 8);

        var all = await _sut.ListCandidatesAsync(RoadmapHarness.ModeratorId, new CandidateQueryDto { TargetAge = 8 });
        Assert.Equal(["InferenceQuestion"], all.Items.Single(c => c.StoryId == 10).ReadyInteractionTypes);

        var filtered = await _sut.ListCandidatesAsync(RoadmapHarness.ModeratorId,
            new CandidateQueryDto { TargetAge = 8, InteractionType = "SceneTitle" });
        Assert.Equal([11], filtered.Items.Select(c => c.StoryId));
    }
```
(Dùng đúng tên thuộc tính danh sách của `PagedResult<T>` trong dự án — nếu là `Items` thì giữ, nếu khác thì đổi theo.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplateServiceTests"`
Expected: FAIL — build error (`Phase`, `FocusReady`, `ReadyInteractionTypes` chưa có).

- [ ] **Step 3: Implement**

DTO: `RoadmapItemInputDto` thêm `public string? Phase { get; set; }`, `public string? FocusInteractionType { get; set; }`; `RoadmapStoryDto` thêm cùng hai thuộc tính và `public bool FocusReady { get; set; }`; `CandidateQueryDto` thêm `public int? TargetAge { get; set; }`, `public string? InteractionType { get; set; }`; `CandidateStoryDto` thêm `public List<string> ReadyInteractionTypes { get; set; } = new();`.

`SetItemsAsync` — sau kiểm `badDays`:
```csharp
        var parsed = inputs.Select(input => (
            input.StoryId,
            PhaseOk: input.Phase is null || (Enum.TryParse<RoadmapPhase>(input.Phase, true, out var p) && Enum.IsDefined(p)),
            Phase: Enum.TryParse<RoadmapPhase>(input.Phase, true, out var phase) ? phase : (RoadmapPhase?)null,
            FocusOk: input.FocusInteractionType is null
                     || (Enum.TryParse<ListeningInteractionType>(input.FocusInteractionType, true, out var f) && Enum.IsDefined(f)),
            Focus: Enum.TryParse<ListeningInteractionType>(input.FocusInteractionType, true, out var focus)
                ? focus : (ListeningInteractionType?)null)).ToList();
        var invalid = parsed.Where(x => !x.PhaseOk || !x.FocusOk).Select(x => x.StoryId).ToList();
        if (invalid.Count > 0)
        {
            throw new BadRequestException($"Giai đoạn hoặc tương tác trọng tâm không hợp lệ: {string.Join(", ", invalid)}.");
        }

        var skillCodes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            s => s.ReadingRoadmapId == roadmap.Id, cancellationToken: cancellationToken)).Select(s => s.SkillCode);
        var allowed = RoadmapSkillCatalog.TypesFor(skillCodes);
        var outside = parsed.Where(x => x.Focus is { } t && !allowed.Contains(t)).Select(x => x.StoryId).ToList();
        if (outside.Count > 0)
        {
            throw new BadRequestException($"Tương tác trọng tâm không thuộc kỹ năng của bộ: {string.Join(", ", outside)}.");
        }
```
Trong `inputs.Select((input, index) => new ReadingRoadmapItem {...})` thêm `Phase = parsed[index].Phase, FocusInteractionType = parsed[index].Focus`. Audit `afterState`: `new { storyIds, phases = parsed.Select(x => x.Phase?.ToString()), focus = parsed.Select(x => x.Focus?.ToString()) }`.

`ListCandidatesAsync`: nếu `query.TargetAge` có giá trị: ngoài 6–10 → `BadRequestException("Tuổi phải từ 6 đến 10.")`; dùng `RoadmapSkillCatalog.BandFor(age)` làm bộ lọc nhóm tuổi (thay `query.AgeBand`). Nếu `InteractionType` có mà không parse được `ListeningInteractionType` → `BadRequestException("Loại tương tác không hợp lệ.")`. Sau khi có danh sách truyện của trang **trước khi phân trang** khi có `InteractionType` (lọc theo loại phải chạy trước phân trang):
```csharp
        IReadOnlyDictionary<int, IReadOnlySet<ListeningInteractionType>>? ready = null;
        if (query.TargetAge is int targetAge)
        {
            ready = await RoadmapInteractionReadiness.LoadAsync(
                _unitOfWork, candidates.Select(s => s.Id).ToList(), targetAge, cancellationToken);
            if (interactionType is { } wanted)
                candidates = candidates.Where(s => ready[s.Id].Contains(wanted)).ToList();
        }
```
(`candidates` là danh sách truyện đã lọc trong hàm hiện tại; nếu hàm đang phân trang ở DB, đổi sang: lấy toàn bộ id thỏa điều kiện → lọc theo `ready` → phân trang trong bộ nhớ khi `InteractionType` có; giữ nguyên đường cũ khi không có.) Khi map `CandidateStoryDto`: `ReadyInteractionTypes = ready?[story.Id].Select(t => t.ToString()).Order().ToList() ?? new()`.

`RoadmapStoryLoader`: đọc thêm `item.Phase`, `item.FocusInteractionType` vào DTO; nhận thêm tham số `int? targetAge`; khi có tuổi gọi `RoadmapInteractionReadiness.LoadAsync` cho các truyện và gán `FocusReady = item.FocusInteractionType is { } t && ready[item.StoryId].Contains(t)`. Cập nhật mọi nơi gọi `RoadmapStoryLoader` truyền `roadmap.TargetAge`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplates"`
Expected: PASS.

---

### Task 6: Kiểm gửi duyệt theo kỹ năng

**Việc này làm gì (nói dễ hiểu):**
Trước khi một lộ trình được gửi cho moderator khác duyệt, hệ thống kiểm: đã chọn tuổi, lĩnh vực, kỹ năng chưa; mỗi truyện đã có giai đoạn và đủ 3 giai đoạn đúng thứ tự chưa; tương tác chính của mỗi truyện có thật sự tới được bé đúng tuổi không; kỹ năng nào cũng có truyện luyện chưa. Nếu kỹ năng khó đo (ít truyện, hoặc chấm bằng giọng nói / chỉ ghi nhận) thì chỉ cảnh báo, không chặn. Quy tắc "mỗi nhóm tuổi + chủ đề chỉ một bộ" được thay bằng "không trùng cùng tuổi và cùng bộ kỹ năng".

**Cần thêm / còn thiếu:**
- Đã có: `RoadmapSubmissionChecker` 6 kiểm, `RoadmapCheck`, `RoadmapCheckCodes`, `CanSubmit` trong `BuildDetailAsync` / `Submission`, gói duyệt.
- Cần thêm: `IsWarning`; 5 mã mới; `combo_unique` mới; `CanSubmit` bỏ qua cảnh báo.
- Còn thiếu / ngoài phạm vi: rubric nhiều tiêu chí (sau MVP).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Interfaces/IRoadmapSubmissionChecker.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/Services/RoadmapSubmissionChecker.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/DTOs/RoadmapTemplateDtos.cs` (`RoadmapCheckDto.IsWarning`)
- Modify: nơi tính `CanSubmit` và chặn submit: `RoadmapTemplateService.cs` (`BuildDetailAsync`), `RoadmapTemplateService.Submission.cs`, `RoadmapReviewService.cs` (nếu map `Checks` / `CanApprove` từ checker) — đổi `checks.All(c => c.Passed)` thành `checks.All(c => c.Passed || c.IsWarning)`; map `IsWarning` vào DTO.
- Test: `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapSubmissionCheckerTests.cs` và các test submit / review hiện có.

**Interfaces:**
- Consumes: Task 1, 3, harness Task 4.
- Produces: `sealed record RoadmapCheck(string Code, bool Passed, string Message, int? RelatedRoadmapId = null, bool IsWarning = false)`; hằng `RoadmapCheckCodes.SkillsValid = "skills_valid"`, `PhasesComplete = "phases_complete"`, `FocusReady = "focus_ready"`, `SkillsCovered = "skills_covered"`, `EnoughEvidence = "enough_evidence"`. Thứ tự kiểm: `not_empty, stories_ready, age_match, level_in_range, no_duplicate_stories, skills_valid, phases_complete, focus_ready, skills_covered, enough_evidence, combo_unique`.

- [ ] **Step 1: Write the failing tests** (thêm vào `RoadmapSubmissionCheckerTests`; thêm helper)

```csharp
    private ReadingRoadmap SkillRoadmap(params (int Story, RoadmapPhase Phase, ListeningInteractionType Focus)[] rows)
    {
        foreach (var id in rows.Select(r => r.Story).Where(id => _h.Stories.All(s => s.Id != id)))
            _h.AddStory(id, "6-8", 2);
        var roadmap = _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId,
            rows.Select(r => r.Story).ToArray(), targetAge: 8, domain: SkillDomain.Thinking, skills: ["Inference", "CauseEffect"]);
        foreach (var (story, phase, focus) in rows)
        {
            var item = _h.RoadmapItems.Single(i => i.ReadingRoadmapId == 1 && i.StoryId == story);
            item.Phase = phase;
            item.FocusInteractionType = focus;
        }
        return roadmap;
    }

    private Task<List<RoadmapCheck>> Evaluate(ReadingRoadmap roadmap) =>
        _sut.EvaluateAsync(roadmap, _h.RoadmapItems.Where(i => i.ReadingRoadmapId == roadmap.Id).ToList());

    private static RoadmapCheck Get(List<RoadmapCheck> checks, string code) => checks.Single(c => c.Code == code);

    [Fact]
    public async Task EvaluateAsync_CompleteSkillRoadmap_PassesAllBlockingChecksAndWarnsOnEvidence()
    {
        var roadmap = SkillRoadmap(
            (10, RoadmapPhase.Familiarize, ListeningInteractionType.InferenceQuestion),
            (11, RoadmapPhase.Practice, ListeningInteractionType.CauseEffect),
            (13, RoadmapPhase.Apply, ListeningInteractionType.InferenceQuestion));
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddReadyInteraction(11, ListeningInteractionType.CauseEffect, 8);
        _h.AddReadyInteraction(13, ListeningInteractionType.InferenceQuestion, 8);

        var checks = await Evaluate(roadmap);

        Assert.Equal(new[]
        {
            RoadmapCheckCodes.NotEmpty, RoadmapCheckCodes.StoriesReady, RoadmapCheckCodes.AgeMatch,
            RoadmapCheckCodes.LevelInRange, RoadmapCheckCodes.NoDuplicateStories, RoadmapCheckCodes.SkillsValid,
            RoadmapCheckCodes.PhasesComplete, RoadmapCheckCodes.FocusReady, RoadmapCheckCodes.SkillsCovered,
            RoadmapCheckCodes.EnoughEvidence, RoadmapCheckCodes.ComboUnique
        }, checks.Select(c => c.Code));
        Assert.All(checks.Where(c => !c.IsWarning), c => Assert.True(c.Passed, c.Code));
        var evidence = Get(checks, RoadmapCheckCodes.EnoughEvidence);
        Assert.True(evidence.IsWarning);
        Assert.False(evidence.Passed);
        Assert.Equal("Dữ liệu đánh giá ít: Suy luận, Nhân quả.", evidence.Message);
    }

    [Fact]
    public async Task EvaluateAsync_MissingTargetAge_FailsSkillsValidOnly()
    {
        var roadmap = _h.AddRoadmap(1, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Draft, RoadmapHarness.ModeratorId, 10);
        var checks = await Evaluate(roadmap);
        Assert.False(Get(checks, RoadmapCheckCodes.SkillsValid).Passed);
        Assert.Equal("Bộ phải có tuổi, lĩnh vực và kỹ năng hợp lệ.", Get(checks, RoadmapCheckCodes.SkillsValid).Message);
        Assert.True(Get(checks, RoadmapCheckCodes.PhasesComplete).Passed);
        Assert.True(Get(checks, RoadmapCheckCodes.FocusReady).Passed);
        Assert.True(Get(checks, RoadmapCheckCodes.SkillsCovered).Passed);
    }

    [Fact]
    public async Task EvaluateAsync_PhaseMissingOrGoingBack_FailsPhasesComplete()
    {
        var roadmap = SkillRoadmap(
            (10, RoadmapPhase.Practice, ListeningInteractionType.InferenceQuestion),
            (11, RoadmapPhase.Familiarize, ListeningInteractionType.CauseEffect),
            (13, RoadmapPhase.Apply, ListeningInteractionType.InferenceQuestion));
        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.PhasesComplete);
        Assert.False(check.Passed);
        Assert.Equal("Mỗi truyện cần giai đoạn; bộ cần đủ Làm quen, Rèn luyện, Vận dụng theo đúng thứ tự.", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_FocusNotReadyForAge_FailsFocusReadyWithStoryIds()
    {
        var roadmap = SkillRoadmap(
            (10, RoadmapPhase.Familiarize, ListeningInteractionType.InferenceQuestion),
            (11, RoadmapPhase.Practice, ListeningInteractionType.CauseEffect),
            (13, RoadmapPhase.Apply, ListeningInteractionType.InferenceQuestion));
        _h.AddReadyInteraction(10, ListeningInteractionType.InferenceQuestion, 8);
        _h.AddReadyInteraction(11, ListeningInteractionType.CauseEffect, 7);
        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.FocusReady);
        Assert.False(check.Passed);
        Assert.Equal("Truyện chưa có tương tác trọng tâm dùng được cho bé 8 tuổi: 11, 13.", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_SkillWithoutStory_FailsSkillsCovered()
    {
        var roadmap = SkillRoadmap(
            (10, RoadmapPhase.Familiarize, ListeningInteractionType.InferenceQuestion),
            (11, RoadmapPhase.Practice, ListeningInteractionType.InferenceQuestion),
            (13, RoadmapPhase.Apply, ListeningInteractionType.InferenceQuestion));
        var check = Get(await Evaluate(roadmap), RoadmapCheckCodes.SkillsCovered);
        Assert.False(check.Passed);
        Assert.Equal("Kỹ năng chưa có truyện luyện: Nhân quả.", check.Message);
    }

    [Fact]
    public async Task EvaluateAsync_PublishedSameAgeAndSkillSet_FailsComboUnique_LegacyComboNoLongerBlocks()
    {
        _h.AddRoadmap(2, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, RoadmapHarness.ModeratorId, 10); // bộ cũ
        var roadmap = SkillRoadmap((10, RoadmapPhase.Familiarize, ListeningInteractionType.InferenceQuestion));
        Assert.True(Get(await Evaluate(roadmap), RoadmapCheckCodes.ComboUnique).Passed);

        _h.AddRoadmap(3, AgeBand.Age_6_8, 6, RoadmapTemplateStatus.Published, RoadmapHarness.ModeratorId, [11],
            targetAge: 8, domain: SkillDomain.Thinking, skills: ["CauseEffect", "Inference"]);
        var combo = Get(await Evaluate(roadmap), RoadmapCheckCodes.ComboUnique);
        Assert.False(combo.Passed);
        Assert.Equal(3, combo.RelatedRoadmapId);
        Assert.Equal("Đã có bộ công khai cùng tuổi và cùng kỹ năng (bộ 3). Hãy Nhân bản bộ đó thay vì tạo bộ mới.", combo.Message);
    }
```
Sửa test cũ `EvaluateAsync_ValidRoadmap_ReturnsSixPassingChecksInStableOrder` → dựng bằng `SkillRoadmap(...)` đủ 3 giai đoạn + tương tác dùng được, mong đợi 11 mã theo thứ tự trên và mọi kiểm không phải cảnh báo đều đạt; `EvaluateAsync_EmptyRoadmap_FailsNotEmpty` đổi `Assert.Equal(6, ...)` → `11`. Mọi test cũ về `combo_unique` cùng nhóm tuổi + chủ đề: đổi sang kịch bản cùng `TargetAge` + cùng kỹ năng. Mọi test submit / review đang mong `CanSubmit == true` với bộ dựng bằng `AddRoadmap(...)` cũ: dựng lại bằng bộ kỹ năng hợp lệ (helper `SkillRoadmap` hoặc tương đương trong file test đó).

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapSubmissionCheckerTests"`
Expected: FAIL — `RoadmapCheckCodes.SkillsValid` chưa có.

- [ ] **Step 3: Implement**

`IRoadmapSubmissionChecker.cs`:
```csharp
public sealed record RoadmapCheck(
    string Code, bool Passed, string Message, int? RelatedRoadmapId = null, bool IsWarning = false);
```
và thêm hằng vào `RoadmapCheckCodes`:
```csharp
    public const string SkillsValid = "skills_valid";
    public const string PhasesComplete = "phases_complete";
    public const string FocusReady = "focus_ready";
    public const string SkillsCovered = "skills_covered";
    public const string EnoughEvidence = "enough_evidence";
```
`RoadmapSubmissionChecker.EvaluateAsync` — sau kiểm `duplicated`, trước `CheckComboAsync`:
```csharp
        var codes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                s => s.ReadingRoadmapId == roadmap.Id && !s.IsDeleted, cancellationToken: cancellationToken))
            .Select(s => s.SkillCode).Distinct().ToList();
        checks.AddRange(await CheckSkillsAsync(roadmap, items, codes, cancellationToken));
        checks.Add(await CheckComboAsync(roadmap, codes, cancellationToken));
        return checks;
```
(xóa dòng `checks.Add(await CheckComboAsync(roadmap, cancellationToken));` cũ). Thêm:
```csharp
    private async Task<IEnumerable<RoadmapCheck>> CheckSkillsAsync(
        ReadingRoadmap roadmap, IReadOnlyList<ReadingRoadmapItem> items, IReadOnlyList<string> codes,
        CancellationToken cancellationToken)
    {
        var skills = codes.Select(RoadmapSkillCatalog.Find).ToList();
        var valid = roadmap.TargetAge is int age && roadmap.Domain is { } domain && skills.Count > 0
                    && skills.All(s => s is not null && s.Age == age && s.Domain == domain);
        var result = new List<RoadmapCheck>
        {
            valid ? Pass(RoadmapCheckCodes.SkillsValid, "Bộ có tuổi, lĩnh vực và kỹ năng hợp lệ.")
                  : Fail(RoadmapCheckCodes.SkillsValid, "Bộ phải có tuổi, lĩnh vực và kỹ năng hợp lệ.")
        };
        if (!valid)
        {
            result.Add(Pass(RoadmapCheckCodes.PhasesComplete, "Bỏ qua vì bộ chưa có kỹ năng hợp lệ."));
            result.Add(Pass(RoadmapCheckCodes.FocusReady, "Bỏ qua vì bộ chưa có kỹ năng hợp lệ."));
            result.Add(Pass(RoadmapCheckCodes.SkillsCovered, "Bỏ qua vì bộ chưa có kỹ năng hợp lệ."));
            result.Add(Pass(RoadmapCheckCodes.EnoughEvidence, "Bỏ qua vì bộ chưa có kỹ năng hợp lệ."));
            return result;
        }

        var targetAge = roadmap.TargetAge!.Value;
        var ordered = items.OrderBy(i => i.Position).ToList();
        var phases = ordered.Select(i => i.Phase).ToList();
        var phasesOk = phases.All(p => p.HasValue)
                       && Enum.GetValues<RoadmapPhase>().All(p => phases.Contains(p))
                       && phases.Zip(phases.Skip(1)).All(pair => pair.First <= pair.Second);
        result.Add(phasesOk
            ? Pass(RoadmapCheckCodes.PhasesComplete, "Đủ ba giai đoạn theo đúng thứ tự.")
            : Fail(RoadmapCheckCodes.PhasesComplete,
                "Mỗi truyện cần giai đoạn; bộ cần đủ Làm quen, Rèn luyện, Vận dụng theo đúng thứ tự."));

        var allowed = RoadmapSkillCatalog.TypesFor(codes);
        var ready = await RoadmapInteractionReadiness.LoadAsync(
            _unitOfWork, items.Select(i => i.StoryId).ToList(), targetAge, cancellationToken);
        var notReady = items.Where(i => i.FocusInteractionType is not { } t || !allowed.Contains(t) || !ready[i.StoryId].Contains(t))
            .Select(i => i.StoryId).ToList();
        result.Add(notReady.Count == 0
            ? Pass(RoadmapCheckCodes.FocusReady, "Mọi truyện có tương tác trọng tâm dùng được.")
            : Fail(RoadmapCheckCodes.FocusReady,
                $"Truyện chưa có tương tác trọng tâm dùng được cho bé {targetAge} tuổi: {Ids(notReady)}."));

        var focusTypes = items.Where(i => i.FocusInteractionType.HasValue).Select(i => i.FocusInteractionType!.Value).ToList();
        var catalogSkills = skills.Select(s => s!).ToList();
        var uncovered = catalogSkills.Where(s => !s.InteractionTypes.Any(focusTypes.Contains)).ToList();
        result.Add(uncovered.Count == 0
            ? Pass(RoadmapCheckCodes.SkillsCovered, "Mỗi kỹ năng có truyện luyện.")
            : Fail(RoadmapCheckCodes.SkillsCovered,
                $"Kỹ năng chưa có truyện luyện: {string.Join(", ", uncovered.Select(s => s.Name))}."));

        var thin = catalogSkills.Where(s => s.Mode is SkillScoringMode.C or SkillScoringMode.D
                                            || focusTypes.Count(s.InteractionTypes.Contains) < 5).ToList();
        result.Add(thin.Count == 0
            ? Pass(RoadmapCheckCodes.EnoughEvidence, "Đủ dữ liệu đánh giá.")
            : new RoadmapCheck(RoadmapCheckCodes.EnoughEvidence, false,
                $"Dữ liệu đánh giá ít: {string.Join(", ", thin.Select(s => s.Name))}.", IsWarning: true));
        return result;
    }
```
Thứ tự tên trong thông báo theo thứ tự `codes` đọc từ DB; để ổn định, sắp `skills` theo vị trí trong `RoadmapSkillCatalog.All`:
```csharp
        var skills = RoadmapSkillCatalog.All.Where(s => codes.Contains(s.Code)).Cast<RoadmapSkill?>()
            .Concat(codes.Where(c => RoadmapSkillCatalog.Find(c) is null).Select(_ => (RoadmapSkill?)null)).ToList();
```
(dùng dòng này thay cho `var skills = codes.Select(RoadmapSkillCatalog.Find).ToList();`).

Thay `CheckComboAsync`:
```csharp
    private async Task<RoadmapCheck> CheckComboAsync(
        ReadingRoadmap roadmap, IReadOnlyList<string> codes, CancellationToken cancellationToken)
    {
        var roadmapId = roadmap.Id;
        var sourceId = roadmap.ClonedFromId ?? 0;
        var age = roadmap.TargetAge;
        if (age == null)
        {
            return Pass(RoadmapCheckCodes.ComboUnique, "Không có bộ công khai trùng tuổi và kỹ năng.");
        }

        var others = await _unitOfWork.Repository<ReadingRoadmap>().FindAsync(
            other => other.Id != roadmapId && other.Id != sourceId && !other.IsDeleted
                     && other.Status == RoadmapTemplateStatus.Published && other.ArchivedAt == null
                     && other.TargetAge == age,
            cancellationToken: cancellationToken);
        var otherIds = others.Select(o => o.Id).ToList();
        var otherSkills = otherIds.Count == 0 ? [] : await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            s => otherIds.Contains(s.ReadingRoadmapId) && !s.IsDeleted, cancellationToken: cancellationToken);
        var mine = codes.ToHashSet();
        var existing = others.OrderBy(o => o.Id).FirstOrDefault(o =>
            otherSkills.Where(s => s.ReadingRoadmapId == o.Id).Select(s => s.SkillCode).ToHashSet().SetEquals(mine));
        return existing == null
            ? Pass(RoadmapCheckCodes.ComboUnique, "Không có bộ công khai trùng tuổi và kỹ năng.")
            : new RoadmapCheck(RoadmapCheckCodes.ComboUnique, false,
                $"Đã có bộ công khai cùng tuổi và cùng kỹ năng (bộ {existing.Id}). Hãy Nhân bản bộ đó thay vì tạo bộ mới.",
                existing.Id);
    }
```
Thêm `using StoryPlatform.Application.Features.RoadmapTemplates;` nếu cần. `RoadmapCheckDto` thêm `public bool IsWarning { get; set; }`; mọi chỗ map `RoadmapCheck → RoadmapCheckDto` gán `IsWarning = check.IsWarning`; mọi chỗ tính `CanSubmit` / chặn submit / `CanApprove` dựa trên checker dùng `checks.All(c => c.Passed || c.IsWarning)` (tìm bằng `grep -rn "Passed" src/Core/StoryPlatform.Application/Features/RoadmapTemplates`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapTemplates"`
Expected: PASS.

---

### Task 7: Kho lộ trình của phụ huynh — lọc và hiển thị kỹ năng

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh tìm lộ trình theo tuổi của con, theo lĩnh vực hoặc theo kỹ năng muốn con luyện, và thấy ngay mỗi lộ trình rèn gì, mục tiêu là gì, kéo dài bao nhiêu ngày. Nếu chép một lộ trình không đúng tuổi con, màn xem trước báo cho phụ huynh biết nhưng vẫn cho chép.

**Cần thêm / còn thiếu:**
- Đã có: `RoadmapLibraryService.ListAsync/GetAsync/PreviewAsync/CopyAsync`, `Warnings` trong `RoadmapChildPlanDto` (đang có `reading_level_outside_range`).
- Cần thêm: lọc `TargetAge` / `Domain` / `SkillCode`; trường mới trong DTO; cảnh báo `target_age_mismatch`.
- Còn thiếu / ngoài phạm vi: đăng ký lộ trình và trạng thái (2B); "lý do đề xuất" (3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/DTOs/RoadmapLibraryDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/RoadmapLibraryService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/RoadmapLibraryService.Copy.cs:170-185`
- Modify: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapHarness.cs` (list `RoadmapSkills` + `Back`)
- Test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/RoadmapLibraryServiceTests.cs`

**Interfaces:**
- Consumes: Task 1, `RoadmapSkillDtos` (Task 4).
- Produces: `RoadmapLibraryQueryDto.TargetAge (int?)`, `.Domain (string?)`, `.SkillCode (string?)`; `RoadmapLibraryItemDto.TargetAge (int?)`, `.Domain (RoadmapDomainDto?)`, `.Skills (List<RoadmapSkillDto>)`, `.OutcomeGoal (string?)`, `.TotalDays (int)`; `RoadmapLibraryStoryDto.Phase/FocusInteractionType (string?)`; warning code `"target_age_mismatch"`.

- [ ] **Step 1: Write the failing tests**

```csharp
    private ReadingRoadmap SkillTemplate(int id, int age, string[] skills, params int[] storyIds)
    {
        var roadmap = _h.AddTemplate(id, age <= 8 ? AgeBand.Age_6_8 : AgeBand.Age_9_10, 5,
            RoadmapTemplateStatus.Published, storyIds);
        roadmap.TargetAge = age;
        roadmap.Domain = SkillDomain.Thinking;
        roadmap.OutcomeGoal = "Mục tiêu";
        foreach (var code in skills)
            _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = _h.RoadmapSkills.Count + 1, ReadingRoadmapId = id, SkillCode = code });
        return roadmap;
    }

    [Fact]
    public async Task ListAsync_FiltersByAgeDomainAndSkill_AndReturnsSkills()
    {
        SkillTemplate(1, 8, ["Inference"]);
        SkillTemplate(2, 8, ["MainIdea"]);
        SkillTemplate(3, 7, ["Sequencing"]);

        var byAge = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto { TargetAge = 8 });
        Assert.Equal([2, 1], byAge.Items.Select(r => r.Id).Order().Reverse());

        var bySkill = await _sut.ListAsync(Owner, new RoadmapLibraryQueryDto { SkillCode = "Inference" });
        var row = Assert.Single(bySkill.Items);
        Assert.Equal((1, 8, "Thinking", "Mục tiêu"), (row.Id, row.TargetAge!.Value, row.Domain!.Code, row.OutcomeGoal));
        Assert.Equal(["Inference"], row.Skills.Select(s => s.Code));

        await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.ListAsync(Owner, new RoadmapLibraryQueryDto { TargetAge = 12 }));
    }

    [Fact]
    public async Task PreviewAsync_ChildAgeDiffersFromTarget_WarnsButStillCopies()
    {
        SkillTemplate(1, 8, ["Inference"], /* id truyện hợp lệ đang dùng trong các test Preview khác của file */ 10);
        _h.Children.Single(c => c.Id == Child).Age = 6;

        var plan = await _sut.PreviewAsync(Owner, 1, new RoadmapCopyRequestDto { ChildProfileIds = [Child] });

        var child = plan.Children.Single();
        Assert.Contains("target_age_mismatch", child.Warnings);
        Assert.Equal("Copy", child.Outcome);
    }
```
(Thay `10` bằng id truyện hợp lệ mà các test `PreviewAsync` hiện có trong file đang dùng với `Published(...)`.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapLibraryServiceTests"`
Expected: FAIL — build error (`TargetAge` trên query/DTO, `RoadmapSkills` trên harness).

- [ ] **Step 3: Implement**

Harness: `public readonly List<ReadingRoadmapSkill> RoadmapSkills = new();` + `Back(RoadmapSkills);`.

DTO: thêm vào `RoadmapLibraryQueryDto`:
```csharp
    public int? TargetAge { get; set; }
    public string? Domain { get; set; }
    public string? SkillCode { get; set; }
```
vào `RoadmapLibraryItemDto`:
```csharp
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    public int TotalDays { get; set; }
```
vào `RoadmapLibraryStoryDto`: `public string? Phase { get; set; }`, `public string? FocusInteractionType { get; set; }`.

`ListAsync` — sau phần tính `categoryId`:
```csharp
        var targetAge = query.TargetAge;
        if (targetAge is < RoadmapSkillCatalog.MinAge or > RoadmapSkillCatalog.MaxAge)
            throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        var filterByTarget = targetAge.HasValue;
        var targetValue = targetAge ?? 0;
        SkillDomain domainValue = default;
        var filterByDomain = !string.IsNullOrWhiteSpace(query.Domain);
        if (filterByDomain && !RoadmapSkillCatalog.TryParseDomain(query.Domain, out domainValue))
            throw new BadRequestException("Lĩnh vực không hợp lệ.");
        var filterBySkill = !string.IsNullOrWhiteSpace(query.SkillCode);
        if (filterBySkill && RoadmapSkillCatalog.Find(query.SkillCode!.Trim()) is null)
            throw new BadRequestException("Kỹ năng không hợp lệ.");
        var skillCode = query.SkillCode?.Trim() ?? string.Empty;
        var skillRoadmapIds = filterBySkill
            ? (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                s => s.SkillCode == skillCode && !s.IsDeleted, cancellationToken: cancellationToken))
                .Select(s => s.ReadingRoadmapId).ToList()
            : new List<int>();
```
và thêm vào `filter`:
```csharp
            && (!filterByTarget || roadmap.TargetAge == targetValue)
            && (!filterByDomain || roadmap.Domain == domainValue)
            && (!filterBySkill || skillRoadmapIds.Contains(roadmap.Id))
```
Sau khi có `roadmaps`, nạp kỹ năng một lần:
```csharp
        var skillRows = await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
            s => roadmapIds.Contains(s.ReadingRoadmapId) && !s.IsDeleted, cancellationToken: cancellationToken);
```
`ToItem` (hàm dựng `RoadmapLibraryItemDto`, dòng ~189) nhận thêm `IEnumerable<string> skillCodes` và `IEnumerable<ReadingRoadmapItem> roadmapItems`, gán:
```csharp
        dto.TargetAge = roadmap.TargetAge;
        dto.Domain = roadmap.Domain is { } d ? RoadmapSkillDtos.Domain(d) : null;
        dto.Skills = RoadmapSkillDtos.ForCodes(skillCodes);
        dto.OutcomeGoal = roadmap.OutcomeGoal;
        dto.TotalDays = roadmapItems.Sum(i => i.Days ?? roadmap.DefaultDaysPerStory);
```
Cập nhật hai nơi gọi (`ListAsync`, `GetAsync`). `GetAsync`: `RoadmapLibraryStoryDto` thêm `Phase = item.Phase?.ToString(), FocusInteractionType = item.FocusInteractionType?.ToString()`.

`RoadmapLibraryService.Copy.cs` — ngay sau khối `reading_level_outside_range`:
```csharp
        var childProfile = await _unitOfWork.Repository<ChildProfile>().GetByIdAsync(childId, cancellationToken);
        if (context.Roadmap.TargetAge is int target && childProfile?.Age is int childAge && childAge != target)
        {
            plan.Warnings.Add("target_age_mismatch");
        }
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmaps"`
Expected: PASS.

---

### Task 8: Dữ liệu seed

**Việc này làm gì (nói dễ hiểu):**
Cập nhật dữ liệu mẫu để môi trường demo có các lộ trình đã gắn tuổi, lĩnh vực và kỹ năng, cộng một lộ trình "Thám tử nhí tìm manh mối" cho bé 8 tuổi ở trạng thái nháp. Lộ trình nháp này cố ý chưa đủ tương tác nên khi gửi duyệt sẽ bị chặn — dùng để thử nhánh lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `40_reading_roadmaps.sql` (6 bộ), `41_reading_roadmap_items.sql` (8 dòng), `SeedDataAlignmentTests`, `Seed-Database.ps1` (bắt buộc số file liên tục).
- Cần thêm: cột mới cho 6 bộ; bộ 7; file `99_reading_roadmap_skills.sql`; phase/focus cho item; test alignment.
- Còn thiếu / ngoài phạm vi: seed tương tác tuổi 8 đã duyệt cho truyện Creator (để bộ 7 gửi duyệt được) — không làm trong 2A.

**Files:**
- Modify: `Database/Seed/40_reading_roadmaps.sql`
- Modify: `Database/Seed/41_reading_roadmap_items.sql`
- Create: `Database/Seed/99_reading_roadmap_skills.sql`
- Modify: `tests/StoryPlatform.UnitTests/SeedDataAlignmentTests.cs`

**Interfaces:**
- Consumes: tên bảng / cột Task 2, mã kỹ năng Task 1.

- [ ] **Step 1: Write the failing test** — thêm vào `SeedDataAlignmentTests` (dùng cách đọc file seed sẵn có trong lớp này; nếu lớp có helper đọc `Database/Seed/<file>`, dùng helper đó):

```csharp
    [Fact]
    public void RoadmapSkillSeed_UsesCatalogSkillsOfEachRoadmapsAgeAndDomain()
    {
        var roadmaps = new Dictionary<int, (int Age, SkillDomain Domain)>
        {
            [1] = (7, SkillDomain.Thinking), [2] = (7, SkillDomain.Thinking), [3] = (9, SkillDomain.Thinking),
            [4] = (7, SkillDomain.Thinking), [5] = (9, SkillDomain.Thinking), [6] = (7, SkillDomain.Cognition),
            [7] = (8, SkillDomain.Thinking)
        };
        var sql = File.ReadAllText(SeedPath("99_reading_roadmap_skills.sql"));
        var rows = System.Text.RegularExpressions.Regex.Matches(sql, @"\(\d+, (\d+), '(\w+)'");
        Assert.NotEmpty(rows);
        foreach (System.Text.RegularExpressions.Match row in rows)
        {
            var skill = RoadmapSkillCatalog.Find(row.Groups[2].Value);
            Assert.NotNull(skill);
            var (age, domain) = roadmaps[int.Parse(row.Groups[1].Value)];
            Assert.Equal((age, domain), (skill!.Age, skill.Domain));
        }
    }
```
(`SeedPath` = helper dựng đường dẫn tới `Database/Seed` mà file test đang dùng; nếu tên khác, dùng tên thật.)

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignmentTests"`
Expected: FAIL — file `99_reading_roadmap_skills.sql` không tồn tại.

- [ ] **Step 3: Update seed**

`40_reading_roadmaps.sql`: thêm cột `"TargetAge", "Domain", "OutcomeGoal"` vào danh sách cột và giá trị:
- bộ 1, 2, 4: `7, 'Thinking', 'Bé kể lại câu chuyện theo đúng trình tự'`
- bộ 3, 5: `9, 'Thinking', 'Bé phát hiện chi tiết vô lý trong truyện'`
- bộ 6: `7, 'Cognition', 'Bé quan sát tranh và kiểm chứng chi tiết'`
- thêm bộ 7:
```sql
    (7, 'Thám tử nhí tìm manh mối', 'Lộ trình suy luận và nhân quả cho bé 8 tuổi', 'Age_6_8', 1, 1,
     3, 2, 'Draft', 11, NULL,
     NULL, NULL, NULL, NULL,
     NULL, NULL, NULL, NOW() - INTERVAL '1 day', false, 8, 'Thinking', 'Bé suy luận từ chi tiết và nối nguyên nhân với kết quả')
```
Sửa comment đầu file thành `-- 40. reading_roadmaps (7): ...` và ghi chú: `Bộ 7 cố ý chưa có tương tác tuổi 8 trên truyện 13/14/16: gửi duyệt trượt focus_ready.`

`41_reading_roadmap_items.sql`: thêm cột `"Phase", "FocusInteractionType"`; dòng 1–8 hiện có điền `NULL, NULL`; thêm:
```sql
    (9, 7, 13, 1, 2, NOW() - INTERVAL '1 day', false, 'Familiarize', 'InferenceQuestion'),
    (10, 7, 14, 2, 2, NOW() - INTERVAL '1 day', false, 'Practice', 'CauseEffect'),
    (11, 7, 16, 3, 2, NOW() - INTERVAL '1 day', false, 'Apply', 'SceneTitle')
```
Sửa comment thành `(11)`.

`99_reading_roadmap_skills.sql`:
```sql
-- 99. reading_roadmap_skills (9): kỹ năng mục tiêu của bộ mẫu; mã lấy từ RoadmapSkillCatalog (tuổi + lĩnh vực của bộ).
INSERT INTO reading_roadmap_skills (
    "Id", "ReadingRoadmapId", "SkillCode", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 1, 'Sequencing', NOW() - INTERVAL '14 days', false),
    (2, 2, 'Sequencing', NOW() - INTERVAL '2 days', false),
    (3, 3, 'Inconsistency', NOW() - INTERVAL '2 days', false),
    (4, 4, 'Sequencing', NOW() - INTERVAL '5 days', false),
    (5, 5, 'Inconsistency', NOW() - INTERVAL '11 days', false),
    (6, 6, 'Observation', NOW() - INTERVAL '1 day', false),
    (7, 7, 'Inference', NOW() - INTERVAL '1 day', false),
    (8, 7, 'CauseEffect', NOW() - INTERVAL '1 day', false),
    (9, 7, 'MainIdea', NOW() - INTERVAL '1 day', false)
ON CONFLICT ("Id") DO NOTHING;
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignmentTests"`
Expected: PASS.

- [ ] **Step 5: Load seed into a local DB (nếu có PostgreSQL local)**

Run (PowerShell): `.\Database\Seed-Database.ps1` theo tham số mặc định của script.
Expected: chạy hết 99 file, không lỗi thứ tự / tên bảng. Nếu không có DB local: ghi rõ "chưa nạp seed thật" trong báo cáo.

---

### Task 9: Tài liệu test API và kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Viết trang hướng dẫn test các API của lộ trình theo kỹ năng (theo template bắt buộc của dự án) để người test bấm theo từng ca: đúng, sai từng điều kiện, sai quyền. Sau đó build và chạy toàn bộ test để chắc không làm hỏng chỗ khác.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/_template-api-test-guide.html`, tài khoản seed (`moderator_demo1` Id 11, `moderator_demo2` Id 12, `parent_demo1` Id 7).
- Cần thêm: `docs/api/lo-trinh-ky-nang-api-test-guide.html`.
- Còn thiếu / ngoài phạm vi: test API của 2B / 3.

**Files:**
- Create: `docs/api/lo-trinh-ky-nang-api-test-guide.html` (copy từ `_template-api-test-guide.html`)

- [ ] **Step 1: Copy template**

Run (PowerShell): `Copy-Item docs/api/_template-api-test-guide.html docs/api/lo-trinh-ky-nang-api-test-guide.html`

- [ ] **Step 2: Fill data section only** (theo CLAUDE.md mục 13)

Sửa `<title>`, `<header>`, section `#chung` và phần dữ liệu `<script>` tới dòng `HẾT PHẦN DỮ LIỆU`; đổi khóa localStorage thành `"lo-trinh-ky-nang-guide-vars"` / `"lo-trinh-ky-nang-guide-checks"`. Các bước (`STEPS`):
- `Task 1 — Danh mục kỹ năng`: `GET /api/v1/RoadmapTemplate/skills?age=8` — ok (moderator_demo1 → 200, 3 lĩnh vực `Language`, `Thinking`, `SocialEmotional`), neg `age=5` → 400 `"Tuổi phải từ 6 đến 10."`, neg token phụ huynh → 403, neg không token → 401.
- `Task 4 — Lưu mẫu`: `POST /api/v1/RoadmapTemplate` body `{ name, mainCategoryId: 1, readingLevelMin: 1, readingLevelMax: 3, defaultDaysPerStory: 2, targetAge: 8, domain: "Thinking", skillCodes: ["Inference","CauseEffect"], outcomeGoal: "..." }` → 200/201 theo code hiện tại, `ageBand: "6-8"`; một ca neg cho mỗi thông báo mục 4.1.
- `Task 5 — Truyện trong mẫu`: `PUT /api/v1/RoadmapTemplate/7/items` với 13/14/16 + phase/focus như seed → 200, `stories[*].focusReady = false`; neg phase `"Later"`; neg focus `"Logic"`. `GET /candidates?targetAge=8` → `readyInteractionTypes` rỗng cho 13/14/16.
- `Task 6 — Gửi duyệt`: `POST /api/v1/RoadmapTemplate/7/submit` (moderator_demo1) → lỗi chặn với `focus_ready` trượt, thông báo `"Truyện chưa có tương tác trọng tâm dùng được cho bé 8 tuổi: 13, 14, 16."` (mã HTTP + message đúng như `RoadmapTemplateService.Submission` trả khi `CanSubmit = false`); `GET /api/v1/RoadmapTemplate/7` → `checks` có `enough_evidence` với `isWarning: true`. Ghi rõ: cần DB vừa seed, chạy Task 5 trước.
- `Task 7 — Kho phụ huynh`: `GET /api/v1/RoadmapLibrary?targetAge=7` (parent_demo1) → bộ 1 (bộ Published tuổi 7); `?skillCode=Inconsistency` → bộ 5; `?targetAge=12` → 400; preview bộ 1 cho bé có tuổi ≠ 7 → `warnings` chứa `target_age_mismatch`.
Kết quả mong đợi phải đối chiếu lại với seed thật và code sau khi implement; điền đúng mã HTTP thật.

- [ ] **Step 3: Verify in browser**

Mở file trong Browser pane, kiểm không có lỗi console, số API / test case hiển thị đúng, vài request dựng đúng tài khoản / URL / body.

- [ ] **Step 4: Full build and test**

Run: `dotnet build`
Expected: Build succeeded, 0 error.
Run: `dotnet test`
Expected: tất cả PASS. Nếu có test ngoài phạm vi đã fail trước thay đổi, ghi rõ kèm output.

- [ ] **Step 5: Verify working tree**

Run: `git status` và `git diff --stat`
Expected: chỉ các file liệt kê trong plan này (+ migration sinh ra) thay đổi.
