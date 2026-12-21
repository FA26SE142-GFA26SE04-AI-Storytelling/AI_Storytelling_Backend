# Mục lỗi theo vị trí khi yêu cầu chỉnh sửa truyện (Phần A) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Moderator chỉ từng mục lỗi theo vị trí (cảnh, tranh, bìa, giọng đọc, từ vựng, câu đố, tương tác, metadata) ở cả Duyệt truyện và Báo cáo nội dung; creator phản hồi Đã sửa/Giải trình; moderator kết luận Đạt/Chưa đạt khi duyệt lại; creator chọn bản gốc khi tạo bản sửa.

**Architecture:** Dùng lại contract `parts` (`ChangeRequestPartDto`) đã có ở Duyệt truyện, thêm `quote` và mã `cover`. Mỗi phần được lưu thành một dòng `ModerationFinding` (bảng mới `moderation_findings`) kèm snapshot. Logic kiểm vị trí, snapshot, kết luận và phản hồi gom vào `ModerationFindingService` (Application, khởi tạo trực tiếp bằng `new ModerationFindingService(uow)` như `CreatorSafetyCheckService`, không đăng ký DI), được `PublicStoryReviewService`, `ContentReportReviewService`, `PublicStorySubmissionService`, `CreatorPublicationService` gọi. `Feedback` JSON vẫn ghi như cũ để Frontend hiện tại đọc được.

**Tech Stack:** .NET / ASP.NET Core, EF Core + PostgreSQL (jsonb), xUnit + Moq (harness list-backed `PublicStoryReviewHarness`, `ContentReportHarness`).

**Spec:** `docs/superpowers/specs/2026-12-20-moderation-findings-design.md`

## Global Constraints

- Tối đa phần trong một quyết định: `PublicReviewRequirements.MaxChangeParts` = 50.
- Ghi chú mỗi phần: 1..`PublicReviewRequirements.MaxPartNoteLength` (1000) ký tự.
- `Quote`: tối đa 500 ký tự, chỉ dùng với `scene_text`.
- `CreatorResponseText`: tối đa 1000 ký tự; bắt buộc khi `Explained`.
- Mã lỗi mới (đúng chuỗi): `FINDINGS_REQUIRED`, `FINDING_QUOTE_NOT_FOUND`, `FINDING_VERDICTS_INCOMPLETE`, `FINDING_RESPONSE_TEXT_REQUIRED`, `FINDING_NOT_EDITABLE`, `FINDINGS_UNANSWERED`.
- Mã phần: `scene_text`, `scene_image`, `scene_audio`, `quiz`, `vocabulary`, `listening`, `metadata`, `cover` (mới).
- Ánh xạ `ViolatedParts`: theo `StoryModerationParts.FromChangeParts` hiện có, thêm `cover → cover`.
- Không đổi hành vi gỡ truyện khi yêu cầu chỉnh sửa (phần B).
- Creator không bao giờ thấy `CreatedByUserId` / `VerdictByUserId`.
- Không commit/push (CLAUDE.md); bỏ bước commit.
- Lệnh EF: `dotnet ef migrations add <Name> --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`.

**Thay đổi phá vỡ contract cần báo Frontend:** sau Task 4–5, `request-changes` và `content-reports/{id}/decision` (outcome `RequestEditAndResubmit`) trả 400 `FINDINGS_REQUIRED` nếu không gửi `parts`. Màn Báo cáo nội dung hiện chỉ gửi `ViolatedParts` nên sẽ hỏng cho tới khi Frontend cập nhật.

---

## File Structure

| File | Trách nhiệm |
|---|---|
| Create `src/Core/StoryPlatform.Domain/Entities/ModerationFinding.cs` | Entity mục lỗi |
| Create `src/Core/StoryPlatform.Domain/Enums/FindingCreatorResponse.cs` | `Fixed`, `Explained` |
| Create `src/Core/StoryPlatform.Domain/Enums/FindingVerdict.cs` | `Passed`, `NotPassed` |
| Create `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationFindingConfiguration.cs` | Cấu hình EF |
| Create `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddModerationFindings.cs` (+Designer, snapshot) | Migration (sinh bằng lệnh) |
| Modify `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` | `DbSet<ModerationFinding>` |
| Create `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs` | Kiểm vị trí, snapshot, lưu, kết luận, phản hồi, vòng mới nhất |
| Create `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/ModerationFindingDtos.cs` | `ModerationFindingDto`, `FindingVerdictDto`, `FindingResponseRequest`, `ApproveRequestDto`, `FindingDraftSet` |
| Modify `.../Moderation/DTOs/PublicStoryReviewDtos.cs` | `Quote` vào `ChangeRequestPartDto`; `FindingVerdicts` vào `RequestChangesDto`, `RejectRequestDto` (+`Parts`); `Findings`, `PreviousFindings` vào `PublicReviewPackageDto` |
| Modify `.../Moderation/PublicReviewRequirements.cs` | `CoverPart`, `MaxQuoteLength` |
| Modify `.../Moderation/StoryModerationParts.cs` | `cover` trong `FromChangeParts` |
| Modify `.../Moderation/Services/PublicStoryReviewService.Decision.cs` | Bắt buộc `parts`, lưu finding, kết luận; xóa `NormalizeChangePart` (chuyển sang service) |
| Modify `.../Moderation/Services/PublicStoryReviewService.cs` | Package trả `Findings`/`PreviousFindings` |
| Modify `.../Moderation/Interfaces/IPublicStoryReviewService.cs` + `src/Core/StoryPlatform.Api/Controllers/PublicStoryReviewController.cs` | `ApproveAsync` nhận `ApproveRequestDto?` |
| Modify `.../ContentReports/DTOs/ContentReportDtos.cs` | `Parts` vào `ContentReportStoryDecisionDto`; `Findings` vào `ContentReportDetailDto` |
| Modify `.../ContentReports/Services/ContentReportReviewService.Decision.cs` (+ file dựng detail) | `parts`, lưu finding |
| Modify `.../Moderation/Services/PublicStorySubmissionService.cs` | Nối `previous` với item báo cáo; chặn `FINDINGS_UNANSWERED` |
| Modify `.../Moderation/Services/CreatorPublicationService.cs` + `Interfaces/ICreatorPublicationService.cs` + `DTOs/CreatorPublicationDtos.cs` + `Api/Controllers/CreatorPublicationController.cs` | API creator, đếm mục lỗi, bản gốc tùy chọn |
| Modify `Database/ai_storytelling_platform.dbml` | Bảng mới |
| Create `docs/api/moderation-findings-api-test-guide.html` | Hướng dẫn test API (từ template) |
| Create `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs` | Test service mới |
| Create `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs` | Test cấu hình EF |
| Modify harness + test hiện có | `PublicStoryReviewHarness`, `ContentReportHarness`, `PublicStoryReviewServiceTests`, `ContentReportReviewServiceTests`, `CreatorPublicationServiceTests`, `PublicStorySubmissionServiceTests`, và các test gọi `RequestEditAndResubmit` không có `parts` |

---

### Task 1: Entity, enum, cấu hình EF và migration

**Việc này làm gì (nói dễ hiểu):**
Tạo chỗ lưu "mục lỗi" trong cơ sở dữ liệu. Mỗi mục lỗi ghi lại moderator chỉ lỗi ở đâu, muốn sửa thế nào, creator trả lời ra sao, và lần duyệt lại kết luận đạt hay chưa. Đây là nền cho mọi task sau; task này chưa đổi hành vi nào của hệ thống.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationItem`, `Story`, `StoryVersion`, `UserAccount`; mẫu cấu hình `ModerationReviewViewConfiguration`; enum lưu string bằng `HasConversion<string>()`; migration EF trong `StoryPlatform.Infrastructure/Migrations`.
- Cần thêm: entity `ModerationFinding`, enum `FindingCreatorResponse`, `FindingVerdict`, bảng `moderation_findings`, `DbSet`, migration, cập nhật `.dbml`.
- Còn thiếu / ngoài phạm vi: chưa có logic ghi dữ liệu (Task 3 trở đi).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Entities/ModerationFinding.cs`
- Create: `src/Core/StoryPlatform.Domain/Enums/FindingCreatorResponse.cs`
- Create: `src/Core/StoryPlatform.Domain/Enums/FindingVerdict.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationFindingConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` (cạnh dòng 70 `DbSet<ModerationItem>`)
- Create (sinh bằng lệnh): `src/Core/StoryPlatform.Infrastructure/Migrations/<timestamp>_AddModerationFindings.cs`, `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs`
- Modify: `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs`

**Interfaces:**
- Produces: `ModerationFinding` (các property dưới), `FindingCreatorResponse { Fixed = 1, Explained = 2 }`, `FindingVerdict { Passed = 1, NotPassed = 2 }`, `ApplicationDbContext.ModerationFindings`.

- [ ] **Step 1: Xem mẫu model test hiện có**

Run: `sed -n 1,60p tests/StoryPlatform.IntegrationTests/Luong5ModeratorSchemaModelTests.cs`
Ghi nhận cách test dựng `ApplicationDbContext` (provider Npgsql + `options`) và cách lấy `context.Model.FindEntityType(...)`. Dùng đúng cách dựng đó ở Step 2.

- [ ] **Step 2: Viết model test (fail)**

```csharp
// tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.IntegrationTests;

public sealed class ModerationFindingModelTests
{
    [Fact]
    public void ModerationFinding_MapsToTableWithStringEnumsAndIndexes()
    {
        using var context = /* dựng ApplicationDbContext giống Luong5ModeratorSchemaModelTests */;
        var entity = context.Model.FindEntityType(typeof(ModerationFinding))!;

        Assert.Equal("moderation_findings", entity.GetTableName());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(ModerationFinding.CreatorResponse))!.GetProviderClrType());
        Assert.Equal(typeof(string), entity.FindProperty(nameof(ModerationFinding.Verdict))!.GetProviderClrType());
        Assert.Equal("jsonb", entity.FindProperty(nameof(ModerationFinding.TargetSnapshotJson))!.GetColumnType());
        Assert.Equal(32, entity.FindProperty(nameof(ModerationFinding.PartType))!.GetMaxLength());
        Assert.Equal(500, entity.FindProperty(nameof(ModerationFinding.Quote))!.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationFinding.ModerationItemId));
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationFinding.StoryId));
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(ModerationFinding.PreviousFindingId));
    }
}
```

Thay dòng `/* dựng ... */` bằng đúng đoạn dựng context đọc được ở Step 1 (không để comment trong code).

- [ ] **Step 3: Chạy test, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter ModerationFindingModelTests`
Expected: FAIL biên dịch (`ModerationFinding` chưa tồn tại).

- [ ] **Step 4: Tạo enum và entity**

```csharp
// src/Core/StoryPlatform.Domain/Enums/FindingCreatorResponse.cs
namespace StoryPlatform.Domain.Enums;

public enum FindingCreatorResponse
{
    Fixed = 1,
    Explained = 2
}
```

```csharp
// src/Core/StoryPlatform.Domain/Enums/FindingVerdict.cs
namespace StoryPlatform.Domain.Enums;

public enum FindingVerdict
{
    Passed = 1,
    NotPassed = 2
}
```

```csharp
// src/Core/StoryPlatform.Domain/Entities/ModerationFinding.cs
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Một mục lỗi theo vị trí trong quyết định kiểm duyệt; creator phản hồi, moderator kết luận khi duyệt lại.</summary>
public class ModerationFinding : BaseEntity
{
    public int ModerationItemId { get; set; }
    public virtual ModerationItem? ModerationItem { get; set; }

    public int StoryId { get; set; }
    public virtual Story? Story { get; set; }

    /// <summary>Bản bị báo cáo (bản moderator đang xem khi quyết định).</summary>
    public int StoryVersionId { get; set; }
    public virtual StoryVersion? StoryVersion { get; set; }

    public int? PreviousFindingId { get; set; }
    public virtual ModerationFinding? PreviousFinding { get; set; }

    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }
    public int? SceneIndex { get; set; }
    public string? Quote { get; set; }
    public string TargetSnapshotJson { get; set; } = "{}";
    public string Note { get; set; } = string.Empty;

    public int CreatedByUserId { get; set; }
    public virtual UserAccount? CreatedByUser { get; set; }

    public FindingCreatorResponse? CreatorResponse { get; set; }
    public string? CreatorResponseText { get; set; }
    public DateTime? RespondedAt { get; set; }

    public FindingVerdict? Verdict { get; set; }
    public int? VerdictByUserId { get; set; }
    public virtual UserAccount? VerdictByUser { get; set; }
    public DateTime? VerdictAt { get; set; }
}
```

- [ ] **Step 5: Cấu hình EF và DbSet**

```csharp
// src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationFindingConfiguration.cs
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ModerationFindingConfiguration : IEntityTypeConfiguration<ModerationFinding>
{
    public void Configure(EntityTypeBuilder<ModerationFinding> builder)
    {
        builder.ToTable("moderation_findings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PartType).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Quote).HasMaxLength(500);
        builder.Property(x => x.TargetSnapshotJson).HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Note).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.CreatorResponse).HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.CreatorResponseText).HasMaxLength(1000);
        builder.Property(x => x.Verdict).HasConversion<string>().HasMaxLength(16);

        builder.HasOne(x => x.ModerationItem).WithMany().HasForeignKey(x => x.ModerationItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Story).WithMany().HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.StoryVersion).WithMany().HasForeignKey(x => x.StoryVersionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.PreviousFinding).WithMany().HasForeignKey(x => x.PreviousFindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CreatedByUser).WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.VerdictByUser).WithMany().HasForeignKey(x => x.VerdictByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.ModerationItemId);
        builder.HasIndex(x => x.StoryId);
        builder.HasIndex(x => x.PreviousFindingId);

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

