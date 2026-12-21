# AI gợi ý sửa từng mục lỗi kiểm duyệt (Part C) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: dùng `superpowers:subagent-driven-development` (khuyến nghị) hoặc `superpowers:executing-plans` để chạy từng Task. Các bước dùng checkbox (`- [ ]`). Kế hoạch **không có bước commit** (CLAUDE.md §3: không tự commit/push).

**Goal:** Với mỗi mục lỗi kiểm duyệt (Part A/B) mà Creator đang phải sửa, Creator bấm "Gợi ý sửa bằng AI" để AI viết lại **đúng phần bị đánh dấu**. Creator xem bản gốc và bản gợi ý cạnh nhau, có thể tự chỉnh, rồi bấm **Áp dụng** thì nội dung mới mới được ghi vào **bản nháp** (bản chỉnh sửa chưa gửi duyệt). Mỗi mục có tối đa 3 lượt gợi ý. AI không bao giờ tự ghi vào nội dung; bản nháp vẫn phải đi qua gửi duyệt lại + Moderator duyệt như cũ trước khi bé thấy.

**Architecture:** Bảng mới `moderation_finding_suggestions` lưu mỗi lượt gợi ý (bản gốc, bản gợi ý, trạng thái). AI service thêm một endpoint chung `POST /api/ai/story-content/fragment-rewrite` (prompt + schema riêng cho 5 loại phần). Core thêm `ModerationFindingSuggestionService` (tạo / liệt kê / áp dụng / bỏ) dựa trên hai lớp phụ: `FindingFragments` (hình dạng JSON + kiểm tra thuần, không DB) và `FindingFragmentApplier` (đọc bản gốc từ phiên bản Moderator đã xem, tìm đúng chỗ trong bản nháp, ghi). Kiểm tra an toàn dùng lại `EvaluateContentSafetyAsync` + từ bị chặn của hệ thống. Frontend thêm thẻ gợi ý trong `CreatorFindingsPanel`.

**Tech Stack:** .NET / EF Core + PostgreSQL (enum lưu string, jsonb), Gemini qua `StoryContentGenerationExecutor`, xUnit + Moq (`PublicStoryReviewHarness`, `StubLlmClient`), Next.js 16 / React 19 / vitest (repo Frontend riêng `E:\Capstone\AI_Storytelling_Frontend`, package root `src`).

**Spec:** `docs/superpowers/specs/2026-12-21-moderation-ai-fix-design.md` (ràng buộc). Part A: `docs/superpowers/plans/2026-12-20-moderation-findings.md`. Part B (đã commit `565771d3`): `docs/superpowers/plans/2026-12-20-moderation-severity.md`.

---

## Quyết định đã chốt (phát hiện khi đọc code — chi tiết ở cuối file)

Có hai chỗ spec viết ngắn hơn thực tế code; plan chọn cách dưới đây và liệt kê lại ở mục "Quyết định / sai lệch giữa spec và code":

1. **Bản nháp chưa có `StoryScene`.** `CreatorPublicationService.CreateRevisionAsync` chỉ sao chép nội dung + từ vựng + câu đố + tương tác nghe; cảnh (`StoryScene`) và media chỉ được tạo ở bước chuẩn bị media. Vì vậy "ánh xạ cảnh theo `SceneNo`" (spec §4.3.2) **không làm được**. Plan coi cảnh là một **đoạn chữ trong `StoryVersion.Content`**: lấy đúng đoạn chữ (hoặc câu trích) từ cảnh của **phiên bản Moderator đã xem**, rồi tìm đoạn đó **đúng một lần** trong `Content` của bản nháp; không tìm thấy → `AI_FIX_TARGET_CHANGED`. Nếu bản nháp đã có `StoryScene` (đã chuẩn bị media) thì cũng `AI_FIX_TARGET_CHANGED`, vì sửa chữ tại chỗ sẽ làm `ValidatePersistedScenes` hỏng.
2. **Sửa tại chỗ, không tạo phiên bản mới.** Các luồng sửa tay (`UpdateStoryAsync`, `ManualAuthoringService`) tạo phiên bản mới cho mỗi lần sửa và đòi trạng thái `ContentReview`. Spec lại ghi `AppliedVersionId`. Plan sửa **ngay trên bản nháp hiện tại** (tiền lệ: nhánh không-Creator của `ProposalService.ApplyStoryProposalAsync`, dùng `ContentShift.RebindInPlaceAsync` để dời câu trích học liệu) và ghi `AppliedVersionId = id bản nháp`. Mọi ghi đều qua `CreatorPublicationGuard.EnsureWritableAsync(..., contentMutation: true)` trong transaction khóa theo truyện.

## Global Constraints (từ spec)

- Enum `FindingSuggestionStatus { Ready = 1, Applied = 2, Discarded = 3, SafetyRejected = 4 }` lưu **string(16)**.
- Bảng `moderation_finding_suggestions` (entity `ModerationFindingSuggestion`): `Id`, `FindingId`, `RequestedByUserId`, `PartType` string(32), `PartId` int?, `OriginalJson` jsonb NOT NULL, `SuggestedJson` jsonb NULL, `Explanation` string(500) NULL, `Status`, `AppliedVersionId` int?, `AppliedAt`, `CreatedAt`, `IsDeleted`; index `(FindingId, CreatedAt)`. Một migration.
- Cấu hình `Moderation:AiFix`: `MaxAttemptsPerFinding` mặc định 3 (kẹp 1..10), `ExecutionBudgetSeconds` mặc định 60 (kẹp 10..180).
- Loại phần hỗ trợ: `scene_text`, `vocabulary`, `quiz`, `listening`, `metadata`. `scene_image`, `scene_audio`, `cover` **không** hỗ trợ → 400 `AI_FIX_PART_NOT_SUPPORTED`.
- API Core: `POST /api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions`; `GET` cùng route (trả `attemptsUsed`, `attemptsMax`); `POST /api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/apply` (body tùy chọn `{ editedJson }`); `POST .../ai-suggestions/{suggestionId}/discard`. DTO: `FindingSuggestionDto { id, findingId, partType, partId, status, original, suggested, explanation, createdAt, appliedAt }`, `FindingSuggestionListDto { items, attemptsUsed, attemptsMax }`.
- API AI: `POST /api/ai/story-content/fragment-rewrite`. Request `RewriteFragmentRequest`: `requestId, executionBudgetSeconds, snapshot, partType, original, quote, instruction, severity, safetyReasons, context{title, outline, before, after}, ageBand, readingLevel, vocabularyLevel, language`. Response `RewriteFragmentResponse { replacement, explanation, metadata }`.
- Mã lỗi mới (thông điệp tiếng Việt thêm vào `UserFacingMessages`, ném `new ConflictException(code, code)` / `new BadRequestException(code, code)` như Part A/B): `AI_FIX_PART_NOT_SUPPORTED` (400), `AI_FIX_ATTEMPTS_EXHAUSTED` (409), `AI_FIX_QUOTE_NOT_FOUND` (409), `AI_FIX_UNAVAILABLE` (503, qua `AssistanceException`), `AI_FIX_REVISION_REQUIRED` (409), `AI_FIX_TARGET_CHANGED` (409, "Phần này đã bị chỉnh sửa, hãy sửa tay"), `AI_FIX_SAFETY_REJECTED` (409, "AI chưa tạo được gợi ý phù hợp, hãy sửa tay"). Dùng lại `FINDING_NOT_EDITABLE`, `CONTENT_SAFETY_SCORE_NOT_MET`, `AI_OUTPUT_INVALID` đã có.
- **Bất biến an toàn (spec §4.4):** (1) nội dung AI chỉ vào bản nháp qua **Apply** do Creator bấm; (2) **không đổi** đường đọc nào của bé; (3) mọi lần ghi vào bản nháp, kể cả `editedJson`, đều qua validator + kiểm tra an toàn; (4) gợi ý bị `SafetyRejected` **không bao giờ** trả nội dung về client (`SuggestedJson` = null, `suggested` = null).
- Không commit/push. Không đụng `models.json` (file untracked có sẵn).
- **Build/test** luôn kèm `--artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` (Visual Studio khóa `bin`). Lỗi **chỉ do môi trường** khi chạy từ đường dẫn đó: test tìm `StoryPlatform.sln` (`SeedDataAlignmentTests`, `AuthoringGuideManagementDocsTests`, `JwtAuthenticationConfigurationTests`, `EndpointAuthorizationMatrixTests.Matrix_matches_snapshot`) và `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization` — chạy lại với thư mục artifacts tạm **trong repo** (xóa sau khi chạy) để thấy chúng pass; không sửa.
- Lệnh EF: `dotnet ef migrations add <Name> --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`.
- Plan nhắm theo tên **thật** trong code: entity `ModerationReviewFinding` (không phải `ModerationFinding`), `DbSet ModerationReviewFindings`, lỗi ném `new ConflictException(code, code)`, khóa theo truyện bằng `uow.BeginTransactionAsync` → `AcquireTransactionLockAsync(storyId)` → `SaveChangesAsync` → `CommitTransactionAsync` (mẫu `CreatorPublicationService.Locked`).
- Quy ước FE (`src/AGENTS.md`): import `@/app/...`, gọi API qua `services/`, màu/cỡ chữ theo token, chữ tiếng Việt, xác nhận hành động ghi qua `confirmDialog`, thông báo qua `showToast`.

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Create | `src/Core/StoryPlatform.Domain/Enums/FindingSuggestionStatus.cs` | 1 |
| Create | `src/Core/StoryPlatform.Domain/Entities/ModerationFindingSuggestion.cs` | 1 |
| Create | `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationFindingSuggestionConfiguration.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` (DbSet) | 1 |
| Create (generated) | `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddModerationFindingSuggestions.cs` + `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs` | 1 |
| Modify | `Database/ai_storytelling_platform.dbml` | 1 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/AiFixOptions.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Application/DependencyInjection.cs`, `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs`, `src/Core/StoryPlatform.Api/appsettings.json` (chỉ thêm khối `AiFix`) | 1 |
| Modify | `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs` | 1 |
| Create | `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingSuggestionServiceTests.cs` | 1, 4, 5 |
| Modify | `src/Shared/StoryPlatform.Contracts/AI/Requests/GenerationRequests.cs`, `…/Responses/GenerationResponses.cs` | 2 |
| Modify | `src/Core/StoryPlatform.Application/Abstractions/AI/IAIStoryGenerationClient.cs`, `src/Core/StoryPlatform.Infrastructure/AI/AIStoryGenerationClient.cs` | 2 |
| Create | `src/AI/StoryPlatform.AI.Application/ContentGeneration/RewriteFragmentHandler.cs` | 3 |
| Modify | `src/AI/StoryPlatform.AI.Application/Common/GenerationSchemas.cs`, `src/AI/StoryPlatform.AI.Application/DependencyInjection.cs`, `src/AI/StoryPlatform.AI.Api/Controllers/StoryContentGenerationController.cs` | 3 |
| Modify | `tests/StoryPlatform.AI.IntegrationTests/StoryContentGenerationHandlerTests.cs` | 3 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragments.cs` | 4 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragmentApplier.cs` | 4, 5 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/Services/ModerationFindingSuggestionService.cs` | 4, 5 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IModerationFindingSuggestionService.cs` | 4 |
| Create | `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/FindingSuggestionDtos.cs` | 4 |
| Modify | `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs`, `tests/StoryPlatform.UnitTests/Common/UserFacingMessagesTests.cs` | 4 |
| Modify | `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewHarness.cs` (thêm list `Suggestions`) | 4 |
| Modify | `src/Core/StoryPlatform.Application/DependencyInjection.cs` (đăng ký service) | 4 |
| Modify | `src/Core/StoryPlatform.Api/Controllers/CreatorPublicationController.cs`, `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` | 6 |
| Create | `E:\Capstone\AI_Storytelling_Frontend\src\app\features\staff\FindingAiFix.tsx` | 7 |
| Modify | `…\src\app\types\backendContracts.ts`, `…\src\app\services\creatorPublicationService.ts`, `…\src\app\features\staff\CreatorFindingsPanel.tsx` | 7 |
| Create | `…\src\tests\unit\staff\findingAiFix.test.tsx` | 7 |
| Modify (không vào git) | `docs/api/moderation-findings-api-test-guide.html` (chỉ phần dữ liệu) | 8 |

**File mới (CLAUDE.md §3):** mỗi file mới ở trên là cần thiết vì chúng là một loại mới chưa có chỗ chứa: enum / entity / configuration / options theo quy ước mỗi kiểu một file của repo (giống `FindingSeverity.cs`, `ModerationReviewFindingConfiguration.cs`, `MinorRevisionOptions.cs` ở Part B). `RewriteFragmentHandler.cs` là handler AI mới (mỗi handler hiện có là một class riêng). `FindingFragments.cs` chứa phần **thuần** (JSON shape + validator) để test không cần DB; `FindingFragmentApplier.cs` chứa phần **chạm DB** (đọc bản gốc, tìm chỗ trong bản nháp, ghi) nhằm giữ service dưới ~400 dòng; `ModerationFindingSuggestionService.cs` + interface + DTO theo cách `ModerationFindingService` / `CreatorPublicationService` đang tách. Test mới gom vào **một** file `ModerationFindingSuggestionServiceTests.cs` (nhiều class) thay vì ba file. Không tạo file ngoài danh sách trên; migration là file do công cụ EF sinh ra.

---

## Task 1: Dữ liệu — enum, entity, bảng, options, DI

**Việc này làm gì (nói dễ hiểu):** Chuẩn bị chỗ lưu cho tính năng: mỗi lần Creator nhờ AI gợi ý sửa một mục lỗi, hệ thống ghi lại một dòng (bản gốc, bản AI gợi ý, trạng thái: sẵn sàng / đã áp dụng / đã bỏ / bị chặn vì an toàn). Dòng này cũng là cách đếm số lượt đã dùng (tối đa 3 lượt mỗi mục lỗi). Task này cũng thêm hai cấu hình điều chỉnh được: số lượt tối đa và thời gian chờ AI.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationReviewFinding` (mục lỗi), mẫu `MinorRevisionOptions` + cách bind trong `Infrastructure/DependencyInjection.cs` + `TryAddSingleton` trong Application DI, mẫu test model-only `ModerationFindingModelTests`.
- Cần thêm: enum `FindingSuggestionStatus`; entity + bảng `moderation_finding_suggestions` + index `(FindingId, CreatedAt)`; `AiFixOptions` (kẹp giá trị); khối cấu hình `Moderation:AiFix`; cập nhật DBML.
- Còn thiếu / ngoài phạm vi: logic tạo/áp dụng gợi ý (Task 4–5), endpoint (Task 6). Không có seed: bảng bắt đầu rỗng.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/FindingSuggestionStatus.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/ModerationFindingSuggestion.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationFindingSuggestionConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs`
- Create (generated): migration `AddModerationFindingSuggestions`
- Modify: `Database/ai_storytelling_platform.dbml`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/AiFixOptions.cs`
- Modify: Application `DependencyInjection.cs`, Infrastructure `DependencyInjection.cs`, `src/Core/StoryPlatform.Api/appsettings.json`
- Test: `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs`, `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingSuggestionServiceTests.cs` (tạo mới, chỉ phần options)

**Interfaces:**
- Produces: `FindingSuggestionStatus`; `ModerationFindingSuggestion`; `ApplicationDbContext.ModerationFindingSuggestions`; `AiFixOptions { SectionName = "Moderation:AiFix"; MaxAttemptsPerFinding; ExecutionBudgetSeconds; EffectiveMaxAttemptsPerFinding; EffectiveExecutionBudgetSeconds }`.
- Consumes: `BaseEntity`, `ModerationReviewFinding`, `UserAccount`.

- [ ] **Step 1: Test options (đỏ trước)**

Tạo `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingSuggestionServiceTests.cs` (Task 4–5 sẽ bổ sung thêm class vào file này):

```csharp
using StoryPlatform.Application.Features.Moderation;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class AiFixOptionsTests
{
    [Fact]
    public void Defaults_AreThreeAttemptsAndSixtySeconds()
    {
        var options = new AiFixOptions();
        Assert.Equal("Moderation:AiFix", AiFixOptions.SectionName);
        Assert.Equal(3, options.EffectiveMaxAttemptsPerFinding);
        Assert.Equal(60, options.EffectiveExecutionBudgetSeconds);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(99, 10)]
    public void MaxAttemptsPerFinding_IsClampedToOneThroughTen(int configured, int expected) =>
        Assert.Equal(expected, new AiFixOptions { MaxAttemptsPerFinding = configured }.EffectiveMaxAttemptsPerFinding);

    [Theory]
    [InlineData(1, 10)]
    [InlineData(45, 45)]
    [InlineData(600, 180)]
    public void ExecutionBudgetSeconds_IsClampedToTenThroughOneEighty(int configured, int expected) =>
        Assert.Equal(expected, new AiFixOptions { ExecutionBudgetSeconds = configured }.EffectiveExecutionBudgetSeconds);
}
```

Chạy (phải đỏ vì chưa có `AiFixOptions`):

```
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiFixOptionsTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

- [ ] **Step 2: Enum, entity, options**

`src/Core/StoryPlatform.Domain/Enums/FindingSuggestionStatus.cs`:

```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một lượt AI gợi ý sửa mục lỗi. Lưu dạng chuỗi (varchar 16).</summary>
public enum FindingSuggestionStatus
{
    Ready = 1,
    Applied = 2,
    Discarded = 3,
    /// <summary>AI viết xong nhưng không qua kiểm tra an toàn; không bao giờ trả nội dung về client.</summary>
    SafetyRejected = 4
}
```

`src/Core/StoryPlatform.Domain/Entities/ModerationFindingSuggestion.cs`:

```csharp
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một lượt AI gợi ý sửa một mục lỗi. Gợi ý không bao giờ tự ghi vào nội dung: chỉ khi Creator bấm Áp dụng
/// thì phần đã kiểm tra mới được ghi vào bản nháp (ghi lại ở <see cref="AppliedVersionId"/>).
/// </summary>
public class ModerationFindingSuggestion : BaseEntity
{
    public int FindingId { get; set; }
    public virtual ModerationReviewFinding? Finding { get; set; }

    public int RequestedByUserId { get; set; }
    public virtual UserAccount? RequestedByUser { get; set; }

    public string PartType { get; set; } = string.Empty;
    public int? PartId { get; set; }

    /// <summary>Phần gốc (JSON theo loại phần) lấy từ phiên bản Moderator đã xem.</summary>
    public string OriginalJson { get; set; } = "{}";

    /// <summary>Phần AI gợi ý đã qua validator + an toàn. Null khi <see cref="FindingSuggestionStatus.SafetyRejected"/>.</summary>
    public string? SuggestedJson { get; set; }

    public string? Explanation { get; set; }
    public FindingSuggestionStatus Status { get; set; } = FindingSuggestionStatus.Ready;

    public int? AppliedVersionId { get; set; }
    public DateTime? AppliedAt { get; set; }
}
```

`src/Core/StoryPlatform.Application/Features/Moderation/AiFixOptions.cs`:

```csharp
namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Cấu hình AI gợi ý sửa mục lỗi. Giá trị ngoài khoảng được kẹp về khoảng hợp lệ (cùng cách MinorRevisionOptions).
/// </summary>
public sealed class AiFixOptions
{
    public const string SectionName = "Moderation:AiFix";

    /// <summary>Số lượt gợi ý tối đa cho mỗi mục lỗi (1..10).</summary>
    public int MaxAttemptsPerFinding { get; set; } = 3;

    /// <summary>Thời gian tối đa chờ AI cho một lượt, tính bằng giây (10..180).</summary>
    public int ExecutionBudgetSeconds { get; set; } = 60;

    public int EffectiveMaxAttemptsPerFinding => Math.Clamp(MaxAttemptsPerFinding, 1, 10);

    public int EffectiveExecutionBudgetSeconds => Math.Clamp(ExecutionBudgetSeconds, 10, 180);
}
```

Chạy lại test Step 1 → xanh.

- [ ] **Step 3: Configuration + DbSet**

Đọc `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationReviewFindingConfiguration.cs` trước và bắt chước đúng cách nó khai báo bảng, jsonb, enum-string và `HasQueryFilter`. Tạo `ModerationFindingSuggestionConfiguration.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public sealed class ModerationFindingSuggestionConfiguration : IEntityTypeConfiguration<ModerationFindingSuggestion>
{
    public void Configure(EntityTypeBuilder<ModerationFindingSuggestion> builder)
    {
        builder.ToTable("moderation_finding_suggestions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PartType).IsRequired().HasMaxLength(32);
        builder.Property(x => x.OriginalJson).IsRequired().HasColumnType("jsonb");
        builder.Property(x => x.SuggestedJson).HasColumnType("jsonb");
        builder.Property(x => x.Explanation).HasMaxLength(500);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasOne(x => x.Finding).WithMany().HasForeignKey(x => x.FindingId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.RequestedByUser).WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.FindingId, x.CreatedAt });
        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

Nếu cấu hình `ModerationReviewFinding` dùng cách khác cho filter/bảng thì làm giống nó (ví dụ không gọi `HasQueryFilter` ở đây nếu filter được áp ở nơi khác). Trong `ApplicationDbContext.cs`, cạnh dòng `DbSet<ModerationReviewFinding> ModerationReviewFindings` (≈ dòng 71) thêm:

```csharp
public DbSet<ModerationFindingSuggestion> ModerationFindingSuggestions => Set<ModerationFindingSuggestion>();
```

(dùng đúng kiểu khai báo của dòng bên cạnh; `ApplyConfigurationsFromAssembly` tự nhận configuration).

- [ ] **Step 4: Test model**

Trong `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs` thêm test dùng helper `CreateModelOnlyContext()` đã có:

```csharp
[Fact]
public void FindingSuggestion_MapsTableStringStatusJsonbAndIndex()
{
    using var context = CreateModelOnlyContext();
    var entity = context.Model.FindEntityType(typeof(StoryPlatform.Domain.Entities.ModerationFindingSuggestion))!;

    Assert.Equal("moderation_finding_suggestions", entity.GetTableName());
    var status = entity.FindProperty("Status")!;
    Assert.Equal(typeof(string), status.GetProviderClrType());
    Assert.Equal(16, status.GetMaxLength());
    Assert.Equal(32, entity.FindProperty("PartType")!.GetMaxLength());
    Assert.Equal(500, entity.FindProperty("Explanation")!.GetMaxLength());
    Assert.Equal("jsonb", entity.FindProperty("OriginalJson")!.GetColumnType());
    Assert.Equal("jsonb", entity.FindProperty("SuggestedJson")!.GetColumnType());
    Assert.False(entity.FindProperty("OriginalJson")!.IsNullable);
    Assert.True(entity.FindProperty("SuggestedJson")!.IsNullable);
    Assert.Contains(entity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "FindingId", "CreatedAt" }));
}
```

Chạy: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ModerationFindingModelTests" --artifacts-path <artifacts>` → xanh.

- [ ] **Step 5: Migration**

Chạy lệnh EF (mục Global Constraints) với tên `AddModerationFindingSuggestions`. Mở file migration sinh ra và kiểm: một `CreateTable("moderation_finding_suggestions")` với đúng các cột/kiểu ở trên, một `CreateIndex` trên `(FindingId, CreatedAt)`, hai FK `Restrict`, **không** có thay đổi nào lên bảng khác. Nếu có thay đổi lạ → dừng và báo (không sửa tay Designer).

- [ ] **Step 6: DI + cấu hình**

Application `DependencyInjection.cs`, ngay dưới dòng `services.TryAddSingleton(new MinorRevisionOptions());` (≈ dòng 136):

```csharp
services.TryAddSingleton(new AiFixOptions());
```

Infrastructure `DependencyInjection.cs`, ngay sau khối `minorRevisionOptions` (≈ dòng 149–151):

```csharp
var aiFixOptions = new AiFixOptions();
configuration.GetSection(AiFixOptions.SectionName).Bind(aiFixOptions);
services.AddSingleton(aiFixOptions);
```

`src/Core/StoryPlatform.Api/appsettings.json`: **không in nội dung file**. Tìm số dòng bằng `grep -n '"MinorRevision"' src/Core/StoryPlatform.Api/appsettings.json`, rồi dùng Edit chèn một khối anh em ngay sau khối `MinorRevision` trong object `Moderation`:

```json
"AiFix": {
  "MaxAttemptsPerFinding": 3,
  "ExecutionBudgetSeconds": 60
}
```

(nhớ dấu phẩy đúng chỗ; kiểm file vẫn là JSON hợp lệ bằng `dotnet build` của Api).

- [ ] **Step 7: DBML**

`Database/ai_storytelling_platform.dbml`: (a) thêm `Enum FindingSuggestionStatus { Ready Applied Discarded SafetyRejected }` cạnh `Enum FindingVerdict` (≈ dòng 177–185); (b) thêm bảng ngay **trước** `Table moderation_findings` (thứ tự chữ cái: `moderation_finding_` < `moderation_findings`), cột theo thứ tự chữ cái, giống cú pháp bảng bên cạnh:

```
Table moderation_finding_suggestions {
  AppliedAt timestamptz
  AppliedVersionId integer
  CreatedAt timestamptz [not null]
  Explanation varchar(500)
  FindingId integer [not null]
  Id integer [pk, increment]
  IsDeleted boolean [not null]
  OriginalJson jsonb [not null]
  PartId integer
  PartType varchar(32) [not null]
  RequestedByUserId integer [not null]
  Status FindingSuggestionStatus [not null, note: 'EF PostgreSQL type: character varying(16)']
  SuggestedJson jsonb
  UpdatedAt timestamptz

  Indexes {
    (FindingId, CreatedAt)
  }
}
```

(c) thêm hai dòng `Ref:` ở cuối file theo mẫu hiện có: `Ref: moderation_finding_suggestions.FindingId > moderation_findings.Id` và `Ref: moderation_finding_suggestions.RequestedByUserId > user_accounts.Id` (kiểm đúng tên bảng người dùng trong file; mở block `moderation_findings` làm mẫu về dấu cách/ghi chú).

- [ ] **Step 8: Build + chạy test**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~AiFixOptionsTests" --artifacts-path <artifacts>
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ModerationFindingModelTests" --artifacts-path <artifacts>
```

Kỳ vọng: build 0 lỗi; các test trên xanh.

---

## Task 2: Hợp đồng AI + client

**Việc này làm gì (nói dễ hiểu):** Định nghĩa "thư từ" giữa hệ thống chính (Core) và dịch vụ AI cho việc viết lại một đoạn: Core gửi đoạn gốc + ghi chú của Moderator + chút ngữ cảnh, AI trả đoạn viết lại + một câu giải thích. Task này chỉ thêm kiểu dữ liệu và hàm gọi; chưa có AI thật phía sau.

**Cần thêm / còn thiếu:**
- Đã có: `IAIStoryGenerationClient` (các hàm mới dùng `throw new NotSupportedException()` mặc định nên các fake test cũ không phải sửa), `AIStoryGenerationClient.PostAsync<TReq,TRes>`, mẫu record trong `GenerationRequests.cs` / `GenerationResponses.cs`.
- Cần thêm: `RewriteFragmentRequest`, `RewriteFragmentContext`, `RewriteFragmentResponse`; `RewriteFragmentAsync` trên interface + bản HTTP gọi `api/ai/story-content/fragment-rewrite`.
- Còn thiếu / ngoài phạm vi: endpoint phía AI (Task 3); dùng client trong service (Task 4). `snapshot` (cấu hình AI được ghim) có trong hợp đồng cho đủ spec nhưng Core **để null** — xem "Quyết định".

**Files:**
- Modify: `src/Shared/StoryPlatform.Contracts/AI/Requests/GenerationRequests.cs`
- Modify: `src/Shared/StoryPlatform.Contracts/AI/Responses/GenerationResponses.cs`
- Modify: `src/Core/StoryPlatform.Application/Abstractions/AI/IAIStoryGenerationClient.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/AI/AIStoryGenerationClient.cs`

**Interfaces:**
- Produces: `RewriteFragmentRequest`, `RewriteFragmentContext` (namespace `StoryPlatform.Contracts.AI.Requests`), `RewriteFragmentResponse` (`StoryPlatform.Contracts.AI.Responses`), `Task<RewriteFragmentResponse> IAIStoryGenerationClient.RewriteFragmentAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default)`.
- Consumes: `AiGenerationSnapshot`, `GenerationMetadataDto`.

- [ ] **Step 1: Hợp đồng request**

Cuối `GenerationRequests.cs` (đảm bảo có `using System.Text.Json;`; file này đã dùng `AiGenerationSnapshot` từ `StoryPlatform.Contracts.AI.Models`):

```csharp
/// <summary>Ngữ cảnh quanh phần cần viết lại; tất cả là văn bản thuần, có thể rỗng.</summary>
public sealed record RewriteFragmentContext
{
    public string Title { get; init; } = string.Empty;
    public string Outline { get; init; } = string.Empty;
    public string Before { get; init; } = string.Empty;
    public string After { get; init; } = string.Empty;
}

