# Tạo lại ảnh cảnh theo ghi chú kiểm duyệt (Phần C2) — Kế hoạch triển khai

> **Thực thi:** người dùng yêu cầu làm trực tiếp trong phiên, **không dùng subagent**. Làm tuần tự từng Task theo các bước đánh dấu `- [ ]`.

**Goal:** Người sáng tác bấm "Tạo lại ảnh theo ghi chú" trên mục lỗi `scene_image`; hệ thống sinh lại đúng ảnh đã chọn, đưa ghi chú của kiểm duyệt viên vào prompt ảnh, với lượt riêng cho từng mục lỗi.

**Architecture:** Mở rộng luồng sinh lại ảnh hiện có (`MediaGenerationService.RegenerateAsync`) bằng một "ngữ cảnh mục lỗi" tùy chọn: thay kiểm tra hạn mức gói bằng kiểm tra lượt của mục lỗi, gắn `ModerationFindingId` và `RegenerationFeedback` vào ảnh ứng viên. Worker sinh ảnh ghép ghi chú vào `PromptFeedback`. Hai endpoint mới trong `MediaGenerationController`. Frontend thêm một component riêng cho mục lỗi ảnh.

**Tech Stack:** .NET 10 / EF Core (PostgreSQL), xUnit + Moq (harness danh sách `FakeUnitOfWork` của `MediaGenerationServiceTests`), Next.js + vitest.

**Spec:** `docs/superpowers/specs/2026-12-21-moderation-ai-fix-images-design.md` (cha: `2026-12-21-moderation-ai-fix-design.md`).

## Global Constraints (từ spec)

- Cột mới `media_assets.ModerationFindingId` (`int?`, không khóa ngoại) và `RegenerationFeedback` (`string(1000)?`); chỉ mục có lọc `"ModerationFindingId" IS NOT NULL`. **Một migration** `AddMediaAssetFindingRegeneration`; cập nhật `Database/ai_storytelling_platform.dbml`.
- Cấu hình `Moderation:AiFix:MaxImageRegenerationsPerFinding` (mặc định **2**, `EffectiveMaxImageRegenerationsPerFinding` kẹp **1..5**) trong `AiFixOptions`; thêm vào khối `AiFix` của `appsettings.json`.
- Lượt đã dùng của mục lỗi = số `MediaAsset` có `ModerationFindingId` đó và `Status != MediaStatus.Failed`. `StoryRegenerationLimits.GetUsageAsync` phải **loại** ảnh có `ModerationFindingId != null` khỏi số đếm ảnh của gói.
- Routes (tiền tố `api/v1/stories/{storyId}/media`, quyền `Shared.MediaGenerate`): `GET findings/{findingId:int}/image-options`, `POST findings/{findingId:int}/image-regeneration` (`RateLimitPolicies.Ai`, trả 202).
- Body POST: `{ beatId, storyVersionId, packageRevision, expectedConfirmed, operationId }`. **Ghi chú luôn lấy từ `finding.Note` phía server**, không nhận từ client.
- `FindingImageOptionsDto`: `eligible, blockedReason, attemptsUsed, attemptsMax, storyVersionId, packageRevision, confirmed, items[{ beatId, beatOrder, visualFocus, assetId }]`. `blockedReason` ∈ `AI_FIX_REVISION_REQUIRED`, `AI_FIX_MEDIA_NOT_READY`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_ATTEMPTS_EXHAUSTED` hoặc null.
- Mã lỗi mới `AI_FIX_MEDIA_NOT_READY` (409), thông điệp: "Hãy chuẩn bị và duyệt media cho bản sửa trước khi tạo lại ảnh."; các mã `AI_FIX_*` khác dùng lại từ `AiFixErrors` (Phần C).
- Ánh xạ cảnh: cảnh của mục lỗi (`PartId`, trong `finding.StoryVersionId`) → cảnh cùng `SceneIndex` của bản nháp, **chỉ khi** số cảnh hai bên bằng nhau; `beatId` phải thuộc cảnh đó.
- Bản nháp mở = bản `IsCurrent` khác `finding.StoryVersionId`, `Moderation.ReviewStatus == VersionReviewStatus.None`, `ReviewSubmittedAt == null` (cùng quy tắc `RequireDraftAsync` của Phần C).
- Không đổi đường đọc nào của trẻ; mọi kiểm tra còn lại của sinh lại ảnh hiện có giữ nguyên (chỉ bỏ kiểm tra hạn mức gói cho lần gọi theo mục lỗi).
- Không commit/push. Không đụng `models.json`. Không dùng subagent cho phần nghiệp vụ nếu người dùng không yêu cầu (người dùng đã yêu cầu plan này được viết không dùng subagent).
- **Build/test** luôn kèm `--artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` (Visual Studio khóa `bin`). Lỗi **chỉ do môi trường** khi chạy từ đường dẫn đó: test tìm `StoryPlatform.sln` (`SeedDataAlignmentTests`, `AuthoringGuideManagementDocsTests`, `JwtAuthenticationConfigurationTests`, `EndpointAuthorizationMatrixTests.Matrix_matches_snapshot`) và `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`; chúng đạt khi chạy với thư mục artifacts tạm **trong repo** (xóa sau khi chạy).
- Lệnh EF: `dotnet ef migrations add <Name> --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`.

---

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Modify | `src/Core/StoryPlatform.Domain/Entities/MediaAsset.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/MediaAssetConfiguration.cs` | 1 |
| Create (generated) | `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddMediaAssetFindingRegeneration.cs` + `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Application/Features/Moderation/AiFixOptions.cs`, `src/Core/StoryPlatform.Api/appsettings.json` | 1 |
| Modify | `src/Core/StoryPlatform.Application/Common/StoryRegenerationLimits.cs` | 1 |
| Modify | `Database/ai_storytelling_platform.dbml` | 1 |
| Modify | `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs`, `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.cs` (`GenerateImageAssetAsync`, `BuildSpecificationWithFeedback`) | 2 |
| Modify | `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs` | 2 |
| Create | `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.FindingImages.cs` | 3 |
| Modify | `…/MediaGeneration/Models/MediaGenerationModels.cs`, `…/Interfaces/IMediaGenerationServices.cs`, `…/Services/MediaGenerationService.cs` (ctor), `…/Services/MediaGenerationService.Replacements.cs` (`RegenerateAsync`) | 3 |
| Modify | `…/Moderation/Services/FindingFragments.cs` (`AiFixErrors`), `…/Common/Exceptions/UserFacingMessages.cs`, `tests/…/Common/UserFacingMessagesTests.cs` | 3 |
| Modify | `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs` (hoặc `MediaGenerationServiceTests.Gaps.cs`) | 3 |
| Modify | `src/Core/StoryPlatform.Api/Controllers/MediaGenerationController.cs`, `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json` | 4 |
| Create (FE) | `E:\Capstone\AI_Storytelling_Frontend\src\app\features\staff\FindingImageFix.tsx`, `src\tests\unit\staff\findingImageFix.test.tsx` | 5 |
| Modify (FE) | `src/app/types/backendContracts.ts`, `src/app/services/creatorPublicationService.ts` (hoặc service media sẵn có), `src/app/features/staff/CreatorFindingsPanel.tsx`, `src/docs/core-api-coverage.json` | 5 |
| Modify | `docs/api/moderation-findings-api-test-guide.html` (chỉ phần dữ liệu; file bị gitignore) | 6 |

**File mới (CLAUDE.md §3):** (1) `MediaGenerationService.FindingImages.cs` — file `partial` của `MediaGenerationService` (lớp đã chia nhiều file `partial`), chứa phần "tạo lại ảnh theo mục lỗi" để không làm phình `MediaGenerationService.cs`; (2) migration `AddMediaAssetFindingRegeneration` — sinh bằng `dotnet ef`; (3) FE `FindingImageFix.tsx` — component riêng cho mục lỗi ảnh để `CreatorFindingsPanel.tsx` (263 dòng) không phình thêm; (4) FE `findingImageFix.test.tsx` — test của component đó.

---

### Task 1: Dữ liệu — hai cột, cấu hình, loại ảnh mục lỗi khỏi hạn mức gói

**Việc này làm gì (nói dễ hiểu):** Chuẩn bị chỗ lưu cho việc "tạo lại ảnh theo ghi chú": mỗi ảnh ứng viên nhớ nó được tạo lại cho mục lỗi nào và ghi chú nào. Thêm cấu hình số lượt riêng (mặc định 2) cho mỗi mục lỗi. Đồng thời đảm bảo các ảnh này không bị tính vào hạn mức "sinh lại ảnh" của gói, vì lượt của việc sửa theo yêu cầu kiểm duyệt là riêng.

**Cần thêm / còn thiếu:**
- Đã có: bảng `media_assets` với `ReplacesMediaAssetId`; `StoryRegenerationLimits.GetUsageAsync`; `AiFixOptions` (Phần C) và khối `AiFix` trong `appsettings.json`; mẫu migration/DBML/model test của Phần C.
- Cần thêm: 2 cột + chỉ mục lọc + migration + DBML; `MaxImageRegenerationsPerFinding`; điều kiện loại ảnh có `ModerationFindingId` khỏi số đếm của gói.
- Còn thiếu / ngoài phạm vi: logic dùng các cột này (Task 2–3).

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Entities/MediaAsset.cs` (sau `ReplacementResolvedAt`)
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/MediaAssetConfiguration.cs`
- Create (generated): migration `AddMediaAssetFindingRegeneration`
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/AiFixOptions.cs`, `src/Core/StoryPlatform.Api/appsettings.json`
- Modify: `src/Core/StoryPlatform.Application/Common/StoryRegenerationLimits.cs`
- Modify: `Database/ai_storytelling_platform.dbml`
- Test: `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs`, `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs`