Trong `ApplicationDbContext.cs`, ngay dưới dòng `public DbSet<ModerationItem> ModerationItems => Set<ModerationItem>();` thêm:

```csharp
    public DbSet<ModerationFinding> ModerationFindings => Set<ModerationFinding>();
```

- [ ] **Step 6: Chạy model test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter ModerationFindingModelTests`
Expected: PASS.

- [ ] **Step 7: Sinh migration**

Run (từ gốc repo): `dotnet ef migrations add AddModerationFindings --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`
Mở file migration: `Up` chỉ có `CreateTable("moderation_findings")` + 6 FK + 3 index (cộng index FK do EF tự tạo cho `StoryVersionId`, `CreatedByUserId`, `VerdictByUserId`); không có thay đổi nào ở bảng khác. Nếu có thay đổi lạ ở bảng khác → dừng, báo người dùng (model đang lệch snapshot từ trước).

Run: `dotnet ef migrations has-pending-model-changes --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: không còn thay đổi chờ.

- [ ] **Step 8: Cập nhật dbml**

Trong `Database/ai_storytelling_platform.dbml`, thêm cạnh bảng `moderation_items`:

```
Table moderation_findings {
  Id int [pk, increment]
  ModerationItemId int [not null, ref: > moderation_items.Id]
  StoryId int [not null, ref: > stories.Id]
  StoryVersionId int [not null, ref: > story_versions.Id]
  PreviousFindingId int [ref: > moderation_findings.Id]
  PartType varchar(32) [not null, note: 'scene_text|scene_image|scene_audio|quiz|vocabulary|listening|metadata|cover']
  PartId int
  SceneIndex int
  Quote varchar(500)
  TargetSnapshotJson jsonb [not null]
  Note varchar(1000) [not null]
  CreatedByUserId int [not null, ref: > user_accounts.Id]
  CreatorResponse varchar(16) [note: 'Fixed|Explained']
  CreatorResponseText varchar(1000)
  RespondedAt timestamptz
  Verdict varchar(16) [note: 'Passed|NotPassed']
  VerdictByUserId int [ref: > user_accounts.Id]
  VerdictAt timestamptz
  CreatedAt timestamptz [not null]
  UpdatedAt timestamptz
  IsDeleted boolean [not null, default: false]
  indexes { ModerationItemId; StoryId; PreviousFindingId }
}
```

Đối chiếu tên bảng tham chiếu (`stories`, `story_versions`, `user_accounts`) và các cột của `BaseEntity` với cách viết các bảng khác trong file; sửa cho khớp nếu khác.

- [ ] **Step 9: Build**

Run: `dotnet build src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj`
Expected: Build succeeded.

---

### Task 2: Mở rộng contract `parts` (quote, cover)

**Việc này làm gì (nói dễ hiểu):**
Cho moderator chỉ lỗi ở ảnh bìa và trích đúng câu bị lỗi trong một cảnh. Đây chỉ là mở rộng "mẫu đơn" mà moderator gửi lên; việc kiểm và lưu làm ở task sau.

**Cần thêm / còn thiếu:**
- Đã có: `ChangeRequestPartDto { PartType, PartId, Note }`; các mã phần trong `PublicReviewRequirements`; `StoryModerationParts.FromChangeParts`.
- Cần thêm: `ChangeRequestPartDto.Quote`; `PublicReviewRequirements.CoverPart = "cover"`, `MaxQuoteLength = 500`; ánh xạ `cover → cover`.
- Còn thiếu / ngoài phạm vi: kiểm `quote` nằm trong cảnh (Task 3).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs:275-280`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/PublicReviewRequirements.cs:40-53`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/StoryModerationParts.cs:60-85`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs` (tạo file, test đầu tiên)

**Interfaces:**
- Produces: `ChangeRequestPartDto.Quote` (string?), `PublicReviewRequirements.CoverPart`, `PublicReviewRequirements.MaxQuoteLength`.

- [ ] **Step 1: Viết test fail**

```csharp
// tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class ModerationFindingServiceTests
{
    [Fact]
    public void FromChangeParts_MapsCoverToCoverPart()
    {
        var parts = StoryModerationParts.FromChangeParts(
        [
            new ChangeRequestPartDto { PartType = PublicReviewRequirements.CoverPart, Note = "Bìa tối" },
            new ChangeRequestPartDto { PartType = PublicReviewRequirements.SceneTextPart, PartId = 1, Note = "Sửa", Quote = "câu" }
        ]);

        Assert.Equal([StoryModerationParts.Content, StoryModerationParts.Cover], parts.OrderBy(StoryModerationParts.All.ToList().IndexOf).ToList());
    }
}
```

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter FromChangeParts_MapsCoverToCoverPart`
Expected: FAIL biên dịch (`CoverPart`, `Quote` chưa có).

- [ ] **Step 3: Cài đặt**

`PublicStoryReviewDtos.cs`, trong `ChangeRequestPartDto` thêm dưới `PartId`:

```csharp
    /// <summary>Câu trích trong cảnh (chỉ với scene_text, tối đa 500 ký tự).</summary>
    public string? Quote { get; set; }
```

`PublicReviewRequirements.cs`, dưới `MetadataPart`:

```csharp
    public const string CoverPart = "cover";
```

và dưới `MaxPartNoteLength`:

```csharp
    public const int MaxQuoteLength = 500;
```

`StoryModerationParts.FromChangeParts`, trong `switch` thêm nhánh trước `_ => null`:

```csharp
                PublicReviewRequirements.CoverPart => Cover,
```

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter FromChangeParts_MapsCoverToCoverPart`
Expected: PASS.

---

### Task 3: `ModerationFindingService`: kiểm vị trí, snapshot, lưu

**Việc này làm gì (nói dễ hiểu):**
Tạo một bộ xử lý dùng chung cho cả Duyệt truyện và Báo cáo nội dung. Nó kiểm từng mục lỗi moderator chỉ ra có đúng vị trí trong bản bị báo cáo không (cảnh có thật, câu trích có trong cảnh, câu đố thuộc đúng bản), chụp lại nội dung lúc đó để creator vẫn xem được về sau, và lưu thành các mục lỗi.

**Cần thêm / còn thiếu:**
- Đã có: `PublicStoryReviewService.NormalizeChangePart` (kiểm vị trí theo id cảnh/mục), harness `PublicStoryReviewHarness` (list-backed, `AddScene`, `AddListening`).
- Cần thêm: `ModerationFindingService.PrepareAsync` (kiểm + snapshot + suy ra `ViolatedParts`), `SaveAsync`, `ToDto`; DTO `ModerationFindingDto`, `FindingDraftSet`; kiểm `quote`; mã `cover`.
- Còn thiếu / ngoài phạm vi: nối vào hai luồng quyết định (Task 4, 5); kết luận (Task 6); phản hồi creator (Task 8).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/ModerationFindingDtos.cs`
- Modify: `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewHarness.cs` (thêm list `Findings`, `Back(Findings)`, thêm vocab/quiz helper nếu chưa có)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs`

**Interfaces:**
- Consumes: `ChangeRequestPartDto` (Task 2), `ModerationFinding` (Task 1).
- Produces:
  - `public sealed record FindingDraftSet(List<ChangeRequestPartDto> Parts, List<ModerationFinding> Findings, List<string> ViolatedParts);`
  - `public sealed class ModerationFindingService(IUnitOfWork uow)`
  - `Task<FindingDraftSet> PrepareAsync(Story story, StoryVersion version, IReadOnlyList<ChangeRequestPartDto>? parts, bool required, CancellationToken ct = default)`
  - `Task SaveAsync(ModerationItem item, int actorUserId, IEnumerable<ModerationFinding> findings, CancellationToken ct = default)`
  - `static ModerationFindingDto ToDto(ModerationFinding finding)`
  - `ModerationFindingDto { Id, PartType, PartId, SceneIndex, Quote, JsonElement Snapshot, Note, CreatorResponse, CreatorResponseText, RespondedAt, Verdict, VerdictAt, PreviousFindingId }` (không có id moderator)

- [ ] **Step 1: Thêm `Findings` vào harness**

Trong `PublicStoryReviewHarness`: thêm field `public readonly List<ModerationFinding> Findings = new();` và trong constructor thêm `Back(Findings);` cạnh `Back(Items);`. Làm tương tự trong `tests/StoryPlatform.UnitTests/Features/ContentReports/ContentReportHarness.cs` (field + `Back(Findings);` cạnh `Back(Items);`).

- [ ] **Step 2: Viết test fail**

Thêm vào `ModerationFindingServiceTests`:

```csharp
    private readonly PublicStoryReviewHarness _h = new();
    private ModerationFindingService Sut => new(_h.UnitOfWork.Object);
    private Story Story => _h.Stories[0];
    private StoryVersion Version => _h.Versions[0];

    private static ChangeRequestPartDto Part(string type, int? id = null, string note = "Cần sửa", string? quote = null) =>
        new() { PartType = type, PartId = id, Note = note, Quote = quote };

    [Fact]
    public async Task PrepareAsync_SceneTextWithQuote_SnapshotsSceneAndDerivesContent()
    {
        _h.AddScene(1, 3);
        _h.Scenes[0].SceneText = "Cá heo gọi  các bạn đến giúp.";

        var set = await Sut.PrepareAsync(Story, Version, [Part("scene_text", 1, quote: "gọi các bạn")], required: true);

        var finding = Assert.Single(set.Findings);
        Assert.Equal(3, finding.SceneIndex);
        Assert.Equal("gọi các bạn", finding.Quote);
        Assert.Contains("Cá heo gọi", finding.TargetSnapshotJson);
        Assert.Equal([StoryModerationParts.Content], set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_QuoteNotInScene_Throws()
    {
        _h.AddScene(1, 1);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            Sut.PrepareAsync(Story, Version, [Part("scene_text", 1, quote: "không có")], required: true));
        Assert.Equal("FINDING_QUOTE_NOT_FOUND", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_SceneOfAnotherVersion_Throws()
    {
        _h.AddScene(1, 1);
        _h.Scenes[0].StoryVersionId = 999;
        await Assert.ThrowsAsync<BadRequestException>(() =>
            Sut.PrepareAsync(Story, Version, [Part("scene_image", 1)], required: true));
    }

    [Fact]
    public async Task PrepareAsync_Required_EmptyParts_ThrowsFindingsRequired()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, [], required: true));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_NotRequired_EmptyParts_ReturnsEmpty()
    {
        var set = await Sut.PrepareAsync(Story, Version, null, required: false);
        Assert.Empty(set.Findings);
        Assert.Empty(set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_Cover_SnapshotsCoverAndIgnoresQuote()
    {
        var set = await Sut.PrepareAsync(Story, Version, [Part("cover", quote: "x")], required: true);
        var finding = Assert.Single(set.Findings);
        Assert.Null(finding.Quote);
        Assert.Null(finding.PartId);
        Assert.Contains("scene:1", finding.TargetSnapshotJson);
        Assert.Equal([StoryModerationParts.Cover], set.ViolatedParts);
    }

    [Fact]
    public async Task PrepareAsync_Quiz_SnapshotsQuestion()
    {
        _h.Quizzes.Add(new QuizItem { Id = 41, StoryVersionId = PublicStoryReviewHarness.VersionId, Question = "Ai giúp rùa?", CorrectAnswer = "Cá heo", Choices = "[\"Cá heo\",\"Cua\"]" });
        var set = await Sut.PrepareAsync(Story, Version, [Part("quiz", 41)], required: true);
        Assert.Contains("Ai giúp rùa?", Assert.Single(set.Findings).TargetSnapshotJson);
    }

    [Fact]
    public async Task PrepareAsync_ListeningInteraction_TakesSceneIndexFromScene()
    {
        _h.AddScene(1, 2);
        var interaction = _h.AddListening(7, PublicStoryReviewHarness.VersionId, ListeningInteractionType.EventOrdering, 0, "Sắp xếp", "a", "b");
        interaction.StorySceneId = 1;
        var set = await Sut.PrepareAsync(Story, Version, [Part("listening", 7)], required: true);
        Assert.Equal(2, Assert.Single(set.Findings).SceneIndex);
    }

    [Fact]
    public async Task PrepareAsync_TooManyParts_Throws()
    {
        var parts = Enumerable.Range(0, PublicReviewRequirements.MaxChangeParts + 1).Select(_ => Part("metadata")).ToList();
        await Assert.ThrowsAsync<BadRequestException>(() => Sut.PrepareAsync(Story, Version, parts, required: true));
    }

    [Fact]
    public async Task SaveAsync_SetsItemAndActorAndAdds()
    {
        var set = await Sut.PrepareAsync(Story, Version, [Part("metadata")], required: true);
        await Sut.SaveAsync(_h.Items[0], PublicStoryReviewHarness.ModeratorId, set.Findings);
        var saved = Assert.Single(_h.Findings);
        Assert.Equal(PublicStoryReviewHarness.ItemId, saved.ModerationItemId);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, saved.CreatedByUserId);
        Assert.Equal(PublicStoryReviewHarness.StoryId, saved.StoryId);
        Assert.Equal(PublicStoryReviewHarness.VersionId, saved.StoryVersionId);
    }
```

Bổ sung `using StoryPlatform.Application.Common.Exceptions; using StoryPlatform.Domain.Entities; using StoryPlatform.Domain.Enums;` ở đầu file.