/// <summary>Viết lại đúng một phần (một đoạn chữ, một từ vựng, một câu đố…) theo ghi chú của Moderator.</summary>
public sealed record RewriteFragmentRequest
{
    public string RequestId { get; init; } = string.Empty;
    public AiGenerationSnapshot? Snapshot { get; init; }
    public int? ExecutionBudgetSeconds { get; init; }
    /// <summary>scene_text | vocabulary | quiz | listening | metadata.</summary>
    public string PartType { get; init; } = string.Empty;
    /// <summary>Phần gốc dạng JSON theo loại phần; AI trả <c>replacement</c> cùng hình dạng.</summary>
    public JsonElement Original { get; init; }
    /// <summary>Câu trích Moderator đánh dấu (chỉ để AI hiểu trọng tâm; <c>Original</c> đã là đoạn cần viết lại).</summary>
    public string? Quote { get; init; }
    /// <summary>Ghi chú của Moderator: điều cần sửa.</summary>
    public string Instruction { get; init; } = string.Empty;
    /// <summary>Minor | Safety.</summary>
    public string Severity { get; init; } = "Minor";
    public IReadOnlyList<string> SafetyReasons { get; init; } = [];
    public RewriteFragmentContext Context { get; init; } = new();
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public string Language { get; init; } = "vi";
}
```

- [ ] **Step 2: Hợp đồng response**

Cuối `GenerationResponses.cs` (thêm `using System.Text.Json;` nếu chưa có; khai báo `Metadata` giống `RefineStoryContentResponse`):

```csharp
public sealed record RewriteFragmentResponse
{
    public string RequestId { get; init; } = string.Empty;
    /// <summary>Phần đã viết lại, cùng hình dạng với <c>Original</c> của request.</summary>
    public JsonElement Replacement { get; init; }
    /// <summary>Một hai câu tiếng Việt: AI đã đổi gì và vì sao (tối đa 500 ký tự).</summary>
    public string Explanation { get; init; } = string.Empty;
    public GenerationMetadataDto Metadata { get; init; } = new();
}
```

- [ ] **Step 3: Interface + client HTTP**

`IAIStoryGenerationClient.cs`, cạnh các hàm mặc định khác:

```csharp
Task<RewriteFragmentResponse> RewriteFragmentAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default) =>
    throw new NotSupportedException();
```

`AIStoryGenerationClient.cs`, cạnh `RefineStoryContentAsync`:

```csharp
public Task<RewriteFragmentResponse> RewriteFragmentAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default) =>
    PostAsync<RewriteFragmentRequest, RewriteFragmentResponse>("api/ai/story-content/fragment-rewrite", request, cancellationToken);
```

(`GeminiDirectClient` **không** đăng ký làm `IAIStoryGenerationClient` nên không phải sửa. Core luôn gán `Original`, nên không lo `JsonElement` mặc định khi serialize.)

- [ ] **Step 4: Build**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

Kỳ vọng: 0 lỗi (các fake `IAIStoryGenerationClient` hiện có vẫn biên dịch nhờ default interface method). Tính đúng đắn của JSON hai chiều được kiểm ở Task 3 (handler test) và Task 4 (service test dùng Moq).

---

## Task 3: Dịch vụ AI — endpoint `fragment-rewrite`

**Việc này làm gì (nói dễ hiểu):** Thêm "người viết lại" phía AI: nhận đoạn bị đánh dấu cùng ghi chú của Moderator, nhờ Gemini viết lại **chỉ đoạn đó** theo đúng khuôn của loại phần (đoạn chữ, từ vựng, câu đố, tương tác nghe, tiêu đề/bài học). Dịch vụ AI chỉ trả đề xuất; mọi kiểm tra an toàn và việc ghi vào truyện nằm ở hệ thống chính.

**Cần thêm / còn thiếu:**
- Đã có: `StoryContentGenerationExecutor.ExecuteAsync` (retry, ngân sách thời gian, schema), `GenerationSchemas`, `GenerationMapping.ToMetadata`, controller `api/ai/story-content`, mẫu test `StubLlmClient`.
- Cần thêm: `RewriteFragmentHandler` (kiểm đầu vào, dựng prompt, chuẩn hóa kết quả), schema theo từng loại phần, route `fragment-rewrite`, đăng ký DI, test handler.
- Còn thiếu / ngoài phạm vi: prompt **không** nằm trong danh mục prompt có phiên bản (`IPromptTemplateProvider`) vì tính năng này chưa có loại `PromptType`; prompt dựng trong code với `PromptVersion = "fragment-rewrite-v1"` (xem "Quyết định"). Kiểm tra an toàn nội dung nằm ở Core (Task 4).

**Files:**
- Create: `src/AI/StoryPlatform.AI.Application/ContentGeneration/RewriteFragmentHandler.cs`
- Modify: `src/AI/StoryPlatform.AI.Application/Common/GenerationSchemas.cs`
- Modify: `src/AI/StoryPlatform.AI.Application/DependencyInjection.cs`
- Modify: `src/AI/StoryPlatform.AI.Api/Controllers/StoryContentGenerationController.cs`
- Test: `tests/StoryPlatform.AI.IntegrationTests/StoryContentGenerationHandlerTests.cs`

**Interfaces:**
- Consumes: `RewriteFragmentRequest` / `RewriteFragmentResponse` (Task 2), `StoryContentGenerationExecutor`, `GenerationSchemas`.
- Produces: `RewriteFragmentHandler.HandleAsync(RewriteFragmentRequest, CancellationToken) → RewriteFragmentResponse`; route `POST api/ai/story-content/fragment-rewrite`.

- [ ] **Step 1: Test (đỏ trước)**

Thêm vào `StoryContentGenerationHandlerTests.cs`, trước class `StubLlmClient` (dùng lại `StubLlmClient`, `Options.Create`, `StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 }`):

```csharp
private static RewriteFragmentRequest FragmentRequest(string partType = "scene_text",
    string original = """{"text":"Bé chạy một mình dưới mưa lớn."}""", string severity = "Minor", string[]? reasons = null) => new()
{
    RequestId = "fix-1", PartType = partType, Original = JsonDocument.Parse(original).RootElement.Clone(),
    Quote = "chạy một mình dưới mưa", Instruction = "Tránh cảnh trẻ chạy dưới mưa một mình", Severity = severity,
    SafetyReasons = reasons ?? [], AgeBand = "6-8", ReadingLevel = "2", VocabularyLevel = "basic", Language = "vi",
    Context = new() { Title = "Mái nhà ấm", Outline = "Mở đầu / phát triển / kết", Before = "Trời tối dần.", After = "Bà gọi bé vào nhà." }
};

[Fact]
public async Task FragmentRewrite_scene_text_returns_replacement_explanation_and_metadata()
{
    var llm = new StubLlmClient("""{"replacement":{"text":"Bé đi cùng mẹ dưới chiếc ô to."},"explanation":"Cho bé đi cùng mẹ để an toàn hơn."}""");
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    var response = await handler.HandleAsync(FragmentRequest());

    Assert.Equal("fix-1", response.RequestId);
    Assert.Equal("Bé đi cùng mẹ dưới chiếc ô to.", response.Replacement.GetProperty("text").GetString());
    Assert.Equal("Cho bé đi cùng mẹ để an toàn hơn.", response.Explanation);
    Assert.Equal("fragment-rewrite-v1", response.Metadata.PromptVersion);
    Assert.Contains("Tránh cảnh trẻ chạy dưới mưa một mình", llm.LastPrompt);
    Assert.Contains("Bé chạy một mình dưới mưa lớn.", llm.LastPrompt);
    Assert.Contains("Trời tối dần.", llm.LastPrompt);
    Assert.Contains("Bà gọi bé vào nhà.", llm.LastPrompt);
}

[Fact]
public async Task FragmentRewrite_prompt_lists_safety_reasons_only_for_safety_severity()
{
    var llm = new StubLlmClient(
        """{"replacement":{"text":"Bé ở trong nhà."},"explanation":"Đổi cảnh."}""",
        """{"replacement":{"text":"Bé ở trong nhà."},"explanation":"Đổi cảnh."}""");
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    await handler.HandleAsync(FragmentRequest(severity: "Safety", reasons: ["dangerous_behavior"]));
    Assert.Contains("dangerous_behavior", llm.LastPrompt);

    await handler.HandleAsync(FragmentRequest(severity: "Minor"));
    Assert.DoesNotContain("dangerous_behavior", llm.LastPrompt);
}

[Theory]
[InlineData("scene_image")]
[InlineData("cover")]
[InlineData("")]
public async Task FragmentRewrite_rejects_unsupported_part_type_before_calling_llm(string partType)
{
    var llm = new StubLlmClient();
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions())));

    await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync(FragmentRequest(partType)));
    Assert.Equal(0, llm.CallCount);
}

[Fact]
public async Task FragmentRewrite_rejects_missing_instruction_or_non_object_original()
{
    var llm = new StubLlmClient();
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions())));

    await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync(FragmentRequest() with { Instruction = "  " }));
    await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync(FragmentRequest(original: "\"chuỗi\"")));
    Assert.Equal(0, llm.CallCount);
}

[Fact]
public async Task FragmentRewrite_retries_when_replacement_has_unknown_fields_then_succeeds()
{
    var llm = new StubLlmClient(
        """{"replacement":{"text":"Bé đi cùng mẹ.","extra":"x"},"explanation":"Lần 1"}""",
        """{"replacement":{"text":"Bé đi cùng mẹ."},"explanation":"Lần 2"}""");
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    var response = await handler.HandleAsync(FragmentRequest());

    Assert.Equal(2, llm.CallCount);
    Assert.Equal("Lần 2", response.Explanation);
}

[Fact]
public async Task FragmentRewrite_truncates_explanation_to_500_characters()
{
    var llm = new StubLlmClient("{\"replacement\":{\"text\":\"Bé đi cùng mẹ.\"},\"explanation\":\"" + new string('a', 800) + "\"}");
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    var response = await handler.HandleAsync(FragmentRequest());

    Assert.Equal(500, response.Explanation.Length);
}

[Theory]
[InlineData("scene_text", """{"text":"a"}""", "text")]
[InlineData("metadata", """{"title":"a","lesson":"b"}""", "title")]
[InlineData("vocabulary", """{"term":"a","definition":"b","example":"c"}""", "definition")]
[InlineData("quiz", """{"type":"MultipleChoice","question":"q","choices":["a","b"],"correctAnswer":"a","hint":"","explanation":""}""", "choices")]
[InlineData("listening", """{"prompt":"p","hint":"","explanation":"","targetLabel":"","matchFeedback":"","noMatchFeedback":"","waitFeedback":"","options":[{"sortOrder":1,"text":"t","feedback":"","counterpoint":""}]}""", "options")]
public async Task FragmentRewrite_uses_a_schema_matching_the_part_type(string partType, string original, string expectedProperty)
{
    var llm = new StubLlmClient("{\"replacement\":" + original + ",\"explanation\":\"ok\"}");
    var handler = new RewriteFragmentHandler(new StoryContentGenerationExecutor(llm, Options.Create(new StoryContentGenerationOptions { BaseRetryDelaySeconds = 0 })));

    await handler.HandleAsync(FragmentRequest(partType, original) with { Quote = null });

    var replacement = llm.LastSchema.GetProperty("properties").GetProperty("replacement");
    Assert.True(replacement.GetProperty("properties").TryGetProperty(expectedProperty, out _));
    Assert.True(llm.LastSchema.GetProperty("properties").TryGetProperty("explanation", out _));
}
```

Chạy (đỏ — chưa có `RewriteFragmentHandler`):

```
dotnet test tests/StoryPlatform.AI.IntegrationTests --filter "FullyQualifiedName~FragmentRewrite" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

- [ ] **Step 2: Schema theo loại phần**

Trong `GenerationSchemas.cs` (class `internal static`; dùng lại hàm `Parse(string)` private đã có ở cuối file), thêm:

```csharp
private const string FragmentString = "{\"type\":\"string\"}";

private static string FragmentObject(params string[] names) =>
    "{\"type\":\"object\",\"properties\":{" + string.Join(",", names.Select(n => $"\"{n}\":{FragmentString}")) +
    "},\"required\":[" + string.Join(",", names.Select(n => $"\"{n}\"")) + "]}";

private const string FragmentQuiz =
    "{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\"},\"question\":{\"type\":\"string\"}," +
    "\"choices\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"correctAnswer\":{\"type\":\"string\"}," +
    "\"hint\":{\"type\":\"string\"},\"explanation\":{\"type\":\"string\"}}," +
    "\"required\":[\"type\",\"question\",\"choices\",\"correctAnswer\",\"hint\",\"explanation\"]}";

private const string FragmentListening =
    "{\"type\":\"object\",\"properties\":{\"prompt\":{\"type\":\"string\"},\"hint\":{\"type\":\"string\"},\"explanation\":{\"type\":\"string\"}," +
    "\"targetLabel\":{\"type\":\"string\"},\"matchFeedback\":{\"type\":\"string\"},\"noMatchFeedback\":{\"type\":\"string\"},\"waitFeedback\":{\"type\":\"string\"}," +
    "\"options\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"sortOrder\":{\"type\":\"integer\"},\"text\":{\"type\":\"string\"}," +
    "\"feedback\":{\"type\":\"string\"},\"counterpoint\":{\"type\":\"string\"}},\"required\":[\"sortOrder\",\"text\",\"feedback\",\"counterpoint\"]}}}," +
    "\"required\":[\"prompt\",\"hint\",\"explanation\",\"targetLabel\",\"matchFeedback\",\"noMatchFeedback\",\"waitFeedback\",\"options\"]}";

/// <summary>Schema {replacement, explanation}; hình dạng của replacement phụ thuộc loại phần. Trường tùy chọn dùng chuỗi rỗng.</summary>
public static JsonElement FragmentRewrite(string partType)
{
    var replacement = partType switch
    {
        "scene_text" => FragmentObject("text"),
        "metadata" => FragmentObject("title", "lesson"),
        "vocabulary" => FragmentObject("term", "definition", "example"),
        "quiz" => FragmentQuiz,
        "listening" => FragmentListening,
        _ => throw new ArgumentException("Unsupported fragment part type.", nameof(partType))
    };
    return Parse("{\"type\":\"object\",\"properties\":{\"replacement\":" + replacement + ",\"explanation\":" + FragmentString +
                 "},\"required\":[\"replacement\",\"explanation\"]}");
}
```

(Nếu `GenerationSchemas.cs` chưa có `using System.Linq`, thêm; `ImplicitUsings` thường đã bật.)

- [ ] **Step 3: Handler + prompt**

Tạo `src/AI/StoryPlatform.AI.Application/ContentGeneration/RewriteFragmentHandler.cs`:

```csharp
using System.Text;
using System.Text.Json;
using StoryPlatform.AI.Application.Common;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;

namespace StoryPlatform.AI.Application.ContentGeneration;

/// <summary>
/// Viết lại đúng một phần truyện bị Moderator đánh dấu. Chỉ trả đề xuất; Core kiểm tra an toàn và chỉ ghi khi Creator bấm Áp dụng.
/// </summary>
public sealed class RewriteFragmentHandler
{
    internal const string PromptVersion = "fragment-rewrite-v1";
    internal const int MaxExplanationLength = 500;
    private const int MaxInstructionLength = 2000;
    private static readonly HashSet<string> PartTypes = ["scene_text", "vocabulary", "quiz", "listening", "metadata"];

    private readonly StoryContentGenerationExecutor _executor;

    public RewriteFragmentHandler(StoryContentGenerationExecutor executor) => _executor = executor;

    public async Task<RewriteFragmentResponse> HandleAsync(RewriteFragmentRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);
        var generated = await _executor.ExecuteAsync(
            RewriteFragmentPrompt.Build(request), "fragment_rewrite_" + request.PartType, GenerationSchemas.FragmentRewrite(request.PartType),
            json => Deserialize(json, request.Original), cancellationToken, executionBudgetSeconds: request.ExecutionBudgetSeconds);
        return new RewriteFragmentResponse
        {
            RequestId = request.RequestId,
            Replacement = generated.Value.Replacement,
            Explanation = generated.Value.Explanation,
            Metadata = generated.Generation.ToMetadata(PromptVersion) with { AttemptCount = generated.AttemptCount }
        };
    }

    internal static void Validate(RewriteFragmentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RequestId)) throw new ArgumentException("requestId is required.", nameof(request));
        if (!PartTypes.Contains(request.PartType)) throw new ArgumentException("Unsupported part type.", nameof(request));
        if (request.Original.ValueKind != JsonValueKind.Object) throw new ArgumentException("original must be a JSON object.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Instruction) || request.Instruction.Length > MaxInstructionLength)
            throw new ArgumentException("instruction is required (max 2000 characters).", nameof(request));
    }

    private sealed record Payload(JsonElement Replacement, string Explanation);

    /// <summary>replacement phải là object có đúng các trường của original (không thêm trường lạ); sai thì ném JsonException để executor thử lại.</summary>
    private static Payload Deserialize(string json, JsonElement original)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("replacement", out var replacement) || replacement.ValueKind != JsonValueKind.Object)
            throw new JsonException("The LLM returned no replacement object.");
        var known = original.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (replacement.EnumerateObject().Any(p => !known.Contains(p.Name)))
            throw new JsonException("The replacement has fields that the original does not have.");
        var explanation = document.RootElement.TryGetProperty("explanation", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()!.Trim() : string.Empty;
        if (explanation.Length > MaxExplanationLength) explanation = explanation[..MaxExplanationLength];
        return new Payload(replacement.Clone(), explanation);
    }
}

internal static class RewriteFragmentPrompt
{
    public static string Build(RewriteFragmentRequest request)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are an editor of children's stories (readers aged 6-12). A content moderator flagged ONE part of a story.");
        prompt.AppendLine("Rewrite ONLY that part so the moderator's concern is fixed. Do not rewrite anything else.");
        prompt.AppendLine("Rules:");
        prompt.AppendLine($"- Write in language \"{request.Language}\" for age band \"{request.AgeBand}\", reading level \"{request.ReadingLevel}\", vocabulary level \"{request.VocabularyLevel}\".");
        prompt.AppendLine("- Keep character names, plot facts and the meaning of the story unless the moderator's note requires changing them.");
        prompt.AppendLine("- Change as little as possible and keep the length close to the original.");
        prompt.AppendLine("- Never add violence, frightening or adult themes, links, phone numbers, email addresses or real personal information.");
        prompt.AppendLine("- Return the same JSON fields as the original part. Do not add fields. Keep identifiers and structure unchanged.");
        prompt.AppendLine("- Leave a field empty (\"\") when it is empty in the original.");
        prompt.AppendLine("- explanation: one or two short sentences in Vietnamese telling the creator what you changed and why (at most 500 characters).");
        prompt.AppendLine();
        prompt.AppendLine($"Severity: {request.Severity}.");
        if (string.Equals(request.Severity, "Safety", StringComparison.OrdinalIgnoreCase) && request.SafetyReasons.Count > 0)
            prompt.AppendLine($"Safety reasons: {string.Join(", ", request.SafetyReasons)}. Remove the unsafe element completely.");
        prompt.AppendLine($"Moderator's note: {request.Instruction.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.Quote)) prompt.AppendLine($"The moderator highlighted this passage: \"{request.Quote.Trim()}\"");
        prompt.AppendLine($"Part type: {request.PartType}");
        prompt.AppendLine(PartRules(request.PartType));
        prompt.AppendLine();
        if (!string.IsNullOrWhiteSpace(request.Context.Title)) prompt.AppendLine($"Story title: {request.Context.Title}");
        if (!string.IsNullOrWhiteSpace(request.Context.Outline)) prompt.AppendLine($"Story outline: {request.Context.Outline}");
        if (!string.IsNullOrWhiteSpace(request.Context.Before)) prompt.AppendLine($"Text right before the part: {request.Context.Before}");
        if (!string.IsNullOrWhiteSpace(request.Context.After)) prompt.AppendLine($"Text right after the part: {request.Context.After}");
        prompt.AppendLine();
        prompt.AppendLine("Original part (JSON):");
        prompt.AppendLine(request.Original.GetRawText());
        return prompt.ToString();
    }

    private static string PartRules(string partType) => partType switch
    {
        "scene_text" => "Rules for this part: return {\"text\": ...} with only the rewritten passage (it replaces the original text exactly where it stands). Keep line breaks. Keep every vocabulary word that appears in the original.",
        "metadata" => "Rules for this part: return {\"title\", \"lesson\"}. Keep the title short (at most 200 characters). If the lesson is empty in the original leave it empty.",
        "vocabulary" => "Rules for this part: keep \"term\" exactly as is. Rewrite \"definition\" (and \"example\" when the original has one) in simple words for the age band.",
        "quiz" => "Rules for this part: keep \"type\" and the number of choices. For MultipleChoice \"correctAnswer\" must equal one of \"choices\"; for TrueFalse it must be true or false and \"choices\" stays empty; for ShortAnswer \"choices\" stays empty.",
        "listening" => "Rules for this part: only rewrite the wording of prompt, hint, explanation, targetLabel, the three feedback fields and each option's text/feedback/counterpoint. Keep the number of options and every sortOrder.",
        _ => string.Empty
    };
}
```

Chạy lại các test của Step 1 → xanh. Nếu `ToMetadata(...) with { AttemptCount = ... }` không biên dịch, mở `GenerateStoryContentHandler.HandleAsync` ngay trong `StoryContentGenerationHandlers.cs` và bắt chước đúng dòng đó.

- [ ] **Step 4: Route + DI**

`StoryContentGenerationController.cs`, cạnh action `quiz` / `content/safety`:

```csharp
[HttpPost("fragment-rewrite")]
public Task<RewriteFragmentResponse> RewriteFragment([FromBody] RewriteFragmentRequest request,
    [FromServices] RewriteFragmentHandler handler, CancellationToken cancellationToken) => handler.HandleAsync(request, cancellationToken);
```

`src/AI/StoryPlatform.AI.Application/DependencyInjection.cs`, cạnh các handler khác:

```csharp
services.AddScoped<RewriteFragmentHandler>();
```

(Giữ nguyên `[ApiController]`/xác thực của controller; route nằm trong `api/ai/story-content`, cùng cơ chế `InternalApiKey` như các route kia.)

- [ ] **Step 5: Build + test**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.AI.IntegrationTests --filter "FullyQualifiedName~StoryContentGenerationHandlerTests" --artifacts-path <artifacts>
dotnet test tests/StoryPlatform.AI.UnitTests --artifacts-path <artifacts>
```

Kỳ vọng: toàn bộ xanh (kể cả test cũ của handler khác).


---

## Task 4: Core — tạo và liệt kê gợi ý (kiểm tra, an toàn, đếm lượt)

**Việc này làm gì (nói dễ hiểu):** Đây là trái tim của tính năng. Khi Creator bấm "Gợi ý sửa bằng AI" cho một mục lỗi, hệ thống: (1) kiểm tra người bấm đúng là tác giả, mục lỗi còn đang chờ sửa, loại phần được hỗ trợ và còn lượt (tối đa 3); (2) kiểm tra Creator đã tạo bản chỉnh sửa (bản nháp) và phần bị đánh dấu vẫn nguyên trong bản nháp; (3) lấy đúng phần gốc mà Moderator đã thấy, gửi AI viết lại; (4) kiểm tra kết quả AI có đúng "khuôn" (ví dụ câu đố vẫn có đủ lựa chọn và đáp án nằm trong đó) và có an toàn cho trẻ không; (5) lưu thành một lượt gợi ý. Tạo gợi ý **không** đổi bất cứ chữ nào của truyện.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationFindingService` (`ListLatestRoundAsync`, `ReadSafetyReasons`, hằng `NotEditable`), `CreatorPublicationGuard`, `LearningSafetyText`, `IAIStoryGenerationClient.EvaluateContentSafetyAsync`, `AssistanceException`, `PublicStoryReviewHarness`, thông điệp `AI_OUTPUT_INVALID` và `CONTENT_SAFETY_SCORE_NOT_MET`.
- Cần thêm: `FindingFragments` (hình dạng JSON + validator thuần), `FindingFragmentApplier` (đọc phần gốc từ phiên bản Moderator đã xem, tìm đúng chỗ trong bản nháp, kiểm luật chữ của tương tác nghe), `ModerationFindingSuggestionService.CreateAsync/ListAsync`, DTO, 7 mã lỗi mới + thông điệp tiếng Việt, đăng ký DI, list `Suggestions` cho harness test.
- Còn thiếu / ngoài phạm vi: Áp dụng / Bỏ gợi ý (Task 5); route HTTP (Task 6); giao diện (Task 7). Lượt chỉ được tính khi **đã lưu** một dòng: AI lỗi / trả sai khuôn thì không mất lượt. Kiểm tra an toàn chạy trên **riêng phần được viết lại**, không phải cả truyện; kiểm tra cả truyện vẫn là bước "kiểm tra nội dung" và duyệt lại hiện có trước khi gửi.

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragments.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragmentApplier.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/Services/ModerationFindingSuggestionService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IModerationFindingSuggestionService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/FindingSuggestionDtos.cs`
- Modify: `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs`, `src/Core/StoryPlatform.Application/DependencyInjection.cs`
- Modify: `tests/StoryPlatform.UnitTests/Common/UserFacingMessagesTests.cs`, `tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewHarness.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingSuggestionServiceTests.cs`

**Interfaces:**
- Consumes: `IAIStoryGenerationClient.RewriteFragmentAsync` / `EvaluateContentSafetyAsync`, `ModerationFindingService.ListLatestRoundAsync`, `ModerationFindingService.ReadSafetyReasons`, `ModerationFindingService.NotEditable`, `AiFixOptions`, `CreatorAuthoringOptions.GenerationSafetyScoreThreshold` (mặc định 90), `LearningSafetyText.BlockedTermsAsync/IsAllowed`, `PublicReviewRequirements.*Part`.
- Produces: `IModerationFindingSuggestionService.CreateAsync(int userId, int storyId, int findingId, CancellationToken) → FindingSuggestionDto`; `ListAsync(int userId, int storyId, int findingId, CancellationToken) → FindingSuggestionListDto`; `AiFixErrors` (hằng mã lỗi); `FindingFragments.Normalize(partType, originalJson, candidateJson, FragmentRules) → string`; `FindingFragmentApplier.ReadOriginalAsync / ResolveAsync / CheckInContext`.

- [ ] **Step 1: Mã lỗi + thông điệp (đỏ trước)**

Trong `UserFacingMessagesTests.cs`, thêm vào Theory `Translate_ModerationFindingCodes_ReturnSpecificVietnamese` (cạnh `FINDINGS_UNANSWERED`):

```csharp
[InlineData("AI_FIX_PART_NOT_SUPPORTED", "Loại phần này chưa hỗ trợ AI gợi ý sửa. Bạn hãy sửa tay nhé.")]
[InlineData("AI_FIX_ATTEMPTS_EXHAUSTED", "Đã dùng hết lượt gợi ý của AI cho mục này. Bạn hãy sửa tay nhé.")]
[InlineData("AI_FIX_QUOTE_NOT_FOUND", "Không xác định được đoạn bị đánh dấu trong nội dung hiện tại. Bạn hãy sửa tay nhé.")]
[InlineData("AI_FIX_UNAVAILABLE", "AI chưa phản hồi được lúc này. Bạn thử lại sau hoặc sửa tay nhé.")]
[InlineData("AI_FIX_REVISION_REQUIRED", "Hãy tạo bản chỉnh sửa mới (chưa gửi duyệt) trước khi nhờ AI gợi ý.")]
[InlineData("AI_FIX_TARGET_CHANGED", "Phần này đã bị chỉnh sửa, hãy sửa tay")]
[InlineData("AI_FIX_SAFETY_REJECTED", "AI chưa tạo được gợi ý phù hợp, hãy sửa tay")]
```

Chạy test → đỏ. Rồi trong `UserFacingMessages.cs`, ngay sau dòng `["FINDINGS_UNANSWERED"] = ...` (≈ dòng 135):

```csharp
["AI_FIX_PART_NOT_SUPPORTED"] = "Loại phần này chưa hỗ trợ AI gợi ý sửa. Bạn hãy sửa tay nhé.",
["AI_FIX_ATTEMPTS_EXHAUSTED"] = "Đã dùng hết lượt gợi ý của AI cho mục này. Bạn hãy sửa tay nhé.",
["AI_FIX_QUOTE_NOT_FOUND"] = "Không xác định được đoạn bị đánh dấu trong nội dung hiện tại. Bạn hãy sửa tay nhé.",
["AI_FIX_UNAVAILABLE"] = "AI chưa phản hồi được lúc này. Bạn thử lại sau hoặc sửa tay nhé.",
["AI_FIX_REVISION_REQUIRED"] = "Hãy tạo bản chỉnh sửa mới (chưa gửi duyệt) trước khi nhờ AI gợi ý.",
["AI_FIX_TARGET_CHANGED"] = "Phần này đã bị chỉnh sửa, hãy sửa tay",
["AI_FIX_SAFETY_REJECTED"] = "AI chưa tạo được gợi ý phù hợp, hãy sửa tay",
```

Test → xanh.

- [ ] **Step 2: `FindingFragments` — test thuần (đỏ trước)**

Thêm vào `ModerationFindingSuggestionServiceTests.cs` (thêm `using System.Text.Json; using StoryPlatform.Application.Features.Moderation.Services;`):

```csharp
public sealed class FindingFragmentsTests
{
    private static readonly FragmentRules NoRules = new([]);
    private static string J(object value) => JsonSerializer.Serialize(value, FindingFragments.Json);