**Interfaces:**
- Produces: `MediaAsset.ModerationFindingId` (`int?`), `MediaAsset.RegenerationFeedback` (`string?`); `AiFixOptions.MaxImageRegenerationsPerFinding` / `EffectiveMaxImageRegenerationsPerFinding` (`int`).

- [ ] **Step 1: Viết test thất bại — model và đếm hạn mức**

Trong `ModerationFindingModelTests.cs` thêm (theo mẫu test `ModerationFindingSuggestion` cùng file):

```csharp
    [Fact]
    public void MediaAsset_has_finding_regeneration_columns()
    {
        using var context = CreateModelOnlyContext();
        var entity = context.Model.FindEntityType(typeof(StoryPlatform.Domain.Entities.MediaAsset))!;

        Assert.True(entity.FindProperty("ModerationFindingId")!.IsNullable);
        var feedback = entity.FindProperty("RegenerationFeedback")!;
        Assert.True(feedback.IsNullable);
        Assert.Equal(1000, feedback.GetMaxLength());
        Assert.Contains(entity.GetIndexes(), i => i.Properties.Any(p => p.Name == "ModerationFindingId"));
    }
```

Trong `MediaGenerationServiceTests.cs` thêm cạnh test `RegenerateAudio_AfterTwoCountedRegenerations_IsRejected_AndProgressShowsTheLimits`:

```csharp
    [Fact]
    public async Task Progress_DoesNotCountFindingDrivenImageRegenerationsTowardsThePlanLimit()
    {
        var store = Seed();
        var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var target = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration);
        foreach (var findingId in new int?[] { null, 7, 7 })
        {
            store.Seed(new MediaAsset
            {
                StoryVersionId = target.StoryVersionId, Type = MediaType.Illustration, Status = MediaStatus.Ready, IsCurrent = false,
                ReplacesMediaAssetId = target.Id, ReplacementResolvedAt = DateTime.UtcNow, ModerationFindingId = findingId
            });
        }

        var progress = await service.GetProgressAsync(1, 1);

        // Chỉ ảnh sinh lại thường (findingId null) tính vào hạn mức gói.
        Assert.Equal((1, 3, 2), (progress.ImageRegeneration!.Used, progress.ImageRegeneration.Limit, progress.ImageRegeneration.Remaining));
    }
```

Thêm test cấu hình (vào `ModerationFindingSuggestionServiceTests.cs`, cùng file test của `AiFixOptions` nếu đã có, ngược lại cuối file):

```csharp
    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 2)]
    [InlineData(9, 5)]
    public void AiFixOptions_ClampsMaxImageRegenerationsPerFinding(int configured, int expected) =>
        Assert.Equal(expected, new AiFixOptions { MaxImageRegenerationsPerFinding = configured }.EffectiveMaxImageRegenerationsPerFinding);
```

- [ ] **Step 2: Chạy test, thấy lỗi biên dịch/không đạt**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts --filter "FullyQualifiedName~DoesNotCountFindingDrivenImageRegenerations|FullyQualifiedName~ClampsMaxImageRegenerationsPerFinding"`
Expected: lỗi biên dịch (`ModerationFindingId`, `MaxImageRegenerationsPerFinding` chưa tồn tại).

- [ ] **Step 3: Cài đặt**

`MediaAsset.cs` — thêm sau `ReplacementResolvedAt`:

```csharp
    /// <summary>Mục lỗi kiểm duyệt đã yêu cầu tạo lại ảnh này (ảnh ứng viên); null với ảnh sinh lại thường.</summary>
    public int? ModerationFindingId { get; set; }
    /// <summary>Ghi chú của kiểm duyệt viên được đưa vào prompt khi sinh ảnh này.</summary>
    public string? RegenerationFeedback { get; set; }
```

`MediaAssetConfiguration.cs` — cạnh các `builder.Property`/`HasIndex` hiện có:

```csharp
        builder.Property(x => x.RegenerationFeedback).HasMaxLength(1000);
        builder.HasIndex(x => x.ModerationFindingId).HasFilter("\"ModerationFindingId\" IS NOT NULL");
```

`AiFixOptions.cs` — thêm:

```csharp
    /// <summary>Số lần tạo lại ảnh tối đa cho mỗi mục lỗi ảnh (1..5); không trừ vào hạn mức sinh lại của gói.</summary>
    public int MaxImageRegenerationsPerFinding { get; set; } = 2;

    public int EffectiveMaxImageRegenerationsPerFinding => Math.Clamp(MaxImageRegenerationsPerFinding, 1, 5);
```

`appsettings.json` — trong khối `Moderation:AiFix` thêm `"MaxImageRegenerationsPerFinding": 2` (giữ đúng cách trình bày hiện có; không in nội dung file khác ra chat).

`StoryRegenerationLimits.cs` — đổi điều kiện đếm:

```csharp
        var replacements = await unitOfWork.Repository<MediaAsset>().FindAsync(
            asset => versionIds.Contains(asset.StoryVersionId) && asset.ReplacesMediaAssetId != null
                     && asset.Status != MediaStatus.Failed && asset.ModerationFindingId == null,
            cancellationToken: cancellationToken);
```

`Database/ai_storytelling_platform.dbml` — trong `Table media_assets` thêm (theo vị trí/giọng văn các cột lân cận):

```
  ModerationFindingId int
  RegenerationFeedback varchar(1000)