- [ ] **Step 3: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter ModerationFindingServiceTests`
Expected: FAIL biên dịch (`ModerationFindingService` chưa có).

- [ ] **Step 4: Tạo DTO**

```csharp
// src/Core/StoryPlatform.Application/Features/Moderation/DTOs/ModerationFindingDtos.cs
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

public sealed record FindingDraftSet(List<ChangeRequestPartDto> Parts, List<ModerationFinding> Findings, List<string> ViolatedParts);

public sealed class ModerationFindingDto
{
    public int Id { get; init; }
    public string PartType { get; init; } = string.Empty;
    public int? PartId { get; init; }
    public int? SceneIndex { get; init; }
    public string? Quote { get; init; }
    public JsonElement Snapshot { get; init; }
    public string Note { get; init; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse? CreatorResponse { get; init; }
    public string? CreatorResponseText { get; init; }
    public DateTime? RespondedAt { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingVerdict? Verdict { get; init; }
    public DateTime? VerdictAt { get; init; }
    public int? PreviousFindingId { get; init; }
}

public sealed class FindingVerdictDto
{
    public int FindingId { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingVerdict Verdict { get; set; }
    /// <summary>Ghi chú mới cho mục bị chuyển sang vòng sau (chỉ dùng khi NotPassed trong request-changes).</summary>
    public string? NoteOverride { get; set; }
}

public sealed class FindingResponseRequest
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingCreatorResponse Response { get; set; }
    public string? Text { get; set; }
}

public sealed class ApproveRequestDto
{
    public List<FindingVerdictDto>? FindingVerdicts { get; set; }
}
```

- [ ] **Step 5: Tạo service (phần Prepare/Save/ToDto)**

```csharp
// src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation;

/// <summary>Mục lỗi theo vị trí: kiểm vị trí, chụp snapshot, lưu, kết luận khi duyệt lại và phản hồi của creator.</summary>
public sealed partial class ModerationFindingService(IUnitOfWork uow)
{
    public const string FindingsRequired = "FINDINGS_REQUIRED";
    public const string QuoteNotFound = "FINDING_QUOTE_NOT_FOUND";
    public const string VerdictsIncomplete = "FINDING_VERDICTS_INCOMPLETE";
    public const string ResponseTextRequired = "FINDING_RESPONSE_TEXT_REQUIRED";
    public const string NotEditable = "FINDING_NOT_EDITABLE";
    public const string Unanswered = "FINDINGS_UNANSWERED";
    public const int MaxResponseTextLength = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record VersionTargets(
        IReadOnlyList<StoryScene> Scenes,
        IReadOnlyList<MediaAsset> Assets,
        IReadOnlyList<QuizItem> Quizzes,
        IReadOnlyList<StoryVocabulary> Vocabulary,
        IReadOnlyList<ListeningInteraction> Listening);

    public async Task<FindingDraftSet> PrepareAsync(
        Story story, StoryVersion version, IReadOnlyList<ChangeRequestPartDto>? parts, bool required, CancellationToken ct = default)
    {
        var requested = parts ?? [];
        if (requested.Count == 0)
        {
            if (required) throw new BadRequestException(FindingsRequired);
            return new FindingDraftSet([], [], []);
        }
        if (requested.Count > PublicReviewRequirements.MaxChangeParts)
            throw new BadRequestException($"Tối đa {PublicReviewRequirements.MaxChangeParts} phần cần sửa trong một lần.");

        var targets = await LoadTargetsAsync(version.Id, ct);
        var normalized = new List<ChangeRequestPartDto>();
        var findings = new List<ModerationFinding>();
        foreach (var raw in requested)
        {
            var part = Normalize(raw, targets);
            normalized.Add(part);
            findings.Add(new ModerationFinding
            {
                StoryId = story.Id,
                StoryVersionId = version.Id,
                PartType = part.PartType,
                PartId = part.PartId,
                SceneIndex = ResolveSceneIndex(part, targets),
                Quote = part.Quote,
                Note = part.Note,
                TargetSnapshotJson = Snapshot(part, story, version, targets)
            });
        }

        return new FindingDraftSet(normalized, findings, StoryModerationParts.FromChangeParts(normalized));
    }

    public async Task SaveAsync(ModerationItem item, int actorUserId, IEnumerable<ModerationFinding> findings, CancellationToken ct = default)
    {
        var repository = uow.Repository<ModerationFinding>();
        foreach (var finding in findings)
        {
            finding.ModerationItemId = item.Id;
            finding.CreatedByUserId = actorUserId;
            await repository.AddAsync(finding, ct);
        }
    }

    public static ModerationFindingDto ToDto(ModerationFinding finding)
    {
        using var snapshot = JsonDocument.Parse(string.IsNullOrWhiteSpace(finding.TargetSnapshotJson) ? "{}" : finding.TargetSnapshotJson);
        return new ModerationFindingDto
        {
            Id = finding.Id,
            PartType = finding.PartType,
            PartId = finding.PartId,
            SceneIndex = finding.SceneIndex,
            Quote = finding.Quote,
            Snapshot = snapshot.RootElement.Clone(),
            Note = finding.Note,
            CreatorResponse = finding.CreatorResponse,
            CreatorResponseText = finding.CreatorResponseText,
            RespondedAt = finding.RespondedAt,
            Verdict = finding.Verdict,
            VerdictAt = finding.VerdictAt,
            PreviousFindingId = finding.PreviousFindingId
        };
    }

    private async Task<VersionTargets> LoadTargetsAsync(int versionId, CancellationToken ct)
    {
        var scenes = await uow.Repository<StoryScene>().FindAsync(x => x.StoryVersionId == versionId, cancellationToken: ct);
        var assets = await uow.Repository<MediaAsset>().FindAsync(
            x => x.StoryVersionId == versionId && x.ParentStoryPackageId == null && x.IsCurrent && !x.IsDeleted && x.Status == MediaStatus.Ready,
            cancellationToken: ct);
        var quizzes = await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        var vocabulary = await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        var listening = await uow.Repository<ListeningInteraction>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct);
        return new VersionTargets(scenes, assets, quizzes, vocabulary, listening);
    }

    private static ChangeRequestPartDto Normalize(ChangeRequestPartDto part, VersionTargets targets)
    {
        var type = part.PartType?.Trim().ToLowerInvariant() ?? string.Empty;
        var note = part.Note?.Trim() ?? string.Empty;
        if (PublicReviewRequirements.UnsupportedChangeParts.Contains(type))
            throw new BadRequestException($"Loại phần \"{type}\" chưa được hỗ trợ.");
        if (note.Length == 0 || note.Length > PublicReviewRequirements.MaxPartNoteLength)
            throw new BadRequestException(
                $"Mỗi phần cần sửa phải có ghi chú (tối đa {PublicReviewRequirements.MaxPartNoteLength} ký tự).");

        var id = part.PartId;
        var positionIsValid = type switch
        {
            PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart =>
                id.HasValue && targets.Scenes.Any(scene => scene.Id == id.Value),
            PublicReviewRequirements.QuizPart => id.HasValue && targets.Quizzes.Any(quiz => quiz.Id == id.Value),
            PublicReviewRequirements.VocabularyPart => id.HasValue && targets.Vocabulary.Any(word => word.Id == id.Value),
            PublicReviewRequirements.ListeningPart => id.HasValue && targets.Listening.Any(x => x.Id == id.Value),
            PublicReviewRequirements.MetadataPart or PublicReviewRequirements.CoverPart => !id.HasValue,
            _ => throw new BadRequestException($"PartType \"{type}\" không hợp lệ.")
        };
        if (!positionIsValid)
            throw new BadRequestException($"Vị trí cần sửa không hợp lệ cho loại phần \"{type}\".");

        string? quote = null;
        if (type == PublicReviewRequirements.SceneTextPart && !string.IsNullOrWhiteSpace(part.Quote))
        {
            quote = CollapseWhitespace(part.Quote);
            if (quote.Length > PublicReviewRequirements.MaxQuoteLength)
                throw new BadRequestException($"Câu trích tối đa {PublicReviewRequirements.MaxQuoteLength} ký tự.");
            var sceneText = CollapseWhitespace(targets.Scenes.Single(scene => scene.Id == id!.Value).SceneText);
            if (!sceneText.Contains(quote, StringComparison.Ordinal))
                throw new BadRequestException(QuoteNotFound);
        }

        return new ChangeRequestPartDto { PartType = type, PartId = id, Note = note, Quote = quote };
    }

    private static int? ResolveSceneIndex(ChangeRequestPartDto part, VersionTargets targets) => part.PartType switch
    {
        PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.SceneImagePart or PublicReviewRequirements.SceneAudioPart =>
            targets.Scenes.Single(scene => scene.Id == part.PartId!.Value).SceneIndex,
        PublicReviewRequirements.ListeningPart =>
            targets.Listening.Single(x => x.Id == part.PartId!.Value).StorySceneId is int sceneId
                ? targets.Scenes.FirstOrDefault(scene => scene.Id == sceneId)?.SceneIndex
                : null,
        _ => null
    };

    private static string Snapshot(ChangeRequestPartDto part, Story story, StoryVersion version, VersionTargets targets)
    {
        object payload = part.PartType switch
        {
            PublicReviewRequirements.SceneTextPart => SceneSnapshot(part, targets, includeText: true),
            PublicReviewRequirements.SceneImagePart => MediaSnapshot(part, targets, MediaType.Illustration),
            PublicReviewRequirements.SceneAudioPart => MediaSnapshot(part, targets, MediaType.TtsAudio),
            PublicReviewRequirements.CoverPart => new { coverImageUrl = story.CoverImageUrl },
            PublicReviewRequirements.QuizPart => targets.Quizzes.Single(x => x.Id == part.PartId!.Value) is var quiz
                ? new { type = quiz.Type.ToString(), question = quiz.Question, choices = quiz.Choices, correctAnswer = quiz.CorrectAnswer }
                : new { },
            PublicReviewRequirements.VocabularyPart => targets.Vocabulary.Single(x => x.Id == part.PartId!.Value) is var word
                ? new { term = word.Term, definition = word.Definition, sourceQuote = word.SourceQuote }
                : new { },
            PublicReviewRequirements.ListeningPart => targets.Listening.Single(x => x.Id == part.PartId!.Value) is var interaction
                ? new { type = interaction.Type.ToString(), targetLabel = interaction.TargetLabel, sceneIndex = ResolveSceneIndex(part, targets) }
                : new { },
            _ => new { title = version.Title, description = story.Description, lesson = version.Lesson }
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static object SceneSnapshot(ChangeRequestPartDto part, VersionTargets targets, bool includeText)
    {
        var scene = targets.Scenes.Single(x => x.Id == part.PartId!.Value);
        return new { sceneIndex = scene.SceneIndex, sceneText = includeText ? scene.SceneText : null, quote = part.Quote };
    }

    private static object MediaSnapshot(ChangeRequestPartDto part, VersionTargets targets, MediaType type)
    {
        var scene = targets.Scenes.Single(x => x.Id == part.PartId!.Value);
        var asset = targets.Assets.FirstOrDefault(x => x.StorySceneId == scene.Id && x.Type == type);
        return new { sceneIndex = scene.SceneIndex, mediaAssetId = asset?.Id, url = asset?.Url };
    }

    private static string CollapseWhitespace(string value) => WhitespaceRegex().Replace(value, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
```

Ghi chú cho người thực hiện: `MediaAsset.Url` là giá trị lưu trong DB (khóa lưu trữ hoặc URL gốc), không phải URL đã ký; khi trả cho client ở Task 8/10, nếu các DTO khác ký URL media qua một service ký, áp dụng cùng service đó cho `snapshot.url`. Tìm bằng `grep -rn "Sign" src/Core/StoryPlatform.Application/Features/ContentReports/ReportedContentBuilder.cs`.

- [ ] **Step 6: Chạy test, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter ModerationFindingServiceTests`
Expected: PASS toàn bộ.

---

### Task 4: Duyệt truyện: bắt buộc `parts` và lưu mục lỗi

**Việc này làm gì (nói dễ hiểu):**
Khi moderator ở màn Duyệt truyện bấm "Yêu cầu chỉnh sửa", hệ thống bắt phải chỉ ra ít nhất một vị trí lỗi, không cho chỉ tích ô chung chung nữa. Mỗi vị trí được lưu thành mục lỗi để creator xem và trả lời. Khi "Từ chối & khóa", moderator có thể chỉ vị trí lỗi nếu muốn, để creator hiểu lý do.

**Cần thêm / còn thiếu:**
- Đã có: `RequestChangesAsync` nhận `Parts` (tùy chọn) và `ViolatedParts`; `DecideAsync` mở transaction và cập nhật item; `NormalizeChangePart`.
- Cần thêm: dùng `ModerationFindingService.PrepareAsync(required: true)`; bỏ đường đi chỉ có `ViolatedParts`; lưu finding trong transaction của `DecideAsync`; `quote` trong `Feedback`; `RejectRequestDto.Parts` (tùy chọn); xóa `NormalizeChangePart` cũ.
- Còn thiếu / ngoài phạm vi: kết luận vòng trước (Task 6).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStoryReviewService.Decision.cs` (`RequestChangesAsync` 165-238, `RejectAsync` 240+, `NormalizeChangePart` 316-357, `DecideAsync` 358+)
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` (`RejectRequestDto`)
- Modify: `src/Core/StoryPlatform.Api/Controllers/PublicStoryReviewController.cs:92-98` (cập nhật `<remarks>`)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewServiceTests.cs` và các test liệt kê ở Step 6

**Interfaces:**
- Consumes: `ModerationFindingService.PrepareAsync`, `SaveAsync` (Task 3).
- Produces: `DecideAsync(..., IReadOnlyList<ModerationFinding>? findings = null, ...)` — tham số mới cuối danh sách trước `cancellationToken`, được Task 6 dùng lại.

- [ ] **Step 1: Viết test fail**

Thêm vào `PublicStoryReviewServiceTests`:

```csharp
    [Fact]
    public async Task RequestChangesAsync_OnlyViolatedParts_IsFindingsRequired()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.RequestChangesAsync(
            PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto { GeneralNote = "Sửa", ViolatedParts = ["content"] }));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
        Assert.Empty(_h.Findings);
    }

    [Fact]
    public async Task RequestChangesAsync_WithParts_SavesFindingsAndQuoteInFeedback()
    {
        _h.AddScene(1, 1);
        _h.Scenes[0].SceneText = "Mọi người cùng gỡ lưới.";
        _h.MarkAllViewed();

        await _h.Sut.RequestChangesAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Sửa",
                Parts = [new ChangeRequestPartDto { PartType = "scene_text", PartId = 1, Quote = "cùng gỡ lưới", Note = "Thêm người lớn" }]
            });

        var finding = Assert.Single(_h.Findings);
        Assert.Equal(PublicStoryReviewHarness.ItemId, finding.ModerationItemId);
        Assert.Equal("cùng gỡ lưới", finding.Quote);
        using var feedback = JsonDocument.Parse(_h.Items[0].Feedback!);
        Assert.Equal("cùng gỡ lưới", feedback.RootElement.GetProperty("parts")[0].GetProperty("quote").GetString());
        Assert.Equal("[\"content\"]", _h.Items[0].ViolatedPartsJson);
    }