    [Fact]
    public void SpanForQuote_IsWhitespaceTolerantAndReturnsVerbatimText()
    {
        var scene = "Trời đổ cơn mưa rào.   Minh chạy\nmột mình dưới mưa lớn.";
        // Moderator lưu câu trích đã gộp khoảng trắng.
        Assert.Equal("Minh chạy\nmột mình", FindingFragments.SpanForQuote(scene, "Minh chạy một mình"));
        Assert.Null(FindingFragments.SpanForQuote(scene, "không có trong cảnh"));
    }

    [Fact]
    public void CountExact_ReportsFirstIndexAndOverlappingMatches()
    {
        Assert.Equal(0, FindingFragments.CountExact("abc", "x", out _));
        Assert.Equal(1, FindingFragments.CountExact("abcabc", "cab", out var index));
        Assert.Equal(2, index);
        Assert.Equal(2, FindingFragments.CountExact("aaa", "aa", out _));
    }

    [Fact]
    public void Splice_KeepsLeadingAndTrailingWhitespaceOfTheOriginalFragment()
    {
        var content = "Mở đầu.\n\n  Bé chạy dưới mưa. \n\nKết.";
        var start = content.IndexOf("  Bé", StringComparison.Ordinal);
        var next = FindingFragments.Splice(content, start, "  Bé chạy dưới mưa. ".Length, "  Bé chạy dưới mưa. ", "Bé đi cùng mẹ.");
        Assert.Equal("Mở đầu.\n\n  Bé đi cùng mẹ. \n\nKết.", next);
    }

    [Fact]
    public void Surround_ReturnsTextAroundTheFragment()
    {
        var (before, after) = FindingFragments.Surround("0123456789", 4, 2, window: 3);
        Assert.Equal("123", before);
        Assert.Equal("678", after);
    }

    [Fact]
    public void Normalize_SceneText_RejectsUnchangedEmptyAndMissingProtectedTerm()
    {
        var original = J(new SceneTextFragment("Bé chạy dưới mưa bằng chiếc ô."));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("scene_text", original, J(new SceneTextFragment("Bé chạy dưới mưa bằng chiếc ô. ")), NoRules));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("scene_text", original, J(new SceneTextFragment("   ")), NoRules));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("scene_text", original,
            J(new SceneTextFragment("Bé đi cùng mẹ.")), new FragmentRules(["ô"])));
        var ok = FindingFragments.Normalize("scene_text", original, J(new SceneTextFragment("Bé đi cùng mẹ dưới chiếc ô.")), new FragmentRules(["ô"]));
        Assert.Equal("Bé đi cùng mẹ dưới chiếc ô.", FindingFragments.Read<SceneTextFragment>(ok).Text);
    }

    [Fact]
    public void Normalize_Metadata_RejectsIdenticalAndEmptyTitle_AndKeepsEmptyLessonEmpty()
    {
        var original = J(new MetadataFragment("Cơn mưa", ""));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("metadata", original, J(new MetadataFragment("Cơn mưa", "")), NoRules));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("metadata", original, J(new MetadataFragment(" ", "")), NoRules));
        var ok = FindingFragments.Read<MetadataFragment>(FindingFragments.Normalize("metadata", original, J(new MetadataFragment("Ngày mưa ấm", "đã thêm bài học")), NoRules));
        Assert.Equal("Ngày mưa ấm", ok.Title);
        Assert.Equal("", ok.Lesson);
    }

    [Fact]
    public void Normalize_Vocabulary_RejectsChangedTermAndKeepsTermVerbatim()
    {
        var original = J(new VocabularyFragment("ấm áp", "Dễ chịu", null));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("vocabulary", original, J(new VocabularyFragment("lạnh", "Dễ chịu hơn", null)), NoRules));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("vocabulary", original, J(new VocabularyFragment("ấm áp", "Dễ chịu", null)), NoRules));
        var ok = FindingFragments.Read<VocabularyFragment>(FindingFragments.Normalize("vocabulary", original,
            J(new VocabularyFragment("ẤM ÁP", "Cảm giác dễ chịu khi được yêu thương", "Bé thấy ấm áp.")), NoRules));
        Assert.Equal("ấm áp", ok.Term);
        Assert.Null(ok.Example); // gốc không có ví dụ thì không thêm ví dụ
    }

    [Fact]
    public void Normalize_Quiz_MultipleChoice_EnforcesChoiceCountAnswerAndType()
    {
        var original = J(new QuizFragment("MultipleChoice", "Ai nấu cháo?", ["Bà", "Ông", "Mẹ"], "Bà", null, "Bà nấu cháo."));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("MultipleChoice", "Ai nấu cháo?", ["Bà", "Ông"], "Bà", null, "x")), NoRules));            // đổi số lựa chọn
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("MultipleChoice", "Ai nấu cháo?", ["Bà", "Ông", "Mẹ"], "Cô", null, "x")), NoRules));        // đáp án ngoài lựa chọn
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("TrueFalse", "Bà nấu cháo?", null, "true", null, "x")), NoRules));                          // đổi loại
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("MultipleChoice", "Ai nấu cháo?", ["Bà", "bà", "Mẹ"], "Bà", null, "x")), NoRules));         // trùng lựa chọn
        var ok = FindingFragments.Read<QuizFragment>(FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("MultipleChoice", "Bà làm gì trong bếp?", ["Nấu cháo", "Ngủ", "Hát"], "nấu cháo", "gợi ý mới", "Bà nấu cháo.")), NoRules));
        Assert.Equal("Nấu cháo", ok.CorrectAnswer);   // chuẩn hóa về đúng chữ của lựa chọn
        Assert.Null(ok.Hint);                          // gốc không có gợi ý thì không thêm
    }

    [Fact]
    public void Normalize_Quiz_TrueFalse_NormalizesAnswerAndDropsChoices()
    {
        var original = J(new QuizFragment("TrueFalse", "Bà nấu cháo.", null, "true", null, null));
        var ok = FindingFragments.Read<QuizFragment>(FindingFragments.Normalize("quiz", original,
            J(new QuizFragment("TrueFalse", "Bà nấu cháo cho cả nhà.", ["x"], "True", null, null)), NoRules));
        Assert.Equal("true", ok.CorrectAnswer);
        Assert.Null(ok.Choices);
    }

    [Fact]
    public void Normalize_Listening_KeepsOptionOrderCountAndEmptyFields()
    {
        var original = J(new ListeningFragment("Ai đang nói?", "Nghe kỹ", null, null, "Đúng rồi!", "Thử lại nhé", null,
            [new(1, "Bà", "Đúng", null), new(2, "Ông", "Chưa đúng", null)]));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("listening", original,
            J(new ListeningFragment("Ai nói?", "Nghe kỹ", null, null, "Đúng rồi!", "Thử lại nhé", null, [new(1, "Bà", "Đúng", null)])), NoRules)); // thiếu lựa chọn
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("listening", original,
            J(new ListeningFragment("Ai nói?", null, null, null, "Đúng rồi!", "Thử lại nhé", null, [new(1, "Bà", "Đúng", null), new(2, "Ông", "Chưa đúng", null)])), NoRules)); // mất gợi ý
        var ok = FindingFragments.Read<ListeningFragment>(FindingFragments.Normalize("listening", original,
            J(new ListeningFragment("Ai đang kể chuyện?", "Nghe kỹ", "thêm giải thích", null, "Đúng rồi!", "Thử lại nhé", null,
                [new(2, "Ông", "Chưa đúng", null), new(1, "Bà", "Đúng", null)])), NoRules));
        Assert.Equal("Ai đang kể chuyện?", ok.Prompt);
        Assert.Null(ok.Explanation);                       // gốc trống thì giữ trống
        Assert.Equal([1, 2], ok.Options.Select(x => x.SortOrder).ToArray());
    }

    [Fact]
    public void Normalize_RejectsMalformedJson_AndUnsupportedPart()
    {
        var original = J(new SceneTextFragment("a"));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("scene_text", original, "[1,2]", NoRules));
        Assert.Throws<FragmentInvalidException>(() => FindingFragments.Normalize("scene_image", original, original, NoRules));
    }

    [Fact]
    public void Canonical_IgnoresKeyOrderAndWhitespaceSoJsonbRoundTripsCompareEqual()
    {
        var stored = "{\"lesson\": \"b\",   \"title\": \"a\"}"; // Postgres jsonb có thể đổi thứ tự khóa và khoảng trắng
        Assert.Equal(J(new MetadataFragment("a", "b")), FindingFragments.Canonical("metadata", stored));
    }

    [Fact]
    public void TextOf_ConcatenatesEveryStringLeaf()
    {
        var text = FindingFragments.TextOf(J(new QuizFragment("MultipleChoice", "Câu hỏi?", ["A", "B"], "A", "gợi ý", null)));
        Assert.Contains("Câu hỏi?", text);
        Assert.Contains("gợi ý", text);
        Assert.Contains("B", text);
    }
}
```

Chạy (đỏ — chưa có `FindingFragments`):

```
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~FindingFragmentsTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

- [ ] **Step 3: `FindingFragments.cs`**

Tạo `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragments.cs` (hằng `PublicReviewRequirements.*Part` là `public const string`, namespace `StoryPlatform.Application.Features.Moderation`; xác nhận bằng grep trước khi dùng, giá trị phải là `scene_text`, `vocabulary`, `quiz`, `listening`, `metadata`):

```csharp
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Common.Exceptions;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>Mã lỗi của AI gợi ý sửa mục lỗi; đồng thời là khóa trong <c>UserFacingMessages</c>.</summary>
public static class AiFixErrors
{
    public const string PartNotSupported = "AI_FIX_PART_NOT_SUPPORTED";
    public const string AttemptsExhausted = "AI_FIX_ATTEMPTS_EXHAUSTED";
    public const string QuoteNotFound = "AI_FIX_QUOTE_NOT_FOUND";
    public const string Unavailable = "AI_FIX_UNAVAILABLE";
    public const string RevisionRequired = "AI_FIX_REVISION_REQUIRED";
    public const string TargetChanged = "AI_FIX_TARGET_CHANGED";
    public const string SafetyRejected = "AI_FIX_SAFETY_REJECTED";

    public static ConflictException Conflict(string code) => new(code, code);
}

/// <summary>Một đoạn chữ của cảnh (hoặc cả cảnh khi Moderator không chọn câu trích).</summary>
public sealed record SceneTextFragment(string Text);
public sealed record MetadataFragment(string Title, string Lesson);
/// <summary>Từ (<c>Term</c>) luôn giữ nguyên; chỉ giải nghĩa và ví dụ được viết lại.</summary>
public sealed record VocabularyFragment(string Term, string Definition, string? Example);
public sealed record QuizFragment(string Type, string Question, List<string>? Choices, string CorrectAnswer, string? Hint, string? Explanation);
public sealed record ListeningOptionFragment(int SortOrder, string Text, string? Feedback, string? Counterpoint);
/// <summary>Chỉ phần chữ của tương tác nghe; loại, neo, đáp án đúng/sai và cấu trúc giữ nguyên.</summary>
public sealed record ListeningFragment(string? Prompt, string? Hint, string? Explanation, string? TargetLabel,
    string? MatchFeedback, string? NoMatchFeedback, string? WaitFeedback, List<ListeningOptionFragment> Options);

/// <summary>Từ vựng của bản nháp: scene_text mới không được làm mất chúng.</summary>
public sealed record FragmentRules(IReadOnlyCollection<string> ProtectedTerms);

/// <summary>Phần AI trả (hoặc Creator sửa) không đúng khuôn của phần gốc. Thông điệp là tiếng Việt, hiển thị được cho Creator.</summary>
public sealed class FragmentInvalidException(string message) : Exception(message);

/// <summary>Hình dạng JSON của năm loại phần được AI gợi ý sửa, cùng các kiểm tra thuần (không DB, dễ test).</summary>
public static class FindingFragments
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Giữ nguyên tiếng Việt có dấu trong JSON lưu DB (không escape \uXXXX).
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static readonly IReadOnlyList<string> SupportedParts =
    [
        PublicReviewRequirements.SceneTextPart, PublicReviewRequirements.VocabularyPart, PublicReviewRequirements.QuizPart,
        PublicReviewRequirements.ListeningPart, PublicReviewRequirements.MetadataPart
    ];

    private const string NoChange = "AI chưa thay đổi nội dung nào.";

    public static bool IsSupported(string partType) => SupportedParts.Contains(partType);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T Read<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, Json) ?? throw new JsonException("Empty fragment.");

    public static string Clean(string? value) => (value ?? string.Empty).Trim();

    public static string? Opt(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static FragmentInvalidException Invalid(string message) => new(message);

    /// <summary>
    /// Đưa JSON đã đọc từ jsonb (Postgres có thể đổi thứ tự khóa / khoảng trắng) về dạng chuẩn để so sánh bằng chuỗi.
    /// </summary>
    public static string Canonical(string partType, string json)
    {
        try
        {
            return partType switch
            {
                PublicReviewRequirements.SceneTextPart => Serialize(Read<SceneTextFragment>(json)),
                PublicReviewRequirements.MetadataPart => Serialize(Read<MetadataFragment>(json)),
                PublicReviewRequirements.VocabularyPart => Serialize(Read<VocabularyFragment>(json)),
                PublicReviewRequirements.QuizPart => Serialize(Read<QuizFragment>(json)),
                PublicReviewRequirements.ListeningPart => Serialize(Read<ListeningFragment>(json)),
                _ => throw Invalid("Loại phần này chưa được hỗ trợ.")
            };
        }
        catch (JsonException) { throw Invalid("Dữ liệu không đúng định dạng của phần này."); }
    }

    /// <summary>
    /// Kiểm <paramref name="candidateJson"/> theo khuôn của <paramref name="originalJson"/> và trả JSON chuẩn hóa để lưu.
    /// Ném <see cref="FragmentInvalidException"/> khi sai khuôn hoặc không đổi gì.
    /// </summary>
    public static string Normalize(string partType, string originalJson, string candidateJson, FragmentRules rules)
    {
        try
        {
            return partType switch
            {
                PublicReviewRequirements.SceneTextPart => Serialize(Scene(Read<SceneTextFragment>(originalJson), Read<SceneTextFragment>(candidateJson), rules)),
                PublicReviewRequirements.MetadataPart => Serialize(Metadata(Read<MetadataFragment>(originalJson), Read<MetadataFragment>(candidateJson))),
                PublicReviewRequirements.VocabularyPart => Serialize(Vocabulary(Read<VocabularyFragment>(originalJson), Read<VocabularyFragment>(candidateJson))),
                PublicReviewRequirements.QuizPart => Serialize(Quiz(Read<QuizFragment>(originalJson), Read<QuizFragment>(candidateJson))),
                PublicReviewRequirements.ListeningPart => Serialize(Listening(Read<ListeningFragment>(originalJson), Read<ListeningFragment>(candidateJson))),
                _ => throw Invalid("Loại phần này chưa được hỗ trợ.")
            };
        }
        catch (JsonException) { throw Invalid("Dữ liệu không đúng định dạng của phần này."); }
    }

    private static SceneTextFragment Scene(SceneTextFragment original, SceneTextFragment candidate, FragmentRules rules)
    {
        var before = Clean(original.Text);
        var text = Clean(candidate.Text);
        if (text.Length == 0) throw Invalid("Đoạn văn mới không được để trống.");
        if (text.Length > Math.Max(2000, before.Length * 3)) throw Invalid("Đoạn văn mới quá dài so với đoạn gốc.");
        if (text == before) throw Invalid(NoChange);
        foreach (var term in rules.ProtectedTerms)
            if (before.Contains(term, StringComparison.OrdinalIgnoreCase) && !text.Contains(term, StringComparison.OrdinalIgnoreCase))
                throw Invalid($"Đoạn văn mới phải giữ từ vựng \"{term}\".");
        return new(text);
    }

    private static MetadataFragment Metadata(MetadataFragment original, MetadataFragment candidate)
    {
        var title = Clean(candidate.Title);
        // Gốc chưa có bài học thì không thêm bài học mới.
        var lesson = Clean(original.Lesson).Length == 0 ? string.Empty : Clean(candidate.Lesson);
        if (title.Length == 0 || title.Length > 200) throw Invalid("Tiêu đề cần có nội dung và tối đa 200 ký tự.");
        if (lesson.Length > 1000) throw Invalid("Bài học tối đa 1000 ký tự.");
        if (title == Clean(original.Title) && lesson == Clean(original.Lesson)) throw Invalid(NoChange);
        return new(title, lesson);
    }

    private static VocabularyFragment Vocabulary(VocabularyFragment original, VocabularyFragment candidate)
    {
        if (!string.Equals(Clean(candidate.Term), Clean(original.Term), StringComparison.OrdinalIgnoreCase))
            throw Invalid("Không được đổi từ cần giải nghĩa.");
        var definition = Clean(candidate.Definition);
        if (definition.Length == 0 || definition.Length > 500) throw Invalid("Giải nghĩa cần có nội dung và tối đa 500 ký tự.");
        var example = Opt(original.Example) is null ? null : Opt(candidate.Example);
        if (example is { Length: > 500 }) throw Invalid("Ví dụ tối đa 500 ký tự.");
        if (definition == Clean(original.Definition) && example == Opt(original.Example)) throw Invalid(NoChange);
        return new(original.Term, definition, example);
    }

    private static QuizFragment Quiz(QuizFragment original, QuizFragment candidate)
    {
        var type = Clean(original.Type);
        if (!string.Equals(Clean(candidate.Type), type, StringComparison.OrdinalIgnoreCase)) throw Invalid("Không được đổi loại câu hỏi.");
        var question = Clean(candidate.Question);
        if (question.Length == 0 || question.Length > 500) throw Invalid("Câu hỏi cần có nội dung và tối đa 500 ký tự.");
        var answer = Clean(candidate.CorrectAnswer);
        List<string>? choices;
        switch (type.ToLowerInvariant())
        {
            case "multiplechoice":
                choices = (candidate.Choices ?? []).Select(Clean).ToList();
                if (choices.Count != (original.Choices?.Count ?? 0) || choices.Count < 2)
                    throw Invalid("Số lựa chọn phải giữ nguyên.");
                if (choices.Any(x => x.Length == 0 || x.Length > 200) || choices.Select(x => x.ToLowerInvariant()).Distinct().Count() != choices.Count)
                    throw Invalid("Các lựa chọn phải khác nhau, mỗi lựa chọn có nội dung (tối đa 200 ký tự).");
                answer = choices.FirstOrDefault(x => string.Equals(x, answer, StringComparison.OrdinalIgnoreCase))
                    ?? throw Invalid("Đáp án đúng phải là một trong các lựa chọn.");
                break;
            case "truefalse":
                choices = null;
                if (!bool.TryParse(answer, out var truth)) throw Invalid("Đáp án câu đúng/sai phải là true hoặc false.");
                answer = truth ? "true" : "false";
                break;
            case "shortanswer":
                choices = null;
                if (answer.Length == 0 || answer.Length > 200) throw Invalid("Đáp án cần có nội dung và tối đa 200 ký tự.");
                break;
            default:
                throw Invalid("Loại câu hỏi này chưa được hỗ trợ.");
        }
        // Gốc chưa có gợi ý / giải thích thì không thêm mới.
        var hint = Opt(original.Hint) is null ? null : Opt(candidate.Hint);
        var explanation = Opt(original.Explanation) is null ? null : Opt(candidate.Explanation);
        if (hint is { Length: > 500 } || explanation is { Length: > 500 }) throw Invalid("Gợi ý và giải thích tối đa 500 ký tự.");
        var result = new QuizFragment(original.Type, question, choices, answer, hint, explanation);
        var baseline = new QuizFragment(original.Type, Clean(original.Question), original.Choices, Clean(original.CorrectAnswer), Opt(original.Hint), Opt(original.Explanation));
        if (Serialize(result) == Serialize(baseline)) throw Invalid(NoChange);
        return result;
    }

    private static ListeningFragment Listening(ListeningFragment original, ListeningFragment candidate)
    {
        string? Field(string? was, string? now, string label)
        {
            if (Opt(was) is null) return null; // gốc để trống thì giữ trống
            var value = Opt(now) ?? throw Invalid($"Thiếu nội dung cho {label}.");
            if (value.Length > 500) throw Invalid($"{label} tối đa 500 ký tự.");
            return value;
        }

        var wasOptions = (original.Options ?? []).OrderBy(x => x.SortOrder).ToList();
        var nowOptions = (candidate.Options ?? []).OrderBy(x => x.SortOrder).ToList();
        if (nowOptions.Count != wasOptions.Count || !nowOptions.Select(x => x.SortOrder).SequenceEqual(wasOptions.Select(x => x.SortOrder)))
            throw Invalid("Số lượng và thứ tự các lựa chọn phải giữ nguyên.");
        var options = wasOptions.Zip(nowOptions, (was, now) =>
        {
            var text = Clean(now.Text);
            if (text.Length == 0 || text.Length > 300) throw Invalid("Mỗi lựa chọn cần có nội dung (tối đa 300 ký tự).");
            return new ListeningOptionFragment(was.SortOrder, text, Field(was.Feedback, now.Feedback, "phản hồi của lựa chọn"),
                Field(was.Counterpoint, now.Counterpoint, "ý ngược lại của lựa chọn"));
        }).ToList();

        var result = new ListeningFragment(
            Field(original.Prompt, candidate.Prompt, "câu dẫn"), Field(original.Hint, candidate.Hint, "gợi ý"),
            Field(original.Explanation, candidate.Explanation, "lời giải thích"), Field(original.TargetLabel, candidate.TargetLabel, "nhãn"),
            Field(original.MatchFeedback, candidate.MatchFeedback, "phản hồi khi đúng"), Field(original.NoMatchFeedback, candidate.NoMatchFeedback, "phản hồi khi chưa đúng"),
            Field(original.WaitFeedback, candidate.WaitFeedback, "phản hồi khi chờ"), options);
        var baseline = new ListeningFragment(Opt(original.Prompt), Opt(original.Hint), Opt(original.Explanation), Opt(original.TargetLabel),
            Opt(original.MatchFeedback), Opt(original.NoMatchFeedback), Opt(original.WaitFeedback),
            wasOptions.Select(x => new ListeningOptionFragment(x.SortOrder, Clean(x.Text), Opt(x.Feedback), Opt(x.Counterpoint))).ToList());
        if (Serialize(result) == Serialize(baseline)) throw Invalid(NoChange);
        return result;
    }

    /// <summary>Mọi chuỗi trong JSON, mỗi chuỗi một dòng; dùng cho kiểm tra từ bị chặn và gửi kiểm tra an toàn.</summary>
    public static string TextOf(string json)
    {
        using var document = JsonDocument.Parse(json);
        var text = new StringBuilder();
        Walk(document.RootElement, text);
        return text.ToString();
    }

    private static void Walk(JsonElement element, StringBuilder text)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String: text.Append(element.GetString()).Append('\n'); break;
            case JsonValueKind.Object: foreach (var property in element.EnumerateObject()) Walk(property.Value, text); break;
            case JsonValueKind.Array: foreach (var item in element.EnumerateArray()) Walk(item, text); break;
        }
    }

    /// <summary>Số lần <paramref name="fragment"/> xuất hiện nguyên văn (so sánh Ordinal, tính cả chồng lấn) trong <paramref name="content"/>.</summary>
    public static int CountExact(string content, string fragment, out int firstIndex)
    {
        firstIndex = -1;
        if (string.IsNullOrEmpty(fragment)) return 0;
        var count = 0;
        var from = 0;
        while (from <= content.Length - fragment.Length)
        {
            var index = content.IndexOf(fragment, from, StringComparison.Ordinal);
            if (index < 0) break;
            if (count == 0) firstIndex = index;
            count++;
            from = index + 1;
        }
        return count;
    }

    /// <summary>
    /// Câu trích của mục lỗi đã được gộp khoảng trắng khi lưu; tìm lại đoạn nguyên văn trong cảnh (khoảng trắng bất kỳ giữa các từ).
    /// </summary>
    public static string? SpanForQuote(string sceneText, string quote)
    {
        var words = quote.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return null;
        var match = Regex.Match(sceneText, string.Join(@"\s+", words.Select(Regex.Escape)), RegexOptions.CultureInvariant);
        return match.Success ? match.Value : null;
    }

    /// <summary>Chữ ngay trước và sau đoạn (tối đa <paramref name="window"/> ký tự mỗi bên) để AI hiểu ngữ cảnh.</summary>
    public static (string Before, string After) Surround(string content, int start, int length, int window = 300)
    {
        var from = Math.Max(0, start - window);
        var to = Math.Min(content.Length, start + length + window);
        return (content[from..start], content[(start + length)..to]);
    }

    /// <summary>Thay đoạn [start, start+length) bằng <paramref name="replacement"/>, giữ khoảng trắng đầu/cuối của đoạn gốc.</summary>
    public static string Splice(string content, int start, int length, string original, string replacement)
    {
        var lead = original[..(original.Length - original.TrimStart().Length)];
        var trail = original[original.TrimEnd().Length..];
        return content[..start] + lead + replacement + trail + content[(start + length)..];
    }
}
```

Chạy lại Step 2 → xanh. Nếu `SpanForQuote` test "Minh chạy\nmột mình" lệch vì regex `\s+`, kiểm lại cách escape (raw `@"\s+"`).

- [ ] **Step 4: DTO + interface**

`src/Core/StoryPlatform.Application/Features/Moderation/DTOs/FindingSuggestionDtos.cs`:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.DTOs;