```

và trong khối `indexes` của bảng một dòng cho `ModerationFindingId` kèm note lọc (theo mẫu dòng `ReplacesMediaAssetId` đã có).

Tạo migration (chạy từ gốc repo):

```
dotnet ef migrations add AddMediaAssetFindingRegeneration --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations
```

Mở file migration sinh ra: `Up` phải chỉ có `AddColumn ModerationFindingId (int, nullable)`, `AddColumn RegenerationFeedback (character varying(1000), nullable)` và `CreateIndex` có `filter`; `Down` đảo lại. Không có thay đổi nào khác (nếu có, dừng và báo).

- [ ] **Step 4: Chạy test, thấy đạt**

Run: cùng lệnh Step 2, thêm `--filter "…|FullyQualifiedName~MediaAsset_has_finding_regeneration_columns"` cho test tích hợp: `dotnet test tests/StoryPlatform.IntegrationTests --artifacts-path <như trên> --filter "FullyQualifiedName~ModerationFindingModelTests"`.
Expected: PASS. Chạy thêm `--filter "FullyQualifiedName~MediaGenerationServiceTests"` và `dotnet build StoryPlatform.sln --artifacts-path <như trên>` (0 lỗi).

---

### Task 2: Worker — đưa ghi chú kiểm duyệt vào prompt ảnh

**Việc này làm gì (nói dễ hiểu):** Khi hệ thống sinh ảnh, nếu ảnh ứng viên mang ghi chú của kiểm duyệt viên thì ghi chú đó được thêm vào chỉ dẫn gửi cho trình sinh ảnh, ví dụ "bỏ cảnh trèo cửa sổ nguy hiểm". Nhờ vậy ảnh mới đổi theo yêu cầu thay vì chỉ ngẫu nhiên khác đi. Những lỗi nội bộ của lần sinh trước (nếu có) vẫn được giữ cùng với ghi chú.

**Cần thêm / còn thiếu:**
- Đã có: `SceneSpecification.WithFeedback`, `GeminiImageGenerationProvider` đọc `PromptFeedback`, `MediaSpecificationPrivacyHelper` lọc riêng tư cho nó; `BuildSpecificationWithFeedback` (lịch sử lỗi nội bộ); bước đánh giá căn chỉnh + an toàn ảnh.
- Cần thêm: hàm ghép ghi chú kiểm duyệt vào `PromptFeedback`; `GenerateImageAssetAsync` gọi nó; `BuildSpecificationWithFeedback` giữ phần `PromptFeedback` sẵn có thay vì ghi đè.
- Còn thiếu / ngoài phạm vi: nơi ghi `RegenerationFeedback` vào ảnh ứng viên (Task 3); ảnh Đoán tranh/bìa không dùng ghi chú.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.cs` (`GenerateImageAssetAsync` ~L965, `BuildSpecificationWithFeedback` ~L1323)
- Test: `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs`

**Interfaces:**
- Consumes: `MediaAsset.RegenerationFeedback` (Task 1).
- Produces: `public static SceneSpecification MediaGenerationService.ApplyModeratorFeedback(SceneSpecification spec, string? note)`.

- [ ] **Step 1: Viết test thất bại**

Trong `MediaGenerationServiceTests.cs`, thêm provider ghi lại đặc tả (mẫu: `PassingImageProvider` cùng file — sao chép cách trả kết quả của nó, chỉ thêm danh sách `Specifications`):

```csharp
    [Fact]
    public async Task ReplacementImage_WithModeratorNote_SendsTheNoteToTheImageProvider()
    {
        var store = Seed();
        var provider = new CapturingImageProvider();
        var service = Create(store, image: provider);
        Assert.True((await service.RunPackageAsync()).Success);
        var current = store.Items<MediaAsset>().First(x => x.Type == MediaType.Illustration && x.IsCurrent);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        await service.RegenerateIllustrationBeatAsync(1, 1, current.IllustrationBeatId!.Value,
            new(version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), Guid.NewGuid().ToString("N")));
        var candidate = store.Items<MediaAsset>().Single(x => x.ReplacesMediaAssetId == current.Id);
        candidate.RegenerationFeedback = "Bỏ chi tiết trèo cửa sổ nguy hiểm";
        provider.Specifications.Clear();

        await service.RunPackageAsync();   // bơm worker như các test sinh lại khác cùng file

        var spec = Assert.Single(provider.Specifications);
        Assert.Contains("Bỏ chi tiết trèo cửa sổ nguy hiểm", spec.PromptFeedback);
    }

    [Fact]
    public void ApplyModeratorFeedback_KeepsExistingFeedback_AndIgnoresBlankNotes()
    {
        var spec = SpecWith(promptFeedback: "- [PREVIOUS] lỗi cũ");

        var combined = MediaGenerationService.ApplyModeratorFeedback(spec, "  đổi góc nhìn  ");

        Assert.Contains("- [PREVIOUS] lỗi cũ", combined.PromptFeedback);
        Assert.Contains("đổi góc nhìn", combined.PromptFeedback);
        Assert.Same(spec, MediaGenerationService.ApplyModeratorFeedback(spec, "   "));
        Assert.Same(spec, MediaGenerationService.ApplyModeratorFeedback(spec, null));
    }
```

`CapturingImageProvider` và `SpecWith(...)`: lớp/hàm trợ giúp private trong file test; `CapturingImageProvider` kế thừa/sao chép `PassingImageProvider` và lưu mỗi `SceneSpecification` nhận được vào `List<SceneSpecification> Specifications`; `SpecWith` dựng `SceneSpecification` tối thiểu (xem constructor ở `MediaGenerationModels.cs` L36–47: `StoryVersionId, StorySceneId, SceneIndex, SceneText, VisualDescription, MediaContext, MustShow, MustNotContradict, PromptFeedback`). Nếu cách bơm worker của test khác `RunPackageAsync`, dùng đúng cách các test sinh lại ảnh khác trong file (xem test quanh L845) và ghi lại trong báo cáo.

- [ ] **Step 2: Chạy test, thấy lỗi**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~ModeratorNote|FullyQualifiedName~ApplyModeratorFeedback"`
Expected: lỗi biên dịch (`ApplyModeratorFeedback` chưa có).

- [ ] **Step 3: Cài đặt**

Trong `MediaGenerationService.cs`, thêm hàm ngay trên `BuildSpecificationWithFeedback`:

```csharp
    /// <summary>
    /// Ghép ghi chú của kiểm duyệt viên (ảnh được tạo lại theo mục lỗi) vào PromptFeedback, giữ phần sẵn có.
    /// Ghi chú trống thì trả nguyên đặc tả.
    /// </summary>
    public static SceneSpecification ApplyModeratorFeedback(SceneSpecification spec, string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return spec;
        var text = "MODERATOR REVIEW NOTE (the previous picture was flagged by a human reviewer; change the picture so the issue " +
                   "below no longer appears, and keep everything else about the scene unchanged):\n" + note.Trim();
        return spec.WithFeedback(string.IsNullOrWhiteSpace(spec.PromptFeedback) ? text : spec.PromptFeedback + "\n" + text);
    }
```

Trong `GenerateImageAssetAsync` đổi dòng dựng đặc tả:

```csharp
            var specification = BuildSpecificationWithFeedback(ApplyModeratorFeedback(baseSpecification, asset.RegenerationFeedback), failureHistory);
```

Trong `BuildSpecificationWithFeedback`, dòng cuối đổi để không ghi đè ghi chú:

```csharp
        var corrections = sb.ToString();
        return baseSpec.WithFeedback(string.IsNullOrWhiteSpace(baseSpec.PromptFeedback) ? corrections : baseSpec.PromptFeedback + "\n" + corrections);
```

(Dự án Application không có `InternalsVisibleTo` cho UnitTests nên hàm để `public static`.)

- [ ] **Step 4: Chạy test, thấy đạt**

Run: cùng lệnh Step 2, rồi `--filter "FullyQualifiedName~MediaGenerationService"` (toàn bộ test media, không được hồi quy).
Expected: PASS.

---

### Task 3: Dịch vụ — tùy chọn ảnh theo mục lỗi và tạo lại ảnh có ghi chú

**Việc này làm gì (nói dễ hiểu):** Đây là phần nghiệp vụ chính. Với một mục lỗi ảnh, hệ thống tìm đúng cảnh tương ứng trong bản sửa nháp, liệt kê các ảnh của cảnh đó để người sáng tác chọn, rồi khi họ chọn một ảnh thì tạo lại ảnh đó theo ghi chú của kiểm duyệt viên. Mỗi mục lỗi chỉ được tạo lại tối đa 2 lần, đếm riêng với hạn mức của gói. Mọi kiểm tra an toàn của luồng sinh lại hiện có vẫn được giữ.

**Cần thêm / còn thiếu:**
- Đã có: `RegenerateAsync` (khóa theo truyện, kiểm tra không có việc đang chạy, bản gói còn mới, nhận lại cùng `operationId`, tạo ảnh ứng viên); `ModerationFindingService.ListLatestRoundAsync`; `AiFixErrors`; `AiFixOptions`.
- Cần thêm: hai phương thức công khai (`GetFindingImageOptionsAsync`, `RegenerateIllustrationForFindingAsync`); tham số "ngữ cảnh mục lỗi" cho `RegenerateAsync` (thay kiểm tra hạn mức gói bằng kiểm tra lượt của mục lỗi và gắn `ModerationFindingId`/`RegenerationFeedback` vào ảnh ứng viên); DTO; mã lỗi `AI_FIX_MEDIA_NOT_READY`.
- Còn thiếu / ngoài phạm vi: route HTTP (Task 4); giao diện (Task 5).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaGenerationService.FindingImages.cs`
- Modify: `…/MediaGeneration/Models/MediaGenerationModels.cs` (DTO), `…/MediaGeneration/Interfaces/IMediaGenerationServices.cs`, `…/MediaGeneration/Services/MediaGenerationService.cs` (ctor), `…/MediaGeneration/Services/MediaGenerationService.Replacements.cs` (`RegenerateAsync`)
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/FindingFragments.cs` (`AiFixErrors.MediaNotReady`), `src/Core/StoryPlatform.Application/Common/Exceptions/UserFacingMessages.cs`, `tests/StoryPlatform.UnitTests/Common/UserFacingMessagesTests.cs`
- Test: `tests/StoryPlatform.UnitTests/MediaGenerationServiceTests.cs`

**Interfaces:**
- Consumes: `MediaAsset.ModerationFindingId/RegenerationFeedback`, `AiFixOptions.EffectiveMaxImageRegenerationsPerFinding` (Task 1).
- Produces:
  - `public sealed record FindingImageOptionsDto(bool Eligible, string? BlockedReason, int AttemptsUsed, int AttemptsMax, int? StoryVersionId, int? PackageRevision, bool? Confirmed, IReadOnlyList<FindingImageOptionItem> Items);`
  - `public sealed record FindingImageOptionItem(int BeatId, int BeatOrder, string VisualFocus, int AssetId);`
  - `public sealed record FindingImageRegenerationRequest([Range(1,int.MaxValue)] int BeatId, [Range(1,int.MaxValue)] int StoryVersionId, [Range(0,int.MaxValue)] int PackageRevision, [Required] bool? ExpectedConfirmed, [Required, StringLength(100)] string OperationId = "");`
  - `IMediaGenerationService.GetFindingImageOptionsAsync(int userId, int storyId, int findingId, CancellationToken ct = default)` → `Task<FindingImageOptionsDto>`
  - `IMediaGenerationService.RegenerateIllustrationForFindingAsync(int userId, int storyId, int findingId, FindingImageRegenerationRequest request, CancellationToken ct = default)` → `Task`
  - `AiFixErrors.MediaNotReady = "AI_FIX_MEDIA_NOT_READY"`.

- [ ] **Step 1: Viết test thất bại**

Trong `MediaGenerationServiceTests.cs` (cạnh các test sinh lại), thêm trợ giúp dựng tình huống. Harness `Seed()` tạo truyện 1 với bản hiện hành `V` (bản nháp); `RunPackageAsync()` sinh cảnh/ảnh cho `V`. Coi `V` là bản nháp, thêm một bản cũ `Vold` đã được duyệt có cùng số cảnh, một đơn kiểm duyệt `ChangesRequested` ở vòng mới nhất và một mục lỗi `scene_image`:

```csharp
    private static (ModerationReviewFinding Finding, StoryScene DraftScene) SeedImageFinding(
        StoryReviewServiceTests.FakeUnitOfWork store, string note = "Bỏ cảnh nguy hiểm", int? oldSceneCount = null)
    {
        var draft = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var draftScenes = store.Items<StoryScene>().Where(x => x.StoryVersionId == draft.Id).OrderBy(x => x.SceneIndex).ToList();
        var old = store.Seed(new StoryVersion { StoryId = draft.StoryId, VersionNo = draft.VersionNo - 1, IsCurrent = false, Title = "old" });
        var oldScenes = Enumerable.Range(0, oldSceneCount ?? draftScenes.Count)
            .Select(i => store.Seed(new StoryScene { StoryVersionId = old.Id, SceneIndex = draftScenes.ElementAtOrDefault(i)?.SceneIndex ?? i + 1, SceneText = "x" }))
            .ToList();
        var item = store.Seed(new ModerationItem
        {
            ItemType = ModerationItemType.ContentReport, Status = ModerationItemStatus.ChangesRequested,
            StoryId = draft.StoryId, StoryVersionId = old.Id, TargetVersionId = old.Id, DecidedAt = DateTime.UtcNow
        });
        var finding = store.Seed(new ModerationReviewFinding
        {
            ModerationItemId = item.Id, StoryId = draft.StoryId, StoryVersionId = old.Id,
            PartType = PublicReviewRequirements.SceneImagePart, PartId = oldScenes[0].Id, Note = note
        });
        return (finding, draftScenes[0]);
    }
```

(`store.Seed(entity)` trả lại entity đã gán Id — nếu `Seed` của harness không trả giá trị, dùng `store.Items<T>()` để lấy lại. Nếu `ListLatestRoundAsync` cần thêm điều kiện (ví dụ `ItemType`/`PreviousItemId`), đọc `ModerationFindingService.ListLatestRoundAsync` và dựng đúng; ghi vào báo cáo.)

Các test (đặt tên chính xác):