    [Fact]
    public async Task RejectAsync_WithParts_SavesFindings()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        await _h.Sut.RejectAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RejectRequestDto
            {
                Reason = "Bạo lực", RejectionReasons = ["severe_violence"],
                Parts = [new ChangeRequestPartDto { PartType = "scene_image", PartId = 1, Note = "Tranh bạo lực" }]
            });
        Assert.Single(_h.Findings);
    }
```

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PublicStoryReviewServiceTests&(FullyQualifiedName~FindingsRequired|FullyQualifiedName~SavesFindings)"`
Expected: FAIL (biên dịch: `RejectRequestDto.Parts` chưa có; sau đó assertion).

- [ ] **Step 3: Thêm `Parts` vào `RejectRequestDto`**

Trong `RejectRequestDto` thêm:

```csharp
    /// <summary>Các vị trí lỗi (tùy chọn) để creator hiểu lý do; không có vòng phản hồi.</summary>
    public List<ChangeRequestPartDto>? Parts { get; set; }
```

- [ ] **Step 4: Sửa `RequestChangesAsync`**

Thay đoạn từ `var requested = request.Parts ?? new List<ChangeRequestPartDto>();` đến hết khối tính `violatedParts` (dòng 183-206) bằng:

```csharp
        var requested = request.Parts ?? new List<ChangeRequestPartDto>();
        StoryModerationPolicy.VerifyReadingMediaOnlyDecision(context.Story, request.ReadingMediaOnlyVerified, requested);

        var content = await LoadContentAsync(context.Version.Id, cancellationToken);
        EnsureRequiredViewsComplete(context, content, "Yêu cầu sửa");
        var findingService = new ModerationFindingService(_unitOfWork);
        var drafts = await findingService.PrepareAsync(context.Story, context.Version, requested, required: true, cancellationToken);
        var parts = drafts.Parts;
        var violatedParts = drafts.ViolatedParts;
```

Trong `feedbackJson`, đổi phép chiếu `parts` thành:

```csharp
            parts = parts.Select(part => new
            {
                partType = part.PartType,
                partId = part.PartId,
                quote = part.Quote,
                note = part.Note
            })
```

Và trong lời gọi `DecideAsync(...)` thêm đối số `findings: drafts.Findings` ngay trước `cancellationToken`.

Lưu ý: `ViolatedParts` của request không còn được đọc trong `RequestChangesAsync`.

- [ ] **Step 5: Sửa `DecideAsync` và `RejectAsync`; xóa `NormalizeChangePart`**

Trong chữ ký `DecideAsync`, thêm tham số `IReadOnlyList<ModerationFinding>? findings,` ngay trước `CancellationToken cancellationToken`, và cập nhật **mọi** lời gọi `DecideAsync` (Approve, RequestChanges, Reject): Approve truyền `findings: null`.

Trong thân `DecideAsync`, ngay sau `_unitOfWork.Repository<ModerationItem>().Update(item);` (sau khối gán item ở dòng ~437) thêm:

```csharp
            if (findings is { Count: > 0 })
            {
                await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, findings, cancellationToken);
            }
```

Trong `RejectAsync`, sau khi tính `violatedParts` (dòng ~267) thêm:

```csharp
        var rejectDrafts = await new ModerationFindingService(_unitOfWork)
            .PrepareAsync(context.Story, context.Version, request.Parts, required: false, cancellationToken);
```

và truyền `findings: rejectDrafts.Findings` vào `DecideAsync`. Không đổi quy tắc `ViolatedParts` / `RejectionReasons` của reject.

Xóa method `NormalizeChangePart` (dòng 316-357) vì logic đã chuyển sang `ModerationFindingService.Normalize`. Grep để chắc không còn chỗ dùng: `grep -rn "NormalizeChangePart" src/`.

- [ ] **Step 5b: Thông báo creator kèm số mục lỗi**

Trong `NotifySubmitterAsync` (cuối `PublicStoryReviewService.Decision.cs`), thêm tham số `int findingCount` ngay sau `string? reason`, và thêm `findingCount` vào object `payload` (sau `reason`). Lời gọi ở `DecideAsync` (dòng ~556) truyền `findings?.Count ?? 0`.

Test: trong `RequestChangesAsync_WithParts_SavesFindingsAndQuoteInFeedback`, thêm setup `_h.Notifications.Setup(x => x.CreateAsync(It.IsAny<int>(), NotificationType.ContentModerationResult, It.IsAny<string?>(), It.IsAny<CancellationToken>())).Callback<int, NotificationType, string?, CancellationToken>((_, _, p, _) => payload = p)` (khai báo `string? payload = null;` trước), rồi assert `JsonDocument.Parse(payload!).RootElement.GetProperty("findingCount").GetInt32() == 1`. Kiểm chữ ký `CreateAsync` thật bằng `grep -n "Task.*CreateAsync" src/Core/StoryPlatform.Application/Features/Notifications/Interfaces/INotificationService.cs` và chỉnh setup cho khớp.

Báo cáo nội dung: tìm chỗ gửi thông báo cho creator trong `ContentReportReviewService` (`grep -n "ContentModerationResult" src/Core/StoryPlatform.Application/Features/ContentReports/Services/*.cs`); nếu payload là object ẩn danh tương tự, thêm `findingCount = drafts.Findings.Count` ở Task 5 Step 6.

- [ ] **Step 6: Cập nhật test cũ dùng `ViolatedParts` không có `Parts`**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~PublicStoryReviewServiceTests`
Các test đang gửi `RequestChangesDto` chỉ có `ViolatedParts` hoặc `Parts` rỗng sẽ fail với `FINDINGS_REQUIRED`. Với mỗi test như vậy: nếu test kiểm hành vi khác (ví dụ trạng thái, thông báo, rollback), thêm `Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }]`; nếu test chính là kiểm "phải đánh dấu ít nhất một phần" thì đổi assertion sang `"FINDINGS_REQUIRED"`. Làm tương tự trong `tests/StoryPlatform.UnitTests/StoryReviewListeningTests.cs` và `tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs` nếu có gọi `RequestChangesAsync`.

- [ ] **Step 7: Cập nhật remarks controller**

Trong `PublicStoryReviewController` `<remarks>` của `RequestChanges`: thay "bắt buộc ghi chú chung và từ 1 đến 50 phần cần sửa" bằng "bắt buộc ghi chú chung và từ 1 đến 50 phần cần sửa (thiếu phần → 400 FINDINGS_REQUIRED; ViolatedParts được tự suy ra). scene_text có thể kèm quote (phải nằm trong cảnh); thêm loại cover cho ảnh bìa."

- [ ] **Step 8: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation|FullyQualifiedName~StoryReviewListening"`
Expected: PASS.

---

### Task 5: Báo cáo nội dung: `parts` trong quyết định

**Việc này làm gì (nói dễ hiểu):**
Màn Báo cáo nội dung (màn trong ảnh chụp) được chỉ lỗi theo vị trí giống Duyệt truyện. Khi chọn "Yêu cầu chỉnh sửa & gửi lại" phải chỉ ít nhất một vị trí; khi "Gỡ & khóa" thì chỉ vị trí là tùy chọn. Nhờ vậy creator nhận được danh sách lỗi cụ thể thay vì chỉ các ô "Phần vi phạm".

**Cần thêm / còn thiếu:**
- Đã có: `DecideStoryAsync` (`ContentReportStoryDecisionDto { Outcome, ViolatedParts, Reason, ... }`), `ResolveTargetVersionAsync` (bản bị báo cáo), `DecideRequestEditAsync`, `DecideRemoveAndLockAsync` (mỗi hàm tự mở transaction).
- Cần thêm: `ContentReportStoryDecisionDto.Parts`; `PrepareAsync(required: RequestEdit)`; lưu finding trong transaction; `ViolatedParts` suy ra khi yêu cầu chỉnh sửa; `parts` trong `Feedback` / `ReviewFeedback`.
- Còn thiếu / ngoài phạm vi: `ArchiveAsync` (endpoint `/archive` cũ) giữ nguyên, không nhận `parts`. Hiển thị finding trong `GET` chi tiết làm ở Task 10.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ContentReports/DTOs/ContentReportDtos.cs` (`ContentReportStoryDecisionDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/ContentReports/Services/ContentReportReviewService.Decision.cs` (`DecideStoryAsync` 54-104, `DecideRequestEditAsync` 228+, `DecideRemoveAndLockAsync` 381+)
- Test: `tests/StoryPlatform.UnitTests/Features/ContentReports/ContentReportReviewServiceTests.cs`, `ContentReportGapTests.cs`, và các file Step 6

**Interfaces:**
- Consumes: `ModerationFindingService.PrepareAsync`, `SaveAsync`.
- Produces: `ContentReportStoryDecisionDto.Parts` (`List<ChangeRequestPartDto>?`).

- [ ] **Step 1: Xem một test RequestEdit có sẵn để dựng dữ liệu**

Run: `sed -n 940,1000p tests/StoryPlatform.UnitTests/Features/ContentReports/ContentReportReviewServiceTests.cs`
Ghi nhận cách test tạo report + item đã claim và gọi `DecideStoryAsync` (tên helper, hằng số item id). Dùng đúng các helper đó cho test mới ở Step 2 (thay `GivenClaimedPublicReport()` bên dưới bằng helper thật).

- [ ] **Step 2: Viết test fail**

```csharp
    [Fact]
    public async Task DecideStoryAsync_RequestEdit_WithoutParts_IsFindingsRequired()
    {
        var itemId = GivenClaimedPublicReport();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _h.Sut.DecideStoryAsync(ContentReportHarness.ModeratorId, itemId,
            new ContentReportStoryDecisionDto { Outcome = StoryModerationOutcome.RequestEditAndResubmit, ViolatedParts = ["content"], Reason = "Sửa" }));
        Assert.Equal("FINDINGS_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_WithParts_SavesFindingsAgainstReportedVersion()
    {
        var itemId = GivenClaimedPublicReport();
        await _h.Sut.DecideStoryAsync(ContentReportHarness.ModeratorId, itemId,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RequestEditAndResubmit, Reason = "Sửa",
                Parts = [new ChangeRequestPartDto { PartType = "cover", Note = "Bìa tối" }]
            });
        var finding = Assert.Single(_h.Findings);
        Assert.Equal(itemId, finding.ModerationItemId);
        Assert.Equal(_h.Items.Single(x => x.Id == itemId).TargetVersionId, finding.StoryVersionId);
        Assert.Equal("[\"cover\"]", _h.Items.Single(x => x.Id == itemId).ViolatedPartsJson);
    }

    [Fact]
    public async Task DecideStoryAsync_RemoveAndLock_WithoutParts_StillAllowed()
    {
        var itemId = GivenClaimedPublicReport();
        await _h.Sut.DecideStoryAsync(ContentReportHarness.ModeratorId, itemId,
            new ContentReportStoryDecisionDto
            {
                Outcome = StoryModerationOutcome.RemoveAndLock, Reason = "Gỡ", ViolatedParts = ["content"],
                ArchiveReason = ArchivedReason.Inappropriate
            });
        Assert.Empty(_h.Findings);
    }
```

- [ ] **Step 3: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ContentReportReviewServiceTests&FullyQualifiedName~Parts"`
Expected: FAIL (biên dịch `Parts`).

- [ ] **Step 4: Thêm `Parts` vào DTO**

Trong `ContentReportStoryDecisionDto` (cần `using StoryPlatform.Application.Features.Moderation.DTOs;`):

```csharp
    /// <summary>Vị trí lỗi: bắt buộc ≥ 1 khi RequestEditAndResubmit, tùy chọn khi RemoveAndLock.</summary>
    public List<ChangeRequestPartDto>? Parts { get; set; }
```

- [ ] **Step 5: Sửa `DecideStoryAsync`**