/// <summary>Một lượt gợi ý. <c>Suggested</c> luôn null khi <c>Status = SafetyRejected</c> (không bao giờ lộ nội dung bị chặn).</summary>
public sealed class FindingSuggestionDto
{
    public int Id { get; init; }
    public int FindingId { get; init; }
    public string PartType { get; init; } = string.Empty;
    public int? PartId { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSuggestionStatus Status { get; init; }
    public JsonElement Original { get; init; }
    public JsonElement? Suggested { get; init; }
    public string? Explanation { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? AppliedAt { get; init; }
}

public sealed class FindingSuggestionListDto
{
    public IReadOnlyList<FindingSuggestionDto> Items { get; init; } = [];
    public int AttemptsUsed { get; init; }
    public int AttemptsMax { get; init; }
}

/// <summary>Body tùy chọn của Apply: Creator chỉnh tay phần AI gợi ý (cùng hình dạng với <c>suggested</c>).</summary>
public sealed class ApplyFindingSuggestionRequest
{
    public JsonElement? EditedJson { get; set; }
}
```

`src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IModerationFindingSuggestionService.cs`:

```csharp
using StoryPlatform.Application.Features.Moderation.DTOs;

namespace StoryPlatform.Application.Features.Moderation.Interfaces;

public interface IModerationFindingSuggestionService
{
    /// <summary>Nhờ AI viết lại phần bị đánh dấu. Không đổi nội dung truyện; chỉ lưu một lượt gợi ý.</summary>
    Task<FindingSuggestionDto> CreateAsync(int userId, int storyId, int findingId, CancellationToken ct = default);

    /// <summary>Các lượt gợi ý của một mục lỗi + số lượt đã dùng / tối đa.</summary>
    Task<FindingSuggestionListDto> ListAsync(int userId, int storyId, int findingId, CancellationToken ct = default);
}
```

- [ ] **Step 5: `FindingFragmentApplier` — đọc gốc, tìm chỗ trong bản nháp, kiểm luật chữ**

Tạo `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragmentApplier.cs` (Task 5 sẽ thêm `ApplyAsync` vào chính file này). Dùng đúng `using` của `StoryReviewService.Listening.cs` cho `ListeningInteractionMapper`, `ListeningRuleContext`, `ListeningInteractionRules`, `StoryBlockParser` (namespace `StoryPlatform.Application.Features.MediaGeneration.Services`):

```csharp
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>Điểm đến của một gợi ý trong bản nháp, sau khi đã xác nhận bản nháp vẫn giữ nguyên phần gốc.</summary>
public sealed class FragmentTarget
{
    public string PartType { get; init; } = string.Empty;
    public StoryVersion Draft { get; init; } = null!;
    /// <summary>scene_text: đoạn chữ gốc, đúng một lần trong <c>Draft.Content</c> tại <see cref="Start"/>.</summary>
    public string FragmentText { get; init; } = string.Empty;
    public int Start { get; init; }
    public StoryVocabulary? Vocabulary { get; init; }
    public QuizItem? Quiz { get; init; }
    public ListeningInteraction? Listening { get; init; }
    public IReadOnlyList<ListeningInteractionOption> Options { get; init; } = [];
}

/// <summary>
/// Phần chạm DB của AI gợi ý sửa: đọc phần gốc từ phiên bản Moderator đã xem, tìm đúng chỗ đó trong bản nháp (ánh xạ vị trí),
/// và (Task 5) ghi phần đã kiểm tra vào bản nháp. Bản nháp chưa có StoryScene, nên cảnh được coi là một đoạn chữ của Content.
/// </summary>
public sealed class FindingFragmentApplier(IUnitOfWork uow, IAIStoryGenerationClient ai)
{
    // ---- Đọc phần gốc (từ phiên bản Moderator đã xem: finding.StoryVersionId) ----

    public async Task<string> ReadOriginalAsync(ModerationReviewFinding finding, CancellationToken ct)
    {
        switch (finding.PartType)
        {
            case PublicReviewRequirements.SceneTextPart:
            {
                var scene = finding.PartId is int sceneId
                    ? await uow.Repository<StoryScene>().FirstOrDefaultAsync(
                        x => x.Id == sceneId && x.StoryVersionId == finding.StoryVersionId && !x.IsDeleted, cancellationToken: ct)
                    : null;
                if (scene is null) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var text = scene.SceneText ?? string.Empty;
                // Có câu trích: chỉ viết lại câu đó; không thì viết lại cả cảnh.
                if (!string.IsNullOrWhiteSpace(finding.Quote))
                    text = FindingFragments.SpanForQuote(text, finding.Quote) ?? throw AiFixErrors.Conflict(AiFixErrors.QuoteNotFound);
                return FindingFragments.Serialize(new SceneTextFragment(text));
            }
            case PublicReviewRequirements.MetadataPart:
            {
                var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(x => x.Id == finding.StoryVersionId, cancellationToken: ct)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(new MetadataFragment(version.Title ?? string.Empty, version.Lesson ?? string.Empty));
            }
            case PublicReviewRequirements.VocabularyPart:
            {
                var row = (await VocabularyRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonVocabulary(row));
            }
            case PublicReviewRequirements.QuizPart:
            {
                var row = (await QuizRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonQuiz(row));
            }
            case PublicReviewRequirements.ListeningPart:
            {
                var row = (await ListeningRowsAsync(finding.StoryVersionId, ct)).FirstOrDefault(x => x.Id == finding.PartId)
                    ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return FindingFragments.Serialize(CanonListening(row, await OptionsAsync(row.Id, ct)));
            }
            default:
                throw new StoryPlatform.Application.Common.Exceptions.BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        }
    }

    // ---- Tìm đúng chỗ trong bản nháp và xác nhận nó chưa bị sửa ----

    public async Task<FragmentTarget> ResolveAsync(StoryVersion draft, ModerationReviewFinding finding, string originalJson, CancellationToken ct)
    {
        var original = FindingFragments.Canonical(finding.PartType, originalJson);
        switch (finding.PartType)
        {
            case PublicReviewRequirements.SceneTextPart:
            {
                var fragment = FindingFragments.Read<SceneTextFragment>(original).Text;
                // Đã chuẩn bị media (có StoryScene): sửa chữ tại chỗ sẽ làm lệch cảnh, bắt Creator sửa tay.
                if (await uow.Repository<StoryScene>().ExistsAsync(x => x.StoryVersionId == draft.Id && !x.IsDeleted, ct))
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var count = FindingFragments.CountExact(draft.Content ?? string.Empty, fragment, out var start);
                if (count == 0) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                if (count > 1) throw AiFixErrors.Conflict(AiFixErrors.QuoteNotFound); // đoạn lặp lại: không biết chỗ nào
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, FragmentText = fragment, Start = start };
            }
            case PublicReviewRequirements.MetadataPart:
                if (FindingFragments.Serialize(new MetadataFragment(draft.Title ?? string.Empty, draft.Lesson ?? string.Empty)) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft };
            case PublicReviewRequirements.VocabularyPart:
            {
                var index = (await VocabularyRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await VocabularyRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count || FindingFragments.Serialize(CanonVocabulary(rows[index])) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Vocabulary = rows[index] };
            }
            case PublicReviewRequirements.QuizPart:
            {
                var index = (await QuizRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await QuizRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count || FindingFragments.Serialize(CanonQuiz(rows[index])) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Quiz = rows[index] };
            }
            case PublicReviewRequirements.ListeningPart:
            {
                var index = (await ListeningRowsAsync(finding.StoryVersionId, ct)).FindIndex(x => x.Id == finding.PartId);
                var rows = await ListeningRowsAsync(draft.Id, ct);
                if (index < 0 || index >= rows.Count) throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                var options = await OptionsAsync(rows[index].Id, ct);
                if (FindingFragments.Serialize(CanonListening(rows[index], options)) != original)
                    throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
                return new FragmentTarget { PartType = finding.PartType, Draft = draft, Listening = rows[index], Options = options };
            }
            default:
                throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        }
    }

    // ---- Luật phụ thuộc ngữ cảnh truyện ----

    /// <summary>
    /// Luật chữ của tương tác nghe (cùng <c>ListeningInteractionRules.ValidateText</c> mà luồng sửa tay dùng) và từ vựng còn nằm trong truyện.
    /// Ném <see cref="FragmentInvalidException"/> khi vi phạm.
    /// </summary>
    public void CheckInContext(Story story, FragmentTarget target, string normalizedJson, IReadOnlyList<string> blockedTerms)
    {
        var content = target.Draft.Content ?? string.Empty;
        if (target.PartType == PublicReviewRequirements.VocabularyPart)
        {
            var term = FindingFragments.Read<VocabularyFragment>(normalizedJson).Term;
            if (!content.Contains(term, StringComparison.OrdinalIgnoreCase)) throw new FragmentInvalidException("Từ vựng phải còn xuất hiện trong nội dung truyện.");
        }
        if (target.PartType != PublicReviewRequirements.ListeningPart || target.Listening is null) return;

        var fragment = FindingFragments.Read<ListeningFragment>(normalizedJson);
        var blocks = new StoryBlockParser().Parse(content);
        var draft = ListeningInteractionMapper.ToDraft(target.Listening, target.Options.OrderBy(x => x.SortOrder).ToArray(), blocks);
        draft = draft with
        {
            Prompt = fragment.Prompt ?? draft.Prompt, Hint = fragment.Hint ?? draft.Hint, Explanation = fragment.Explanation ?? draft.Explanation,
            TargetLabel = fragment.TargetLabel ?? draft.TargetLabel, MatchFeedback = fragment.MatchFeedback ?? draft.MatchFeedback,
            NoMatchFeedback = fragment.NoMatchFeedback ?? draft.NoMatchFeedback, WaitFeedback = fragment.WaitFeedback ?? draft.WaitFeedback,
            Options = draft.Options.Select((option, i) => option with
            {
                Text = fragment.Options[i].Text, Feedback = fragment.Options[i].Feedback ?? option.Feedback,
                Counterpoint = fragment.Options[i].Counterpoint ?? option.Counterpoint
            }).ToArray()
        };
        var context = new ListeningRuleContext
        {
            Type = draft.Type, Count = 1, AgeBand = ListeningInteractionGenerator.ToAgeBand(story.AgeBand), TargetAge = draft.TargetAge ?? 0,
            Content = content, Blocks = blocks, GroundingSource = $"{content} {target.Draft.Lesson}",
            IsSafe = text => LearningSafetyText.IsAllowed(text, blockedTerms), GradingWords = ListeningInteractionRules.DefaultGradingWords
        };
        var errors = ListeningInteractionRules.ValidateText(draft, 0, context);
        if (errors.Count > 0) throw new FragmentInvalidException("Nội dung tương tác nghe chưa đúng quy tắc: " + string.Join(", ", errors.Select(x => x.Code).Distinct()) + ".");
    }

    // ---- Dạng chuẩn của từng dòng DB (dùng cho cả gốc lẫn bản nháp nên so sánh được bằng chuỗi) ----

    private static VocabularyFragment CanonVocabulary(StoryVocabulary v) =>
        new(v.Term ?? string.Empty, FindingFragments.Clean(v.Definition), FindingFragments.Opt(v.Example));

    private static QuizFragment CanonQuiz(QuizItem q) =>
        new(q.Type.ToString(), FindingFragments.Clean(q.Question), ParseChoices(q.Choices), FindingFragments.Clean(q.CorrectAnswer),
            FindingFragments.Opt(q.Hint), FindingFragments.Opt(q.Explanation));

    private static ListeningFragment CanonListening(ListeningInteraction i, IEnumerable<ListeningInteractionOption> options) =>
        new(FindingFragments.Opt(i.Prompt), FindingFragments.Opt(i.Hint), FindingFragments.Opt(i.Explanation), FindingFragments.Opt(i.TargetLabel),
            FindingFragments.Opt(i.MatchFeedback), FindingFragments.Opt(i.NoMatchFeedback), FindingFragments.Opt(i.WaitFeedback),
            options.OrderBy(o => o.SortOrder).ThenBy(o => o.Id)
                .Select(o => new ListeningOptionFragment(o.SortOrder, FindingFragments.Clean(o.Text), FindingFragments.Opt(o.Feedback), FindingFragments.Opt(o.Counterpoint))).ToList());

    private static List<string>? ParseChoices(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<string>>(json, FindingFragments.Json); }
        catch (JsonException) { return null; }
    }

    // ---- Truy vấn: thứ tự theo Id; bản nháp là bản sao nên cùng thứ tự với phiên bản gốc ----

    private async Task<List<StoryVocabulary>> VocabularyRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<QuizItem>> QuizRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<ListeningInteraction>> ListeningRowsAsync(int versionId, CancellationToken ct) =>
        (await uow.Repository<ListeningInteraction>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.Id).ToList();

    private async Task<List<ListeningInteractionOption>> OptionsAsync(int interactionId, CancellationToken ct) =>
        (await uow.Repository<ListeningInteractionOption>().FindAsync(x => x.ListeningInteractionId == interactionId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();
}
```

(`ai` chưa dùng ở Task 4; dùng ở Task 5 cho `ListeningInteractionGenerator.RetireMediaAsync`. Nếu trình biên dịch cảnh báo tham số chưa dùng thì chấp nhận — hoặc thêm tham số ở Task 5; chọn cách thứ nhất để giữ chữ ký ổn định. `ListeningInteractionRules.ValidateText` trả `IReadOnlyList<ListeningValidationError>`; nếu đối tượng lỗi không có `.Code` thì dùng đúng tên thuộc tính ở `ListeningInteractionRules.cs`. `ListeningInteractionDraft.Options` là `IReadOnlyList<ListeningOptionDraft>` nên gán mảng được.)

- [ ] **Step 6: Harness — thêm list `Suggestions`**

`tests/StoryPlatform.UnitTests/Features/Moderation/PublicStoryReviewHarness.cs`: thêm field cạnh `Findings` và một dòng `Back` trong constructor:

```csharp
public readonly List<ModerationFindingSuggestion> Suggestions = new();
// trong constructor, cạnh Back(Findings):
Back(Suggestions);
```

- [ ] **Step 7: Service — test (đỏ trước)**

Thêm vào `ModerationFindingSuggestionServiceTests.cs` (thêm `using Moq; using StoryPlatform.Application.Abstractions.AI; using StoryPlatform.Application.Common.Exceptions; using StoryPlatform.Application.Features.CreatorAssistance; using StoryPlatform.Contracts.AI.Requests; using StoryPlatform.Contracts.AI.Responses; using StoryPlatform.Domain.Entities; using StoryPlatform.Domain.Enums;`). Lớp nền dùng chung cho cả Task 4 và Task 5:

```csharp
public abstract class SuggestionHarnessBase
{
    protected const int Creator = PublicStoryReviewHarness.CreatorId, Moderator = PublicStoryReviewHarness.ModeratorId;
    protected const int StoryId = PublicStoryReviewHarness.StoryId, SourceVersionId = PublicStoryReviewHarness.VersionId;
    protected const int DraftId = 51, SceneId = 701, FindingId = 900, ItemId = 110;
    protected const string SceneText = "Trời đổ cơn mưa rào. Minh chạy một mình dưới mưa lớn.\n\nBà nấu cháo ở nhà.";
    protected readonly PublicStoryReviewHarness H = new();
    protected readonly Mock<IAIStoryGenerationClient> Ai = new();
    protected readonly ModerationFindingSuggestionService Sut;

    protected SuggestionHarnessBase()
    {
        H.Items.Clear();
        var source = H.Versions[0];
        source.Content = SceneText;
        source.IsCurrent = false;
        H.Versions.Add(new StoryVersion
        {
            Id = DraftId, StoryId = StoryId, VersionNo = source.VersionNo + 1, IsCurrent = true, BaseVersionId = SourceVersionId,
            Title = source.Title, Content = SceneText, Lesson = source.Lesson
        });
        H.Scenes.Add(new StoryScene { Id = SceneId, StoryVersionId = SourceVersionId, SceneIndex = 0, SceneText = SceneText });
        H.Items.Add(new ModerationItem
        {
            Id = ItemId, StoryId = StoryId, StoryVersionId = SourceVersionId, ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.ChangesRequested, DecidedAt = DateTime.UtcNow.AddHours(-1)
        });
        AddFinding(FindingId, "scene_text", SceneId, "Minh chạy một mình dưới mưa");
        Ai.Setup(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Rewrite("{\"text\":\"Minh đi cùng bà dưới chiếc ô to\"}"));
        Ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = true, SafetyScore = 98 });
        Sut = new ModerationFindingSuggestionService(H.UnitOfWork.Object, Ai.Object);
    }

    protected ModerationReviewFinding AddFinding(int id, string partType, int? partId, string? quote = null, FindingSeverity severity = FindingSeverity.Minor)
    {
        var finding = new ModerationReviewFinding
        {
            Id = id, ModerationItemId = ItemId, StoryId = StoryId, StoryVersionId = SourceVersionId, PartType = partType, PartId = partId,
            SceneIndex = partType == "scene_text" ? 0 : null, Quote = quote, Note = "Tránh cảnh trẻ chạy dưới mưa một mình",
            Severity = severity, CreatedByUserId = Moderator
        };
        H.Findings.Add(finding);
        return finding;
    }

    protected static RewriteFragmentResponse Rewrite(string replacementJson, string explanation = "Cho bé đi cùng bà để an toàn hơn.") => new()
    {
        RequestId = "r", Replacement = JsonDocument.Parse(replacementJson).RootElement.Clone(), Explanation = explanation
    };