```csharp
    [Fact]
    public async Task FindingImageOptions_ListsTheDraftScenesBeats_WithAttempts()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.True(options.Eligible);
        Assert.Null(options.BlockedReason);
        Assert.Equal((0, 2), (options.AttemptsUsed, options.AttemptsMax));
        var beats = store.Items<IllustrationBeat>().Where(x => x.StorySceneId == draftScene.Id).Select(x => x.Id).ToHashSet();
        Assert.NotEmpty(options.Items);
        Assert.All(options.Items, i => Assert.Contains(i.BeatId, beats));
    }

    [Fact]
    public async Task FindingImageOptions_WhenSceneCountsDiffer_IsBlockedAsTargetChanged()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, _) = SeedImageFinding(store, oldSceneCount: store.Items<StoryScene>().Count() + 1);

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.False(options.Eligible);
        Assert.Equal("AI_FIX_TARGET_CHANGED", options.BlockedReason);
    }

    [Fact]
    public async Task FindingImageOptions_WhenNoMediaPackage_IsBlockedAsMediaNotReady()
    {
        var store = Seed(); var service = Create(store);
        var draft = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var finding = SeedFindingWithoutScenes(store, draft);   // mục lỗi scene_image, bản nháp chưa có StoryScene

        var options = await service.GetFindingImageOptionsAsync(1, 1, finding.Id);

        Assert.False(options.Eligible);
        Assert.Equal("AI_FIX_MEDIA_NOT_READY", options.BlockedReason);
    }

    [Fact]
    public async Task RegenerateForFinding_CopiesTheFindingNoteToTheCandidate_AndDoesNotUseThePlanLimit()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store, note: "Bỏ cảnh nguy hiểm");
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        // Hạn mức gói đã hết: sinh lại theo mục lỗi vẫn phải chạy được.
        FillPlanImageLimit(store, version.Id);

        await service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
            new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-1"));

        var candidate = store.Items<MediaAsset>().Single(x => x.ModerationFindingId == finding.Id);
        Assert.Equal("Bỏ cảnh nguy hiểm", candidate.RegenerationFeedback);
        Assert.Equal(beat.Id, candidate.IllustrationBeatId);
        Assert.Equal(MediaType.Illustration, candidate.Type);
    }

    [Fact]
    public async Task RegenerateForFinding_AfterMaxAttempts_IsRejected_AndFailedAttemptsDoNotCount()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);
        var current = store.Items<MediaAsset>().First(x => x.IllustrationBeatId == beat.Id && x.IsCurrent);
        SeedFindingAssets(store, version.Id, current, finding.Id, MediaStatus.Ready, MediaStatus.Ready, MediaStatus.Failed);   // 2 tính, 1 lỗi không tính

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.ConflictException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
                new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-2")));

        Assert.Contains("AI_FIX_ATTEMPTS_EXHAUSTED", error.Message);
    }

    [Fact]
    public async Task RegenerateForFinding_WithABeatOutsideTheMappedScene_IsRejected()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        var foreignBeat = store.Seed(new IllustrationBeat { StorySceneId = draftScene.Id + 999, BeatOrder = 1, VisualFocus = "x" });
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        await Assert.ThrowsAnyAsync<Exception>(() => service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
            new(foreignBeat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-3")));
        Assert.DoesNotContain(store.Items<MediaAsset>(), a => a.ModerationFindingId == finding.Id);
    }

    [Fact]
    public async Task RegenerateForFinding_ForANonImageFinding_IsRejected()
    {
        var store = Seed(); var service = Create(store);
        Assert.True((await service.RunPackageAsync()).Success);
        var (finding, draftScene) = SeedImageFinding(store);
        finding.PartType = PublicReviewRequirements.SceneTextPart;
        var beat = store.Items<IllustrationBeat>().First(x => x.StorySceneId == draftScene.Id);
        var version = store.Items<StoryVersion>().Single(x => x.IsCurrent);

        var error = await Assert.ThrowsAsync<StoryPlatform.Application.Common.Exceptions.BadRequestException>(() =>
            service.RegenerateIllustrationForFindingAsync(1, 1, finding.Id,
                new(beat.Id, version.Id, version.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(version), "finding-op-4")));
        Assert.Contains("AI_FIX_PART_NOT_SUPPORTED", error.Message);
    }
```

Trợ giúp cần viết cùng file test: `SeedFindingWithoutScenes` (mục lỗi `scene_image` trỏ một cảnh của bản cũ, bản nháp chưa chạy `RunPackageAsync`), `FillPlanImageLimit(store, versionId)` (thêm 3 `MediaAsset` thay thế `Ready`, `ModerationFindingId = null`, `ReplacesMediaAssetId` trỏ một ảnh có thật), `SeedFindingAssets(store, versionId, current, findingId, params MediaStatus[] statuses)` (mỗi trạng thái một `MediaAsset` thay thế với `ModerationFindingId = findingId`, `ReplacesMediaAssetId = current.Id`, `ReplacementResolvedAt = DateTime.UtcNow`).

Test thông điệp trong `UserFacingMessagesTests.cs`: thêm `"AI_FIX_MEDIA_NOT_READY"` vào danh sách mã mà test hiện có kiểm (theo cách các mã `AI_FIX_*` Phần C được liệt kê).

- [ ] **Step 2: Chạy test, thấy lỗi biên dịch**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~FindingImage|FullyQualifiedName~RegenerateForFinding|FullyQualifiedName~UserFacingMessages"`
Expected: lỗi biên dịch (phương thức/DTO chưa có).

- [ ] **Step 3: Cài đặt**

`FindingFragments.cs` (`AiFixErrors`) thêm: `public const string MediaNotReady = "AI_FIX_MEDIA_NOT_READY";`

`UserFacingMessages.cs` thêm cạnh các mã `AI_FIX_*`:

```csharp
        ["AI_FIX_MEDIA_NOT_READY"] = "Hãy chuẩn bị và duyệt media cho bản sửa trước khi tạo lại ảnh.",
```

`MediaGenerationModels.cs` thêm các record DTO ở mục Interfaces (đặt gần `RegenerateMediaRequest`, dùng cùng kiểu thuộc tính annotation như record đó).

`IMediaGenerationServices.cs` — trong `IMediaGenerationService` thêm hai chữ ký ở Interfaces.

`MediaGenerationService.cs` — ctor: thêm tham số cuối `StoryPlatform.Application.Features.Moderation.AiFixOptions? aiFixOptions = null` và trường `private readonly AiFixOptions _aiFix;` gán `_aiFix = aiFixOptions ?? new();`.

`MediaGenerationService.Replacements.cs` — đổi `RegenerateAsync`:

```csharp
    /// <summary>Tạo lại ảnh/audio do Creator yêu cầu theo mục lỗi kiểm duyệt (lượt riêng, ghi chú vào prompt).</summary>
    private sealed record FindingRegeneration(int FindingId, string Note);

    private async Task RegenerateAsync(int userId, int storyId, int targetId, MediaType type, RegenerateMediaRequest input,
        CancellationToken ct, FindingRegeneration? finding = null)
```

- `var hash = CommandHash(new { kind, targetId, input, findingId = finding?.FindingId });`
- Thay khối kiểm tra hạn mức gói:

```csharp
            if (finding is null)
            {
                var regeneration = await StoryRegenerationLimits.GetUsageAsync(_unitOfWork, _planSettings, storyId, ct);
                StoryRegenerationLimits.EnsureAvailable(
                    type == MediaType.Illustration ? regeneration.Images : regeneration.Audio,
                    type == MediaType.Illustration ? "ảnh" : "audio");
            }
            else if (await CountFindingRegenerationsAsync(finding.FindingId, ct) >= _aiFix.EffectiveMaxImageRegenerationsPerFinding)
            {
                throw StoryPlatform.Application.Features.Moderation.Services.AiFixErrors.Conflict(
                    StoryPlatform.Application.Features.Moderation.Services.AiFixErrors.AttemptsExhausted);
            }
```

- Trong `AddAsync(new() { ... })` của ảnh ứng viên thêm `ModerationFindingId = finding?.FindingId, RegenerationFeedback = finding?.Note,`.

Tạo `MediaGenerationService.FindingImages.cs`:

```csharp
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.MediaGeneration.Services;

public sealed partial class MediaGenerationService
{
    private Task<int> CountFindingRegenerationsAsync(int findingId, CancellationToken ct) =>
        _unitOfWork.Repository<MediaAsset>().CountAsync(x => x.ModerationFindingId == findingId && x.Status != MediaStatus.Failed && !x.IsDeleted, ct);

    public async Task<FindingImageOptionsDto> GetFindingImageOptionsAsync(int userId, int storyId, int findingId, CancellationToken ct = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
        await EnsureMutationPermissionAsync(story, userId, ct);
        var finding = await LoadImageFindingAsync(storyId, findingId, ct);
        var used = await CountFindingRegenerationsAsync(finding.Id, ct);
        var max = _aiFix.EffectiveMaxImageRegenerationsPerFinding;
        var draft = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);

        FindingImageOptionsDto Blocked(string code) =>
            new(false, code, used, max, draft?.Id, draft?.MediaState.MediaPackageRevision,
                draft is null ? null : MediaPackageConfirmation.IsConfirmed(draft), []);

        if (draft is null || !IsOpenDraft(draft, finding)) return Blocked(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) return Blocked(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct);
        if (scene is null) return Blocked(AiFixErrors.TargetChanged);
        if (used >= max) return Blocked(AiFixErrors.AttemptsExhausted);

        var beats = (await _unitOfWork.Repository<IllustrationBeat>().FindAsync(
            x => x.StorySceneId == scene.Id && !x.IsDeleted, cancellationToken: ct)).OrderBy(x => x.BeatOrder).ToList();
        var assets = await _unitOfWork.Repository<MediaAsset>().FindAsync(
            x => x.StoryVersionId == draft.Id && x.IsCurrent && x.Type == MediaType.Illustration && x.ParentStoryPackageId == null
                 && x.IllustrationBeatId != null, cancellationToken: ct);
        var items = beats
            .Select(b => (Beat: b, Asset: assets.FirstOrDefault(a => a.IllustrationBeatId == b.Id)))
            .Where(x => x.Asset is not null && x.Asset.Status == MediaStatus.Ready)
            .Select(x => new FindingImageOptionItem(x.Beat.Id, x.Beat.BeatOrder, x.Beat.VisualFocus, x.Asset!.Id))
            .ToList();
        return new(true, null, used, max, draft.Id, draft.MediaState.MediaPackageRevision, MediaPackageConfirmation.IsConfirmed(draft), items);
    }

    public async Task RegenerateIllustrationForFindingAsync(int userId, int storyId, int findingId,
        FindingImageRegenerationRequest input, CancellationToken ct = default)
    {
        var story = await LoadAuthorizedStoryAsync(userId, storyId, ct);
        await EnsureMutationPermissionAsync(story, userId, ct);
        var finding = await LoadImageFindingAsync(storyId, findingId, ct);
        var draft = await _unitOfWork.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (draft is null || !IsOpenDraft(draft, finding)) throw AiFixErrors.Conflict(AiFixErrors.RevisionRequired);
        if (story.Status is not (StoryStatus.MediaReview or StoryStatus.Ready)) throw AiFixErrors.Conflict(AiFixErrors.MediaNotReady);
        var scene = await MapDraftSceneAsync(finding, draft, ct) ?? throw AiFixErrors.Conflict(AiFixErrors.TargetChanged);
        var beat = await _unitOfWork.Repository<IllustrationBeat>().FirstOrDefaultAsync(
            x => x.Id == input.BeatId && x.StorySceneId == scene.Id && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Illustration beat", input.BeatId);
        await RegenerateAsync(userId, storyId, beat.Id, MediaType.Illustration,
            new RegenerateMediaRequest(input.StoryVersionId, input.PackageRevision, input.ExpectedConfirmed, input.OperationId),
            ct, new FindingRegeneration(finding.Id, finding.Note));
    }

    /// <summary>Mục lỗi ảnh còn hiệu lực: thuộc truyện, đúng loại, và nằm trong vòng yêu cầu sửa mới nhất.</summary>
    private async Task<ModerationReviewFinding> LoadImageFindingAsync(int storyId, int findingId, CancellationToken ct)
    {
        var finding = await _unitOfWork.Repository<ModerationReviewFinding>().FirstOrDefaultAsync(
            x => x.Id == findingId && x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Finding", findingId);
        if (finding.PartType != PublicReviewRequirements.SceneImagePart)
            throw new BadRequestException(AiFixErrors.PartNotSupported, AiFixErrors.PartNotSupported);
        var latest = await new ModerationFindingService(_unitOfWork).ListLatestRoundAsync(storyId, ct);
        if (latest.All(x => x.Id != finding.Id))
            throw new ConflictException(ModerationFindingService.NotEditable, ModerationFindingService.NotEditable);
        return finding;
    }

    private static bool IsOpenDraft(StoryVersion draft, ModerationReviewFinding finding) =>
        draft.Id != finding.StoryVersionId && draft.Moderation.ReviewStatus == VersionReviewStatus.None
        && draft.Moderation.ReviewSubmittedAt == null;

    /// <summary>Cảnh của bản nháp cùng SceneIndex với cảnh bị đánh dấu, chỉ khi hai bản có cùng số cảnh.</summary>
    private async Task<StoryScene?> MapDraftSceneAsync(ModerationReviewFinding finding, StoryVersion draft, CancellationToken ct)
    {
        var reviewedScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == finding.StoryVersionId && !x.IsDeleted, cancellationToken: ct);
        var draftScenes = await _unitOfWork.Repository<StoryScene>().FindAsync(
            x => x.StoryVersionId == draft.Id && !x.IsDeleted, cancellationToken: ct);
        var flagged = reviewedScenes.FirstOrDefault(x => x.Id == finding.PartId);
        if (flagged is null || draftScenes.Count == 0 || reviewedScenes.Count != draftScenes.Count) return null;
        return draftScenes.FirstOrDefault(x => x.SceneIndex == flagged.SceneIndex);
    }
}
```

Lưu ý khi cài: nếu `FindAsync` trả kiểu khác `IReadOnlyList` (dùng `.Count`/`.Count()` cho khớp); nếu `finding.Note` có tên khác thì dùng đúng tên thuộc tính của `ModerationReviewFinding`; nếu `PublicReviewRequirements`/`ModerationFindingService.NotEditable` cần `using` thêm thì thêm. `MediaNotReady` được kiểm cả khi bản nháp chưa có cảnh (`MapDraftSceneAsync` trả null thì chỉ sau khi đã qua `story.Status`), đúng thứ tự: RevisionRequired → MediaNotReady → TargetChanged → AttemptsExhausted.

- [ ] **Step 4: Chạy test, thấy đạt**

Run: cùng lệnh Step 2, rồi `--filter "FullyQualifiedName~MediaGenerationService|FullyQualifiedName~StoryRegeneration|FullyQualifiedName~UserFacingMessages"` và `dotnet build StoryPlatform.sln --artifacts-path <như trên>`.
Expected: PASS, 0 lỗi build. Nếu một test cũ phụ thuộc chữ ký `RegenerateAsync`/ctor bị vỡ, sửa tối thiểu và ghi vào báo cáo.

---

### Task 4: API — hai endpoint trong `MediaGenerationController`

**Việc này làm gì (nói dễ hiểu):** Mở hai đường gọi cho giao diện: một để xem các ảnh của cảnh có lỗi và số lượt còn lại, một để bấm "Tạo lại ảnh". Gọi tạo lại trả về "đã nhận" ngay, ảnh được sinh nền như sinh lại ảnh thông thường.