Thay dòng `var violatedParts = StoryModerationParts.NormalizeAndValidate(request.ViolatedParts, required: !useRejectionReasons);` và dòng `var targetVersion = ...` bằng:

```csharp
        var targetVersion = await ResolveTargetVersionAsync(context, request.TargetVersionId, cancellationToken);
        var isRequestEdit = request.Outcome == StoryModerationOutcome.RequestEditAndResubmit;
        FindingDraftSet drafts;
        if (targetVersion == null)
        {
            if (isRequestEdit || request.Parts is { Count: > 0 })
                throw new BadRequestException("MODERATION_DECISION_INVALID");
            drafts = new FindingDraftSet([], [], []);
        }
        else
        {
            drafts = await new ModerationFindingService(_unitOfWork)
                .PrepareAsync(context.Story, targetVersion, request.Parts, required: isRequestEdit, cancellationToken);
        }
        var violatedParts = isRequestEdit
            ? drafts.ViolatedParts
            : StoryModerationParts.NormalizeAndValidate(request.ViolatedParts, required: !useRejectionReasons);
```

Truyền `drafts` xuống: đổi chữ ký `DecideRequestEditAsync(..., StoryVersion? targetVersion, FindingDraftSet drafts, CancellationToken)` và `DecideRemoveAndLockAsync(..., List<string> rejectionReasons, FindingDraftSet drafts, CancellationToken)`, cập nhật hai lời gọi.

- [ ] **Step 6: Lưu finding và `parts` trong hai hàm quyết định**

Trong `DecideRequestEditAsync`, ngay sau `_unitOfWork.Repository<ModerationItem>().Update(item);`:

```csharp
            item.Feedback = JsonSerializer.Serialize(new
            {
                generalNote = reason,
                outcome = StoryModerationOutcome.RequestEditAndResubmit.ToString(),
                violatedParts,
                parts = drafts.Parts.Select(part => new { partType = part.PartType, partId = part.PartId, quote = part.Quote, note = part.Note })
            });
            await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, drafts.Findings, cancellationToken);
```

(gán `item.Feedback` trước `Update` nếu thứ tự trong code yêu cầu; trong harness thứ tự không ảnh hưởng). Trong khối `targetVersion.Moderation.ReviewFeedback = JsonSerializer.Serialize(new { ... })` (dòng ~281) thêm thuộc tính `parts = drafts.Parts.Select(part => new { partType = part.PartType, partId = part.PartId, quote = part.Quote, note = part.Note })`.

Trong `DecideRemoveAndLockAsync`, sau `_unitOfWork.Repository<ModerationItem>().Update(item);` thêm:

```csharp
            if (drafts.Findings.Count > 0)
            {
                await new ModerationFindingService(_unitOfWork).SaveAsync(item, context.Actor.Id, drafts.Findings, cancellationToken);
            }
```

- [ ] **Step 7: Cập nhật test cũ**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ContentReports|FullyQualifiedName~RoadmapLibraryServiceTests|FullyQualifiedName~RoadmapNeedsUpdateTests"`
Mỗi test gọi `RequestEditAndResubmit` không có `Parts` (6 test trong `ContentReportReviewServiceTests`, 1 trong `RoadmapLibraryServiceTests`, 1 trong `RoadmapNeedsUpdateTests` — kiểm xem các test roadmap có thực sự đi qua `DecideStoryAsync` không; nếu là enum của luồng khác thì bỏ qua): thêm `Parts = [new ChangeRequestPartDto { PartType = "metadata", Note = "Sửa" }]` và sửa assertion `ViolatedPartsJson` mong đợi thành `["content"]` nếu test đang kiểm giá trị cũ client gửi.
Expected sau khi sửa: PASS.

---

### Task 6: Kết luận Đạt / Chưa đạt khi duyệt lại

**Việc này làm gì (nói dễ hiểu):**
Khi creator gửi bản sửa lên, moderator phải kết luận từng mục lỗi cũ là đã đạt hay chưa. Chỉ duyệt công khai được khi mọi mục đạt. Mục chưa đạt tự chuyển sang lần yêu cầu sửa tiếp theo, kèm ghi chú mới nếu moderator muốn. Nhờ vậy không mục lỗi nào bị bỏ quên giữa các vòng.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationItem.PreviousItemId` (item duyệt lại trỏ về item đã yêu cầu sửa); `ApproveAsync(actor, item)` chưa có body.
- Cần thêm: `ModerationFindingService.ApplyVerdictsAsync`; `FindingVerdicts` trong `RequestChangesDto`, `RejectRequestDto`, `ApproveRequestDto`; `ApproveAsync` nhận `ApproveRequestDto?`; sinh mục kế thừa.
- Còn thiếu / ngoài phạm vi: item duyệt lại sau Báo cáo nội dung chỉ có `PreviousItemId` sau Task 7.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` (`RequestChangesDto`, `RejectRequestDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStoryReviewService.Decision.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IPublicStoryReviewService.cs:19`
- Modify: `src/Core/StoryPlatform.Api/Controllers/PublicStoryReviewController.cs:84-90`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs`, `PublicStoryReviewServiceTests.cs`

**Interfaces:**
- Consumes: `FindingVerdictDto`, `ApproveRequestDto` (Task 3).
- Produces:
  - `public enum FindingVerdictMode { Approve, RequestChanges, Reject }` (trong `ModerationFindingService.cs`)
  - `Task<List<ModerationFinding>> ApplyVerdictsAsync(ModerationItem current, StoryVersion currentVersion, int actorUserId, IReadOnlyList<FindingVerdictDto>? verdicts, FindingVerdictMode mode, CancellationToken ct = default)` — trả về các mục kế thừa chưa lưu (chỉ khác rỗng ở `RequestChanges`).
  - `Task<List<ModerationFinding>> ListForItemAsync(int moderationItemId, CancellationToken ct = default)`
  - `IPublicStoryReviewService.ApproveAsync(int actorUserId, int itemId, ApproveRequestDto? request = null, CancellationToken cancellationToken = default)`

- [ ] **Step 1: Viết test fail cho service**

Thêm vào `ModerationFindingServiceTests`:

```csharp
    private ModerationItem GivenResubmissionWithPreviousFindings(params int[] findingIds)
    {
        _h.Items[0].Status = ModerationItemStatus.ChangesRequested;
        _h.Items.Add(new ModerationItem
        {
            Id = 200, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Claimed,
            ClaimedByUserId = PublicStoryReviewHarness.ModeratorId, StoryId = PublicStoryReviewHarness.StoryId,
            StoryVersionId = PublicStoryReviewHarness.VersionId, IsResubmission = true, PreviousItemId = PublicStoryReviewHarness.ItemId
        });
        foreach (var id in findingIds)
            _h.Findings.Add(new ModerationFinding
            {
                Id = id, ModerationItemId = PublicStoryReviewHarness.ItemId, StoryId = PublicStoryReviewHarness.StoryId,
                StoryVersionId = PublicStoryReviewHarness.VersionId, PartType = "quiz", PartId = 41, Note = "Đáp án sai",
                TargetSnapshotJson = "{\"question\":\"Ai?\"}", CreatedByUserId = PublicStoryReviewHarness.ModeratorId,
                CreatorResponse = FindingCreatorResponse.Fixed
            });
        return _h.Items[1];
    }

    [Fact]
    public async Task ApplyVerdicts_Approve_MissingVerdict_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.ApplyVerdictsAsync(current, Version, PublicStoryReviewHarness.ModeratorId,
            [new FindingVerdictDto { FindingId = 1, Verdict = FindingVerdict.Passed }], FindingVerdictMode.Approve));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task ApplyVerdicts_Approve_WithNotPassed_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1);
        await Assert.ThrowsAsync<BadRequestException>(() => Sut.ApplyVerdictsAsync(current, Version, PublicStoryReviewHarness.ModeratorId,
            [new FindingVerdictDto { FindingId = 1, Verdict = FindingVerdict.NotPassed }], FindingVerdictMode.Approve));
    }

    [Fact]
    public async Task ApplyVerdicts_UnknownFindingId_Throws()
    {
        var current = GivenResubmissionWithPreviousFindings(1);
        await Assert.ThrowsAsync<BadRequestException>(() => Sut.ApplyVerdictsAsync(current, Version, PublicStoryReviewHarness.ModeratorId,
            [new FindingVerdictDto { FindingId = 1, Verdict = FindingVerdict.Passed }, new FindingVerdictDto { FindingId = 99, Verdict = FindingVerdict.Passed }],
            FindingVerdictMode.Approve));
    }

    [Fact]
    public async Task ApplyVerdicts_RequestChanges_CarriesNotPassedWithoutPartId()
    {
        var current = GivenResubmissionWithPreviousFindings(1, 2);
        var carried = await Sut.ApplyVerdictsAsync(current, Version, PublicStoryReviewHarness.ModeratorId,
        [
            new FindingVerdictDto { FindingId = 1, Verdict = FindingVerdict.Passed },
            new FindingVerdictDto { FindingId = 2, Verdict = FindingVerdict.NotPassed, NoteOverride = "Vẫn sai" }
        ], FindingVerdictMode.RequestChanges);

        var next = Assert.Single(carried);
        Assert.Equal(2, next.PreviousFindingId);
        Assert.Null(next.PartId);
        Assert.Equal("Vẫn sai", next.Note);
        Assert.Equal("quiz", next.PartType);
        Assert.Equal("{\"question\":\"Ai?\"}", next.TargetSnapshotJson);
        Assert.Equal(FindingVerdict.Passed, _h.Findings.Single(f => f.Id == 1).Verdict);
        Assert.Equal(FindingVerdict.NotPassed, _h.Findings.Single(f => f.Id == 2).Verdict);
        Assert.Equal(PublicStoryReviewHarness.ModeratorId, _h.Findings.Single(f => f.Id == 2).VerdictByUserId);
    }

    [Fact]
    public async Task ApplyVerdicts_NoPreviousFindings_IgnoresEmptyVerdicts()
    {
        var carried = await Sut.ApplyVerdictsAsync(_h.Items[0], Version, PublicStoryReviewHarness.ModeratorId, null, FindingVerdictMode.Approve);
        Assert.Empty(carried);
    }
```

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingServiceTests&FullyQualifiedName~ApplyVerdicts"`
Expected: FAIL biên dịch.

- [ ] **Step 3: Cài đặt `ApplyVerdictsAsync`, `ListForItemAsync`**

Thêm vào `ModerationFindingService.cs` (ngoài class):

```csharp
public enum FindingVerdictMode { Approve, RequestChanges, Reject }
```

Thêm vào class:

```csharp
    public async Task<List<ModerationFinding>> ListForItemAsync(int moderationItemId, CancellationToken ct = default) =>
        (await uow.Repository<ModerationFinding>().FindAsync(x => x.ModerationItemId == moderationItemId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.Id).ToList();

    public async Task<List<ModerationFinding>> ApplyVerdictsAsync(
        ModerationItem current, StoryVersion currentVersion, int actorUserId,
        IReadOnlyList<FindingVerdictDto>? verdicts, FindingVerdictMode mode, CancellationToken ct = default)
    {
        var previous = current.PreviousItemId is int previousId ? await ListForItemAsync(previousId, ct) : [];
        var given = verdicts ?? [];
        if (previous.Count == 0)
        {
            if (given.Count > 0) throw new BadRequestException(VerdictsIncomplete);
            return [];
        }

        var byId = given.GroupBy(x => x.FindingId).ToDictionary(g => g.Key, g => g.Last());
        if (byId.Count != given.Count || byId.Count != previous.Count || previous.Any(f => !byId.ContainsKey(f.Id)))
            throw new BadRequestException(VerdictsIncomplete);
        if (mode == FindingVerdictMode.Approve && byId.Values.Any(v => v.Verdict != FindingVerdict.Passed))
            throw new BadRequestException(VerdictsIncomplete);

        var now = DateTime.UtcNow;
        var carried = new List<ModerationFinding>();
        var repository = uow.Repository<ModerationFinding>();
        foreach (var finding in previous)
        {
            var verdict = byId[finding.Id];
            finding.Verdict = verdict.Verdict;
            finding.VerdictByUserId = actorUserId;
            finding.VerdictAt = now;
            repository.Update(finding);

            if (mode != FindingVerdictMode.RequestChanges || verdict.Verdict != FindingVerdict.NotPassed) continue;
            var note = string.IsNullOrWhiteSpace(verdict.NoteOverride) ? finding.Note : verdict.NoteOverride.Trim();
            if (note.Length > PublicReviewRequirements.MaxPartNoteLength)
                throw new BadRequestException(
                    $"Mỗi phần cần sửa phải có ghi chú (tối đa {PublicReviewRequirements.MaxPartNoteLength} ký tự).");
            carried.Add(new ModerationFinding
            {
                StoryId = finding.StoryId,
                StoryVersionId = currentVersion.Id,
                PreviousFindingId = finding.Id,
                PartType = finding.PartType,
                PartId = null,
                SceneIndex = finding.SceneIndex,
                Quote = finding.Quote,
                TargetSnapshotJson = finding.TargetSnapshotJson,
                Note = note
            });
        }
        return carried;
    }
```

Nếu `IGenericRepository<T>` không có `Update`, kiểm `grep -n "void Update" src/Core/StoryPlatform.Application/Abstractions/Persistence/IGenericRepository.cs`; code hiện có gọi `_unitOfWork.Repository<ModerationItem>().Update(item)` nên method tồn tại.

- [ ] **Step 4: Chạy test service, xác nhận pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingServiceTests"`
Expected: PASS.