    protected void AiReturns(string replacementJson) =>
        Ai.Setup(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(Rewrite(replacementJson));
}

public sealed class ModerationFindingSuggestionCreateTests : SuggestionHarnessBase
{
    [Fact]
    public async Task Create_SceneTextWithQuote_RewritesOnlyTheQuoteAndSavesReadySuggestion()
    {
        var dto = await Sut.CreateAsync(Creator, StoryId, FindingId);

        Assert.Equal(FindingSuggestionStatus.Ready, dto.Status);
        Assert.Equal("Minh chạy một mình dưới mưa", dto.Original.GetProperty("text").GetString());
        Assert.Equal("Minh đi cùng bà dưới chiếc ô to", dto.Suggested!.Value.GetProperty("text").GetString());
        Assert.Equal("Cho bé đi cùng bà để an toàn hơn.", dto.Explanation);
        var row = Assert.Single(H.Suggestions);
        Assert.Equal(FindingId, row.FindingId);
        Assert.Equal(Creator, row.RequestedByUserId);
        Assert.Equal("scene_text", row.PartType);
        Ai.Verify(x => x.RewriteFragmentAsync(It.Is<RewriteFragmentRequest>(r =>
            r.PartType == "scene_text" && r.Instruction == "Tránh cảnh trẻ chạy dưới mưa một mình" && r.Severity == "Minor" &&
            r.Context.Before.Contains("Trời đổ cơn mưa rào.") && r.Context.After.Contains("Bà nấu cháo") && r.ExecutionBudgetSeconds == 60),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_SceneTextWithoutQuote_UsesTheWholeSceneText()
    {
        H.Findings.Single(x => x.Id == FindingId).Quote = null;
        AiReturns("{\"text\":\"Bé ở nhà cùng bà.\"}");

        var dto = await Sut.CreateAsync(Creator, StoryId, FindingId);

        Assert.Equal(SceneText, dto.Original.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Create_NeverModifiesTheDraftOrTheSourceVersion()
    {
        await Sut.CreateAsync(Creator, StoryId, FindingId);

        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == DraftId).Content);
        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == SourceVersionId).Content);
    }

    [Theory]
    [InlineData("scene_image")]
    [InlineData("scene_audio")]
    [InlineData("cover")]
    public async Task Create_UnsupportedPart_Throws400_AI_FIX_PART_NOT_SUPPORTED(string partType)
    {
        AddFinding(901, partType, null);

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.CreateAsync(Creator, StoryId, 901));

        Assert.Equal("AI_FIX_PART_NOT_SUPPORTED", ex.ErrorCode);
        Ai.Verify(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_FindingOfAnOlderRound_Throws_FINDING_NOT_EDITABLE()
    {
        H.Items.Add(new ModerationItem
        {
            Id = 111, StoryId = StoryId, StoryVersionId = DraftId, ItemType = ModerationItemType.PublicStoryReview,
            Status = ModerationItemStatus.ChangesRequested, DecidedAt = DateTime.UtcNow
        });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("FINDING_NOT_EDITABLE", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_FindingOfAnotherStory_Throws_NotFound()
    {
        H.Findings.Single(x => x.Id == FindingId).StoryId = 999;

        await Assert.ThrowsAsync<NotFoundException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));
    }

    [Fact]
    public async Task Create_ByAnotherCreator_IsRejected()
    {
        await Assert.ThrowsAnyAsync<AppException>(() => Sut.CreateAsync(PublicStoryReviewHarness.ModeratorId, StoryId, FindingId));
        Assert.Empty(H.Suggestions);
    }

    [Fact]
    public async Task Create_WhenDraftIsStillTheReviewedVersion_Throws_AI_FIX_REVISION_REQUIRED()
    {
        H.Versions.Single(x => x.Id == DraftId).IsCurrent = false;
        H.Versions.Single(x => x.Id == SourceVersionId).IsCurrent = true;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_REVISION_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_WhenDraftAlreadySubmitted_Throws_AI_FIX_REVISION_REQUIRED()
    {
        H.Versions.Single(x => x.Id == DraftId).Moderation.ReviewSubmittedAt = DateTime.UtcNow;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_REVISION_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_AfterThreeAttempts_Throws_AI_FIX_ATTEMPTS_EXHAUSTED_WithoutCallingAi()
    {
        for (var i = 0; i < 3; i++)
            H.Suggestions.Add(new ModerationFindingSuggestion { Id = 10 + i, FindingId = FindingId, RequestedByUserId = Creator, PartType = "scene_text", Status = FindingSuggestionStatus.Discarded });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_ATTEMPTS_EXHAUSTED", ex.ErrorCode);
        Ai.Verify(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_RespectsConfiguredMaxAttempts()
    {
        var one = new ModerationFindingSuggestionService(H.UnitOfWork.Object, Ai.Object, new AiFixOptions { MaxAttemptsPerFinding = 1 });
        await one.CreateAsync(Creator, StoryId, FindingId);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => one.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_ATTEMPTS_EXHAUSTED", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_QuoteMissingFromTheReviewedScene_Throws_AI_FIX_QUOTE_NOT_FOUND()
    {
        H.Findings.Single(x => x.Id == FindingId).Quote = "câu không có trong cảnh";

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_QUOTE_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_QuoteAppearingTwiceInTheDraft_Throws_AI_FIX_QUOTE_NOT_FOUND()
    {
        var draft = H.Versions.Single(x => x.Id == DraftId);
        draft.Content += "\n\nMinh chạy một mình dưới mưa lớn.";
        H.Findings.Single(x => x.Id == FindingId).Quote = "Minh chạy một mình dưới mưa lớn.";

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_QUOTE_NOT_FOUND", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_WhenCreatorAlreadyEditedTheSentence_Throws_AI_FIX_TARGET_CHANGED()
    {
        H.Versions.Single(x => x.Id == DraftId).Content = SceneText.Replace("Minh chạy một mình dưới mưa", "Minh đi cùng bà");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_TARGET_CHANGED", ex.ErrorCode);
        Ai.Verify(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_WhenDraftAlreadyHasScenes_Throws_AI_FIX_TARGET_CHANGED()
    {
        H.Scenes.Add(new StoryScene { Id = 702, StoryVersionId = DraftId, SceneIndex = 0, SceneText = SceneText });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_TARGET_CHANGED", ex.ErrorCode);
    }

    [Theory]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(TimeoutException))]
    [InlineData(typeof(NotSupportedException))]
    public async Task Create_WhenAiIsUnavailable_Throws503_AndDoesNotConsumeAnAttempt(Type failure)
    {
        Ai.Setup(x => x.RewriteFragmentAsync(It.IsAny<RewriteFragmentRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync((Exception)Activator.CreateInstance(failure)!);

        var ex = await Assert.ThrowsAsync<AssistanceException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal(503, ex.StatusCode);
        Assert.Equal("AI_FIX_UNAVAILABLE", ex.Message);
        Assert.Empty(H.Suggestions);
    }

    [Theory]
    [InlineData("{\"text\":\"   \"}")]                                          // rỗng
    [InlineData("{\"text\":\"Minh chạy một mình dưới mưa\"}")]                  // không đổi gì
    [InlineData("{\"other\":\"x\"}")]                                           // sai khuôn
    public async Task Create_WhenAiReturnsAnUnusableShape_Throws_AI_OUTPUT_INVALID_AndDoesNotConsumeAnAttempt(string replacement)
    {
        AiReturns(replacement);

        var ex = await Assert.ThrowsAsync<AssistanceException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal(502, ex.StatusCode);
        Assert.Equal("AI_OUTPUT_INVALID", ex.Message);
        Assert.Empty(H.Suggestions);
    }

    [Theory]
    [InlineData(false, 99)]   // AI chặn
    [InlineData(true, 50)]    // dưới ngưỡng điểm an toàn (mặc định 90)
    public async Task Create_WhenSafetyFails_SavesSafetyRejectedRowWithoutContent_AndThrows_AI_FIX_SAFETY_REJECTED(bool allowed, double score)
    {
        Ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = allowed, SafetyScore = score });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_SAFETY_REJECTED", ex.ErrorCode);
        var row = Assert.Single(H.Suggestions);
        Assert.Equal(FindingSuggestionStatus.SafetyRejected, row.Status);
        Assert.Null(row.SuggestedJson);
        Assert.Null(row.Explanation);
    }

    [Fact]
    public async Task Create_WhenSafetyCheckItselfIsUnavailable_Throws503_AndDoesNotConsumeAnAttempt()
    {
        Ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException());

        var ex = await Assert.ThrowsAsync<AssistanceException>(() => Sut.CreateAsync(Creator, StoryId, FindingId));

        Assert.Equal("AI_FIX_UNAVAILABLE", ex.Message);
        Assert.Empty(H.Suggestions);
    }

    [Fact]
    public async Task Create_SafetySeverity_PassesSafetyReasonsToAi()
    {
        var finding = AddFinding(902, "scene_text", SceneId, "Minh chạy một mình dưới mưa", FindingSeverity.Safety);
        finding.SafetyReasonsJson = "[\"dangerous_behavior\"]";

        await Sut.CreateAsync(Creator, StoryId, 902);

        Ai.Verify(x => x.RewriteFragmentAsync(It.Is<RewriteFragmentRequest>(r =>
            r.Severity == "Safety" && r.SafetyReasons.SequenceEqual(new[] { "dangerous_behavior" })), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_Metadata_AsksAiForTitleAndLesson()
    {
        H.Versions.Single(x => x.Id == SourceVersionId).Title = "Cơn mưa";
        H.Versions.Single(x => x.Id == DraftId).Title = "Cơn mưa";
        AddFinding(903, "metadata", null);
        AiReturns("{\"title\":\"Ngày mưa ấm\",\"lesson\":\"Biết ơn\"}");

        var dto = await Sut.CreateAsync(Creator, StoryId, 903);

        Assert.Equal("Cơn mưa", dto.Original.GetProperty("title").GetString());
        Assert.Equal("Ngày mưa ấm", dto.Suggested!.Value.GetProperty("title").GetString());
    }

    [Fact]
    public async Task List_ReturnsAttemptCountsAndNeverExposesSuggestedForSafetyRejected()
    {
        H.Suggestions.Add(new ModerationFindingSuggestion
        {
            Id = 1, FindingId = FindingId, RequestedByUserId = Creator, PartType = "scene_text", OriginalJson = "{\"text\":\"a\"}",
            SuggestedJson = "{\"text\":\"không được lộ\"}", Status = FindingSuggestionStatus.SafetyRejected, CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        });
        H.Suggestions.Add(new ModerationFindingSuggestion
        {
            Id = 2, FindingId = FindingId, RequestedByUserId = Creator, PartType = "scene_text", OriginalJson = "{\"text\":\"a\"}",
            SuggestedJson = "{\"text\":\"b\"}", Explanation = "ok", Status = FindingSuggestionStatus.Ready, CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        });

        var list = await Sut.ListAsync(Creator, StoryId, FindingId);

        Assert.Equal(2, list.AttemptsUsed);
        Assert.Equal(3, list.AttemptsMax);
        Assert.Equal([1, 2], list.Items.Select(x => x.Id).ToArray());
        Assert.Null(list.Items[0].Suggested);
        Assert.Equal("b", list.Items[1].Suggested!.Value.GetProperty("text").GetString());
    }

    [Fact]
    public async Task List_ForAnotherStoryFinding_Throws_NotFound()
    {
        H.Findings.Single(x => x.Id == FindingId).StoryId = 999;

        await Assert.ThrowsAsync<NotFoundException>(() => Sut.ListAsync(Creator, StoryId, FindingId));
    }
}
```

Chạy (đỏ — chưa có service): `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingSuggestionCreateTests" --artifacts-path <artifacts>`.

- [ ] **Step 8: `ModerationFindingSuggestionService` (Create + List)**

Tạo `src/Core/StoryPlatform.Application/Features/Moderation/Services/ModerationFindingSuggestionService.cs`. `AuthorizeCreator` và `Locked` là bản sao nhỏ của hai hàm **private** cùng tên trong `CreatorPublicationService` (không refactor file đó — ngoài phạm vi):

```csharp
using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Services;
using StoryPlatform.Application.Features.CreatorAssistance;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>
/// AI gợi ý sửa từng mục lỗi. Tạo gợi ý chỉ lưu một dòng; chỉ Apply (Creator bấm) mới ghi vào bản nháp.
/// Lượt chỉ được tính khi đã lưu dòng, và việc đếm + lưu nằm trong cùng transaction khóa theo truyện.
/// </summary>
public sealed class ModerationFindingSuggestionService(IUnitOfWork uow, IAIStoryGenerationClient ai, AiFixOptions? options = null,
    CreatorAuthoringOptions? authoring = null, TimeProvider? clock = null) : IModerationFindingSuggestionService
{
    private const int MaxExplanationLength = 500;
    private readonly AiFixOptions _options = options ?? new();
    private readonly CreatorAuthoringOptions _authoring = authoring ?? new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly FindingFragmentApplier _applier = new(uow, ai);

    public async Task<FindingSuggestionDto> CreateAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        var story = await AuthorizeCreator(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
        var finding = await LoadFindingAsync(storyId, findingId, ct);
        await EnsureInLatestRoundAsync(storyId, finding, ct);
        if (!FindingFragments.IsSupported(finding.PartType))
            throw new BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        if (await CountAttemptsAsync(finding.Id, ct) >= _options.EffectiveMaxAttemptsPerFinding)
            throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);

        var draft = await RequireDraftAsync(storyId, finding, ct);
        var originalJson = await _applier.ReadOriginalAsync(finding, ct);
        var target = await _applier.ResolveAsync(draft, finding, originalJson, ct);
        var rules = await RulesAsync(draft.Id, ct);
        var blocked = await LearningSafetyText.BlockedTermsAsync(uow, story, ct);

        var response = await RewriteAsync(story, draft, finding, originalJson, target, ct);
        string suggestedJson;
        try
        {
            suggestedJson = FindingFragments.Normalize(finding.PartType, originalJson, response.Replacement.GetRawText(), rules);
            _applier.CheckInContext(story, target, suggestedJson, blocked);
        }
        catch (Exception ex) when (ex is FragmentInvalidException or InvalidOperationException)
        {
            // AI trả sai khuôn: lỗi phía AI, không lưu dòng nên không mất lượt.
            throw new AssistanceException("AI_OUTPUT_INVALID", 502);
        }

        var safe = await IsSafeAsync(story, draft, finding.PartType, suggestedJson, blocked, ct);
        var explanation = Truncate(response.Explanation);
        return await SaveAsync(userId, storyId, finding, originalJson,
            safe ? suggestedJson : null, safe ? explanation : null,
            safe ? FindingSuggestionStatus.Ready : FindingSuggestionStatus.SafetyRejected, ct);
    }

    public async Task<FindingSuggestionListDto> ListAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        await AuthorizeCreator(userId, storyId, ct);
        var finding = await LoadFindingAsync(storyId, findingId, ct);
        var rows = await RowsAsync(finding.Id, ct);
        return new()
        {
            Items = rows.Select(ToDto).ToList(),
            AttemptsUsed = rows.Count,
            AttemptsMax = _options.EffectiveMaxAttemptsPerFinding
        };
    }

    // ---- AI ----

    private async Task<RewriteFragmentResponse> RewriteAsync(Story story, StoryVersion draft, ModerationReviewFinding finding,
        string originalJson, FragmentTarget target, CancellationToken ct)
    {
        var budget = _options.EffectiveExecutionBudgetSeconds;
        var (before, after) = target.PartType == PublicReviewRequirements.SceneTextPart
            ? FindingFragments.Surround(draft.Content ?? string.Empty, target.Start, target.FragmentText.Length)
            : (string.Empty, string.Empty);
        using var original = JsonDocument.Parse(originalJson);
        var request = new RewriteFragmentRequest
        {
            RequestId = $"ai-fix-{finding.Id}-{Guid.NewGuid():N}",
            ExecutionBudgetSeconds = budget,
            PartType = finding.PartType,
            Original = original.RootElement.Clone(),
            Quote = finding.Quote,
            Instruction = finding.Note,
            Severity = finding.Severity.ToString(),
            SafetyReasons = ModerationFindingService.ReadSafetyReasons(finding.SafetyReasonsJson),
            Context = new()
            {
                Title = draft.Title ?? string.Empty,
                Outline = string.Join("\n", new[] { draft.OutlineOpening, draft.OutlineDevelopment, draft.OutlineEnding }.Where(x => !string.IsNullOrWhiteSpace(x))),
                Before = before, After = after
            },
            AgeBand = story.AgeBand, ReadingLevel = story.ReadingLevel?.ToString() ?? string.Empty,
            VocabularyLevel = story.VocabularyLevel ?? string.Empty, Language = story.Language
        };
        // Chờ lâu hơn ngân sách của AI một chút để AI tự báo hết giờ trước; quá nữa thì ta tự cắt.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(budget + 15));
        try { return await ai.RewriteFragmentAsync(request, linked.Token); }
        catch (Exception ex) when (IsAiFailure(ex, ct)) { throw new AssistanceException(AiFixErrors.Unavailable, 503); }
    }

    /// <summary>Kiểm tra an toàn riêng phần được viết lại: từ bị chặn của hệ thống rồi AI chấm điểm. AI không phản hồi → 503 (không mất lượt).</summary>
    private async Task<bool> IsSafeAsync(Story story, StoryVersion draft, string partType, string json, IReadOnlyList<string> blocked, CancellationToken ct)
    {
        var text = FindingFragments.TextOf(json);
        if (!LearningSafetyText.IsAllowed(text, blocked)) return false;
        var title = partType == PublicReviewRequirements.MetadataPart ? FindingFragments.Read<MetadataFragment>(json).Title : draft.Title ?? story.Title ?? "Truyện";
        var lesson = partType == PublicReviewRequirements.MetadataPart ? FindingFragments.Read<MetadataFragment>(json).Lesson : draft.Lesson ?? string.Empty;
        try
        {
            var safety = await ai.EvaluateContentSafetyAsync(new EvaluateContentSafetyRequest
            {
                RequestId = $"ai-fix-safety-{story.Id}-{Guid.NewGuid():N}",
                AgeBand = story.AgeBand,
                Language = story.Language,
                BlockedTopics = blocked,
                RestrictedTopics = [],
                Story = new StoryContentDto { Title = title, Lesson = lesson, StorySections = [new StorySectionDto(1, string.Empty, text)] }
            }, ct);
            var score = (decimal)(safety.SafetyScore ?? (safety.IsAllowed ? 100d : 0d));
            return safety.IsAllowed && score >= _authoring.GenerationSafetyScoreThreshold;
        }
        catch (Exception ex) when (IsAiFailure(ex, ct)) { throw new AssistanceException(AiFixErrors.Unavailable, 503); }
    }

    private static bool IsAiFailure(Exception ex, CancellationToken caller) =>
        ex is AIServiceRequestException or HttpRequestException or TimeoutException or NotSupportedException or JsonException
        || ex is OperationCanceledException && !caller.IsCancellationRequested;

    // ---- Lưu ----

    private async Task<FindingSuggestionDto> SaveAsync(int userId, int storyId, ModerationReviewFinding finding, string originalJson,
        string? suggestedJson, string? explanation, FindingSuggestionStatus status, CancellationToken ct)
    {
        var max = _options.EffectiveMaxAttemptsPerFinding;
        // Đếm lại trong khóa: hai lượt chạy song song không vượt quá số lượt tối đa (lượt thua bị bỏ, không lưu).
        var saved = await Locked<ModerationFindingSuggestion?>(storyId, async () =>
        {
            if (await CountAttemptsAsync(finding.Id, ct) >= max) return null;
            var row = new ModerationFindingSuggestion
            {
                FindingId = finding.Id, RequestedByUserId = userId, PartType = finding.PartType, PartId = finding.PartId,
                OriginalJson = originalJson, SuggestedJson = suggestedJson, Explanation = explanation, Status = status,
                CreatedAt = _clock.GetUtcNow().UtcDateTime
            };
            await uow.Repository<ModerationFindingSuggestion>().AddAsync(row, ct);
            return row;
        }, ct);
        if (saved is null) throw AiFixErrors.Conflict(AiFixErrors.AttemptsExhausted);
        // Lượt bị chặn vì an toàn vẫn được lưu (và tính lượt) nhưng nội dung không bao giờ trả về.
        if (status == FindingSuggestionStatus.SafetyRejected) throw AiFixErrors.Conflict(AiFixErrors.SafetyRejected);
        return ToDto(saved);
    }

    // ---- Điều kiện ----

    /// <summary>Bản nháp = bản hiện hành, khác phiên bản Moderator đã xem, chưa gửi duyệt.</summary>
    private async Task<StoryVersion> RequireDraftAsync(int storyId, ModerationReviewFinding finding, CancellationToken ct)
    {
        var draft = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (draft is null || draft.Id == finding.StoryVersionId
            || draft.Moderation.ReviewStatus != VersionReviewStatus.None || draft.Moderation.ReviewSubmittedAt != null
            || await uow.Repository<ModerationItem>().ExistsAsync(x => x.ItemType == ModerationItemType.PublicStoryReview
                && x.StoryVersionId == draft.Id && !x.IsDeleted, ct))
            throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        return draft;
    }

    private async Task<ModerationReviewFinding> LoadFindingAsync(int storyId, int findingId, CancellationToken ct) =>
        await uow.Repository<ModerationReviewFinding>().FirstOrDefaultAsync(
            x => x.Id == findingId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("Finding", findingId);

    private async Task EnsureInLatestRoundAsync(int storyId, ModerationReviewFinding finding, CancellationToken ct)
    {
        var latest = await new ModerationFindingService(uow).ListLatestRoundAsync(storyId, ct);
        if (latest.All(x => x.Id != finding.Id))
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
    }

    private async Task<int> CountAttemptsAsync(int findingId, CancellationToken ct) => (await RowsAsync(findingId, ct)).Count;

    private async Task<List<ModerationFindingSuggestion>> RowsAsync(int findingId, CancellationToken ct) =>
        (await uow.Repository<ModerationFindingSuggestion>().FindAsync(x => x.FindingId == findingId && !x.IsDeleted, cancellationToken: ct))
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();

    private async Task<FragmentRules> RulesAsync(int draftId, CancellationToken ct) =>
        new((await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == draftId && !x.IsDeleted, cancellationToken: ct))
            .Select(x => x.Term).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    // Bản sao của hai hàm private cùng tên trong CreatorPublicationService (không refactor file đó).
    private async Task<Story> AuthorizeCreator(int userId, int storyId, CancellationToken ct)
    {
        var user = await uow.Repository<UserAccount>().FirstOrDefaultAsync(x => x.Id == userId, cancellationToken: ct);
        if (user == null || user.IsDeleted || user.Role != UserRole.ContentCreator || user.Status != AccountStatus.Active || user.LockedUntil > DateTime.UtcNow)
            throw new ForbiddenException();
        // Tracked load: giữ AuthoringRevisionToken gốc làm giá trị concurrency khi Apply đổi token.
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (story == null || story.IsDeleted || story.WorkspaceRemovedAt != null || story.Scope != StoryScope.Creator || story.AuthorUserId != userId)
            throw new NotFoundException("Story", storyId);
        return story;
    }

    private async Task<T> Locked<T>(int storyId, Func<Task<T>> action, CancellationToken ct)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var result = await action();
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return result;
        }
        catch { await uow.RollbackTransactionAsync(CancellationToken.None); throw; }
    }

    private static string? Truncate(string? value)
    {
        var text = FindingFragments.Opt(value);
        return text is null || text.Length <= MaxExplanationLength ? text : text[..MaxExplanationLength];
    }

    private static FindingSuggestionDto ToDto(ModerationFindingSuggestion row) => new()
    {
        Id = row.Id, FindingId = row.FindingId, PartType = row.PartType, PartId = row.PartId, Status = row.Status,
        Original = ParseJson(row.OriginalJson),
        // Gợi ý bị chặn vì an toàn không bao giờ lộ nội dung, kể cả khi dữ liệu cũ còn lưu.
        Suggested = row.Status == FindingSuggestionStatus.SafetyRejected || row.SuggestedJson is null ? null : ParseJson(row.SuggestedJson),
        Explanation = row.Explanation, CreatedAt = row.CreatedAt, AppliedAt = row.AppliedAt
    };

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
```

Chạy lại test Step 7 → xanh. Sai khác thường gặp: (a) nếu `PublicStoryReviewHarness` mặc định dùng `StoryVersion` có `Moderation` đã `Approved`/đã nộp (constructor `CreatorPublicationServiceTests` còn gán lại), bản nháp trong `SuggestionHarnessBase` là object mới nên `Moderation` mặc định là `None`; (b) nếu harness không gán `CreatedAt`/`Id` khi `AddAsync`, các test `List_*` đã gán tay; test Create chỉ cần `Single`; (c) nếu `Repository<T>().ExistsAsync(predicate, ct)` của harness không hỗ trợ, đọc `Back<T>` để biết các hàm đã hỗ trợ và dùng `FindAsync(...).Any()` thay thế trong `RequireDraftAsync`/`ResolveAsync`.

- [ ] **Step 9: DI**

Application `DependencyInjection.cs`, cạnh `services.AddScoped<ICreatorPublicationService, CreatorPublicationService>();` (≈ dòng 151):

```csharp
services.AddScoped<IModerationFindingSuggestionService, ModerationFindingSuggestionService>();
```

(`AiFixOptions`, `CreatorAuthoringOptions`, `IAIStoryGenerationClient`, `TimeProvider` đã có đăng ký; các tham số optional còn lại DI tự điền mặc định.)

- [ ] **Step 10: Build + test**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingSuggestion|FullyQualifiedName~FindingFragments|FullyQualifiedName~UserFacingMessages|FullyQualifiedName~AiFixOptions" --artifacts-path <artifacts>
```

Kỳ vọng: 0 lỗi build; các test trên xanh.

---

## Task 5: Core — Áp dụng và Bỏ gợi ý (ghi vào bản nháp)

**Việc này làm gì (nói dễ hiểu):** Khi Creator xem gợi ý và bấm **Áp dụng** (có thể sau khi tự chỉnh lại chữ), hệ thống mới thật sự ghi nội dung vào **bản nháp**: đúng đoạn chữ, từ vựng, câu đố, tương tác nghe hoặc tiêu đề/bài học đã bị đánh dấu. Trước khi ghi, hệ thống kiểm lại một lần nữa: bản nháp có còn là bản chưa gửi duyệt không, phần đó có bị ai sửa trong lúc chờ không, nội dung (kể cả phần Creator tự chỉnh) có đúng khuôn và an toàn không. Bấm **Bỏ** thì chỉ đánh dấu gợi ý là đã bỏ. Việc áp dụng không gửi duyệt gì cả: Creator vẫn phải tự gửi duyệt lại và Moderator vẫn duyệt như thường.

**Cần thêm / còn thiếu:**
- Đã có: `ContentShift.RebindInPlaceAsync` (dời câu trích của học liệu khi sửa chữ tại chỗ), `ReadabilityCalculator.Calculate`, `ListeningInteractionGenerator.RetireMediaAsync`, `CreatorPublicationGuard.EnsureWritableAsync`, `Locked`.
- Cần thêm: `ApplyAsync` và `DiscardAsync` trong service + interface; `FindingFragmentApplier.ApplyAsync` (ghi từng loại phần); kiểm lại an toàn khi Creator chỉnh tay; test đủ nhánh.
- Còn thiếu / ngoài phạm vi: không tự đánh dấu mục lỗi là "Đã sửa" ở backend (Creator vẫn phản hồi qua `PUT .../response`; giao diện gợi ý chọn sẵn "Đã sửa" ở Task 7); không có audit log riêng (dòng gợi ý đã lưu `AppliedVersionId`, `AppliedAt`, `RequestedByUserId`); không mở rộng sang ảnh/âm thanh/bìa.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragmentApplier.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/ModerationFindingSuggestionService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IModerationFindingSuggestionService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingSuggestionServiceTests.cs`

**Interfaces:**
- Consumes: `FragmentTarget`, `FindingFragments`, `ContentShift` (namespace `StoryPlatform.Application.Features.StoryReview.Services`, `internal` cùng assembly), `ReadabilityCalculator`, `ListeningInteractionGenerator`.
- Produces: `IModerationFindingSuggestionService.ApplyAsync(int userId, int storyId, int suggestionId, ApplyFindingSuggestionRequest? request, CancellationToken) → FindingSuggestionDto`; `DiscardAsync(int userId, int storyId, int suggestionId, CancellationToken) → FindingSuggestionDto`; `FindingFragmentApplier.ApplyAsync(FragmentTarget target, Story story, string normalizedJson, int userId, CancellationToken)`.

- [ ] **Step 1: Test (đỏ trước)**

Thêm vào `ModerationFindingSuggestionServiceTests.cs`:

```csharp
public sealed class ModerationFindingSuggestionApplyTests : SuggestionHarnessBase
{
    private ModerationFindingSuggestion ReadySuggestion(string partType = "scene_text", int findingId = FindingId, string? original = null, string? suggested = null)
    {
        var row = new ModerationFindingSuggestion
        {
            Id = 40, FindingId = findingId, RequestedByUserId = Creator, PartType = partType, PartId = H.Findings.Single(x => x.Id == findingId).PartId,
            OriginalJson = original ?? "{\"text\":\"Minh chạy một mình dưới mưa\"}",
            SuggestedJson = suggested ?? "{\"text\":\"Minh đi cùng bà dưới chiếc ô to\"}", Explanation = "ok",
            Status = FindingSuggestionStatus.Ready, CreatedAt = DateTime.UtcNow
        };
        H.Suggestions.Add(row);
        return row;
    }

    [Fact]
    public async Task Apply_SceneText_SplicesTheDraftContentAndMarksApplied()
    {
        var row = ReadySuggestion();

        var dto = await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        var draft = H.Versions.Single(x => x.Id == DraftId);
        Assert.Equal("Trời đổ cơn mưa rào. Minh đi cùng bà dưới chiếc ô to lớn.\n\nBà nấu cháo ở nhà.", draft.Content);
        Assert.Equal(FindingSuggestionStatus.Applied, dto.Status);
        Assert.Equal(FindingSuggestionStatus.Applied, row.Status);
        Assert.Equal(DraftId, row.AppliedVersionId);
        Assert.NotNull(row.AppliedAt);
        Assert.Equal(Creator, draft.EditorUserId);
        Assert.Equal(VersionEditType.AiRefined, draft.EditType);
    }

    [Fact]
    public async Task Apply_SceneText_DoesNotTouchTheVersionTheModeratorReviewed()
    {
        var row = ReadySuggestion();

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == SourceVersionId).Content);
        Assert.Equal(SceneText, H.Scenes.Single(x => x.Id == SceneId).SceneText);
    }

    [Fact]
    public async Task Apply_SceneText_KeepsStoryHeaderContentInSyncAndRotatesAuthoringToken()
    {
        var story = H.Stories.Single(x => x.Id == StoryId);
        var tokenBefore = story.AuthoringRevisionToken;
        var row = ReadySuggestion();

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Assert.Contains("Minh đi cùng bà dưới chiếc ô to", story.Content);
        Assert.NotEqual(tokenBefore, story.AuthoringRevisionToken);
    }

    [Fact]
    public async Task Apply_EditedJson_WinsOverSuggestionAndIsRevalidated()
    {
        var row = ReadySuggestion();
        var edited = JsonDocument.Parse("{\"text\":\"Minh ở nhà cùng bà\"}").RootElement.Clone();

        await Sut.ApplyAsync(Creator, StoryId, row.Id, new ApplyFindingSuggestionRequest { EditedJson = edited });

        Assert.Contains("Minh ở nhà cùng bà", H.Versions.Single(x => x.Id == DraftId).Content);
        Assert.Equal("Minh ở nhà cùng bà", JsonDocument.Parse(row.SuggestedJson!).RootElement.GetProperty("text").GetString());
    }

    [Theory]
    [InlineData("{\"text\":\"  \"}")]
    [InlineData("{\"text\":\"Minh chạy một mình dưới mưa\"}")]
    [InlineData("[1]")]
    public async Task Apply_InvalidEditedJson_Throws400_AndLeavesDraftUntouched(string edited)
    {
        var row = ReadySuggestion();
        var request = new ApplyFindingSuggestionRequest { EditedJson = JsonDocument.Parse(edited).RootElement.Clone() };

        await Assert.ThrowsAsync<BadRequestException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, request));

        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == DraftId).Content);
        Assert.Equal(FindingSuggestionStatus.Ready, row.Status);
    }

    [Fact]
    public async Task Apply_EditedJsonFailingSafety_Throws_CONTENT_SAFETY_SCORE_NOT_MET_AndLeavesDraftUntouched()
    {
        var row = ReadySuggestion();
        Ai.Setup(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EvaluateContentSafetyResponse { IsAllowed = false, SafetyScore = 10 });
        var request = new ApplyFindingSuggestionRequest { EditedJson = JsonDocument.Parse("{\"text\":\"Nội dung Creator tự viết\"}").RootElement.Clone() };

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, request));

        Assert.Equal("CONTENT_SAFETY_SCORE_NOT_MET", ex.Message);
        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == DraftId).Content);
    }

    [Fact]
    public async Task Apply_UneditedSuggestion_DoesNotCallTheSafetyCheckAgain()
    {
        var row = ReadySuggestion();

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Ai.Verify(x => x.EvaluateContentSafetyAsync(It.IsAny<EvaluateContentSafetyRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Apply_WhenCreatorEditedTheSentenceMeanwhile_Throws_AI_FIX_TARGET_CHANGED()
    {
        var row = ReadySuggestion();
        H.Versions.Single(x => x.Id == DraftId).Content = SceneText.Replace("Minh chạy một mình dưới mưa", "Minh đứng trước hiên");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));

        Assert.Equal("AI_FIX_TARGET_CHANGED", ex.ErrorCode);
        Assert.Equal(FindingSuggestionStatus.Ready, row.Status);
    }

    [Fact]
    public async Task Apply_WhenDraftNowHasScenes_Throws_AI_FIX_TARGET_CHANGED()
    {
        var row = ReadySuggestion();
        H.Scenes.Add(new StoryScene { Id = 702, StoryVersionId = DraftId, SceneIndex = 0, SceneText = SceneText });

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));

        Assert.Equal("AI_FIX_TARGET_CHANGED", ex.ErrorCode);
    }

    [Fact]
    public async Task Apply_WhenDraftWasSubmittedMeanwhile_Throws_AI_FIX_REVISION_REQUIRED()
    {
        var row = ReadySuggestion();
        H.Versions.Single(x => x.Id == DraftId).Moderation.ReviewSubmittedAt = DateTime.UtcNow;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));

        Assert.Equal("AI_FIX_REVISION_REQUIRED", ex.ErrorCode);
        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == DraftId).Content);
    }

    [Theory]
    [InlineData(FindingSuggestionStatus.Applied)]
    [InlineData(FindingSuggestionStatus.Discarded)]
    [InlineData(FindingSuggestionStatus.SafetyRejected)]
    public async Task Apply_WhenNotReady_Throws_FINDING_NOT_EDITABLE(FindingSuggestionStatus status)
    {
        var row = ReadySuggestion();
        row.Status = status;
        if (status == FindingSuggestionStatus.SafetyRejected) row.SuggestedJson = null;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));

        Assert.Equal("FINDING_NOT_EDITABLE", ex.ErrorCode);
    }

    [Fact]
    public async Task Apply_SuggestionOfAnotherStory_Throws_NotFound()
    {
        var row = ReadySuggestion();
        H.Findings.Single(x => x.Id == FindingId).StoryId = 999;

        await Assert.ThrowsAsync<NotFoundException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));
    }

    [Fact]
    public async Task Apply_Metadata_UpdatesDraftVersionAndStoryHeader()
    {
        H.Versions.Single(x => x.Id == SourceVersionId).Title = "Cơn mưa";
        var draft = H.Versions.Single(x => x.Id == DraftId);
        draft.Title = "Cơn mưa";
        draft.Lesson = "Biết ơn";
        H.Versions.Single(x => x.Id == SourceVersionId).Lesson = "Biết ơn";
        AddFinding(903, "metadata", null);
        var row = ReadySuggestion("metadata", 903, "{\"title\":\"Cơn mưa\",\"lesson\":\"Biết ơn\"}", "{\"title\":\"Ngày mưa ấm\",\"lesson\":\"Biết ơn bà\"}");

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Assert.Equal("Ngày mưa ấm", draft.Title);
        Assert.Equal("Biết ơn bà", draft.Lesson);
        Assert.Equal("Ngày mưa ấm", H.Stories.Single(x => x.Id == StoryId).Title);
        Assert.Equal("Biết ơn bà", H.Stories.Single(x => x.Id == StoryId).MoralLesson);
    }

    [Fact]
    public async Task Apply_Vocabulary_UpdatesTheDraftRowAtTheSameOrdinal()
    {
        H.Vocabulary.Add(new StoryVocabulary { Id = 301, StoryVersionId = SourceVersionId, Term = "mưa", Definition = "Nước rơi từ trời" });
        H.Vocabulary.Add(new StoryVocabulary { Id = 302, StoryVersionId = SourceVersionId, Term = "cháo", Definition = "Dụng cụ che mưa" });
        H.Vocabulary.Add(new StoryVocabulary { Id = 401, StoryVersionId = DraftId, Term = "mưa", Definition = "Nước rơi từ trời" });
        H.Vocabulary.Add(new StoryVocabulary { Id = 402, StoryVersionId = DraftId, Term = "cháo", Definition = "Dụng cụ che mưa" });
        AddFinding(904, "vocabulary", 302);
        var row = ReadySuggestion("vocabulary", 904, "{\"term\":\"cháo\",\"definition\":\"Dụng cụ che mưa\",\"example\":null}",
            "{\"term\":\"cháo\",\"definition\":\"Vật dùng để che mưa che nắng\",\"example\":null}");

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Assert.Equal("Vật dùng để che mưa che nắng", H.Vocabulary.Single(x => x.Id == 402).Definition);
        Assert.Equal("Dụng cụ che mưa", H.Vocabulary.Single(x => x.Id == 401).Definition);
        Assert.Equal("Dụng cụ che mưa", H.Vocabulary.Single(x => x.Id == 302).Definition);   // phiên bản gốc không đổi
    }

    [Fact]
    public async Task Apply_Vocabulary_WhenDraftRowWasEditedMeanwhile_Throws_AI_FIX_TARGET_CHANGED()
    {
        H.Vocabulary.Add(new StoryVocabulary { Id = 302, StoryVersionId = SourceVersionId, Term = "cháo", Definition = "Dụng cụ che mưa" });
        H.Vocabulary.Add(new StoryVocabulary { Id = 402, StoryVersionId = DraftId, Term = "cháo", Definition = "Creator đã tự sửa" });
        AddFinding(904, "vocabulary", 302);
        var row = ReadySuggestion("vocabulary", 904, "{\"term\":\"cháo\",\"definition\":\"Dụng cụ che mưa\",\"example\":null}",
            "{\"term\":\"cháo\",\"definition\":\"Vật dùng để che mưa\",\"example\":null}");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.ApplyAsync(Creator, StoryId, row.Id, null));

        Assert.Equal("AI_FIX_TARGET_CHANGED", ex.ErrorCode);
        Assert.Equal("Creator đã tự sửa", H.Vocabulary.Single(x => x.Id == 402).Definition);
    }

    [Fact]
    public async Task Apply_Quiz_UpdatesQuestionChoicesAndAnswerAndKeepsOptionFeedback()
    {
        H.Quizzes.Add(new QuizItem { Id = 501, StoryVersionId = SourceVersionId, Type = QuizType.MultipleChoice, Question = "Ai nấu cháo?", Choices = "[\"Bà\",\"Ông\"]", CorrectAnswer = "Bà", OptionFeedbackJson = "[\"Đúng\",\"Chưa đúng\"]" });
        H.Quizzes.Add(new QuizItem { Id = 601, StoryVersionId = DraftId, Type = QuizType.MultipleChoice, Question = "Ai nấu cháo?", Choices = "[\"Bà\",\"Ông\"]", CorrectAnswer = "Bà", OptionFeedbackJson = "[\"Đúng\",\"Chưa đúng\"]" });
        AddFinding(905, "quiz", 501);
        var row = ReadySuggestion("quiz", 905,
            "{\"type\":\"MultipleChoice\",\"question\":\"Ai nấu cháo?\",\"choices\":[\"Bà\",\"Ông\"],\"correctAnswer\":\"Bà\",\"hint\":null,\"explanation\":null}",
            "{\"type\":\"MultipleChoice\",\"question\":\"Ai nấu cháo cho cả nhà?\",\"choices\":[\"Bà\",\"Bố\"],\"correctAnswer\":\"Bà\",\"hint\":null,\"explanation\":null}");

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        var quiz = H.Quizzes.Single(x => x.Id == 601);
        Assert.Equal("Ai nấu cháo cho cả nhà?", quiz.Question);
        Assert.Equal(["Bà", "Bố"], JsonSerializer.Deserialize<List<string>>(quiz.Choices!)!.ToArray());
        Assert.Equal("[\"Đúng\",\"Chưa đúng\"]", quiz.OptionFeedbackJson);
        Assert.Equal("Ai nấu cháo?", H.Quizzes.Single(x => x.Id == 501).Question);
    }

    [Fact]
    public async Task Apply_Listening_UpdatesTextFieldsAndOptionsAndRetiresMedia()
    {
        var source = H.AddListening(701, SourceVersionId, ListeningInteractionType.TrueFalse, 10);
        source.Prompt = "Bà nấu cháo đúng không?";
        H.ListeningOptions.Add(new ListeningInteractionOption { Id = 7011, ListeningInteractionId = 701, SortOrder = 1, Text = "Đúng", Feedback = "Giỏi lắm" });
        var copy = H.AddListening(801, DraftId, ListeningInteractionType.TrueFalse, 10);
        copy.Prompt = "Bà nấu cháo đúng không?";
        H.ListeningOptions.Add(new ListeningInteractionOption { Id = 8011, ListeningInteractionId = 801, SortOrder = 1, Text = "Đúng", Feedback = "Giỏi lắm" });
        AddFinding(906, "listening", 701);
        var row = ReadySuggestion("listening", 906,
            "{\"prompt\":\"Bà nấu cháo đúng không?\",\"hint\":null,\"explanation\":null,\"targetLabel\":null,\"matchFeedback\":null,\"noMatchFeedback\":null,\"waitFeedback\":null,\"options\":[{\"sortOrder\":1,\"text\":\"Đúng\",\"feedback\":\"Giỏi lắm\",\"counterpoint\":null}]}",
            "{\"prompt\":\"Bà nấu cháo cho cả nhà đúng không?\",\"hint\":null,\"explanation\":null,\"targetLabel\":null,\"matchFeedback\":null,\"noMatchFeedback\":null,\"waitFeedback\":null,\"options\":[{\"sortOrder\":1,\"text\":\"Đúng\",\"feedback\":\"Con trả lời tốt lắm\",\"counterpoint\":null}]}");

        await Sut.ApplyAsync(Creator, StoryId, row.Id, null);

        Assert.Equal("Bà nấu cháo cho cả nhà đúng không?", copy.Prompt);
        Assert.Equal("Con trả lời tốt lắm", H.ListeningOptions.Single(x => x.Id == 8011).Feedback);
        Assert.Equal("Bà nấu cháo đúng không?", source.Prompt);
        Assert.Equal("Giỏi lắm", H.ListeningOptions.Single(x => x.Id == 7011).Feedback);
    }

    [Fact]
    public async Task Discard_ReadySuggestion_MarksDiscardedAndStillCountsAsAnAttempt()
    {
        var row = ReadySuggestion();

        var dto = await Sut.DiscardAsync(Creator, StoryId, row.Id);

        Assert.Equal(FindingSuggestionStatus.Discarded, dto.Status);
        Assert.Equal(FindingSuggestionStatus.Discarded, row.Status);
        Assert.Equal(1, (await Sut.ListAsync(Creator, StoryId, FindingId)).AttemptsUsed);
        Assert.Equal(SceneText, H.Versions.Single(x => x.Id == DraftId).Content);
    }

    [Fact]
    public async Task Discard_AlreadyDiscarded_IsIdempotent_ButApplied_Throws_FINDING_NOT_EDITABLE()
    {
        var row = ReadySuggestion();
        await Sut.DiscardAsync(Creator, StoryId, row.Id);
        Assert.Equal(FindingSuggestionStatus.Discarded, (await Sut.DiscardAsync(Creator, StoryId, row.Id)).Status);

        row.Status = FindingSuggestionStatus.Applied;
        var ex = await Assert.ThrowsAsync<ConflictException>(() => Sut.DiscardAsync(Creator, StoryId, row.Id));
        Assert.Equal("FINDING_NOT_EDITABLE", ex.ErrorCode);
    }
}
```

Lưu ý khi chạy: test listening dùng chữ mẫu ngắn; nếu `ListeningInteractionRules.ValidateText` từ chối (ví dụ thiếu phản hồi bắt buộc hoặc trùng từ chấm điểm) thì chỉnh chữ mẫu cho hợp lệ, không nới luật. Các test dựng dòng `StoryVocabulary` / `QuizItem` / `ListeningInteraction` trực tiếp trong `H.*`; nếu entity có thuộc tính bắt buộc khác (ví dụ `LearningGoal`) thì thêm giá trị tối thiểu; `H.AddListening(id, versionId, type, anchorOffset, ...)` đã có sẵn trong harness (xem chữ ký thật trước khi gọi).
Chạy (đỏ): `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingSuggestionApplyTests" --artifacts-path <artifacts>`.

- [ ] **Step 2: `FindingFragmentApplier.ApplyAsync`**

Thêm vào `FindingFragmentApplier` (thêm `using StoryPlatform.Application.Features.StoryReview.Services; using StoryPlatform.Domain.Enums;`). Mọi hàm gọi `uow.Repository<T>().Update(entity)` vì các `FirstOrDefaultAsync/FindAsync` của repo là đọc không-tracking (cùng cách `ProposalService.ApplyStoryProposalAsync`). Nơi gọi đã giữ khóa theo truyện + đã qua `CreatorPublicationGuard.EnsureWritableAsync`:

```csharp
/// <summary>Ghi phần đã kiểm tra vào bản nháp. Người gọi giữ khóa theo truyện, đã kiểm EnsureWritable và đã gọi ResolveAsync ngay trong khóa.</summary>
public async Task ApplyAsync(FragmentTarget target, Story story, string normalizedJson, int userId, CancellationToken ct)
{
    var draft = target.Draft;
    switch (target.PartType)
    {
        case PublicReviewRequirements.SceneTextPart:
        {
            var replacement = FindingFragments.Read<SceneTextFragment>(normalizedJson).Text;
            var previous = draft.Content ?? string.Empty;
            var next = FindingFragments.Splice(previous, target.Start, target.FragmentText.Length, target.FragmentText, replacement);
            // Học liệu giữ lại, câu trích dời theo chỗ sửa (cùng tiền lệ ProposalService.ApplyStoryProposalAsync).
            await new ContentShift(previous, next).RebindInPlaceAsync(uow, draft.Id, ct);
            draft.Content = next;
            draft.EditorUserId = userId;
            draft.EditType = VersionEditType.AiRefined;
            var readability = ReadabilityCalculator.Calculate(next, story.Language);
            draft.ReadabilityFkgl = readability.Fkgl;
            draft.ReadabilityFre = readability.Fre;
            uow.Repository<StoryVersion>().Update(draft);
            story.Content = next;
            break;
        }
        case PublicReviewRequirements.MetadataPart:
        {
            var metadata = FindingFragments.Read<MetadataFragment>(normalizedJson);
            draft.Title = metadata.Title;
            draft.Lesson = metadata.Lesson.Length == 0 ? draft.Lesson : metadata.Lesson;
            draft.EditorUserId = userId;
            draft.EditType = VersionEditType.AiRefined;
            uow.Repository<StoryVersion>().Update(draft);
            story.Title = draft.Title;
            story.MoralLesson = draft.Lesson;
            break;
        }
        case PublicReviewRequirements.VocabularyPart:
        {
            var vocabulary = FindingFragments.Read<VocabularyFragment>(normalizedJson);
            var row = target.Vocabulary!;
            row.Definition = vocabulary.Definition;
            row.Example = vocabulary.Example;
            uow.Repository<StoryVocabulary>().Update(row);
            break;
        }
        case PublicReviewRequirements.QuizPart:
        {
            var quiz = FindingFragments.Read<QuizFragment>(normalizedJson);
            var row = target.Quiz!;
            row.Question = quiz.Question;
            row.Choices = quiz.Choices is null ? null : FindingFragments.Serialize(quiz.Choices);
            row.CorrectAnswer = quiz.CorrectAnswer;
            row.Hint = quiz.Hint;
            row.Explanation = quiz.Explanation;   // OptionFeedbackJson giữ nguyên: số lựa chọn không đổi
            uow.Repository<QuizItem>().Update(row);
            break;
        }
        case PublicReviewRequirements.ListeningPart:
        {
            var fragment = FindingFragments.Read<ListeningFragment>(normalizedJson);
            var row = target.Listening!;
            row.Prompt = fragment.Prompt ?? row.Prompt;
            row.Hint = fragment.Hint ?? row.Hint;
            row.Explanation = fragment.Explanation ?? row.Explanation;
            row.TargetLabel = fragment.TargetLabel ?? row.TargetLabel;
            row.MatchFeedback = fragment.MatchFeedback ?? row.MatchFeedback;
            row.NoMatchFeedback = fragment.NoMatchFeedback ?? row.NoMatchFeedback;
            row.WaitFeedback = fragment.WaitFeedback ?? row.WaitFeedback;
            uow.Repository<ListeningInteraction>().Update(row);
            var optionRepo = uow.Repository<ListeningInteractionOption>();
            var options = target.Options.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).ToList();
            for (var i = 0; i < options.Count; i++)
            {
                options[i].Text = fragment.Options[i].Text;
                options[i].Feedback = fragment.Options[i].Feedback ?? options[i].Feedback;
                options[i].Counterpoint = fragment.Options[i].Counterpoint ?? options[i].Counterpoint;
                optionRepo.Update(options[i]);
            }
            // Chữ đổi thì media đã sinh cho tương tác này không còn khớp: tắt để bước media sinh lại (cùng luồng sửa tay).
            await new ListeningInteractionGenerator(uow, ai).RetireMediaAsync([row.Id], options.Select(x => x.Id).ToArray(), ct);
            break;
        }
        default:
            throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
    }
}
```

(Kiểm tên thật: `ReadabilityCalculator` namespace và kiểu trả về giống đoạn trong `ProposalService`; thuộc tính `StoryVersion.ReadabilityFkgl/ReadabilityFre`; `ListeningInteraction.MatchFeedback/NoMatchFeedback/WaitFeedback`. Sai tên → sửa theo entity, không đổi hành vi. `ContentShift` là `internal`: cùng assembly Application nên dùng được.)

- [ ] **Step 3: Service — Apply + Discard**

Thêm vào interface:

```csharp
/// <summary>Ghi gợi ý (hoặc bản Creator tự chỉnh <c>EditedJson</c>) vào bản nháp sau khi kiểm lại; chỉ Creator bấm mới ghi.</summary>
Task<FindingSuggestionDto> ApplyAsync(int userId, int storyId, int suggestionId, ApplyFindingSuggestionRequest? request, CancellationToken ct = default);

/// <summary>Bỏ gợi ý (không đổi nội dung truyện; vẫn tính một lượt).</summary>
Task<FindingSuggestionDto> DiscardAsync(int userId, int storyId, int suggestionId, CancellationToken ct = default);
```

Thêm vào `ModerationFindingSuggestionService`:

```csharp
public async Task<FindingSuggestionDto> ApplyAsync(int userId, int storyId, int suggestionId, ApplyFindingSuggestionRequest? request, CancellationToken ct = default)
{
    var story = await AuthorizeCreator(userId, storyId, ct);
    CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
    var (suggestion, finding) = await LoadSuggestionAsync(storyId, suggestionId, ct);
    if (suggestion.Status != FindingSuggestionStatus.Ready || suggestion.SuggestedJson is null)
        throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
    await EnsureInLatestRoundAsync(storyId, finding, ct);

    var draft = await RequireDraftAsync(storyId, finding, ct);
    var target = await _applier.ResolveAsync(draft, finding, suggestion.OriginalJson, ct);
    var rules = await RulesAsync(draft.Id, ct);
    var blocked = await LearningSafetyText.BlockedTermsAsync(uow, story, ct);

    var finalJson = FindingFragments.Canonical(finding.PartType, suggestion.SuggestedJson);
    var edited = false;
    if (request?.EditedJson is { } editedJson && editedJson.ValueKind != JsonValueKind.Null)
    {
        if (editedJson.ValueKind != JsonValueKind.Object) throw new BadRequestException("Nội dung chỉnh sửa không hợp lệ.");
        try { finalJson = FindingFragments.Normalize(finding.PartType, suggestion.OriginalJson, editedJson.GetRawText(), rules); }
        catch (FragmentInvalidException ex) { throw new BadRequestException(ex.Message); }
        edited = finalJson != FindingFragments.Canonical(finding.PartType, suggestion.SuggestedJson);
    }
    try { _applier.CheckInContext(story, target, finalJson, blocked); }
    catch (FragmentInvalidException ex) { throw new BadRequestException(ex.Message); }
    // Mọi lần ghi đều qua kiểm tra an toàn: từ bị chặn luôn chạy; AI chấm điểm lại khi Creator đã chỉnh tay
    // (bản AI gốc đã được chấm lúc tạo gợi ý).
    if (!LearningSafetyText.IsAllowed(FindingFragments.TextOf(finalJson), blocked)
        || edited && !await IsSafeAsync(story, draft, finding.PartType, finalJson, blocked, ct))
        throw new BadRequestException("CONTENT_SAFETY_SCORE_NOT_MET");

    await Locked(storyId, async () =>
    {
        // Đọc lại mọi thứ trong khóa: bản nháp có thể đã đổi trong lúc chờ kiểm tra an toàn.
        var lockedDraft = await RequireDraftAsync(storyId, finding, ct);
        await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, lockedDraft.Id, ct, contentMutation: true);
        var lockedTarget = await _applier.ResolveAsync(lockedDraft, finding, suggestion.OriginalJson, ct);
        await _applier.ApplyAsync(lockedTarget, story, finalJson, userId, ct);
        if (finding.PartType is PublicReviewRequirements.SceneTextPart or PublicReviewRequirements.MetadataPart)
        {
            // Đổi nội dung bản nháp: đổi token để các màn đang mở bản cũ phải tải lại (cùng cách CreateRevisionAsync).
            story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
            uow.Repository<Story>().Update(story);
        }
        suggestion.SuggestedJson = finalJson;
        suggestion.Status = FindingSuggestionStatus.Applied;
        suggestion.AppliedVersionId = lockedDraft.Id;
        suggestion.AppliedAt = _clock.GetUtcNow().UtcDateTime;
        uow.Repository<ModerationFindingSuggestion>().Update(suggestion);
        return true;
    }, ct);
    return ToDto(suggestion);
}

public async Task<FindingSuggestionDto> DiscardAsync(int userId, int storyId, int suggestionId, CancellationToken ct = default)
{
    var story = await AuthorizeCreator(userId, storyId, ct);
    CreatorPublicationGuard.EnsureActiveAndUnlocked(story);
    var (suggestion, _) = await LoadSuggestionAsync(storyId, suggestionId, ct);
    if (suggestion.Status == FindingSuggestionStatus.Discarded) return ToDto(suggestion);
    if (suggestion.Status != FindingSuggestionStatus.Ready)
        throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
    await Locked(storyId, () =>
    {
        suggestion.Status = FindingSuggestionStatus.Discarded;
        uow.Repository<ModerationFindingSuggestion>().Update(suggestion);
        return Task.FromResult(true);
    }, ct);
    return ToDto(suggestion);
}

private async Task<(ModerationFindingSuggestion Suggestion, ModerationReviewFinding Finding)> LoadSuggestionAsync(int storyId, int suggestionId, CancellationToken ct)
{
    var suggestion = await uow.Repository<ModerationFindingSuggestion>().FirstOrDefaultAsync(x => x.Id == suggestionId && !x.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException("Finding", suggestionId);
    var finding = await LoadFindingAsync(storyId, suggestion.FindingId, ct); // NotFound khi mục lỗi thuộc truyện khác
    return (suggestion, finding);
}
```

Ghi chú hành vi cần giữ: (1) `story` lấy bằng `AuthorizeCreator` là bản **tracked** nên `AuthoringRevisionToken` gốc là giá trị concurrency khi đổi token; (2) `Apply` chỉ rotate token cho `scene_text` / `metadata` (hai loại đổi thân truyện); (3) nếu `uow.Repository<Story>().Update(story)` gây lỗi vì entity đã tracked, bỏ dòng `Update` (entity tracked tự được lưu) — kiểm cách `CreateRevisionAsync` làm; (4) `ApplyAsync` đặt `suggestion.SuggestedJson = finalJson` để lưu đúng nội dung đã áp dụng (kể cả bản Creator chỉnh).

Chạy lại các test Step 1 → xanh.

- [ ] **Step 4: Build + test**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ModerationFindingSuggestion|FullyQualifiedName~FindingFragments" --artifacts-path <artifacts>
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Moderation|FullyQualifiedName~CreatorPublication|FullyQualifiedName~StoryReview" --artifacts-path <artifacts>
```

Kỳ vọng: xanh; không test Moderation/Creator/StoryReview cũ nào hỏng (các lớp mới không đổi hành vi cũ).


---

## Task 6: API — bốn endpoint của Creator + snapshot phân quyền

**Việc này làm gì (nói dễ hiểu):** Mở cửa cho giao diện gọi vào tính năng: tạo gợi ý, xem các gợi ý đã có của một mục lỗi, áp dụng một gợi ý, bỏ một gợi ý. Cả bốn đều chỉ dành cho Creator (quyền Studio) và đi qua cùng cơ chế trả lỗi chung của hệ thống nên mã lỗi và câu tiếng Việt ở Task 4–5 tự hiện ra đúng. Bài kiểm tra "ai được gọi endpoint nào" của dự án cũng được cập nhật để ghi nhận bốn đường dẫn mới.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorPublicationController` (cùng tiền tố `/api/v1/creator/stories/{storyId}/…`, quyền `Permissions.Creator.Studio`, `HandleResult`, `GetCurrentUserId`), bài test `endpoint-authorization.snapshot.json` + biến `UPDATE_AUTHZ_SNAPSHOT=1`.
- Cần thêm: một phụ thuộc mới `IModerationFindingSuggestionService` trong controller; bốn action `CreateFindingSuggestion`, `ListFindingSuggestions`, `ApplyFindingSuggestion`, `DiscardFindingSuggestion`; bốn khóa mới trong snapshot (vai trò ContentCreator).
- Còn thiếu / ngoài phạm vi: không có endpoint cho Moderator xem gợi ý (spec: gợi ý chỉ là việc giữa Creator và AI); không thêm tầng phân quyền mới (dùng đúng quyền Studio như các endpoint mục lỗi khác); giao diện gọi ở Task 7.

**Files:**
- Modify: `src/Core/StoryPlatform.Api/Controllers/CreatorPublicationController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` (sinh lại, chỉ thêm 4 khóa)

**Interfaces:**
- Consumes: `IModerationFindingSuggestionService` (Task 4–5), `FindingSuggestionDto`, `FindingSuggestionListDto`, `ApplyFindingSuggestionRequest`.
- Produces:
  - `POST /api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions` → `ApiResponse<FindingSuggestionDto>` (200).
  - `GET  /api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions` → `ApiResponse<FindingSuggestionListDto>`.
  - `POST /api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/apply` (body tùy chọn `{ "editedJson": {…} }`) → `ApiResponse<FindingSuggestionDto>`.
  - `POST /api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/discard` → `ApiResponse<FindingSuggestionDto>`.

- [ ] **Step 1: Controller**

Đổi dòng khai báo lớp và thêm `using` (`StoryPlatform.Application.Features.Moderation.Interfaces` và `.DTOs` đã có):

```csharp
public sealed class CreatorPublicationController(ICreatorPublicationService service, IModerationFindingSuggestionService suggestions) : BaseApiController
```

Thêm ngay sau action `RespondToFinding` (trước `DecideRemoval`):

```csharp
    /// <summary>Nhờ AI gợi ý cách sửa một mục lỗi (tối đa số lượt cấu hình, mặc định 3). Chỉ lưu gợi ý, không đổi nội dung truyện.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> CreateFindingSuggestion(int storyId, int findingId, CancellationToken ct) =>
        HandleResult(await suggestions.CreateAsync(GetCurrentUserId(), storyId, findingId, ct));
    /// <summary>Các lượt gợi ý đã có của một mục lỗi, kèm số lượt đã dùng / tối đa.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpGet("/api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionListDto>>> ListFindingSuggestions(int storyId, int findingId, CancellationToken ct) =>
        HandleResult(await suggestions.ListAsync(GetCurrentUserId(), storyId, findingId, ct));
    /// <summary>Áp dụng gợi ý vào bản nháp (body tùy chọn: editedJson là bản Creator tự chỉnh). Không gửi duyệt.</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/apply")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> ApplyFindingSuggestion(int storyId, int suggestionId, [FromBody] ApplyFindingSuggestionRequest? input, CancellationToken ct) =>
        HandleResult(await suggestions.ApplyAsync(GetCurrentUserId(), storyId, suggestionId, input, ct));
    /// <summary>Bỏ gợi ý (vẫn tính một lượt).</summary>
    [HasPermission(Permissions.Creator.Studio)]
    [HttpPost("/api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/discard")]
    public async Task<ActionResult<ApiResponse<FindingSuggestionDto>>> DiscardFindingSuggestion(int storyId, int suggestionId, CancellationToken ct) =>
        HandleResult(await suggestions.DiscardAsync(GetCurrentUserId(), storyId, suggestionId, ct));
```

Trước khi sửa, kiểm không có nơi nào tự dựng `new CreatorPublicationController(`:

```
grep -rn "new CreatorPublicationController(" src tests
```

Kỳ vọng: không có kết quả (nếu có thì thêm đối số `Mock.Of<IModerationFindingSuggestionService>()`).

Body `[FromBody] ... ?` là tùy chọn: nếu hệ thống cấu hình `SuppressImplicitRequiredAttributeForNonNullableReferenceTypes` khác mặc định mà POST không body bị 400/415, đổi thành `[FromBody] ApplyFindingSuggestionRequest? input = null` và để giao diện luôn gửi `{}` (Task 7 đã gửi `{}`).

- [ ] **Step 2: Build và sinh lại snapshot phân quyền**

```
dotnet build src/Core/StoryPlatform.Api --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

PowerShell (đặt biến rồi chạy đúng bài test snapshot — tên lớp xem bằng `grep -rn "UPDATE_AUTHZ_SNAPSHOT" tests/StoryPlatform.UnitTests`):

```
$env:UPDATE_AUTHZ_SNAPSHOT = "1"
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorization" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
Remove-Item Env:UPDATE_AUTHZ_SNAPSHOT
```

Kiểm diff chỉ thêm đúng 4 khóa, vai trò `ContentCreator`:

```
git diff -- tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json
```

Kỳ vọng diff gồm đúng bốn mục:
`CreatorPublicationController.ApplyFindingSuggestion#POST /api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/apply`,
`CreatorPublicationController.CreateFindingSuggestion#POST /api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions`,
`CreatorPublicationController.DiscardFindingSuggestion#POST /api/v1/creator/stories/{storyId:int}/ai-suggestions/{suggestionId:int}/discard`,
`CreatorPublicationController.ListFindingSuggestions#GET /api/v1/creator/stories/{storyId:int}/findings/{findingId:int}/ai-suggestions`
— mỗi mục `["ContentCreator"]`, chen đúng vị trí theo thứ tự chữ cái; không khóa nào khác đổi. Chạy lại không có biến môi trường:

```
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~EndpointAuthorization" --artifacts-path <artifacts>
```

Kỳ vọng: xanh. Nếu snapshot đổi cả các khóa khác thì dừng và điều tra (có thể do thay đổi chưa commit từ nơi khác), không commit cả diff đó.

---

## Task 7: Frontend — thẻ "Gợi ý sửa bằng AI" trong danh sách mục lỗi của Creator

**Việc này làm gì (nói dễ hiểu):** Trong cửa sổ "Các mục cần sửa" của Creator, mỗi mục lỗi thuộc loại AI hỗ trợ (đoạn văn, tiêu đề/bài học, từ vựng, câu hỏi, tương tác nghe) có thêm nút **Gợi ý sửa bằng AI** và dòng "Đã dùng x/3 lượt". Khi AI trả gợi ý, Creator thấy bản gốc đặt cạnh bản gợi ý, có thể sửa tay từng ô chữ, rồi bấm **Áp dụng** (có hỏi lại một lần) hoặc **Bỏ**. Sau khi áp dụng, mục đó được tự chọn sẵn "Đã sửa" để Creator chỉ cần lưu phản hồi. Loại phần chưa hỗ trợ (ảnh, âm thanh, bìa) không có nút này, Creator vẫn sửa tay như trước.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorFindingsPanel` (danh sách mục lỗi, `draftOf`, `readOnly`, phản hồi Đã sửa/Giải trình), `creatorPublicationService`, `confirmDialog`, `showToast`, `apiRequest` (trả `r.message` tiếng Việt từ backend, `r.status`).
- Cần thêm: kiểu dữ liệu `FindingSuggestion*`; bốn hàm service; component `FindingAiFixCard` + các hàm thuần (`supportsAiFix`, `attemptsLabel`, `canRequestAiFix`, `fragmentFields`, `setFragmentField`) + `SuggestionCompare`; gắn vào `CreatorFindingsPanel` khi không `readOnly`; test vitest.
- Còn thiếu / ngoài phạm vi: không tự gửi duyệt lại; không có màn hình riêng cho Moderator; không kiểm tra "bản nháp" ở phía giao diện (backend trả `AI_FIX_REVISION_REQUIRED` và giao diện hiện đúng câu đó). Chỉ cho tạo gợi ý mới khi chưa có gợi ý đang chờ (`Ready`): đây là tiện lợi của giao diện, không phải luật backend.

**Files** (đường dẫn gốc `E:\Capstone\AI_Storytelling_Frontend\src`):
- Modify: `app/types/backendContracts.ts`
- Modify: `app/services/creatorPublicationService.ts`
- Create: `app/features/staff/FindingAiFix.tsx`
- Modify: `app/features/staff/CreatorFindingsPanel.tsx`
- Create: `tests/unit/staff/findingAiFix.test.tsx`

**Interfaces:**
- Consumes: bốn endpoint Task 6.
- Produces: `supportsAiFix(partType)`, `attemptsLabel(used, max)`, `canRequestAiFix(state)`, `fragmentFields(json)`, `setFragmentField(json, path, value)`, `SuggestionCompare`, default `FindingAiFixCard({ storyId, finding, onApplied })`.

Quy tắc FE (`src/AGENTS.md`, `src/CLAUDE.md`): đọc hai file này trước khi viết; dùng class CSS sẵn có (`btn`, `btn-p`, `btn-g`, `btn-s`, `notice`, `field`, `lbl`, `inp`, `row st-wrap`, `sub`, `mod-pre`, `pill`); không thêm thư viện; icon từ `lucide-react`.

- [ ] **Step 1: Kiểu dữ liệu** (`backendContracts.ts`, ngay sau `ModerationFindingDto`)

```ts
/** Trạng thái một lượt AI gợi ý sửa mục lỗi (backend trả chuỗi). */
export type FindingSuggestionStatus = 'Ready' | 'Applied' | 'Discarded' | 'SafetyRejected';

/** Một lượt gợi ý. `original` / `suggested` cùng hình dạng theo loại phần; `suggested` luôn null khi SafetyRejected. */
export interface FindingSuggestionDto {
  'id': number;
  'findingId': number;
  'partType': ModerationFindingPartType | string;
  'partId': number | null;
  'status': FindingSuggestionStatus;
  'original': Record<string, unknown>;
  'suggested': Record<string, unknown> | null;
  'explanation': string | null;
  'createdAt': string;
  'appliedAt': string | null;
}

export interface FindingSuggestionListDto {
  'items': FindingSuggestionDto[];
  'attemptsUsed': number;
  'attemptsMax': number;
}

/** Body của Apply: `editedJson` là bản Creator tự chỉnh (cùng hình dạng với `suggested`); bỏ trống = dùng đúng gợi ý của AI. */
export interface ApplyFindingSuggestionRequest {
  'editedJson'?: Record<string, unknown> | null;
}
```

- [ ] **Step 2: Service** (`creatorPublicationService.ts`, ngay sau `respondFinding`)

```ts
  /** Các lượt AI gợi ý sửa của một mục lỗi + số lượt đã dùng / tối đa. */
  suggestions: (id: number, findingId: number, signal?: AbortSignal) =>
    apiRequest<B.FindingSuggestionListDto>(`${root(id)}/findings/${findingId}/ai-suggestions`, 'Không tải được gợi ý của AI.', { signal }),
  /** Nhờ AI gợi ý sửa; chỉ lưu gợi ý, không đổi truyện. Lỗi 409/503 mang câu tiếng Việt trong `message`. */
  createSuggestion: (id: number, findingId: number) =>
    apiRequest<B.FindingSuggestionDto>(`${root(id)}/findings/${findingId}/ai-suggestions`, 'AI chưa tạo được gợi ý.', { method: 'POST' }),
  /** Ghi gợi ý (hoặc bản tự chỉnh) vào bản nháp. Luôn gửi body (`{}` khi không chỉnh) để tránh lỗi body rỗng. */
  applySuggestion: (id: number, suggestionId: number, editedJson?: Record<string, unknown> | null) =>
    apiRequest<B.FindingSuggestionDto>(`${root(id)}/ai-suggestions/${suggestionId}/apply`, 'Không áp dụng được gợi ý.',
      { method: 'POST', body: editedJson ? { editedJson } : {} }),
  discardSuggestion: (id: number, suggestionId: number) =>
    apiRequest<B.FindingSuggestionDto>(`${root(id)}/ai-suggestions/${suggestionId}/discard`, 'Không bỏ được gợi ý.', { method: 'POST' }),
```

- [ ] **Step 3: Test (đỏ trước)** — `tests/unit/staff/findingAiFix.test.tsx`

```tsx
import { describe, expect, it } from 'vitest';
import { renderToStaticMarkup } from 'react-dom/server';
import type * as B from '@/app/types/backendContracts';
import {
  SuggestionCompare,
  attemptsLabel,
  canRequestAiFix,
  fragmentFields,
  setFragmentField,
  supportsAiFix,
} from '@/app/features/staff/FindingAiFix';

const quiz = { type: 'MultipleChoice', question: 'Ai nấu cháo?', choices: ['Bà', 'Ông'], correctAnswer: 'Bà', hint: null, explanation: null };
const listening = {
  prompt: 'Ai nói?', hint: null, explanation: null, targetLabel: null, matchFeedback: 'Đúng rồi', noMatchFeedback: null, waitFeedback: null,
  options: [{ sortOrder: 1, text: 'Bà', feedback: 'Giỏi', counterpoint: null }],
};

describe('supportsAiFix', () => {
  it.each(['scene_text', 'metadata', 'vocabulary', 'quiz', 'listening'])('%s được hỗ trợ', part => expect(supportsAiFix(part)).toBe(true));
  it.each(['scene_image', 'scene_audio', 'cover', 'stop_point'])('%s không được hỗ trợ', part => expect(supportsAiFix(part)).toBe(false));
});

describe('attemptsLabel / canRequestAiFix', () => {
  it('hiển thị số lượt đã dùng', () => expect(attemptsLabel(1, 3)).toBe('Đã dùng 1/3 lượt gợi ý'));
  it('cho tạo khi còn lượt và chưa có gợi ý đang chờ', () =>
    expect(canRequestAiFix({ used: 2, max: 3, busy: false, hasReady: false })).toBe(true));
  it.each([
    { used: 3, max: 3, busy: false, hasReady: false },
    { used: 0, max: 3, busy: true, hasReady: false },
    { used: 1, max: 3, busy: false, hasReady: true },
  ])('không cho tạo: %o', state => expect(canRequestAiFix(state)).toBe(false));
});

describe('fragmentFields', () => {
  it('liệt kê ô chữ của đoạn văn', () => {
    expect(fragmentFields({ text: 'Bé chạy.' })).toEqual([
      { path: ['text'], label: 'Đoạn văn', value: 'Bé chạy.', readOnly: false, multiline: true },
    ]);
  });
  it('khóa từ cần giải nghĩa và loại câu hỏi, bỏ qua giá trị rỗng và số', () => {
    const vocabulary = fragmentFields({ term: 'mưa', definition: 'Nước rơi từ trời', example: null });
    expect(vocabulary.find(f => f.path[0] === 'term')?.readOnly).toBe(true);
    expect(vocabulary.some(f => f.path[0] === 'example')).toBe(false);
    expect(fragmentFields(quiz).find(f => f.path[0] === 'type')?.readOnly).toBe(true);
  });
  it('trải phẳng lựa chọn và các lựa chọn của tương tác nghe, bỏ sortOrder', () => {
    expect(fragmentFields(quiz).filter(f => f.path[0] === 'choices').map(f => f.path)).toEqual([['choices', 0], ['choices', 1]]);
    const paths = fragmentFields(listening).map(f => f.path.join('.'));
    expect(paths).toContain('options.0.text');
    expect(paths).toContain('options.0.feedback');
    expect(paths).not.toContain('options.0.sortOrder');
    expect(paths).not.toContain('options.0.counterpoint');
  });
});

describe('setFragmentField', () => {
  it('đổi một ô mà không sửa đối tượng gốc', () => {
    const next = setFragmentField(quiz, ['choices', 1], 'Bố');
    expect(next.choices).toEqual(['Bà', 'Bố']);
    expect(quiz.choices).toEqual(['Bà', 'Ông']);
  });
  it('đổi ô lồng trong options', () => {
    const next = setFragmentField(listening, ['options', 0, 'text'], 'Ông');
    expect((next.options as Array<{ text: string }>)[0].text).toBe('Ông');
    expect(listening.options[0].text).toBe('Bà');
  });
});

describe('SuggestionCompare', () => {
  const suggestion: B.FindingSuggestionDto = {
    id: 1, findingId: 9, partType: 'scene_text', partId: 19, status: 'Ready',
    original: { text: 'Minh chạy một mình dưới mưa' }, suggested: { text: 'Minh đi cùng bà dưới chiếc ô' },
    explanation: 'Cho bé đi cùng người lớn.', createdAt: '2026-12-21T00:00:00Z', appliedAt: null,
  };
  it('hiện bản gốc, ô chỉnh sửa chứa bản gợi ý và lời giải thích', () => {
    const html = renderToStaticMarkup(<SuggestionCompare suggestion={suggestion} edited={suggestion.suggested!} disabled={false} onEdit={() => {}} />);
    expect(html).toContain('Minh chạy một mình dưới mưa');
    expect(html).toContain('Minh đi cùng bà dưới chiếc ô');
    expect(html).toContain('Cho bé đi cùng người lớn.');
    expect(html).toContain('<textarea');
  });
  it('ô khóa (từ cần giải nghĩa) không phải textarea', () => {
    const vocab: B.FindingSuggestionDto = {
      ...suggestion, partType: 'vocabulary', original: { term: 'mưa', definition: 'a', example: null },
      suggested: { term: 'mưa', definition: 'b', example: null },
    };
    const html = renderToStaticMarkup(<SuggestionCompare suggestion={vocab} edited={vocab.suggested!} disabled={false} onEdit={() => {}} />);
    expect(html).toContain('Từ cần giải nghĩa');
    expect(html).not.toContain("<textarea");
    expect(html.match(/<input/g)?.length).toBe(1); // chỉ "Giải nghĩa" (ngắn) sửa được, dạng input
  });
});
```

Chạy (đỏ — chưa có component): trong `E:\Capstone\AI_Storytelling_Frontend\src`: `npx vitest run tests/unit/staff/findingAiFix.test.tsx`.

- [ ] **Step 4: `FindingAiFix.tsx`**

```tsx
'use client';

import { useCallback, useEffect, useState } from 'react';
import { Check, Sparkles, X } from 'lucide-react';
import { confirmDialog } from '@/app/lib/confirm';
import { showToast } from '@/app/lib/toast';
import { creatorPublicationService } from '@/app/services/creatorPublicationService';
import type * as B from '@/app/types/backendContracts';

/** Loại phần AI hỗ trợ gợi ý sửa; khớp backend (`FindingFragments.SupportedParts`). */
const AI_FIX_PARTS = ['scene_text', 'metadata', 'vocabulary', 'quiz', 'listening'];
export const supportsAiFix = (partType: string): boolean => AI_FIX_PARTS.includes(partType);

export const attemptsLabel = (used: number, max: number): string => `Đã dùng ${used}/${max} lượt gợi ý`;

/** Còn lượt, không đang chờ AI, và chưa có gợi ý đang chờ quyết định (Áp dụng / Bỏ trước đã). */
export const canRequestAiFix = ({ used, max, busy, hasReady }: { used: number; max: number; busy: boolean; hasReady: boolean }): boolean =>
  !busy && !hasReady && used < max;

export type FragmentPath = Array<string | number>;
export interface FragmentField { path: FragmentPath; label: string; value: string; readOnly: boolean; multiline: boolean }

/** Khóa không cho sửa: backend từ chối đổi từ cần giải nghĩa và loại câu hỏi. */
const READ_ONLY_KEYS = new Set(['term', 'type']);
/** Khóa không hiển thị: số thứ tự và ý ngược lại không phải thứ Creator cần so sánh. */
const HIDDEN_KEYS = new Set(['sortOrder', 'counterpoint']);
const LABELS: Record<string, string> = {
  text: 'Đoạn văn', title: 'Tiêu đề', lesson: 'Bài học', term: 'Từ cần giải nghĩa', definition: 'Giải nghĩa', example: 'Ví dụ',
  type: 'Loại câu hỏi', question: 'Câu hỏi', choices: 'Lựa chọn', correctAnswer: 'Đáp án đúng', hint: 'Gợi ý', explanation: 'Giải thích',
  prompt: 'Câu dẫn', targetLabel: 'Nhãn', matchFeedback: 'Phản hồi khi đúng', noMatchFeedback: 'Phản hồi khi chưa đúng',
  waitFeedback: 'Phản hồi khi chờ', feedback: 'Phản hồi', options: 'Lựa chọn',
};

/** Trải JSON của một phần thành các ô chữ: chỉ chuỗi có nội dung; null (không có ở bản gốc) và số bị bỏ qua. */
export function fragmentFields(json: Record<string, unknown>): FragmentField[] {
  const fields: FragmentField[] = [];
  const visit = (value: unknown, path: FragmentPath, label: string, key: string, index?: number) => {
    if (typeof value === 'string') {
      const suffix = index === undefined ? '' : ` ${index + 1}`;
      fields.push({ path, label: `${label}${suffix}`, value, readOnly: READ_ONLY_KEYS.has(key), multiline: value.length > 60 || key === 'text' });
    } else if (Array.isArray(value)) {
      value.forEach((item, i) => visit(item, [...path, i], LABELS[key] ?? key, key, i));
    } else if (value && typeof value === 'object') {
      Object.entries(value as Record<string, unknown>).forEach(([k, v]) => {
        if (!HIDDEN_KEYS.has(k)) visit(v, [...path, k], `${label ? `${label}: ` : ''}${LABELS[k] ?? k}`, k);
      });
    }
  };
  Object.entries(json).forEach(([k, v]) => { if (!HIDDEN_KEYS.has(k)) visit(v, [k], LABELS[k] ?? k, k); });
  return fields;
}

const valueAt = (json: unknown, path: FragmentPath): unknown =>
  path.reduce<unknown>((cur, key) => (cur && typeof cur === 'object' ? (cur as Record<string | number, unknown>)[key] : undefined), json);

/** Trả bản sao của `json` với ô ở `path` đổi thành `value`; không sửa đối tượng gốc. */
export function setFragmentField(json: Record<string, unknown>, path: FragmentPath, value: string): Record<string, unknown> {
  const write = (node: unknown, rest: FragmentPath): unknown => {
    if (rest.length === 0) return value;
    const [head, ...tail] = rest;
    if (Array.isArray(node)) return node.map((item, i) => (i === head ? write(item, tail) : item));
    return { ...(node as Record<string, unknown>), [head]: write((node as Record<string, unknown>)[head as string], tail) };
  };
  return write(json, path) as Record<string, unknown>;
}

/** Bản gốc (chỉ đọc) đặt trên bản gợi ý (sửa được) cho từng ô. */
export function SuggestionCompare({ suggestion, edited, disabled, onEdit }: {
  suggestion: B.FindingSuggestionDto;
  edited: Record<string, unknown>;
  disabled: boolean;
  onEdit: (next: Record<string, unknown>) => void;
}) {
  return (
    <div className="st-ai-fix-compare">
      {suggestion.explanation && <p className="sub"><b>AI giải thích:</b> {suggestion.explanation}</p>}
      {fragmentFields(edited).map(field => {
        const was = valueAt(suggestion.original, field.path);
        const id = `ai-fix-${suggestion.id}-${field.path.join('-')}`;
        return (
          <div className="field" key={field.path.join('.')}>
            <label className="lbl" htmlFor={id}>{field.label}</label>
            {typeof was === 'string' && was !== field.value && <p className="mod-pre sub"><b>Bản gốc:</b> {was}</p>}
            {field.readOnly ? (
              <p className="mod-pre" id={id}>{field.value}</p>
            ) : field.multiline ? (
              <textarea id={id} className="inp" rows={3} disabled={disabled} value={field.value}
                onChange={event => onEdit(setFragmentField(edited, field.path, event.target.value))} />
            ) : (
              <input id={id} className="inp" disabled={disabled} value={field.value}
                onChange={event => onEdit(setFragmentField(edited, field.path, event.target.value))} />
            )}
          </div>
        );
      })}
    </div>
  );
}
```


Tiếp theo trong cùng file — thẻ chính:

```tsx
export default function FindingAiFixCard({ storyId, finding, onApplied }: {
  storyId: number;
  finding: B.ModerationFindingDto;
  /** Gọi sau khi Áp dụng thành công để panel chọn sẵn "Đã sửa". */
  onApplied: () => void;
}) {
  const [list, setList] = useState<B.FindingSuggestionListDto | null>(null);
  const [edited, setEdited] = useState<Record<number, Record<string, unknown>>>({});
  const [busy, setBusy] = useState(false);

  const load = useCallback(async (signal?: AbortSignal) => {
    const r = await creatorPublicationService.suggestions(storyId, finding.id, signal);
    if (signal?.aborted) return;
    if (r.success && r.data) setList(r.data);
  }, [storyId, finding.id]);

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [load]);

  if (!supportsAiFix(finding.partType)) return null;
  const ready = list?.items.find(item => item.status === 'Ready' && item.suggested) ?? null;
  const used = list?.attemptsUsed ?? 0;
  const max = list?.attemptsMax ?? 3;
  const current = ready ? (edited[ready.id] ?? ready.suggested!) : null;
  const changed = !!ready && JSON.stringify(current) !== JSON.stringify(ready.suggested);

  /** Chạy một thao tác; lỗi 409 (hết lượt, bản nháp đổi…) thì tải lại để số lượt và danh sách đúng. */
  const run = async <T,>(action: () => Promise<{ success: boolean; message?: string; status?: number; data?: T | null }>, ok?: string) => {
    if (busy) return false;
    setBusy(true);
    const r = await action();
    setBusy(false);
    if (r.success) { if (ok) showToast(ok, 'ok'); await load(); return true; }
    showToast(r.message || 'Không thực hiện được.', 'err');
    if (r.status === 409) await load();
    return false;
  };

  const create = () => void run(() => creatorPublicationService.createSuggestion(storyId, finding.id));
  const discard = () => ready && void run(() => creatorPublicationService.discardSuggestion(storyId, ready.id), 'Đã bỏ gợi ý.');
  const apply = async () => {
    if (!ready || !current) return;
    if (!(await confirmDialog('Áp dụng gợi ý này vào bản nháp? Nội dung bản nháp sẽ thay đổi. Bạn vẫn cần gửi duyệt lại sau khi sửa xong.'))) return;
    const done = await run(() => creatorPublicationService.applySuggestion(storyId, ready.id, changed ? current : null), 'Đã áp dụng vào bản nháp.');
    if (done) onApplied();
  };

  return (
    <div className="st-ai-fix">
      <div className="row st-wrap">
        <button type="button" className="btn btn-s" disabled={!canRequestAiFix({ used, max, busy, hasReady: !!ready })} onClick={create}>
          <Sparkles className="ic" />{busy && !ready ? 'AI đang viết…' : 'Gợi ý sửa bằng AI'}
        </button>
        <span className="st-review-meta">{attemptsLabel(used, max)}</span>
      </div>
      {!ready && used >= max && <p className="sub" role="status">Đã hết lượt gợi ý của AI cho mục này, bạn hãy sửa tay nhé.</p>}
      {ready && current && (
        <>
          <SuggestionCompare suggestion={ready} edited={current} disabled={busy} onEdit={next => setEdited(cur => ({ ...cur, [ready.id]: next }))} />
          <div className="row st-wrap">
            <button type="button" className="btn btn-p" disabled={busy} onClick={() => void apply()}><Check className="ic" />Áp dụng vào bản nháp</button>
            <button type="button" className="btn btn-g" disabled={busy} onClick={discard}><X className="ic" />Bỏ gợi ý</button>
          </div>
        </>
      )}
    </div>
  );
}
```

Chạy lại test Step 3 → xanh.

- [ ] **Step 5: Gắn vào `CreatorFindingsPanel`**

Thêm import: `import FindingAiFixCard, { supportsAiFix } from './FindingAiFix';`. Trong nhánh `readOnly ? … : (<>…</>)`, ngay trước `<div className="seg" role="radiogroup" …>`:

```tsx
{supportsAiFix(finding.partType) && (
  <FindingAiFixCard
    storyId={storyId}
    finding={finding}
    onApplied={() => setDrafts(cur => (cur[finding.id]?.response ? cur : { ...cur, [finding.id]: { ...draft, response: 'Fixed' } }))}
  />
)}
```

(`draft` là biến cùng tên trong vòng `map` hiện có.) Không đổi gì khác trong file.

- [ ] **Step 6: Kiểm tra**

Trong `E:\Capstone\AI_Storytelling_Frontend\src`:

```
npx vitest run tests/unit/staff/findingAiFix.test.tsx tests/unit/staff/moderationFindings.test.tsx
npm run lint
npm run typecheck:strict
```

Kỳ vọng: test mới và test cũ xanh; lint và typecheck không có lỗi mới (so với trước khi sửa: chạy `git stash` không dùng; chỉ so với lỗi sẵn có trong file khác).


---

## Task 8: Tài liệu test API + kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):** Thêm vào trang hướng dẫn test API hiện có (`moderation-findings-api-test-guide.html`) một mục mới "Task 11 — AI gợi ý sửa từng mục lỗi": mô tả bốn API mới, các bước hệ thống kiểm, và danh sách test case (đúng / lỗi / biên) với kết quả mong đợi ghi đúng mã HTTP và câu tiếng Việt thật mà code trả. Sau đó chạy lại toàn bộ build và test của Backend (Core + AI) và Frontend, rà soát `git status` để chắc chắn chỉ có các file đã nêu thay đổi, rồi mở trang hướng dẫn trong trình duyệt để xem có lỗi console hay không.

**Cần thêm / còn thiếu:**
- Đã có: trang `docs/api/moderation-findings-api-test-guide.html` dựng từ template (CLAUDE.md §13) với `STEPS` t4–t10, `SEEDAPI`, `VAR_DEFS`, `CONTROLLER_ROUTES`, hằng `CRE`, `MOD1`, `J()`, `A()`, `P()`, `E_NOT_EDITABLE`; hai khóa localStorage đã đúng tên chức năng.
- Cần thêm: một phần tử `STEPS` mới `id: "t11"`; bốn mục `SEEDAPI`; một dòng `VAR_DEFS` (`SUGGESTION_ID`); hai dòng `CONTROLLER_ROUTES`; cập nhật dòng "Thứ tự chạy" và câu mô tả đầu trang (chỉ chữ, không đụng engine).
- Còn thiếu / ngoài phạm vi: trang này nằm trong `.gitignore` (`/docs/api/*`) nên **không vào commit**; test case "ok" cần AI thật chạy nên nội dung gợi ý không cố định, chỉ kiểm hình dạng và quy tắc; không thêm test tự động tích hợp gọi AI thật.

**Files:**
- Modify (không vào git): `docs/api/moderation-findings-api-test-guide.html` — chỉ phần dữ liệu `<script>` tới dòng `HẾT PHẦN DỮ LIỆU`, thêm `<li>`/chữ ở đầu trang (`<p class="sub">` ngay dưới `<h1>` và dòng "Lưu ý thứ tự" trong `#chung`).

**Interfaces:**
- Consumes: bốn endpoint Task 6, mã lỗi Task 4, bộ seed `Database/Seed` (truyện 14, mục 21, phiên bản 19, mục lỗi 3–6 sau Task 4).
- Produces: step `t11` trong trang hướng dẫn.

- [ ] **Step 1: Xác minh dữ liệu seed trước khi viết kết quả mong đợi**

Chạy (không in chuỗi kết nối): đọc lại các dòng seed của truyện 14 và phiên bản 19 để chắc chắn `Content` của phiên bản 19 chứa `ngọn đèn an toàn` **đúng một lần** và truyện 14 chưa có `StoryScene` ở bản nháp:

```
grep -rn "ngọn đèn an toàn" Database/Seed | head
grep -rn "StoryVersions\|story_versions" Database/Seed | grep -n " 19\b" | head
```

Nếu `Content` của phiên bản 19 lặp câu trích hai lần, đổi câu trích trong test sang một đoạn chỉ xuất hiện một lần (và sửa `FINDING_SAMPLE`/`SEEDAPI` của trang cho khớp) — kết quả mong đợi phải tính từ dữ liệu thật, không đoán.

- [ ] **Step 2: Thêm bước `t11` vào `STEPS`** (sau phần tử `t10`, trước dấu `]` đóng mảng)

Hằng số thông điệp dùng riêng cho bước này, thêm ngay sau `E_UNANSWERED` ở khối hằng số:

```js
const M_AI_NOT_SUPPORTED = "Loại phần này chưa hỗ trợ AI gợi ý sửa. Bạn hãy sửa tay nhé.";
const M_AI_EXHAUSTED = "Đã dùng hết lượt gợi ý của AI cho mục này. Bạn hãy sửa tay nhé.";
const M_AI_QUOTE = "Không xác định được đoạn bị đánh dấu trong nội dung hiện tại. Bạn hãy sửa tay nhé.";
const M_AI_UNAVAILABLE = "AI chưa phản hồi được lúc này. Bạn thử lại sau hoặc sửa tay nhé.";
const M_AI_REVISION = "Hãy tạo bản chỉnh sửa mới (chưa gửi duyệt) trước khi nhờ AI gợi ý.";
const M_AI_TARGET = "Phần này đã bị chỉnh sửa, hãy sửa tay";
const M_AI_SAFETY = "AI chưa tạo được gợi ý phù hợp, hãy sửa tay";
const M_AI_INVALID = "AI trả về kết quả chưa dùng được. Bạn thử lại nhé.";
const M_SAFETY_SCORE = "Nội dung chưa đạt mức an toàn tối thiểu cho lứa tuổi đã chọn.";
const E_AI_NOT_SUPPORTED = `400 "${M_AI_NOT_SUPPORTED}" kèm errors = ["AI_FIX_PART_NOT_SUPPORTED"]`;
const E_AI_EXHAUSTED = `409 "${M_AI_EXHAUSTED}" kèm errors = ["AI_FIX_ATTEMPTS_EXHAUSTED"]`;
const E_AI_QUOTE = `409 "${M_AI_QUOTE}" kèm errors = ["AI_FIX_QUOTE_NOT_FOUND"]`;
const E_AI_REVISION = `409 "${M_AI_REVISION}" kèm errors = ["AI_FIX_REVISION_REQUIRED"]`;
const E_AI_TARGET = `409 "${M_AI_TARGET}" kèm errors = ["AI_FIX_TARGET_CHANGED"]`;
const E_AI_SAFETY = `409 "${M_AI_SAFETY}" kèm errors = ["AI_FIX_SAFETY_REJECTED"]`;
const E_AI_UNAVAILABLE = `503 "${M_AI_UNAVAILABLE}" (không có errors; AI_FIX_UNAVAILABLE là message gốc)`;
const E_AI_INVALID = `502 "${M_AI_INVALID}" (AI_OUTPUT_INVALID, không tính lượt)`;
const SUG = "/api/v1/creator/stories/14/findings/3/ai-suggestions";
```

Phần tử step:

```js
{
  id: "t11", title: "Task 11 — AI gợi ý sửa từng mục lỗi",
  desc: "Creator bấm Gợi ý sửa bằng AI cho một mục lỗi của lần yêu cầu sửa mới nhất (đoạn văn, tiêu đề/bài học, từ vựng, câu hỏi, tương tác nghe). AI viết lại đúng phần bị đánh dấu; tối đa 3 lượt mỗi mục (cấu hình Moderation:AiFix). Tạo gợi ý chỉ lưu một dòng, KHÔNG đổi nội dung; chỉ Áp dụng mới ghi vào bản nháp (bản chưa gửi duyệt) và vẫn phải gửi duyệt lại, Moderator vẫn duyệt như thường.",
  flow: [
    "Chạy sau Task 4 (mục 21 ChangesRequested, mục lỗi 3–6 của truyện 14) và cần AI service đang chạy với khóa LLM hợp lệ cho các test \"Đúng\". Các test lỗi không cần AI thật.",
    "creator_demo tạo bản chỉnh sửa: POST /api/v1/creator/stories/14/revisions với { \"sourceVersionId\": 19 } (xem Task 9). Nếu truyện 14 đã được dùng ở bước khác, dùng truyện 21 sau Task 5 (mục lỗi FINDING_REPORT_1) và đổi đường dẫn tương ứng.",
    "Trước khi có bản chỉnh sửa, mọi lệnh tạo gợi ý trả 409 AI_FIX_REVISION_REQUIRED (chạy test này TRƯỚC khi tạo bản chỉnh sửa).",
    "Chạy test Đúng tạo gợi ý (mục lỗi 3), xem danh sách, rồi Áp dụng hoặc Bỏ. Lượt đã tạo (kể cả Bỏ, kể cả bị chặn an toàn) luôn tính; AI lỗi hoặc trả sai khuôn thì không tính lượt.",
    "Thứ tự trong bước: lỗi chưa có bản nháp → tạo bản chỉnh sửa → tạo gợi ý → danh sách → Bỏ → tạo lần 2 → Áp dụng → tạo tới hết 3 lượt → lỗi hết lượt."
  ],
  apis: [
  { m: "POST", p: "/api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions", role: "ContentCreator (chủ truyện)",
    what: "Nhờ AI viết lại phần bị đánh dấu của một mục lỗi. Lưu một gợi ý ở trạng thái Ready (hoặc SafetyRejected nếu không an toàn). Không đổi nội dung truyện.",
    detail: [
      ["Hệ thống kiểm lần lượt", [
        "Creator Active, là tác giả truyện, truyện không bị khóa → nếu không: 403 / 404.",
        "Mục lỗi thuộc truyện này → nếu không: 404; mục lỗi không thuộc lần yêu cầu sửa mới nhất → 409 FINDING_NOT_EDITABLE.",
        "Loại phần nằm trong scene_text, metadata, vocabulary, quiz, listening → nếu không (scene_image, scene_audio, cover…): 400 AI_FIX_PART_NOT_SUPPORTED.",
        "Số lượt đã dùng (mọi gợi ý đã lưu của mục lỗi, mọi trạng thái) < tối đa (mặc định 3) → nếu không: 409 AI_FIX_ATTEMPTS_EXHAUSTED, không gọi AI.",
        "Có bản nháp: phiên bản hiện hành khác phiên bản Moderator đã xem, chưa gửi duyệt, chưa có yêu cầu duyệt → nếu không: 409 AI_FIX_REVISION_REQUIRED.",
        "Phần gốc: lấy từ phiên bản Moderator đã xem (scene_text: câu trích hoặc cả cảnh). Câu trích không có trong cảnh gốc hoặc xuất hiện nhiều lần trong bản nháp: 409 AI_FIX_QUOTE_NOT_FOUND. Phần đó trong bản nháp đã khác bản gốc (Creator đã sửa) hoặc bản nháp đã có cảnh: 409 AI_FIX_TARGET_CHANGED."]],
      ["Xử lý", [
        "Gửi AI (ngoài transaction, tối đa ExecutionBudgetSeconds, mặc định 60 giây): phần gốc, ghi chú Moderator, mức lỗi + lý do An toàn, tiêu đề, dàn ý, chữ trước/sau đoạn, độ tuổi.",
        "AI lỗi / hết giờ: 503 AI_FIX_UNAVAILABLE. AI trả sai khuôn hoặc không đổi gì: 502 AI_OUTPUT_INVALID. Cả hai không lưu dòng nào nên không mất lượt.",
        "Kiểm tra an toàn riêng phần được viết lại: từ bị chặn rồi AI chấm điểm (ngưỡng CreatorAuthoring GenerationSafetyScoreThreshold, mặc định 90). Không đạt: lưu dòng SafetyRejected (không lưu nội dung), tính một lượt, trả 409 AI_FIX_SAFETY_REJECTED.",
        "Lưu dòng Ready trong transaction có khóa theo truyện (đếm lại lượt trong khóa)."]],
      ["Kết quả", ["data: id, findingId, partType, partId, status = \"Ready\", original, suggested, explanation, createdAt, appliedAt = null."]]
    ],
    warn: "Test Đúng gọi AI thật: nội dung suggested thay đổi mỗi lần. Chỉ kiểm hình dạng (ví dụ scene_text có đúng một khóa text, khác original) và các quy tắc.",
    body: null,
    resp: J({ success: true, message: "Thao tác thành công.", data: { id: 1, findingId: 3, partType: "scene_text", partId: 19, status: "Ready", original: { text: "ngọn đèn an toàn" }, suggested: { text: "chiếc đèn nhỏ ấm áp" }, explanation: "Mô tả rõ hơn vị trí đặt đèn.", createdAt: "2026-12-21T08:00:00Z", appliedAt: null }, errors: null }),
    tests: [
      ["neg", "Chưa có bản chỉnh sửa (bản hiện hành vẫn là phiên bản Moderator đã xem)", E_AI_REVISION, `${CRE}. POST ${SUG} (chạy TRƯỚC khi gọi revisions).`],
      ["ok", "Mục lỗi 3 (scene_text, có câu trích), đã có bản chỉnh sửa", `200; data.status = "Ready", data.original.text = câu trích đã lưu (không phải cả cảnh), data.suggested.text khác original.text và không rỗng, data.explanation có chữ (tối đa 500 ký tự), appliedAt = null. Nội dung bản nháp chưa đổi (GET /api/v1/creator/stories/14/... hoặc SQL SELECT "Content" FROM story_versions WHERE "Id" = <bản nháp>). Danh sách lượt của mục 3 có 1 dòng.`, `${CRE}. POST ${SUG} (sau khi POST /api/v1/creator/stories/14/revisions với { "sourceVersionId": 19 }).`],
      ["ok", "Tạo lần 2 sau khi Bỏ lần 1", `200; data.id mới, attemptsUsed trong danh sách = 2.`, `${CRE}. POST ${SUG} (sau khi Bỏ gợi ý đầu).`],
      ["edge", "Mục lỗi scene_text KHÔNG có câu trích (cả cảnh)", `200; data.original.text = toàn bộ chữ của cảnh gốc; suggested.text khác. Chỉ dùng một mục không có quote (tự dựng bằng Task 4 trên bộ seed khác) nếu truyện 14 không có.`, `${CRE}. POST /api/v1/creator/stories/14/findings/<FINDING_NO_QUOTE>/ai-suggestions`],
      ["ok", "Các loại khác (metadata / vocabulary / quiz / listening)", `200; original và suggested cùng hình dạng với loại phần: metadata { title, lesson }, vocabulary { term (giữ nguyên), definition, example }, quiz { type (giữ nguyên), question, choices (cùng số lựa chọn), correctAnswer thuộc choices, hint, explanation }, listening { prompt, hint, …, options (cùng số lượng và sortOrder) }. Trường trống ở bản gốc vẫn trống.`, `${CRE}. POST /api/v1/creator/stories/14/findings/<FINDING_ID_CUA_LOAI>/ai-suggestions (dùng mục lỗi loại tương ứng dựng bằng Task 4 trên bộ seed có từ vựng / quiz).`],
      ["neg", "Mục lỗi ảnh (scene_image, mục 4)", E_AI_NOT_SUPPORTED, `${CRE}. POST /api/v1/creator/stories/14/findings/4/ai-suggestions`],
      ["neg", "Mục lỗi âm thanh (scene_audio, mục 5)", E_AI_NOT_SUPPORTED, `${CRE}. POST /api/v1/creator/stories/14/findings/5/ai-suggestions`],
      ["neg", "Mục lỗi ảnh bìa (cover, mục 6)", E_AI_NOT_SUPPORTED, `${CRE}. POST /api/v1/creator/stories/14/findings/6/ai-suggestions`],
      ["neg", "Hết 3 lượt (Ready, Bỏ, Áp dụng hay SafetyRejected đều tính)", E_AI_EXHAUSTED + "; không gọi AI (AI service không nhận request)", `${CRE}. POST ${SUG} (lần thứ 4 của mục 3).`],
      ["neg", "Creator đã tự sửa đúng đoạn bị đánh dấu trong bản nháp", E_AI_TARGET, `${CRE}. Sửa Content của bản nháp để câu trích không còn nguyên văn (SQL UPDATE story_versions SET "Content" = replace("Content", 'ngọn đèn an toàn', 'chiếc đèn') WHERE "Id" = <bản nháp>), rồi POST ${SUG}.`],
      ["neg", "Câu trích xuất hiện hai lần trong bản nháp", E_AI_QUOTE, `${CRE}. Nối thêm câu trích vào cuối Content bản nháp bằng SQL, rồi POST ${SUG}.`],
      ["neg", "Bản nháp đã gửi duyệt / đã có yêu cầu duyệt", E_AI_REVISION, `${CRE}. Sau POST /api/v1/PublicStorySubmission/submit cho bản nháp, gọi POST ${SUG}.`],
      ["neg", "Mục lỗi của lần yêu cầu sửa cũ (không còn là vòng mới nhất)", E_NOT_EDITABLE, `${CRE}. Sau khi Moderator yêu cầu sửa lần hai (Task 6), gọi POST với id mục lỗi vòng 1.`],
      ["neg", "AI service tắt hoặc hết giờ", E_AI_UNAVAILABLE + "; danh sách vẫn đúng số lượt (không tăng)", `${CRE}. Tắt AI service rồi POST ${SUG}.`],
      ["neg", "AI trả sai khuôn hoặc không đổi gì", E_AI_INVALID, `${CRE}. Cần giả lập AI trả {"text":"  "} (xem test tự động FragmentRewrite_* ở Task 3); không có cách tự nhiên trên DB thật.`],
      ["neg", "Gợi ý không an toàn (từ bị chặn hoặc điểm dưới 90)", E_AI_SAFETY + "; danh sách có 1 dòng status = \"SafetyRejected\", suggested = null, attemptsUsed tăng 1", `${CRE}. Cần giả lập kết quả không an toàn (xem test tự động Create_WhenSafetyFails_*).`],
      ["neg", "Mục lỗi của truyện khác (findingId 3 nhưng storyId 17)", `404 (thông điệp NotFound chung, kiểm bằng một lần gọi thật vì thông điệp phụ thuộc EntityNames)`, `${CRE}. POST /api/v1/creator/stories/17/findings/3/ai-suggestions`],
      ["neg", "Truyện của người khác (truyện 1)", `404 "Không tìm thấy truyện. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập."`, `${CRE}. POST /api/v1/creator/stories/1/findings/3/ai-suggestions`],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "GET", p: "/api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions", role: "ContentCreator (chủ truyện)",
    what: "Các lượt gợi ý của một mục lỗi (cũ → mới) và số lượt đã dùng / tối đa. Không yêu cầu bản nháp.",
    detail: [
      ["Kết quả", ["data.items[]: id, findingId, partType, partId, status (Ready / Applied / Discarded / SafetyRejected), original, suggested (null khi SafetyRejected), explanation, createdAt, appliedAt.", "data.attemptsUsed = số dòng đã lưu (mọi trạng thái); data.attemptsMax = cấu hình Moderation:AiFix:MaxAttemptsPerFinding (mặc định 3, kẹp 1–10)."]]
    ],
    resp: J({ success: true, message: "Thao tác thành công.", data: { items: [{ id: 1, findingId: 3, partType: "scene_text", partId: 19, status: "Ready", original: { text: "ngọn đèn an toàn" }, suggested: { text: "chiếc đèn nhỏ ấm áp" }, explanation: "Mô tả rõ hơn vị trí đặt đèn.", createdAt: "2026-12-21T08:00:00Z", appliedAt: null }], attemptsUsed: 1, attemptsMax: 3 }, errors: null }),
    tests: [
      ["ok", "Mục lỗi 3 sau một lượt tạo", `200; items có 1 dòng status = "Ready", attemptsUsed = 1, attemptsMax = 3.`, `${CRE}. GET ${SUG}`],
      ["ok", "Mục lỗi chưa có gợi ý nào", `200; items = [], attemptsUsed = 0, attemptsMax = 3.`, `${CRE}. GET /api/v1/creator/stories/14/findings/4/ai-suggestions`],
      ["edge", "Lượt bị chặn an toàn", `200; dòng đó có status = "SafetyRejected", suggested = null, explanation = null (không bao giờ lộ nội dung bị chặn); attemptsUsed vẫn tính dòng này.`, `${CRE}. GET ${SUG} (sau test SafetyRejected).`],
      ["neg", "Mục lỗi của truyện khác", `404 (thông điệp NotFound chung)`, `${CRE}. GET /api/v1/creator/stories/17/findings/3/ai-suggestions`],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "POST", p: "/api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/apply", role: "ContentCreator (chủ truyện)",
    what: "Áp dụng gợi ý (hoặc bản Creator tự chỉnh) vào bản nháp. Đây là bước duy nhất ghi nội dung. Không gửi duyệt và không tự đánh dấu mục lỗi là Đã sửa.",
    detail: [
      ["Body (tùy chọn)", ["{} hoặc không có body: dùng đúng gợi ý của AI.", "editedJson: bản Creator tự chỉnh, cùng hình dạng với data.suggested. Được kiểm lại đúng luật như gợi ý của AI (từ vựng/loại câu hỏi giữ nguyên, số lựa chọn giữ nguyên, đáp án thuộc lựa chọn…) → sai: 400 với câu tiếng Việt nêu lý do; từ bị chặn hoặc AI chấm không đạt: 400 CONTENT_SAFETY_SCORE_NOT_MET."]],
      ["Hệ thống kiểm lần lượt", [
        "Quyền như Create; gợi ý thuộc mục lỗi của truyện này → nếu không: 404.",
        "Gợi ý đang Ready, mục lỗi còn trong lần yêu cầu sửa mới nhất → nếu không (Applied / Discarded / SafetyRejected / vòng cũ): 409 FINDING_NOT_EDITABLE.",
        "Bản nháp còn hợp lệ (hiện hành, chưa gửi duyệt): nếu không 409 AI_FIX_REVISION_REQUIRED. Phần bị đánh dấu trong bản nháp còn đúng như lúc tạo gợi ý: nếu không (hoặc bản nháp đã có cảnh) 409 AI_FIX_TARGET_CHANGED.",
        "Chữ cuối cùng qua kiểm luật theo ngữ cảnh truyện (tương tác nghe dùng ListeningInteractionRules.ValidateText; từ vựng còn nằm trong truyện) và kiểm tra an toàn: AI chấm lại CHỈ khi Creator đã chỉnh tay."]],
      ["Xử lý (một transaction, khóa theo truyện)", [
        "scene_text: thay đúng đoạn (giữ khoảng trắng đầu/cuối), dời câu trích của học liệu theo chỗ sửa, EditType = AiRefined, tính lại độ đọc, đồng bộ Story.Content, đổi AuthoringRevisionToken.",
        "metadata: cập nhật tiêu đề/bài học của bản nháp và Story.Title / MoralLesson. vocabulary / quiz: cập nhật dòng cùng thứ tự trong bản nháp (quiz giữ nguyên phản hồi từng lựa chọn). listening: cập nhật chữ rồi tắt media cũ của tương tác.",
        "Gợi ý chuyển Applied, AppliedVersionId = id bản nháp, AppliedAt = giờ hiện tại. Phiên bản Moderator đã xem KHÔNG đổi."]],
      ["Kết quả", ["data: gợi ý với status = \"Applied\", suggested = nội dung đã ghi."]]
    ],
    body: J({ editedJson: { text: "chiếc đèn nhỏ đặt xa rèm cửa" } }),
    resp: J({ success: true, message: "Thao tác thành công.", data: { id: 1, findingId: 3, partType: "scene_text", partId: 19, status: "Applied", original: { text: "ngọn đèn an toàn" }, suggested: { text: "chiếc đèn nhỏ đặt xa rèm cửa" }, explanation: "Mô tả rõ hơn vị trí đặt đèn.", createdAt: "2026-12-21T08:00:00Z", appliedAt: "2026-12-21T08:05:00Z" }, errors: null }),
    tests: [
      ["ok", "Áp dụng đúng gợi ý của AI (không body)", `200; status = "Applied", appliedAt có giá trị. SQL: SELECT "Content" FROM story_versions WHERE "Id" = <bản nháp> → câu trích đã được thay bằng suggested.text, phần còn lại của Content giữ nguyên; phiên bản 19 không đổi; moderation_finding_suggestions.AppliedVersionId = id bản nháp.`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply`, "{}"],
      ["ok", "Áp dụng bản Creator tự chỉnh", `200; Content bản nháp chứa đúng chữ trong editedJson.text; suggestedJson trong DB = bản đã chỉnh.`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply với { "editedJson": { "text": "chiếc đèn nhỏ đặt xa rèm cửa" } }`],
      ["neg", "editedJson để trống chữ", `400 kèm câu tiếng Việt "Đoạn văn mới không được để trống."; bản nháp không đổi, gợi ý vẫn Ready.`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply với { "editedJson": { "text": "   " } }`],
      ["neg", "editedJson giống hệt bản gốc", `400 "AI chưa thay đổi nội dung nào."`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply với { "editedJson": { "text": "ngọn đèn an toàn" } }`],
      ["neg", "editedJson không phải đối tượng", `400 "Nội dung chỉnh sửa không hợp lệ."`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply với { "editedJson": [1, 2] }`],
      ["neg", "editedJson chứa từ bị chặn / điểm an toàn thấp", `400 "${M_SAFETY_SCORE}" (CONTENT_SAFETY_SCORE_NOT_MET); bản nháp không đổi.`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply với một editedJson.text chứa từ trong BlockedTopics của truyện (xem dữ liệu seed của truyện).`],
      ["neg", "Đã áp dụng rồi", E_NOT_EDITABLE, `${CRE}. Gọi Apply lần hai với cùng <SUGGESTION_ID>.`],
      ["neg", "Gợi ý đã Bỏ", E_NOT_EDITABLE, `${CRE}. Bỏ rồi gọi Apply cùng id.`],
      ["neg", "Gợi ý SafetyRejected", E_NOT_EDITABLE, `${CRE}. Apply id của dòng SafetyRejected.`],
      ["neg", "Creator sửa tay đoạn đó sau khi AI gợi ý", E_AI_TARGET + "; gợi ý vẫn Ready", `${CRE}. Sau khi tạo gợi ý, UPDATE Content bản nháp để câu trích không còn nguyên văn, rồi Apply.`],
      ["neg", "Bản nháp đã gửi duyệt sau khi tạo gợi ý", E_AI_REVISION, `${CRE}. Submit bản nháp rồi Apply.`],
      ["neg", "Gợi ý của truyện khác", `404 (thông điệp NotFound chung)`, `${CRE}. POST /api/v1/creator/stories/17/ai-suggestions/<SUGGESTION_ID>/apply`],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "POST", p: "/api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/discard", role: "ContentCreator (chủ truyện)",
    what: "Bỏ một gợi ý đang Ready. Không đổi nội dung truyện; lượt đã dùng vẫn tính.",
    detail: [
      ["Hệ thống kiểm lần lượt", ["Quyền như Apply. Ready → Discarded. Đã Discarded: trả lại chính nó (idempotent). Applied / SafetyRejected: 409 FINDING_NOT_EDITABLE."]],
      ["Kết quả", ["data: gợi ý với status = \"Discarded\"."]]
    ],
    resp: J({ success: true, message: "Thao tác thành công.", data: { id: 1, findingId: 3, partType: "scene_text", partId: 19, status: "Discarded", original: { text: "ngọn đèn an toàn" }, suggested: { text: "chiếc đèn nhỏ ấm áp" }, explanation: "Mô tả rõ hơn vị trí đặt đèn.", createdAt: "2026-12-21T08:00:00Z", appliedAt: null }, errors: null }),
    tests: [
      ["ok", "Bỏ gợi ý Ready", `200; status = "Discarded"; Content bản nháp không đổi; GET danh sách vẫn attemptsUsed = số dòng (không giảm).`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/discard`],
      ["edge", "Bỏ lần hai cùng gợi ý", `200; status = "Discarded" (idempotent).`, `${CRE}. POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/discard`],
      ["neg", "Gợi ý đã Applied", E_NOT_EDITABLE, `${CRE}. Bỏ một gợi ý đã Áp dụng.`],
      ["neg", "Gợi ý của truyện khác", `404 (thông điệp NotFound chung)`, `${CRE}. POST /api/v1/creator/stories/17/ai-suggestions/<SUGGESTION_ID>/discard`],
      ["neg", "Gọi bằng token Moderator", "403 (body rỗng)"],
      ["neg", "Không gửi token", "401"]
    ] },
  { m: "POST", p: "(tài liệu) POST /api/ai/story-content/fragment-rewrite (AI service, chỉ nội bộ Core gọi)", role: "Nội bộ (Core → AI)",
    what: "Endpoint của AI service mà Core gọi. Không dùng trực tiếp trong trình duyệt; kiểm tra bằng test tự động và, khi cần, bằng Swagger của AI service.",
    tests: [
      ["ok", "Test tự động của AI service", `Tất cả test FragmentRewrite_* xanh: lược đồ theo loại phần, prompt nêu câu trích và ghi chú, từ chối trường lạ, thử lại khi JSON sai, giới hạn giải thích 500 ký tự.`, `Chạy: dotnet test tests/StoryPlatform.AI.IntegrationTests --filter "FullyQualifiedName~FragmentRewrite"`],
      ["neg", "partType không hỗ trợ", `400 (ArgumentException của handler).`, `Swagger của AI service: POST /api/ai/story-content/fragment-rewrite với partType = "cover".`]
    ] }
  ]
}
```

Lưu ý khi dán vào trang: (1) phần tử trên đặt **sau dấu phẩy** của phần tử `t10`; (2) nếu engine yêu cầu `body` là chuỗi, thay `body: null` của API Create bằng `body: "{}"` hoặc bỏ khóa `body`; (3) test dùng `<SUGGESTION_ID>` và `<FINDING_NO_QUOTE>`/`<FINDING_ID_CUA_LOAI>`: dùng cơ chế `<TÊN>` của trang, khai báo ở `VAR_DEFS` bên dưới (hai id còn lại ghi là "chỉ có khi dựng bộ seed riêng").

- [ ] **Step 3: `SEEDAPI`, `VAR_DEFS`, `CONTROLLER_ROUTES`, chữ đầu trang**

Thêm vào cuối mảng `SEEDAPI` (trước `];`):

```js
  ["=POST /api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions", { as: "creator_demo", url: "POST /api/v1/creator/stories/14/findings/3/ai-suggestions", note: "Sau Task 4 và sau khi tạo bản chỉnh sửa truyện 14 (revisions với sourceVersionId = 19). Tối đa 3 lượt mỗi mục lỗi; cần AI service chạy." }],
  ["=GET /api/v1/creator/stories/{storyId}/findings/{findingId}/ai-suggestions", { as: "creator_demo", url: "GET /api/v1/creator/stories/14/findings/3/ai-suggestions", note: "Danh sách lượt gợi ý và số lượt đã dùng của mục lỗi 3." }],
  ["=POST /api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/apply", { as: "creator_demo", url: "POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/apply", body: J({ editedJson: { text: "chiếc đèn nhỏ đặt xa rèm cửa" } }), note: "Bỏ editedJson (gửi {}) để dùng đúng gợi ý của AI." }],
  ["=POST /api/v1/creator/stories/{storyId}/ai-suggestions/{suggestionId}/discard", { as: "creator_demo", url: "POST /api/v1/creator/stories/14/ai-suggestions/<SUGGESTION_ID>/discard", note: "Bỏ vẫn tính một lượt." }],
```

Thêm vào `VAR_DEFS`:

```js
  ["SUGGESTION_ID", "1", "Id gợi ý đầu tiên tạo ở Task 11 (đọc từ data.id của lần tạo, hoặc từ GET danh sách)"],
  ["FINDING_NO_QUOTE", "<id>", "Mục lỗi scene_text không có câu trích (chỉ có khi dựng thêm bằng Task 4)"],
  ["FINDING_ID_CUA_LOAI", "<id>", "Mục lỗi loại metadata / vocabulary / quiz / listening (chỉ có khi dựng thêm bằng Task 4 trên bộ seed có học liệu)"],
```

Thêm vào mảng nối của `CONTROLLER_ROUTES`:

```js
  ["/api/v1/creator/stories/{}/findings/{}/ai-suggestions", "CreatorPublicationController"],
  ["/api/v1/creator/stories/{}/ai-suggestions/{}", "CreatorPublicationController"]
```

(nhớ thêm dấu phẩy sau phần tử cuối hiện có). Cập nhật chữ (không đụng engine): dòng "Thứ tự chạy cả trang" trong `flow` của `t4` và `<li><b>Lưu ý thứ tự:</b>` thêm `→ Task 11` sau Task 10, và `<p class="sub">` dưới `<h1>`: "Task 4–9" → "Task 4–11" kèm "AI gợi ý sửa từng mục lỗi". Không đổi hai khóa localStorage (đã là `moderation-findings-guide-vars` / `-checks`).

- [ ] **Step 4: Kiểm tra trang trong trình duyệt** (CLAUDE.md §13.7)

Mở `E:\Capstone\AI_Storytelling_Backend\docs\api\moderation-findings-api-test-guide.html` bằng `mcp__Claude_Browser__preview_start` hoặc `navigate` (`file:///E:/Capstone/AI_Storytelling_Backend/docs/api/moderation-findings-api-test-guide.html`), rồi:
- `read_console_messages` (chỉ lỗi): kỳ vọng không có lỗi.
- Đếm khối API và test case: so với số trước khi sửa cộng 5 API và số test case mới (4 API Core + 1 mục tài liệu AI; tổng test mới = số dòng test đã thêm). Dùng `javascript_tool` đọc `STEPS.reduce((n, s) => n + s.apis.length, 0)` và tổng `tests.length`.
- Mở API Create / Apply: kiểm request JSON dựng ra đúng tài khoản `creator_demo`, đúng URL `/api/v1/creator/stories/14/findings/3/ai-suggestions`, và body Apply có `editedJson`.
- Tìm kiếm `ai-suggestions` trong ô tìm API: hiện 4 khối + mục tài liệu.

- [ ] **Step 5: Build và test toàn bộ**

```
dotnet build --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.UnitTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.IntegrationTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.AI.UnitTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
dotnet test tests/StoryPlatform.AI.IntegrationTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts
```

Kỳ vọng: 0 lỗi build; mọi test xanh **trừ** các thất bại đã biết do môi trường khi dùng thư mục artifacts ngoài repo: (a) test tìm `StoryPlatform.sln` từ thư mục build, (b) `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`. Với hai trường hợp này chạy lại bằng thư mục artifacts tạm **trong repo** rồi xóa thư mục đó ngay sau khi chạy (ví dụ `--artifacts-path artifacts-verify`, rồi `Remove-Item -Recurse artifacts-verify`; đảm bảo thư mục không còn trong `git status`). Mọi thất bại khác phải được điều tra, không bỏ qua; nêu rõ trong báo cáo cuối nếu còn.

Test tích hợp EF (`FindingSuggestion_MapsTableStringStatusJsonbAndIndex`) cần PostgreSQL thử nghiệm đang chạy như các test tích hợp cũ; nếu môi trường không có DB thì ghi rõ "chưa chạy được vì thiếu DB" thay vì báo xanh.

Frontend (trong `E:\Capstone\AI_Storytelling_Frontend\src`):

```
npm test
npm run lint
npm run typecheck:strict
```

Kỳ vọng: toàn bộ xanh, không lỗi lint/type mới.

- [ ] **Step 6: Rà soát git trước khi báo xong** (CLAUDE.md §2.7)

```
git -C E:/Capstone/AI_Storytelling_Backend status --short
git -C E:/Capstone/AI_Storytelling_Backend diff --stat
git -C E:/Capstone/AI_Storytelling_Frontend status --short
```

Kỳ vọng Backend: chỉ các file trong bảng "File Structure" ở trên (cộng file spec/plan chưa theo dõi đã có từ trước); `models.json` vẫn là file chưa theo dõi có sẵn và **không bị đụng**; không có `appsettings*.json` nào đổi ngoài khối `AiFix` đã thêm ở Task 1 (kiểm bằng `git diff -- src/Core/StoryPlatform.Api/appsettings.json`, không in nội dung nhạy cảm); không còn thư mục `artifacts-verify`/`bin`/`obj` ngoài `.gitignore`. Trang hướng dẫn API không hiện trong `git status` (bị ignore) — đó là bình thường. Kỳ vọng Frontend: chỉ 5 file ở Task 7. Không commit: chờ người dùng yêu cầu.

---

## Tự rà soát: ánh xạ spec → Task

| Mục của spec (`2026-12-21-moderation-ai-fix-design.md`) | Task |
|---|---|
| Phạm vi: 5 loại phần (scene_text, metadata, vocabulary, quiz, listening); ảnh/âm thanh/bìa dùng thông báo "chưa hỗ trợ" | 3 (lược đồ theo loại), 4 (`FindingFragments`, `AI_FIX_PART_NOT_SUPPORTED`), 7 (`supportsAiFix`) |
| Bảng `moderation_finding_suggestions`, trạng thái Ready/Applied/Discarded/SafetyRejected | 1 |
| Cấu hình lượt tối đa (mặc định 3) và ngân sách thời gian | 1 (`AiFixOptions`), 4 (dùng), 8 (tài liệu) |
| Endpoint AI nội bộ `fragment-rewrite`, hợp đồng + client | 2, 3 |
| Tạo gợi ý: kiểm quyền, vòng mới nhất, loại phần, lượt, bản nháp, vị trí; không đổi nội dung | 4 |
| Ánh xạ cảnh theo câu trích / cả cảnh (spec nói theo thứ tự cảnh; thực tế bản nháp chưa có cảnh) | 4 (xem mục "Sai lệch" #1) |
| Kiểm khuôn đầu ra theo loại (đáp án thuộc lựa chọn, số lựa chọn, từ vựng giữ nguyên, tương tác nghe) | 4 (`FindingFragments.Normalize`, `CheckInContext`) |
| Kiểm tra an toàn (từ bị chặn + AI chấm + ngưỡng), lưu SafetyRejected không lộ nội dung | 4 (Create), 5 (Apply khi chỉnh tay) |
| Lỗi AI không tính lượt; đếm lượt trong khóa theo truyện | 4 |
| Áp dụng: kiểm lại bản nháp / vị trí, ghi theo loại, `AppliedVersionId`, không gửi duyệt | 5 |
| Chỉnh tay trước khi Áp dụng (`editedJson`) được kiểm lại như gợi ý AI | 5 |
| Bỏ gợi ý (vẫn tính lượt), idempotent | 5 |
| Bốn endpoint Creator + phân quyền | 6 |
| Giao diện: nút, số lượt, so sánh gốc/gợi ý, sửa tay, Áp dụng có xác nhận, Bỏ, tự chọn "Đã sửa" | 7 |
| Mã lỗi `AI_FIX_*` + thông điệp tiếng Việt | 4 (`UserFacingMessages` + test) |
| Bất biến an toàn: con người vẫn duyệt, không bỏ qua guardrail | Global Constraints; 5 (không gửi duyệt); 8 (kiểm) |
| Tài liệu test API (CLAUDE.md §13) | 8 |

Kiểm tên nhất quán giữa các Task: `AiFixOptions` (`MaxAttemptsPerFinding`, `ExecutionBudgetSeconds`, `EffectiveMaxAttemptsPerFinding`, `EffectiveExecutionBudgetSeconds`), `FindingSuggestionStatus`, `ModerationFindingSuggestion` (`FindingId`, `RequestedByUserId`, `PartType`, `PartId`, `OriginalJson`, `SuggestedJson`, `Explanation`, `Status`, `AppliedVersionId`, `AppliedAt`), `RewriteFragmentRequest/Response`, `IAIStoryGenerationClient.RewriteFragmentAsync`, `FindingFragments`, `FindingFragmentApplier`, `FragmentTarget`, `IModerationFindingSuggestionService.{Create,List,Apply,Discard}Async`, `FindingSuggestionDto`, `FindingSuggestionListDto`, `ApplyFindingSuggestionRequest.EditedJson`, `AiFixErrors.*` — mỗi tên chỉ có một định nghĩa; Task sau chỉ dùng lại đúng tên của Task trước. Nếu khi thực thi Task 1–3 tên thuộc tính thật khác (ví dụ `Effective…` đặt tên khác), đồng bộ lại ở Task 4 trước khi build.

## Quyết định / sai lệch giữa spec và code

1. **Cảnh không tồn tại trong bản nháp (spec không khả thi nguyên văn).** Spec ánh xạ cảnh theo số thứ tự cảnh giữa phiên bản cũ và bản nháp. Nhưng `CreateRevisionAsync` chỉ chép nội dung, từ vựng, quiz, tương tác nghe, **không chép `StoryScene`/media**. Vì vậy một cảnh được coi là một đoạn chữ của `StoryVersion.Content`: đoạn cần viết lại là câu trích nguyên văn (so khớp bỏ qua khác biệt khoảng trắng, vì câu trích lưu đã gộp khoảng trắng) hoặc cả chữ cảnh của phiên bản Moderator đã xem. Đoạn đó phải xuất hiện **đúng một lần** trong `Content` của bản nháp: 0 lần → `AI_FIX_TARGET_CHANGED`; nhiều lần → `AI_FIX_QUOTE_NOT_FOUND`. Nếu bản nháp đã có `StoryScene` (đã chuẩn bị media) → `AI_FIX_TARGET_CHANGED`, buộc sửa tay vì sửa chữ tại chỗ sẽ làm lệch cảnh.
2. **Ghi tại chỗ vào bản nháp, không tạo `StoryVersion` mới.** Bản nháp chưa gửi duyệt nên sửa tại chỗ (tiền lệ `ProposalService.ApplyStoryProposalAsync`: `ContentShift.RebindInPlaceAsync`, `EditType = AiRefined`, tính lại độ đọc). `AppliedVersionId` = id bản nháp. Không đụng `SafetyScore` (điểm chấm xám cũ tự lỗi thời theo dấu vân tay nội dung); cần xác nhận lại các nơi đọc `SafetyScore` khi thực thi Task 5.
3. **Điều kiện "có bản nháp"** (`AI_FIX_REVISION_REQUIRED`): phiên bản hiện hành tồn tại, khác phiên bản Moderator đã xem, `ReviewStatus == None`, chưa `ReviewSubmittedAt`, chưa có yêu cầu `PublicStoryReview` cho nó. Kiểm cả lúc Tạo và lúc Áp dụng.
4. **Phần không phải cảnh** (vocabulary/quiz/listening): đọc phần gốc từ dòng của **phiên bản nguồn** theo `PartId`, rồi tìm dòng bản nháp theo **thứ tự** (dòng thứ n theo Id của bản nguồn ↔ dòng thứ n của bản nháp, vì bản nháp là bản sao) và **xác nhận bằng so sánh nội dung chuẩn hóa** với phần gốc; khác → `AI_FIX_TARGET_CHANGED`.
5. **Tương tác nghe: chỉ phần chữ.** Spec nói "cùng hình dạng với bản gốc" là quá rộng cho 28 loại tương tác; chỉ cho AI sửa các trường chữ (câu dẫn, gợi ý, giải thích, nhãn, các phản hồi, chữ/phản hồi từng lựa chọn). Loại, neo, đáp án đúng/sai, số lựa chọn và `sortOrder` giữ nguyên; trường trống ở bản gốc phải vẫn trống; `ListeningInteractionRules.ValidateText` chạy trong ngữ cảnh truyện; ghi xong gọi `RetireMediaAsync`.
6. **Đếm lượt:** `attemptsUsed` = số dòng đã lưu (mọi trạng thái, kể cả Discarded và SafetyRejected). AI hỏng/không dùng được không lưu dòng nên không tính. Quy trình: kiểm nhanh → gọi AI **ngoài transaction** (ngân sách + 15 giây) → trong `Locked` đếm lại rồi lưu. Không bao giờ vượt tối đa giữa nhiều instance; đua hiếm có thể lãng phí một lần gọi AI nhưng không lưu dòng thừa.
7. **Mã trạng thái spec để mở:** `AI_FIX_PART_NOT_SUPPORTED` 400; `AI_FIX_ATTEMPTS_EXHAUSTED`, `AI_FIX_QUOTE_NOT_FOUND`, `AI_FIX_REVISION_REQUIRED`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_SAFETY_REJECTED` 409; `AI_FIX_UNAVAILABLE` 503 (`AssistanceException`, không có mảng `errors`); AI trả sai khuôn 502 `AI_OUTPUT_INVALID`.
8. **An toàn khi Áp dụng:** luôn kiểm từ bị chặn; chỉ gọi AI chấm lại khi `editedJson` có và khác gợi ý đã lưu (bản AI đã được chấm lúc tạo); lỗi → 400 `CONTENT_SAFETY_SCORE_NOT_MET`. Sai khuôn của `editedJson` → 400 kèm lý do tiếng Việt.
9. **Khác:** Apply/Discard dựa `suggestionId` không có `findingId` trên đường dẫn → tra gợi ý → mục lỗi, `finding.StoryId == storyId` nếu không 404; Discard một gợi ý đã Discarded là idempotent; Apply/Discard gợi ý không Ready hoặc mục lỗi không còn trong vòng mới nhất → `FINDING_NOT_EDITABLE`; `List` không đòi bản nháp và không bao giờ trả `suggested` cho SafetyRejected; không có `PromptType`/mục catalog (prompt dựng trong code, `fragment-rewrite-v1`) và `Snapshot` cấu hình AI để null ở Core; không thêm audit log; `AuthorizeCreator`/`Locked` được sao thành hàm private nhỏ trong service mới (bản gốc là private của `CreatorPublicationService`, không refactor); giao diện tự chọn "Đã sửa" sau khi Áp dụng.
10. **Môi trường test:** hai nhóm thất bại đã biết khi build bằng thư mục artifacts ngoài repo (tìm `StoryPlatform.sln`; `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`) — chạy lại với thư mục artifacts tạm trong repo rồi xóa; snapshot phân quyền cần `UPDATE_AUTHZ_SNAPSHOT=1` cho 4 khóa mới.