**Cần thêm / còn thiếu:**
- Đã có: `MediaGenerationController` (quyền `Shared.MediaGenerate`, route `api/v1/stories/{storyId}/media`, mẫu `RegenerateIllustrationBeat` trả 202 với giới hạn tần suất AI); bộ test snapshot phân quyền endpoint.
- Cần thêm: 2 route mới; cập nhật snapshot phân quyền (2 khóa mới).
- Còn thiếu / ngoài phạm vi: Frontend gọi API (Task 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Api/Controllers/MediaGenerationController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
- Test: `tests/StoryPlatform.UnitTests/Authorization/EndpointAuthorizationMatrixTests.cs` (test sẵn có, không sửa)

**Interfaces:**
- Consumes: `IMediaGenerationService.GetFindingImageOptionsAsync / RegenerateIllustrationForFindingAsync`, DTO của Task 3.
- Produces: `GET api/v1/stories/{storyId}/media/findings/{findingId}/image-options` → `ApiResponse<FindingImageOptionsDto>`; `POST api/v1/stories/{storyId}/media/findings/{findingId}/image-regeneration` → 202.

- [ ] **Step 1: Chạy test phân quyền để thấy lỗi sau khi thêm route (Step 2 làm trước nếu cần)** — thêm route ở Step 2 rồi chạy test snapshot, thấy `Matrix_matches_snapshot` báo 2 khóa mới.

- [ ] **Step 2: Cài đặt** — trong `MediaGenerationController.cs`, ngay dưới `RegenerateIllustrationBeat`:

```csharp
    [HttpGet("findings/{findingId:int}/image-options")]
    [ProducesResponseType(typeof(ApiResponse<FindingImageOptionsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<FindingImageOptionsDto>>> GetFindingImageOptions(
        int storyId, int findingId, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        return Ok(ApiResponse<FindingImageOptionsDto>.Ok(await _service.GetFindingImageOptionsAsync(userId, storyId, findingId, cancellationToken)));
    }

    [HttpPost("findings/{findingId:int}/image-regeneration")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegenerateFindingImage(
        int storyId, int findingId, FindingImageRegenerationRequest request, CancellationToken cancellationToken)
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!int.TryParse(value, out var userId)) throw new UnauthorizedAccessException();
        await _service.RegenerateIllustrationForFindingAsync(userId, storyId, findingId, request, cancellationToken);
        return Accepted();
    }
```

Thêm `using` còn thiếu (`StoryPlatform.Application.Features.MediaGeneration.Models`) nếu cần.

- [ ] **Step 3: Cập nhật snapshot phân quyền**

Run (PowerShell): `$env:UPDATE_AUTHZ_SNAPSHOT='1'; dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"; Remove-Item Env:UPDATE_AUTHZ_SNAPSHOT`
Mở `git diff` của `endpoint-authorization.snapshot.json`: chỉ được thêm **2 khóa** mới (2 route trên) cùng quyền `Shared.MediaGenerate`; nếu có thay đổi khác, dừng và báo.

- [ ] **Step 4: Chạy lại không có biến môi trường**

Run: `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <như trên> --filter "FullyQualifiedName~EndpointAuthorizationMatrixTests"` — chạy với thư mục artifacts tạm trong repo nếu test tìm `.sln` (xóa thư mục sau khi chạy).
Expected: PASS.

---

### Task 5: Frontend — nút "Tạo lại ảnh theo ghi chú" ở mục lỗi ảnh

**Việc này làm gì (nói dễ hiểu):** Trong bảng "Việc cần sửa" của người sáng tác, mục lỗi về ảnh có thêm nút tạo lại ảnh. Bấm vào sẽ hiện các ảnh của cảnh đó để chọn, cho biết còn mấy lần, và nếu chưa làm được thì nói rõ lý do bằng tiếng Việt (ví dụ cần chuẩn bị media cho bản sửa trước). Sau khi gửi yêu cầu, người dùng được hướng tới bước duyệt media sẵn có để xem ảnh mới và xác nhận.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorFindingsPanel` (đã gắn `FindingAiFixCard` cho mục lỗi chữ), service gọi API, mẫu component/test của Phần C (`FindingAiFix.tsx`, `findingAiFix.test.tsx`), nhãn lỗi tiếng Việt cho `AI_FIX_*`.
- Cần thêm: kiểu dữ liệu và hai hàm gọi API; component `FindingImageFix`; gắn vào `CreatorFindingsPanel` cho `partType === 'scene_image'`; thông báo cho `AI_FIX_MEDIA_NOT_READY`; cập nhật `core-api-coverage.json`.
- Còn thiếu / ngoài phạm vi: bìa, giọng đọc; tự điều hướng vào màn duyệt media (chỉ hiện liên kết/nhắc).

**Files (repo `E:\Capstone\AI_Storytelling_Frontend`, gốc package `src`):**
- Create: `src/app/features/staff/FindingImageFix.tsx`
- Create: `src/tests/unit/staff/findingImageFix.test.tsx`
- Modify: `src/app/types/backendContracts.ts`, service gọi API (file đang chứa `regenerateIllustration`: `src/app/services/aiStoryCreationService.ts` hoặc `creatorPublicationService.ts` — chọn nơi các hàm creator-findings đã nằm, ghi vào báo cáo), `src/app/features/staff/CreatorFindingsPanel.tsx`, `src/docs/core-api-coverage.json`

**Interfaces:**
- Consumes: hai route của Task 4; type `FindingImageOptionsDto` (camelCase), `StoryMediaPackage` sẵn có (để lấy ảnh theo `beatId`/`assetId`).
- Produces: `FindingImageFixCard` (props: `storyId`, `finding`, `onStarted`), các hàm thuần `imageFixBlockedMessage(code)`, `imageAttemptsLabel(used, max)`.

- [ ] **Step 1: Viết test thất bại** (`findingImageFix.test.tsx`, theo kiểu `findingAiFix.test.tsx`): (1) `imageFixBlockedMessage` trả đúng câu tiếng Việt cho 4 mã (`AI_FIX_REVISION_REQUIRED`, `AI_FIX_MEDIA_NOT_READY`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_ATTEMPTS_EXHAUSTED`); (2) `imageAttemptsLabel(1, 2)` = "Còn 1/2 lần"; (3) render khi `eligible=false` → hiện thông báo lý do, nút gửi bị khóa; (4) render khi `eligible=true` với 2 ảnh → chọn ảnh thứ hai rồi bấm gửi gọi API với đúng `beatId`, `storyVersionId`, `packageRevision`, `expectedConfirmed`, và một `operationId` không rỗng; (5) lỗi 409 `AI_FIX_ATTEMPTS_EXHAUSTED` từ API hiện thông báo tiếng Việt qua `toast`/vùng lỗi theo quy ước sẵn có.

- [ ] **Step 2: Chạy test thấy lỗi** — Run (trong `E:\Capstone\AI_Storytelling_Frontend\src`): `npx vitest run tests/unit/staff/findingImageFix.test.tsx` → FAIL (module chưa có).

- [ ] **Step 3: Cài đặt** — đọc `src/AGENTS.md` và `FindingAiFix.tsx` trước, bắt chước lớp CSS/token/`Dialog`/`toast`. Component ≤ ~250 dòng, chữ Việt có dấu, không màu cứng, không mock trong `app/`. `operationId` sinh bằng `crypto.randomUUID()` (như các lần gọi sinh lại ảnh sẵn có nếu đã có hàm sinh mã). Thông điệp mã lỗi:

```ts
export const imageFixBlockedMessage = (code: string | null): string => ({
  AI_FIX_REVISION_REQUIRED: 'Hãy bấm "Tạo bản chỉnh sửa" trước khi tạo lại ảnh.',
  AI_FIX_MEDIA_NOT_READY: 'Hãy chuẩn bị và duyệt media cho bản sửa trước khi tạo lại ảnh.',
  AI_FIX_TARGET_CHANGED: 'Cảnh này đã thay đổi so với bản được yêu cầu sửa. Hãy tạo lại ảnh thủ công.',
  AI_FIX_ATTEMPTS_EXHAUSTED: 'Đã dùng hết lượt tạo lại ảnh cho mục này. Hãy thay ảnh thủ công.',
} as Record<string, string>)[code ?? ''] ?? 'Chưa thể tạo lại ảnh lúc này.';

export const imageAttemptsLabel = (used: number, max: number): string => `Còn ${Math.max(max - used, 0)}/${max} lần`;
```

`CreatorFindingsPanel.tsx`: với `finding.partType === 'scene_image'` render `FindingImageFixCard` (không làm file vượt thêm đáng kể; nếu vượt ~250 dòng nhiều, đưa phần điều kiện vào `FindingImageFix.tsx`). Cập nhật `core-api-coverage.json` theo cách `creatorPublicationService` đã làm cho Phần C (dòng route mới, đúng định dạng file; không sửa dòng khác).

- [ ] **Step 4: Chạy kiểm tra** — Run (trong `src`): `npx tsc --noEmit`, `npx eslint app`, `npx vitest run` (toàn bộ). Expected: sạch / đạt hết.

---

### Task 6: Trang hướng dẫn test API + kiểm tra toàn bộ

**Việc này làm gì (nói dễ hiểu):** Thêm vào trang hướng dẫn test API các ca thử cho tính năng tạo lại ảnh (đúng/sai, hết lượt, sai quyền), rồi chạy toàn bộ build và test của cả hai repo để chắc chắn không hỏng gì cũ.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/moderation-findings-api-test-guide.html` (bị gitignore) với các bước Task 1–11 (Task 11 là AI gợi ý sửa chữ); khung/engine không được sửa (CLAUDE.md §13).
- Cần thêm: một bước "Task 12 — Tạo lại ảnh theo ghi chú" trong phần dữ liệu: `image-options` (đủ điều kiện, chưa có bản nháp, chưa có gói media, cảnh lệch), `image-regeneration` (đúng, hết lượt, beat ngoài cảnh, mục lỗi không phải ảnh, không token, sai vai trò); lưu ý thứ tự chạy và dữ liệu seed cần có gói media.
- Còn thiếu / ngoài phạm vi: thử với dịch vụ ảnh thật (cần khóa/ chi phí).

**Files:**
- Modify: `docs/api/moderation-findings-api-test-guide.html` (chỉ `STEPS`, `OVERRIDES`/`SEEDAPI`/`TESTDATA` liên quan; không sửa phần engine)

- [ ] **Step 1: Kiểm seed** — xem `Database/Seed` xem có truyện của `creator_demo` đã có bản nháp + gói media + mục lỗi `scene_image` chưa. Nếu chưa, ghi rõ trong test là cần dựng dữ liệu (tạo bản sửa, chuẩn bị media) và đặt ca "đúng" ở dạng `todo`/mô tả thủ công thay vì bịa id.
- [ ] **Step 2: Viết bước mới** theo đúng cấu trúc các bước Task 10–11 (id, title `"Task 12 — Tạo lại ảnh theo ghi chú"`, desc, flow, apis với `detail`, `body`, `resp`; mỗi test case `[loại, tình huống, kết quả mong đợi, dữ liệu, body?]`, kết quả mong đợi ghi mã HTTP và `message`/`errorCode` đúng như code; mật khẩu chỉ ghi mật khẩu demo của seed).
- [ ] **Step 3: Mở trang trong trình duyệt** (`file:///E:/Capstone/AI_Storytelling_Backend/docs/api/moderation-findings-api-test-guide.html`): không lỗi console; có "Task 12"; số API/test case đúng; vài request JSON dựng ra đúng tài khoản/URL/body.
- [ ] **Step 4: Kiểm tra toàn bộ Backend**
  Run: `dotnet build StoryPlatform.sln --artifacts-path <như trên>` và `dotnet test tests/StoryPlatform.UnitTests --artifacts-path <thư mục artifacts tạm trong repo>` (để test tìm `.sln` cũng đạt), `dotnet test tests/StoryPlatform.AI.IntegrationTests …`, `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ModerationFindingModelTests"`; **xóa thư mục artifacts tạm** sau khi chạy.
  Expected: 0 lỗi build; test đạt hết (không còn lỗi môi trường nếu dùng thư mục trong repo).
- [ ] **Step 5: Kiểm tra toàn bộ Frontend** — trong `src`: `npx tsc --noEmit`, `npx eslint app`, `npx vitest run`. Expected: sạch / đạt hết.
- [ ] **Step 6: Kiểm tra cây làm việc** — `git status --short` ở cả hai repo: chỉ có các file trong bảng File Structure (cộng spec/plan C2); `models.json` vẫn chưa theo dõi; không file thừa/thư mục artifacts tạm.

---

## Ánh xạ spec → Task (tự rà soát)

| Mục spec | Task |
|---|---|
| §3 Dữ liệu (2 cột, chỉ mục, cấu hình, đếm lượt, loại khỏi gói) | 1 |
| §6 Worker ghép ghi chú vào `PromptFeedback` | 2 |
| §5 Điều kiện và quy tắc (1–8) | 3 |
| §4 API (2 route, DTO, `blockedReason`) | 3 (DTO, dịch vụ), 4 (route) |
| §7 Frontend | 5 |
| §8 Kiểm thử (unit, model, snapshot, FE, trang hướng dẫn) | 1–6 |
| §9 Ngoài phạm vi (bìa, audio, tất cả ảnh một lần) | không làm (ghi trong các task) |

## Quyết định / sai lệch giữa spec và code (đã chọn)

- **Route** đặt trong `MediaGenerationController` (tiền tố `api/v1/stories/{storyId}/media`, quyền `Shared.MediaGenerate`) thay vì dưới `/creator/...`, để dùng chung kiểm tra quyền/tần suất của luồng media; spec đã ghi đúng như vậy.
- **Không dùng `ImageRegenerationLimit` của gói** cho lần gọi theo mục lỗi, và loại ảnh theo mục lỗi khỏi số đếm của gói (Task 1) để hai bộ đếm không lẫn.
- **Ghi chú lấy từ `finding.Note` phía server**, nên người sáng tác không thể gửi prompt tùy ý qua endpoint này.
- **Kiểm tra bản nháp mở** được nhắc lại trong dịch vụ media (không dùng chung hàm private `RequireDraftAsync` của Phần C) để tránh sửa Phần C; nếu muốn bỏ trùng lặp, rút gọn thành một hàm tĩnh dùng chung ở một lần dọn dẹp sau.
- **Chưa kiểm chứng với dịch vụ sinh ảnh thật**: toàn bộ test dùng nhà cung cấp giả; chất lượng ảnh và việc Gemini thực sự theo ghi chú cần thử tay.
- Các chữ ký/tên thuộc tính cần xác nhận khi thực thi (đã ghi cạnh từng bước): `ModerationReviewFinding.Note`, kiểu trả về của `FindAsync`, `InternalsVisibleTo` của dự án test, trợ giúp seed của `FakeUnitOfWork`, điều kiện của `ListLatestRoundAsync`.