- [ ] **Step 5: Viết test fail cho luồng Duyệt truyện**

Thêm vào `PublicStoryReviewServiceTests`:

```csharp
    private void GivenPreviousRoundFinding(int findingId = 900)
    {
        _h.Items.Add(new ModerationItem
        {
            Id = 90, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = PublicStoryReviewHarness.VersionId, DecidedAt = DateTime.UtcNow.AddDays(-1)
        });
        _h.Items[0].IsResubmission = true;
        _h.Items[0].PreviousItemId = 90;
        _h.Findings.Add(new ModerationFinding
        {
            Id = findingId, ModerationItemId = 90, StoryId = PublicStoryReviewHarness.StoryId, StoryVersionId = PublicStoryReviewHarness.VersionId,
            PartType = "metadata", Note = "Đổi tiêu đề", TargetSnapshotJson = "{}", CreatedByUserId = PublicStoryReviewHarness.ModeratorId,
            CreatorResponse = FindingCreatorResponse.Fixed
        });
    }

    [Fact]
    public async Task ApproveAsync_PreviousFindingsWithoutVerdicts_IsBadRequest()
    {
        _h.MakeApprovable();
        GivenPreviousRoundFinding();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _h.Sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId));
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", ex.Message);
    }

    [Fact]
    public async Task ApproveAsync_AllPassed_RecordsVerdicts()
    {
        _h.MakeApprovable();
        GivenPreviousRoundFinding();
        await _h.Sut.ApproveAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new ApproveRequestDto { FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.Passed }] });
        Assert.Equal(FindingVerdict.Passed, _h.Findings.Single().Verdict);
    }

    [Fact]
    public async Task RequestChangesAsync_NotPassedOnly_CarriesFindingWithoutNewParts()
    {
        _h.AddScene(1, 1);
        _h.MarkAllViewed();
        GivenPreviousRoundFinding();
        await _h.Sut.RequestChangesAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId,
            new RequestChangesDto
            {
                GeneralNote = "Chưa sửa xong",
                FindingVerdicts = [new FindingVerdictDto { FindingId = 900, Verdict = FindingVerdict.NotPassed }]
            });
        var carried = _h.Findings.Single(f => f.ModerationItemId == PublicStoryReviewHarness.ItemId);
        Assert.Equal(900, carried.PreviousFindingId);
        Assert.Equal("[\"content\"]", _h.Items[0].ViolatedPartsJson);
    }
```

- [ ] **Step 6: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PublicStoryReviewServiceTests&(FullyQualifiedName~Verdicts|FullyQualifiedName~Carries)"`
Expected: FAIL biên dịch (`ApproveRequestDto` param, `FindingVerdicts`).

- [ ] **Step 7: DTO, interface, controller**

`RequestChangesDto` và `RejectRequestDto` thêm:

```csharp
    /// <summary>Kết luận cho từng mục lỗi của vòng trước (bắt buộc đủ khi item là lần gửi lại có mục lỗi).</summary>
    public List<FindingVerdictDto>? FindingVerdicts { get; set; }
```

`IPublicStoryReviewService.ApproveAsync` đổi thành:

```csharp
    Task<PublicReviewDecisionResultDto> ApproveAsync(
        int actorUserId, int itemId, ApproveRequestDto? request = null, CancellationToken cancellationToken = default);
```

`PublicStoryReviewController.Approve`:

```csharp
    [HttpPost("{itemId:int}/approve")]
    public async Task<ActionResult<ApiResponse<PublicReviewDecisionResultDto>>> Approve(
        int itemId, [FromBody] ApproveRequestDto? request, CancellationToken cancellationToken)
    {
        var result = await _reviewService.ApproveAsync(GetCurrentUserId(), itemId, request, cancellationToken);
        return HandleResult(result, "Đã duyệt và công khai truyện.");
    }
```

Kiểm các chỗ khác gọi `ApproveAsync(` với `cancellationToken` theo vị trí: `grep -rn "\.ApproveAsync(" src tests | grep -v "Removal\|Roadmap\|Badge"` và sửa sang đối số có tên `cancellationToken:` nếu đang truyền token ở vị trí thứ 3.

- [ ] **Step 8: Nối kết luận vào ba quyết định**

`ApproveAsync`: đổi chữ ký giống interface. Ngay sau kiểm `blockers.Count > 0` thêm:

```csharp
        var findingService = new ModerationFindingService(_unitOfWork);
        await findingService.ApplyVerdictsAsync(context.Item, context.Version, context.Actor.Id,
            request?.FindingVerdicts, FindingVerdictMode.Approve, cancellationToken);
```

`RequestChangesAsync`: thay đoạn tạo `drafts` (Task 4 Step 4) bằng:

```csharp
        var findingService = new ModerationFindingService(_unitOfWork);
        var carried = await findingService.ApplyVerdictsAsync(context.Item, context.Version, context.Actor.Id,
            request.FindingVerdicts, FindingVerdictMode.RequestChanges, cancellationToken);
        var drafts = await findingService.PrepareAsync(context.Story, context.Version, requested,
            required: carried.Count == 0, cancellationToken);
        if (carried.Count + drafts.Findings.Count > PublicReviewRequirements.MaxChangeParts)
            throw new BadRequestException($"Tối đa {PublicReviewRequirements.MaxChangeParts} phần cần sửa trong một lần.");
        var allFindings = carried.Concat(drafts.Findings).ToList();
        var parts = drafts.Parts
            .Concat(carried.Select(f => new ChangeRequestPartDto { PartType = f.PartType, Quote = f.Quote, Note = f.Note }))
            .ToList();
        var violatedParts = StoryModerationParts.FromChangeParts(parts);
```

và truyền `findings: allFindings` vào `DecideAsync`.

`RejectAsync`: trước khi tạo `rejectDrafts` thêm:

```csharp
        await new ModerationFindingService(_unitOfWork).ApplyVerdictsAsync(context.Item, context.Version, context.Actor.Id,
            request.FindingVerdicts, FindingVerdictMode.Reject, cancellationToken);
```

Lưu ý transaction: các thay đổi `Verdict` được entity tracking ghi xuống ở `SaveChangesAsync` trong `DecideAsync`; nếu `DecideAsync` ném lỗi thì transaction rollback nên kết luận cũng không lưu. Không gọi `SaveChangesAsync` trong `ApplyVerdictsAsync`.

- [ ] **Step 9: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation"`
Expected: PASS.

---

### Task 7: Nối lần gửi lại với Báo cáo nội dung và chặn mục chưa phản hồi

**Việc này làm gì (nói dễ hiểu):**
Khi creator sửa xong truyện bị báo cáo và gửi lại, bản gửi lại phải được nối với quyết định báo cáo trước đó, để moderator thấy các mục lỗi cũ và kết luận từng mục. Đồng thời, creator không gửi duyệt lại được khi còn mục lỗi chưa trả lời.

**Cần thêm / còn thiếu:**
- Đã có: `PublicStorySubmissionService.SubmitAsync` tạo item với `PreviousItemId = previous?.Id`; `FindReturnedItemAsync` chỉ xét item `PublicStoryReview`.
- Cần thêm: `FindReturnedItemAsync` xét cả item `ContentReport` `ChangesRequested`; `ModerationFindingService.FindLatestChangesRequestedAsync`, `ListLatestRoundAsync`, `EnsureLatestRoundAnsweredAsync`; gọi kiểm trong submit.
- Còn thiếu / ngoài phạm vi: luồng hoàn lượt gửi duyệt (`TokenQuotaService.Creator`, dùng `PreviousItemId == changesRequestedItemId`) sẽ bắt đầu thấy item báo cáo làm `previous`; Step 5 kiểm hành vi này, nếu đổi số lượt thì dừng và báo người dùng.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStorySubmissionService.cs` (`SubmitAsync` ~133, `FindReturnedItemAsync` 425-443)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStorySubmissionServiceTests.cs`, `ModerationFindingServiceTests.cs`

**Interfaces:**
- Produces:
  - `Task<ModerationItem?> FindLatestChangesRequestedAsync(int storyId, CancellationToken ct = default)` — item mới nhất (theo `DecidedAt`, rồi `Id`) của truyện có `Status == ChangesRequested`, `ItemType` là `PublicStoryReview` hoặc `ContentReport`, và là quyết định mới nhất trong số các item đã quyết định của hai loại đó.
  - `Task<List<ModerationFinding>> ListLatestRoundAsync(int storyId, CancellationToken ct = default)`
  - `Task EnsureLatestRoundAnsweredAsync(int storyId, CancellationToken ct = default)` — ném `ConflictException(Unanswered, Unanswered)` nếu còn mục `CreatorResponse == null`.

- [ ] **Step 1: Viết test fail**

Trong `ModerationFindingServiceTests`:

```csharp
    [Fact]
    public async Task EnsureLatestRoundAnswered_UnansweredFinding_Throws()
    {
        GivenResubmissionWithPreviousFindings(1);
        _h.Items.RemoveAt(1);
        _h.Items[0].DecidedAt = DateTime.UtcNow;
        _h.Findings[0].CreatorResponse = null;
        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.EnsureLatestRoundAnsweredAsync(PublicStoryReviewHarness.StoryId));
        Assert.Equal("FINDINGS_UNANSWERED", ex.Message);
    }

    [Fact]
    public async Task FindLatestChangesRequested_ContentReportItem_IsReturned()
    {
        _h.Items[0].Status = ModerationItemStatus.Approved;
        _h.Items[0].DecidedAt = DateTime.UtcNow.AddDays(-2);
        _h.Items.Add(new ModerationItem
        {
            Id = 300, ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.ChangesRequested,
            StoryId = PublicStoryReviewHarness.StoryId, DecidedAt = DateTime.UtcNow
        });
        Assert.Equal(300, (await Sut.FindLatestChangesRequestedAsync(PublicStoryReviewHarness.StoryId))?.Id);
    }
```

Trong `PublicStorySubmissionServiceTests`, đọc trước một test submit thành công (`grep -n "public async Task SubmitAsync" tests/StoryPlatform.UnitTests/Features/Moderation/PublicStorySubmissionServiceTests.cs | head`) để dùng đúng helper dựng truyện sẵn sàng gửi; rồi thêm hai test:
  - `SubmitAsync_LatestContentReportChangesRequested_LinksPreviousItem`: thêm item `ContentReport` `ChangesRequested` (`Id = 300`, `DecidedAt = now`) cho truyện, không có finding; submit thành công; assert item mới có `PreviousItemId == 300` và `IsResubmission == true`.
  - `SubmitAsync_UnansweredFinding_IsConflict`: như trên nhưng thêm một `ModerationFinding` (`ModerationItemId = 300`, `CreatorResponse = null`); assert `ConflictException` với message `"FINDINGS_UNANSWERED"` và không có item mới.

Thêm `Back(Findings)` vào harness test này nếu nó không dùng `PublicStoryReviewHarness` (kiểm field `_h` ở dòng ~20).

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EnsureLatestRoundAnswered|FullyQualifiedName~FindLatestChangesRequested|FullyQualifiedName~LinksPreviousItem|FullyQualifiedName~UnansweredFinding"`
Expected: FAIL.

- [ ] **Step 3: Cài đặt trong service**

```csharp
    public async Task<ModerationItem?> FindLatestChangesRequestedAsync(int storyId, CancellationToken ct = default)
    {
        var decided = await uow.Repository<ModerationItem>().FindAsync(
            x => x.StoryId == storyId && x.DecidedAt != null && !x.IsDeleted
                 && (x.ItemType == ModerationItemType.PublicStoryReview || x.ItemType == ModerationItemType.ContentReport),
            cancellationToken: ct);
        var latest = decided.OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        return latest?.Status == ModerationItemStatus.ChangesRequested ? latest : null;
    }

    public async Task<List<ModerationFinding>> ListLatestRoundAsync(int storyId, CancellationToken ct = default) =>
        await FindLatestChangesRequestedAsync(storyId, ct) is { } latest ? await ListForItemAsync(latest.Id, ct) : [];

    public async Task EnsureLatestRoundAnsweredAsync(int storyId, CancellationToken ct = default)
    {
        if ((await ListLatestRoundAsync(storyId, ct)).Any(x => x.CreatorResponse == null))
            throw new ConflictException(Unanswered, Unanswered);
    }
```

Kiểm chữ ký `ConflictException(string message, string code)` bằng `grep -n "public ConflictException" src/Core/StoryPlatform.Application/Common/Exceptions/*.cs`; code hiện có dùng `new ConflictException("STORY_REMOVED_AND_LOCKED", "STORY_REMOVED_AND_LOCKED")`.

- [ ] **Step 4: Sửa submission**

Trong `SubmitAsync`, ngay trước `var returned = await FindReturnedItemAsync(story.Id, cancellationToken);` thêm:

```csharp
        await new ModerationFindingService(_unitOfWork).EnsureLatestRoundAnsweredAsync(story.Id, cancellationToken);
```

Trong `FindReturnedItemAsync`, đổi điều kiện `item.ItemType == ModerationItemType.PublicStoryReview` thành:

```csharp
            item => (item.ItemType == ModerationItemType.PublicStoryReview
                     || (item.ItemType == ModerationItemType.ContentReport && item.Status == ModerationItemStatus.ChangesRequested))
```

(giữ nguyên phần còn lại). Item báo cáo chỉ được tính khi `ChangesRequested`, nên các báo cáo bị bỏ qua / gỡ không ảnh hưởng.

- [ ] **Step 5: Chạy test liên quan, kiểm hoàn lượt**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~PublicStorySubmission|FullyQualifiedName~TokenQuota|FullyQualifiedName~ModerationFindingServiceTests"`
Expected: PASS. Nếu test `TokenQuota*` đổi kết quả (lượt gửi lại sau báo cáo được miễn phí/hoàn khác trước) → dừng, báo người dùng quyết định trước khi sửa test.

---

### Task 8: API creator: xem mục lỗi, phản hồi, đếm

**Việc này làm gì (nói dễ hiểu):**
Creator mở truyện bị yêu cầu sửa sẽ thấy danh sách mục lỗi: ở đâu, nội dung lúc bị báo cáo, moderator muốn sửa gì. Với từng mục, creator chọn "Đã sửa" hoặc "Giải trình" (giải trình thì phải ghi lý do). Danh sách truyện và danh sách báo cáo hiện thêm "đã trả lời bao nhiêu / tổng bao nhiêu mục".

**Cần thêm / còn thiếu:**
- Đã có: `CreatorPublicationController` (route `/api/v1/creator/...`, `[HasPermission(Permissions.Creator.Studio)]`), `CreatorPublicationService.AuthorizeCreator`, `GetStatusAsync`, `ListContentReportsAsync`.
- Cần thêm: `ModerationFindingService.RespondAsync`; service creator `ListFindingsAsync`, `RespondToFindingAsync`; 2 route; `FindingCount`, `AnsweredFindingCount` trong `CreatorPublicationStatus` và `CreatorContentReportDto`.
- Còn thiếu / ngoài phạm vi: giao diện Frontend.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/ModerationFindingService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/CreatorPublicationService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/ICreatorPublicationService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/CreatorPublicationDtos.cs` (dòng 19 `CreatorPublicationStatus`, dòng 87 `CreatorContentReportDto`)
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorPublicationController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs`

**Interfaces:**
- Produces:
  - `ModerationFindingService.RespondAsync(int storyId, int findingId, FindingResponseRequest request, CancellationToken ct = default) : Task<ModerationFinding>`
  - `ICreatorPublicationService.ListFindingsAsync(int userId, int storyId, CancellationToken ct = default) : Task<List<ModerationFindingDto>>`
  - `ICreatorPublicationService.RespondToFindingAsync(int userId, int storyId, int findingId, FindingResponseRequest input, CancellationToken ct = default) : Task<ModerationFindingDto>`
  - `CreatorPublicationStatus.FindingCount`, `.AnsweredFindingCount` (`int { get; init; }`), tương tự cho `CreatorContentReportDto`.

- [ ] **Step 1: Viết test fail**

Trong `CreatorPublicationServiceTests` (harness đã có `Findings` từ Task 3):

```csharp
    private ModerationFinding GivenChangesRequestedWithFinding()
    {
        h.Stories[0].IsPublished = false;
        h.Items.Add(new ModerationItem
        {
            Id = 120, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.ChangesRequested,
            StoryId = StoryId, StoryVersionId = VersionId, DecidedAt = DateTime.UtcNow
        });
        var finding = new ModerationFinding
        {
            Id = 1, ModerationItemId = 120, StoryId = StoryId, StoryVersionId = VersionId, PartType = "metadata",
            Note = "Đổi tiêu đề", TargetSnapshotJson = "{\"title\":\"Cũ\"}", CreatedByUserId = Moderator
        };
        h.Findings.Add(finding);
        return finding;
    }

    [Fact]
    public async Task ListFindings_ReturnsLatestRoundWithoutModeratorId()
    {
        GivenChangesRequestedWithFinding();
        var list = await service.ListFindingsAsync(Creator, StoryId);
        var dto = Assert.Single(list);
        Assert.Equal("Cũ", dto.Snapshot.GetProperty("title").GetString());
        Assert.DoesNotContain("CreatedByUserId", System.Text.Json.JsonSerializer.Serialize(dto));
    }

    [Fact]
    public async Task RespondToFinding_ExplainedWithoutText_IsBadRequest()
    {
        GivenChangesRequestedWithFinding();
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Explained }));
        Assert.Equal("FINDING_RESPONSE_TEXT_REQUIRED", ex.Message);
    }

    [Fact]
    public async Task RespondToFinding_Fixed_SavesAndCanBeChanged()
    {
        GivenChangesRequestedWithFinding();
        await service.RespondToFindingAsync(Creator, StoryId, 1, new FindingResponseRequest { Response = FindingCreatorResponse.Fixed, Text = "Đã đổi" });
        await service.RespondToFindingAsync(Creator, StoryId, 1, new FindingResponseRequest { Response = FindingCreatorResponse.Explained, Text = "Giữ vì ..." });
        Assert.Equal(FindingCreatorResponse.Explained, h.Findings[0].CreatorResponse);
        Assert.NotNull(h.Findings[0].RespondedAt);
    }

    [Fact]
    public async Task RespondToFinding_AfterResubmission_IsConflict()
    {
        GivenChangesRequestedWithFinding();
        h.Items.Add(new ModerationItem { Id = 121, ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Pending,
            StoryId = StoryId, StoryVersionId = VersionId, PreviousItemId = 120, IsResubmission = true });
        var ex = await Assert.ThrowsAsync<ConflictException>(() => service.RespondToFindingAsync(Creator, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed }));
        Assert.Equal("FINDING_NOT_EDITABLE", ex.Message);
    }

    [Fact]
    public async Task RespondToFinding_OtherCreator_IsForbiddenOrNotFound()
    {
        GivenChangesRequestedWithFinding();
        h.Users.Add(new UserAccount { Id = 21, Username = "other", Email = "o@example.com", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        await Assert.ThrowsAnyAsync<AppException>(() => service.RespondToFindingAsync(21, StoryId, 1,
            new FindingResponseRequest { Response = FindingCreatorResponse.Fixed }));
    }

    [Fact]
    public async Task PublicationStatus_CountsFindings()
    {
        GivenChangesRequestedWithFinding().CreatorResponse = FindingCreatorResponse.Fixed;
        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal(1, status.FindingCount);
        Assert.Equal(1, status.AnsweredFindingCount);
    }
```

Kiểm tên lớp cơ sở ngoại lệ (`AppException`) bằng `sed -n 1,30p src/Core/StoryPlatform.Application/Common/Exceptions/AppException.cs`; dùng đúng tên lớp cha chung của `ForbiddenException`/`NotFoundException`.

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPublicationServiceTests&(FullyQualifiedName~Finding)"`
Expected: FAIL biên dịch.

- [ ] **Step 3: `RespondAsync` trong `ModerationFindingService`**

```csharp
    public async Task<ModerationFinding> RespondAsync(int storyId, int findingId, FindingResponseRequest request, CancellationToken ct = default)
    {
        var latest = await FindLatestChangesRequestedAsync(storyId, ct);
        var finding = latest == null ? null : (await ListForItemAsync(latest.Id, ct)).FirstOrDefault(x => x.Id == findingId);
        if (latest == null || finding == null
            || await uow.Repository<ModerationItem>().ExistsAsync(x => x.PreviousItemId == latest.Id && !x.IsDeleted, ct))
            throw new ConflictException(NotEditable, NotEditable);

        var text = request.Text?.Trim();
        if (string.IsNullOrEmpty(text)) text = null;
        if (request.Response == FindingCreatorResponse.Explained && text == null)
            throw new BadRequestException(ResponseTextRequired);
        if (text?.Length > MaxResponseTextLength)
            throw new BadRequestException($"Phản hồi tối đa {MaxResponseTextLength} ký tự.");
        if (!Enum.IsDefined(request.Response))
            throw new BadRequestException("MODERATION_DECISION_INVALID");

        finding.CreatorResponse = request.Response;
        finding.CreatorResponseText = text;
        finding.RespondedAt = DateTime.UtcNow;
        uow.Repository<ModerationFinding>().Update(finding);
        await uow.SaveChangesAsync(ct);
        return finding;
    }
```

- [ ] **Step 4: Service creator, interface, DTO đếm**

Trong `CreatorPublicationDtos.cs`: thêm vào thân record `CreatorPublicationStatus` (đã có `{ ... init; }` như `ReviewFeedback`):

```csharp
    public int FindingCount { get; init; }
    public int AnsweredFindingCount { get; init; }
```

và thêm hai property `init` y hệt vào `CreatorContentReportDto` (nếu record đó chưa có thân `{ }` thì thêm thân).

Trong `ICreatorPublicationService` thêm hai method theo **Interfaces** ở trên.

Trong `CreatorPublicationService` thêm:

```csharp
    public async Task<List<ModerationFindingDto>> ListFindingsAsync(int userId, int storyId, CancellationToken ct = default)
    {
        await AuthorizeCreator(userId, storyId, ct);
        return (await new ModerationFindingService(uow).ListLatestRoundAsync(storyId, ct)).Select(ModerationFindingService.ToDto).ToList();
    }

    public Task<ModerationFindingDto> RespondToFindingAsync(int userId, int storyId, int findingId, FindingResponseRequest input, CancellationToken ct = default) =>
        Locked(storyId, async () =>
        {
            await AuthorizeCreator(userId, storyId, ct);
            return ModerationFindingService.ToDto(await new ModerationFindingService(uow).RespondAsync(storyId, findingId, input, ct));
        });
```

Kiểm `Locked(...)` trả `Task<T>` với lambda async (đã dùng trong `CreateRevisionAsync`); nếu `Locked` mở transaction và commit, bỏ `SaveChangesAsync` thừa trong `RespondAsync` không cần — `SaveChangesAsync` hai lần vẫn an toàn.

Trong `GetStatusAsync`, khi dựng `CreatorPublicationStatus` (dòng ~190-200, nơi gán `ReviewFeedback = ...`), thêm:

```csharp
            FindingCount = latestRound.Count,
            AnsweredFindingCount = latestRound.Count(x => x.CreatorResponse != null),
```

với `var latestRound = await new ModerationFindingService(uow).ListLatestRoundAsync(storyId, ct);` đặt trước khối dựng DTO.

Trong `ListContentReportsAsync` (dòng ~610-660), với mỗi report có item đã quyết định: `var itemFindings = await findingService.ListForItemAsync(item.Id, ct);` và gán `FindingCount = itemFindings.Count, AnsweredFindingCount = itemFindings.Count(x => x.CreatorResponse != null)` (0 khi chưa quyết định). Nếu danh sách lớn, gom một lần `FindAsync(x => itemIds.Contains(x.ModerationItemId))` rồi `GroupBy` thay vì gọi từng item.

- [ ] **Step 5: Controller**

Thêm vào `CreatorPublicationController`:

```csharp
    /// <summary>Mục lỗi của lần yêu cầu sửa mới nhất (không có thông tin moderator).</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/findings")]
    public async Task<ActionResult<ApiResponse<List<ModerationFindingDto>>>> ListFindings(int storyId, CancellationToken ct) =>
        HandleResult(await service.ListFindingsAsync(GetCurrentUserId(), storyId, ct));

    /// <summary>Phản hồi một mục lỗi: Fixed (text tùy chọn) hoặc Explained (bắt buộc text). Sửa được tới khi gửi duyệt lại.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPut("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/response")]
    public async Task<ActionResult<ApiResponse<ModerationFindingDto>>> RespondToFinding(int storyId, int findingId, [FromBody] FindingResponseRequest input, CancellationToken ct) =>
        HandleResult(await service.RespondToFindingAsync(GetCurrentUserId(), storyId, findingId, input, ct));
```

- [ ] **Step 6: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPublication|FullyQualifiedName~ModerationFindingServiceTests"`
Expected: PASS.

Nếu có test route kiểm danh sách route creator (ví dụ `CreatorAuthoringRouteTests`, `tests/StoryPlatform.UnitTests/Controllers`), chạy `dotnet test tests/StoryPlatform.UnitTests --filter FullyQualifiedName~Route` và cập nhật danh sách mong đợi nếu có.

---

### Task 9: Tạo bản sửa từ bản gốc bất kỳ

**Việc này làm gì (nói dễ hiểu):**
Khi bị yêu cầu sửa, creator có thể chọn làm tiếp từ một bản cũ hơn (ví dụ V1 ổn hơn V3) thay vì chỉ từ bản bị báo cáo. Bản sửa copy đầy đủ chữ, từ vựng, câu đố… từ bản được chọn, và vẫn phải trả lời mọi mục lỗi, vẫn phải qua duyệt đầy đủ.

**Cần thêm / còn thiếu:**
- Đã có: `CreateRevisionAsync` copy văn bản, outline, từ vựng, câu đố… nhưng chặn `STALE_STORY_VERSION` nếu `SourceVersionId` khác bản hiện tại; các kiểm "đã nộp duyệt / yêu cầu sửa / cần gỡ" đang xét `source`.
- Cần thêm: cho phép `SourceVersionId` là version bất kỳ chưa xóa của truyện; các kiểm trạng thái chuyển sang xét `current`; `BaseVersionId = source.Id`.
- Còn thiếu / ngoài phạm vi: `RestoreVersionAsync` của trình soạn giữ nguyên.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/CreatorPublicationService.cs:465-530`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs`

**Interfaces:**
- Consumes: `CreatorRevisionRequest.SourceVersionId` (đã có).
- Produces: không đổi chữ ký.

- [ ] **Step 1: Xem test CreateRevision hiện có**

Run: `grep -n "CreateRevisionAsync" tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs`
Đọc một test thành công để biết cách dựng trạng thái "bị yêu cầu sửa" (`ModerationOutcome = RequestEditAndResubmit`, `ModerationTargetVersionId`, `IsPublished = false`).

- [ ] **Step 2: Viết test fail**

```csharp
    [Fact]
    public async Task CreateRevision_FromOlderVersion_CopiesItsContentAndLearning()
    {
        // Trạng thái: V1 (50) cũ, V2 (51) là bản hiện tại bị yêu cầu sửa.
        var v2 = h.CloneVersion(VersionId, 51);
        v2.Content = "Nội dung V2 bị báo cáo.";
        h.Versions.Single(v => v.Id == VersionId).Content = "Nội dung V1.";
        h.Quizzes.Add(new QuizItem { Id = 41, StoryVersionId = VersionId, Question = "Câu hỏi V1", CorrectAnswer = "A", Choices = "[\"A\",\"B\"]" });
        h.Stories[0].IsPublished = false;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = 51;
        v2.Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;

        await service.CreateRevisionAsync(Creator, StoryId, new CreatorRevisionRequest { SourceVersionId = VersionId });

        var revision = h.Versions.Single(v => v.IsCurrent);
        Assert.Equal("Nội dung V1.", revision.Content);
        Assert.Equal(VersionId, revision.BaseVersionId);
        Assert.Contains(h.Quizzes, q => q.StoryVersionId == revision.Id && q.Question == "Câu hỏi V1");
        Assert.False(v2.IsCurrent);
    }

    [Fact]
    public async Task CreateRevision_VersionOfAnotherStory_IsNotFound()
    {
        h.Stories[0].IsPublished = false;
        h.Stories[0].ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        h.Stories[0].ModerationTargetVersionId = VersionId;
        h.Versions.Add(new StoryVersion { Id = 777, StoryId = 999, VersionNo = 1, Title = "x" });
        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new CreatorRevisionRequest { SourceVersionId = 777 }));
    }
```

Điều chỉnh tên property của `CreatorRevisionRequest` nếu khác (`grep -n "record CreatorRevisionRequest\|class CreatorRevisionRequest" -A5 src/Core/StoryPlatform.Application/Features/Moderation/DTOs/CreatorPublicationDtos.cs`).

- [ ] **Step 3: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreateRevision_FromOlderVersion|FullyQualifiedName~CreateRevision_VersionOfAnotherStory"`
Expected: FAIL (`STALE_STORY_VERSION`).

- [ ] **Step 4: Cài đặt**

Trong `CreateRevisionAsync`, thay:

```csharp
            var current = versions.FirstOrDefault(x => x.IsCurrent) ?? throw new NotFoundException("StoryVersion");
            if (current.Id != input.SourceVersionId)
                throw new ConflictException("STALE_STORY_VERSION");

            var source = current;
            var isTargetRevisionFromModeration = story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit
                && story.ModerationTargetVersionId == source.Id;
```

bằng:

```csharp
            var current = versions.FirstOrDefault(x => x.IsCurrent) ?? throw new NotFoundException("StoryVersion");
            var source = versions.FirstOrDefault(x => x.Id == input.SourceVersionId) ?? throw new NotFoundException("StoryVersion");
            var isTargetRevisionFromModeration = story.ModerationOutcome == StoryModerationOutcome.RequestEditAndResubmit
                && story.ModerationTargetVersionId == current.Id;
```

Trong hai khối kiểm tiếp theo (`source.Moderation.ReviewStatus == VersionReviewStatus.Approved ...` và `submitted ...`), đổi mọi `source.` / `source.Id` thành `current.` / `current.Id`. Giữ nguyên phần copy (`Title = source.Title`, `Content = source.Content`, `BaseVersionId = source.Id`, vòng copy `StoryVocabulary`/`QuizItem` theo `source.Id`, provenance `source.Id`). `current.IsCurrent = false` giữ nguyên.

`versions` được tải với `!x.IsDeleted` và `x.StoryId == storyId` nên version của truyện khác hoặc đã xóa → `NotFoundException`.

- [ ] **Step 5: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~CreatorPublication|FullyQualifiedName~Wave"`
Expected: PASS. Test cũ kiểm `STALE_STORY_VERSION` (nếu có) phải được sửa: đổi kỳ vọng thành tạo được bản sửa từ version đó, hoặc `NotFoundException` khi id không thuộc truyện — báo rõ trong tổng kết.

---

### Task 10: `GET` chi tiết trả mục lỗi cho moderator

**Việc này làm gì (nói dễ hiểu):**
Khi moderator mở một mục duyệt hoặc báo cáo, màn hình nhận được danh sách mục lỗi đã ghi (nếu mục đã quyết định). Với lần gửi lại, màn hình nhận thêm các mục lỗi vòng trước kèm phản hồi của creator, để moderator tick Đạt / Chưa đạt.

**Cần thêm / còn thiếu:**
- Đã có: `PublicStoryReviewService.GetPackageAsync` → `PublicReviewPackageDto`; `ContentReportDetailDto` (dựng trong `ContentReportReviewService`); cả hai đã trả nội dung cảnh/mục kèm id.
- Cần thêm: `Findings`, `PreviousFindings` (`List<ModerationFindingDto>`) trong `PublicReviewPackageDto`; `Findings` trong `ContentReportDetailDto`.
- Còn thiếu / ngoài phạm vi: Báo cáo nội dung không có `PreviousFindings` (bản sửa luôn quay về Duyệt truyện).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` (`PublicReviewPackageDto`, dòng 6)
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/PublicStoryReviewService.cs` (`GetPackageAsync`, dòng 81+)
- Modify: `src/Core/StoryPlatform.Application/Features/ContentReports/DTOs/ContentReportDtos.cs` (`ContentReportDetailDto`, dòng 41)
- Modify: file dựng `ContentReportDetailDto` (tìm bằng `grep -rn "new ContentReportDetailDto" src/Core/StoryPlatform.Application`)
- Test: `PublicStoryReviewServiceTests.cs`, `ContentReportReviewServiceTests.cs`

**Interfaces:**
- Consumes: `ModerationFindingService.ListForItemAsync`, `ToDto`.
- Produces: `PublicReviewPackageDto.Findings`, `.PreviousFindings`; `ContentReportDetailDto.Findings`.

- [ ] **Step 1: Viết test fail**

```csharp
    [Fact]
    public async Task GetPackageAsync_Resubmission_IncludesPreviousFindingsWithCreatorResponse()
    {
        _h.AddScene(1, 1);
        GivenPreviousRoundFinding();
        var package = await _h.Sut.GetPackageAsync(PublicStoryReviewHarness.ModeratorId, PublicStoryReviewHarness.ItemId);
        var previous = Assert.Single(package.PreviousFindings);
        Assert.Equal(FindingCreatorResponse.Fixed, previous.CreatorResponse);
        Assert.Empty(package.Findings);
    }
```

Trong `ContentReportReviewServiceTests`: sau một quyết định `RequestEditAndResubmit` có `Parts` (dùng lại dữ liệu Task 5 Step 2), gọi method lấy chi tiết (tìm bằng `grep -n "Task<ContentReportDetailDto>" src/Core/StoryPlatform.Application/Features/ContentReports/Services/*.cs`) và assert `Assert.Single(detail.Findings)`.

- [ ] **Step 2: Chạy, xác nhận fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~IncludesPreviousFindings|FullyQualifiedName~Detail&FullyQualifiedName~Finding"`
Expected: FAIL biên dịch.

- [ ] **Step 3: Cài đặt**

Thêm vào `PublicReviewPackageDto`:

```csharp
    public List<ModerationFindingDto> Findings { get; set; } = new();
    public List<ModerationFindingDto> PreviousFindings { get; set; } = new();
```

Trong `GetPackageAsync`, sau khi đã có `context` và trước khi trả DTO:

```csharp
        var findingService = new ModerationFindingService(_unitOfWork);
        package.Findings = (await findingService.ListForItemAsync(context.Item.Id, cancellationToken)).Select(ModerationFindingService.ToDto).ToList();
        package.PreviousFindings = context.Item.PreviousItemId is int previousItemId
            ? (await findingService.ListForItemAsync(previousItemId, cancellationToken)).Select(ModerationFindingService.ToDto).ToList()
            : new();
```

(đổi `package` thành tên biến DTO thật trong method).

Thêm vào `ContentReportDetailDto`: `public List<ModerationFindingDto> Findings { get; set; } = new();` và gán tương tự trong chỗ dựng detail bằng `ListForItemAsync(item.Id)`.

Nếu snapshot media cần URL đã ký (xem ghi chú Task 3 Step 5), áp dụng ở đây cho `PartType` là `scene_image`, `scene_audio`, `cover`.

- [ ] **Step 4: Chạy test**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation|FullyQualifiedName~ContentReports"`
Expected: PASS.

---

### Task 11: Tài liệu test API và kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Viết trang hướng dẫn test API theo mẫu của dự án, để người test bấm thử từng API (yêu cầu sửa có vị trí, creator phản hồi, gửi lại, duyệt lại có kết luận). Sau đó build và chạy toàn bộ test để chắc không làm hỏng chỗ khác.

**Cần thêm / còn thiếu:**
- Đã có: template `docs/api/_template-api-test-guide.html`, tài khoản seed trong `Database/Seed`.
- Cần thêm: `docs/api/moderation-findings-api-test-guide.html`.
- Còn thiếu / ngoài phạm vi: Frontend.

**Files:**
- Create: `docs/api/moderation-findings-api-test-guide.html` (copy từ template)
- Test: toàn bộ solution

**Interfaces:**
- Consumes: route và mã lỗi của Task 4–10.

- [ ] **Step 1: Copy template**

Run: `cp docs/api/_template-api-test-guide.html docs/api/moderation-findings-api-test-guide.html`
Đổi hai khóa localStorage `"TEMPLATE-guide-vars"`, `"TEMPLATE-guide-checks"` thành `"moderation-findings-guide-vars"`, `"moderation-findings-guide-checks"`.

- [ ] **Step 2: Lấy dữ liệu seed thật**

Run: `grep -rln "moderator_demo\|creator_demo" Database/Seed | head` rồi đọc các file seed liên quan để lấy: tài khoản moderator/creator demo, một truyện của creator đang có item `PublicStoryReview` chờ duyệt (id truyện, id version, id item, id cảnh, id câu đố), và một `ContentReport` đang mở (id item). Chỉ ghi mật khẩu demo như template.

- [ ] **Step 3: Điền phần dữ liệu**

Chỉ sửa `<title>`, `<header>`, section `#chung` và phần `<script>` tới dòng `HẾT PHẦN DỮ LIỆU`. `STEPS`:
- `Task 4 — Duyệt truyện yêu cầu sửa có vị trí`: `POST /api/v1/moderation/public-story-reviews/{itemId}/request-changes`; test case: ok (scene_text + quote, cover, quiz), neg (chỉ ViolatedParts → 400 FINDINGS_REQUIRED; quote không có → 400 FINDING_QUOTE_NOT_FOUND; id cảnh của version khác → 400 "Vị trí cần sửa không hợp lệ cho loại phần \"scene_image\"."; 51 phần; không token; token creator), edge (đúng 50 phần; quote có khoảng trắng thừa).
- `Task 5 — Báo cáo nội dung có vị trí`: `POST /api/v1/moderation/content-reports/{itemId}/decision`; ok/neg/edge tương tự, thêm RemoveAndLock không có parts → 200.
- `Task 8 — Creator xem và phản hồi`: `GET /api/v1/creator/stories/{storyId}/findings`, `PUT .../findings/{findingId}/response`; neg: Explained thiếu text → 400 FINDING_RESPONSE_TEXT_REQUIRED; sau khi gửi lại → 409 FINDING_NOT_EDITABLE; creator khác → 403/404.
- `Task 7 — Gửi duyệt lại`: `POST /api/v1/creator/public-story-submissions/submit` (lấy route thật từ `PublicStorySubmissionController`); neg: còn mục chưa phản hồi → 409 FINDINGS_UNANSWERED.
- `Task 6 — Duyệt lại có kết luận`: approve thiếu kết luận → 400 FINDING_VERDICTS_INCOMPLETE; approve còn NotPassed → 400; request-changes chỉ có NotPassed → 200, mục mới có `previousFindingId`.
- `Task 9 — Tạo bản sửa từ bản cũ`: `POST /api/v1/creator/stories/{storyId}/revisions` với `sourceVersionId` cũ → 200; version truyện khác → 404.
Mỗi test case theo dạng `[loại, tình huống, kết quả mong đợi, dữ liệu, body?]`, kết quả mong đợi tính từ seed thật; ghi rõ test phụ thuộc thứ tự (4 → 8 → 7 → 6).

- [ ] **Step 4: Kiểm trang trong trình duyệt**

Mở `docs/api/moderation-findings-api-test-guide.html` bằng built-in browser (`mcp__Claude_Browser__navigate` tới đường dẫn file), kiểm: không lỗi console (`read_console_messages` onlyErrors), số API/test case hiển thị đúng, bấm Copy request ở 3 test case và đối chiếu tài khoản/URL/body.

- [ ] **Step 5: Build và test toàn bộ**

Run: `dotnet build`
Expected: Build succeeded, không warning mới ở file đã sửa.

Run: `dotnet test`
Expected: PASS toàn bộ. Test fail không liên quan tới thay đổi (đã fail trước đó) → kiểm bằng `git stash`-free cách: chạy đúng test đó trên commit gốc chỉ khi người dùng đồng ý; nếu không thì ghi rõ trong tổng kết.

- [ ] **Step 6: Kiểm git diff**

Run: `git status` và `git diff --stat`
Expected: chỉ các file trong mục File Structure (cộng test đã sửa và file migration sinh ra). `models.json` (chưa track từ trước) không bị đụng.
