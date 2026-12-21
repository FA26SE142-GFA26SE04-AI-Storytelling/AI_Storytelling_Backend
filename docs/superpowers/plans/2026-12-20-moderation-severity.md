# Moderation severity levels (Part B) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: dùng `superpowers:subagent-driven-development` (khuyến nghị) hoặc `superpowers:executing-plans` để chạy từng Task. Các bước dùng checkbox (`- [ ]`). Kế hoạch **không có bước commit** (CLAUDE.md §3: không tự commit/push).

**Goal:** Moderator đánh dấu từng mục lỗi là **Nhẹ (Minor)** hoặc **An toàn (Safety)** khi yêu cầu sửa. Có mục An toàn → truyện bị gỡ khỏi thư viện ngay (như hôm nay). Chỉ có mục Nhẹ và truyện đang công khai → truyện **vẫn công khai**, Creator có hạn 14 ngày để sửa và gửi lại; hệ thống nhắc trước 3 ngày và tự gỡ khi quá hạn mà chưa gửi lại.

**Architecture:** Thêm enum `FindingSeverity` + 4 cột (2 trên `moderation_findings`, 2 trên `moderation_items`). `ModerationFindingService` chuẩn hóa/kiểm tra severity cho cả Duyệt công khai lẫn Báo cáo nội dung (dùng chung `PrepareAsync`). `ContentReportReviewService.DecideRequestEditAsync` quyết định gỡ ngay hay giữ công khai + đặt `RevisionDueAt`. Job mới `MinorRevisionSweepService` (chạy trong `ModerationSweepWorker`, 5 phút/lần) nhắc hạn và gỡ truyện quá hạn. Frontend thêm công tắc Nhẹ/An toàn, nhãn, dòng tóm tắt và banner hạn sửa.

**Tech Stack:** .NET / EF Core + PostgreSQL (enum lưu string, jsonb), xUnit + Moq (`ContentReportHarness`, `PublicStoryReviewHarness`), Next.js 16 / React 19 / vitest (repo Frontend riêng).

**Spec:** `docs/superpowers/specs/2026-12-20-moderation-severity-design.md` (ràng buộc). Part A (đã commit): `docs/superpowers/plans/2026-12-20-moderation-findings.md`.

---

## Quyết định đã chốt cho Task 5 (phát hiện khi đọc code)

Spec §6.1 giữ truyện **công khai** sau yêu cầu sửa nhẹ, nhưng code hiện tại chặn đường sửa-và-gửi-lại của Creator khi truyện còn công khai:

- `CreatorPublicationService.CreateRevisionAsync` ném `MODERATOR_REMOVAL_REQUIRED` khi `story.IsPublished`; `ComputeCanCreateRevision` trả `false` khi `story.IsPublished`.
- `PublicStorySubmissionService` ném `CURRENT_UNPUBLISHED_VERSION_REQUIRED` khi `story.IsPublished`.
- Tạo bản sửa đổi `IsCurrent` sang bản mới (bé đọc theo bản `IsCurrent` — `ChildStoryLookup.FindAsync`) và ghi đè `story.Title/Content` ⇒ nếu truyện vẫn công khai thì **bản nháp chưa duyệt lộ tới bé**, vi phạm ràng buộc "mọi thay đổi nội dung trẻ thấy phải được người duyệt".

**Đã chốt (người dùng chọn "Cách 1" ngày 2026-12-20; spec §6.2a):** cho phép Creator tạo bản sửa khi truyện đang "công khai-chờ sửa nhẹ", và **trong cùng transaction gỡ truyện khỏi thư viện ngay lúc bắt đầu sửa** (không chạy archive handler — tiền lệ `DecideRemovalAsync`). Nghĩa là "vẫn công khai" kéo dài đến khi Creator bắt đầu sửa hoặc quá hạn; sau đó truyện chờ duyệt lại như luồng cũ. Phương án khác (bé tiếp tục đọc bản đã duyệt trong lúc có bản nháp) phải đổi đường đọc của bé — **ngoài spec**, cần quyết định riêng.

## Global Constraints (từ spec)

- Enum `FindingSeverity { Minor = 1, Safety = 2 }` lưu **string(16)**, NOT NULL, mặc định `Minor` (cột `moderation_findings.Severity`); `SafetyReasonsJson` jsonb NULL (mảng mã; ≥1 mã khi Safety, null/rỗng khi Minor).
- `moderation_items` thêm `RevisionDueAt` timestamptz null, `RevisionReminderSentAt` timestamptz null. **Một migration** thêm đủ 4 cột; dòng cũ `Severity='Minor'`, các cột kia null. Cập nhật `Database/ai_storytelling_platform.dbml` và `Database/Seed/104_moderation_findings.sql` (thêm cột `Severity`).
- 10 mã lý do an toàn (`StoryRejectionReasons.FindingSafetyCodes`, **public**): `severe_violence, sexual_content, dangerous_behavior, self_harm, discrimination_hate, bullying_abuse, psychological_impact, misinformation, social_vices, privacy_child_exploitation`. `idea_deviation` và `education_message` **chỉ** dành cho Nhẹ. Tập `SafetyCodes` 7 mã **private** hiện có (dùng cho `ArchiveReasonFor` của "Gỡ và khóa") **giữ nguyên, không đổi**.
- Đầu vào: `ChangeRequestPartDto` thêm `severity` (string; thiếu → `Minor`) và `safetyReasons` (string[]). `severity` không hợp lệ → 400 `MODERATION_DECISION_INVALID`; Safety không có lý do → 400 `FINDING_SAFETY_REASON_REQUIRED`; mã ngoài 10 mã, hoặc Minor mà có lý do → 400 `FINDING_SAFETY_REASON_INVALID`; mã được chuẩn hóa (trim, lowercase, bỏ trùng). Thông điệp trong `UserFacingMessages`: `FINDING_SAFETY_REASON_REQUIRED` = "Mục lỗi mức An toàn cần chọn ít nhất một lý do."; `FINDING_SAFETY_REASON_INVALID` = "Lý do an toàn không hợp lệ cho mục lỗi này." (ném `new BadRequestException(code, code)` như các mã Part A).
- Đầu ra: `ModerationFindingDto` + `severity`, `safetyReasons`; `ContentReportDecisionResultDto` + `keptPublic` (bool), `revisionDueAt`; `CreatorPublicationStatus` và `CreatorContentReportDto` + `revisionDueAt` (của yêu cầu sửa còn hiệu lực gần nhất, ngược lại null); JSON Feedback (`item.Feedback`, `ReviewFeedback`) mỗi part + `severity`, `safetyReasons`.
- Thông báo: payload `ContentModerationResult` thêm `keptPublic`, `revisionDueAt`; thêm `NotificationType.ContentRevisionDueSoon = 57`, `ContentRevisionExpiredUnpublished = 58`, payload `storyId, storyTitle, moderationItemId, revisionDueAt`.
- Cấu hình `Moderation:MinorRevision`: `DeadlineDays` mặc định 14 (1..90), `ReminderDaysBefore` mặc định 3 (0..DeadlineDays-1; 0 = không nhắc).
- "Thiếu severity = Minor". Không đổi đường đọc truyện của bé. Severity của Báo cáo (Part A `ContentReport`) **không** làm gì ở Duyệt công khai (chỉ để hiển thị; không gỡ/không đặt hạn).
- Không commit/push. Không đụng `models.json` (file untracked có sẵn).
- **Build/test** luôn kèm `--artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` (Visual Studio khóa `bin`). Lỗi **chỉ do môi trường** khi chạy từ đường dẫn đó: test tìm `StoryPlatform.sln` (`SeedDataAlignmentTests`) và `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization` — ghi nhận, không sửa.
- Lệnh EF: `dotnet ef migrations add <Name> --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`.
- Plan nhắm theo tên **thật** trong code (khác Part A plan): entity `ModerationReviewFinding` (không phải `ModerationFinding`), `DbSet ModerationReviewFindings`, lỗi ném `new BadRequestException(code, code)`, carry-over qua `PlanVerdictsAsync` / `ApplyVerdictPlan`.

## File Structure

| Hành động | Đường dẫn | Task |
|---|---|---|
| Create | `src/Core/StoryPlatform.Domain/Enums/FindingSeverity.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Domain/Entities/ModerationReviewFinding.cs`, `ModerationItem.cs` | 1 |
| Modify | `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationReviewFindingConfiguration.cs`, `ModerationItemConfiguration.cs` | 1 |
| Create (generated) | `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddModerationSeverity.cs` + `.Designer.cs`; Modify `ApplicationDbContextModelSnapshot.cs` | 1 |
| Modify | `Database/ai_storytelling_platform.dbml`, `Database/Seed/104_moderation_findings.sql` | 1, 4 |
| Modify | `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs` | 1 |
| Modify | `…/Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs`, `ModerationFindingDtos.cs` | 2 |
| Modify | `…/Application/Features/Moderation/StoryModerationParts.cs`, `ModerationFindingService.cs` | 2 |
| Modify | `…/Application/Common/Exceptions/UserFacingMessages.cs` | 2 |
| Modify | `…/Moderation/Services/PublicStoryReviewService.Decision.cs` (feedback JSON + carried parts) | 2 |
| Modify | `tests/…/Common/UserFacingMessagesTests.cs`, `tests/…/Features/Moderation/ModerationFindingServiceTests.cs` | 2 |
| Create | `…/Application/Features/Moderation/MinorRevisionOptions.cs` | 3 |
| Modify | `…/ContentReports/Services/ContentReportReviewService.cs` (ctor), `.Decision.cs`; `…/ContentReports/DTOs/ContentReportDtos.cs`; Application `DependencyInjection.cs`; Infrastructure `DependencyInjection.cs`; `StoryPlatform.Api/appsettings.json` | 3 |
| Modify | `tests/…/Features/ContentReports/ContentReportReviewServiceTests.cs`, `StoryArchiveConsequencesTests.cs` (nếu vỡ) | 3 |
| Create | `…/Moderation/Interfaces/IMinorRevisionSweepService.cs`, `…/Moderation/Services/MinorRevisionSweepService.cs`, `tests/…/Features/Moderation/MinorRevisionSweepServiceTests.cs` | 4 |
| Modify | `Domain/Enums/NotificationType.cs`, `Application/Features/Notifications/NotificationGroups.cs`, `Infrastructure/BackgroundServices/ModerationSweepWorker.cs`, Application `DependencyInjection.cs`, `tests/…/Notifications/NotificationGroupsTests.cs` | 4 |
| Modify | `…/Moderation/Services/CreatorPublicationService.cs` + `tests/…/CreatorPublicationServiceTests.cs` | 5 |
| Modify | `…/Moderation/DTOs/CreatorPublicationDtos.cs`, `CreatorPublicationService.cs`, `ContentReports/DTOs/ContentReportDtos.cs` (`ReportedStoryDto.IsPublished`, `ContentReportDetailDto.MinorRevisionDeadlineDays`), `ReportedContentBuilder.cs`, `ContentReportReviewService.cs` (GetDetail), `tests/…/ModerationQueueServiceTests.cs` | 6 |
| Create (FE) | `E:\Capstone\AI_Storytelling_Frontend\src\app\features\staff\findingSeverity.tsx` | 7 |
| Modify (FE) | `types/backendContracts.ts`, `ChangePartsEditor.tsx`, `changeRequestOptions.ts`, `ContentReportReviewPanel.tsx`, `FindingVerdictsSection.tsx`, `CreatorFindingsPanel.tsx`, `CreatorMyStories.tsx`, `CreatorContentReports.tsx`, `CreatorReportDetailDialog.tsx`, `lib/notifications.ts`, `tests/unit/staff/moderationFindings.test.tsx`, `tests/unit/lib/notifications.test.ts` | 7 |
| Modify | `docs/api/moderation-findings-api-test-guide.html` (chỉ phần dữ liệu) | 8 |

**File mới (CLAUDE.md §3):** (1) `FindingSeverity.cs` — enum domain, bắt buộc vì cột lưu enum. (2) Migration `AddModerationSeverity` — sinh bằng `dotnet ef`. (3) `MinorRevisionOptions.cs` — lớp cấu hình bind `Moderation:MinorRevision`, theo mẫu `GrayZoneOptions`. (4) `IMinorRevisionSweepService.cs` + `MinorRevisionSweepService.cs` — job nhắc/gỡ, tách khỏi `ModerationSweepService` (đã dài) để dễ test; (5) `MinorRevisionSweepServiceTests.cs` — test của job. (6) FE `findingSeverity.tsx` — gom hằng số/nhãn/badge/banner dùng chung 5 component, tránh nhân bản (mỗi component còn ≤ ~250 dòng).

---

### Task 1: Domain + lưu trữ (enum, 4 cột, migration, DBML, seed)

**Việc này làm gì (nói dễ hiểu):** Chuẩn bị chỗ lưu cho mức độ lỗi. Mỗi mục lỗi sẽ có thêm "mức" (Nhẹ hoặc An toàn) và danh sách lý do an toàn; mỗi yêu cầu sửa của báo cáo nội dung có thêm hạn sửa và dấu "đã nhắc hạn". Dữ liệu cũ tự hiểu là mức Nhẹ, nên không có gì thay đổi với những truyện đang xử lý.

**Cần thêm / còn thiếu:**
- Đã có: bảng `moderation_findings` (entity `ModerationReviewFinding`), bảng `moderation_items` (entity `ModerationItem`), mẫu enum-lưu-chuỗi với `HasConversion<string>()` + `HasDefaultValue`/`HasSentinel` trong `ModerationItemConfiguration`, test mô hình `ModerationFindingModelTests`.
- Cần thêm: enum `FindingSeverity`; 2 thuộc tính trên finding, 2 trên item; cấu hình EF; 1 migration `AddModerationSeverity` (4 cột); cập nhật DBML + seed `104`; test siêu dữ liệu 4 cột.
- Còn thiếu / ngoài phạm vi: đọc/ghi giá trị (Task 2–3); chỉ mục trên `RevisionDueAt` — không thêm (job lọc theo `Status=ChangesRequested`, số dòng nhỏ); nếu EXPLAIN cho thấy chậm thì xử lý sau.

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/FindingSeverity.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/ModerationReviewFinding.cs`, `src/Core/StoryPlatform.Domain/Entities/ModerationItem.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ModerationReviewFindingConfiguration.cs`, `ModerationItemConfiguration.cs`
- Create (sinh bằng EF): `src/Core/StoryPlatform.Infrastructure/Migrations/*_AddModerationSeverity*.cs`; Modify `ApplicationDbContextModelSnapshot.cs`
- Modify: `Database/ai_storytelling_platform.dbml`, `Database/Seed/104_moderation_findings.sql`
- Test: `tests/StoryPlatform.IntegrationTests/ModerationFindingModelTests.cs`

**Interfaces:**
- Produces: `FindingSeverity { Minor = 1, Safety = 2 }`; `ModerationReviewFinding.Severity` (`FindingSeverity`, mặc định `Minor`), `ModerationReviewFinding.SafetyReasonsJson` (`string?`); `ModerationItem.RevisionDueAt` / `RevisionReminderSentAt` (`DateTime?`).

- [ ] **Step 1: Viết test mô hình thất bại**

Thêm vào `ModerationFindingModelTests.cs` (dùng đúng cách dựng `ApplicationDbContext` với `UseNpgsql("Host=localhost;Database=model_only;…")` như test sẵn có `ModerationReviewFinding_MapsToTableWithStringEnumsAndIndexes`; cần `using Microsoft.EntityFrameworkCore;` để dùng `GetColumnType()`):

```csharp
[Fact]
public void ModerationSeverity_MapsFourNewColumns()
{
    using var db = CreateModelOnlyContext(); // cùng cách dựng context của test bên trên (tách helper nếu test cũ đang inline)
    var finding = db.Model.FindEntityType(typeof(ModerationReviewFinding))!;
    var severity = finding.FindProperty(nameof(ModerationReviewFinding.Severity))!;
    Assert.False(severity.IsNullable);
    Assert.Equal(16, severity.GetMaxLength());
    Assert.Equal(typeof(string), severity.GetProviderClrType());
    Assert.Equal(FindingSeverity.Minor, severity.GetDefaultValue());

    var reasons = finding.FindProperty(nameof(ModerationReviewFinding.SafetyReasonsJson))!;
    Assert.True(reasons.IsNullable);
    Assert.Equal("jsonb", reasons.GetColumnType());

    var item = db.Model.FindEntityType(typeof(ModerationItem))!;
    Assert.True(item.FindProperty(nameof(ModerationItem.RevisionDueAt))!.IsNullable);
    Assert.True(item.FindProperty(nameof(ModerationItem.RevisionReminderSentAt))!.IsNullable);
}
```

- [ ] **Step 2: Chạy, xác nhận lỗi biên dịch/thất bại**

`dotnet test tests/StoryPlatform.IntegrationTests/StoryPlatform.IntegrationTests.csproj --filter "FullyQualifiedName~ModerationFindingModelTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts`
Expected: FAIL (build error: `Severity`/`RevisionDueAt` chưa tồn tại).

- [ ] **Step 3: Tạo enum**

`src/Core/StoryPlatform.Domain/Enums/FindingSeverity.cs`:

```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Mức độ của một mục lỗi kiểm duyệt: Nhẹ (có hạn sửa) hoặc An toàn (gỡ truyện ngay).</summary>
public enum FindingSeverity
{
    Minor = 1,
    Safety = 2
}
```

- [ ] **Step 4: Thêm thuộc tính entity**

`ModerationReviewFinding.cs` (sau `Note`):

```csharp
    /// <summary>Mức độ lỗi. Dòng cũ và dữ liệu thiếu mức đều là Minor.</summary>
    public FindingSeverity Severity { get; set; } = FindingSeverity.Minor;

    /// <summary>Mảng JSON mã lý do an toàn (đúng 10 mã trong <c>StoryRejectionReasons.FindingSafetyCodes</c>); null khi Minor.</summary>
    public string? SafetyReasonsJson { get; set; }
```

`ModerationItem.cs` (cạnh `RemovedAt`):

```csharp
    /// <summary>Hạn Creator sửa và gửi lại khi báo cáo chỉ có lỗi Nhẹ và truyện vẫn công khai (null = không có hạn).</summary>
    public DateTime? RevisionDueAt { get; set; }

    /// <summary>Lúc đã gửi thông báo nhắc sắp hết hạn (đảm bảo chỉ nhắc một lần).</summary>
    public DateTime? RevisionReminderSentAt { get; set; }
```

- [ ] **Step 5: Cấu hình EF**

`ModerationReviewFindingConfiguration.cs` (cạnh `Verdict`):

```csharp
        builder.Property(x => x.Severity).HasConversion<string>().HasMaxLength(16).IsRequired()
            .HasDefaultValue(FindingSeverity.Minor);
        builder.Property(x => x.SafetyReasonsJson).HasColumnType("jsonb");
```
(thêm `using StoryPlatform.Domain.Enums;`). Nếu EF cảnh báo sentinel, làm đúng theo mẫu `.HasDefaultValue(...).HasSentinel(...)` đang dùng trong `ModerationItemConfiguration`.

`ModerationItemConfiguration.cs`: không cần cấu hình thêm cho 2 cột `DateTime?` (map mặc định `timestamp with time zone`). Mở file xác nhận các cột `DateTime?` cạnh đó (vd `RemovedAt`) không có cấu hình đặc biệt; nếu có thì sao y.

- [ ] **Step 6: Sinh migration và kiểm**

`dotnet ef migrations add AddModerationSeverity --project src/Core/StoryPlatform.Infrastructure/StoryPlatform.Infrastructure.csproj --startup-project src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj --output-dir Migrations`

Mở file `Up()` mới và xác nhận đúng 4 `AddColumn`: `Severity` (`character varying(16)`, `nullable: false`, `defaultValue: "Minor"`), `SafetyReasonsJson` (`jsonb`, nullable), `RevisionDueAt`, `RevisionReminderSentAt` (`timestamp with time zone`, nullable); `Down()` xóa đúng 4 cột. **Không** có thay đổi nào khác (nếu có drift ngoài 4 cột thì dừng và báo). Không chạy `database update`.

- [ ] **Step 7: DBML**

`Database/ai_storytelling_platform.dbml`: thêm khối `Enum FindingSeverity { Minor Safety }` cạnh `Enum FindingVerdict` (~L177-185); trong `Table moderation_findings` (~L1468, cột theo thứ tự chữ cái) thêm `SafetyReasonsJson jsonb` và `Severity FindingSeverity [note: 'EF PostgreSQL type: character varying(16)']` (theo cú pháp của `CreatorResponse` cùng bảng); trong `Table moderation_items` thêm `RevisionDueAt timestamptz` và `RevisionReminderSentAt timestamptz` (theo chữ cái, gần `RemovedAt`/`RowVersion`). Làm giống dòng cùng kiểu đang có trong file.

- [ ] **Step 8: Seed**

`Database/Seed/104_moderation_findings.sql`: thêm `"Severity"` vào danh sách cột của `INSERT INTO moderation_findings (...)` và `'Minor'` vào đúng vị trí giá trị của cả hai dòng seed (id 1, 2). Giữ `ON CONFLICT ("Id") DO NOTHING`.

- [ ] **Step 9: Chạy test, xác nhận PASS**

Lệnh ở Step 2. Expected: PASS (cả test cũ trong file). Chạy thêm `dotnet build` toàn solution để chắc migration biên dịch: `dotnet build StoryPlatform.sln --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` (Expected: 0 error).

---

### Task 2: Hợp đồng DTO + kiểm tra severity + mã lỗi + kế thừa mục lỗi

**Việc này làm gì (nói dễ hiểu):** Cho phép moderator gửi kèm mức (Nhẹ/An toàn) và lý do an toàn cho từng mục lỗi, dù ở màn Duyệt truyện hay Báo cáo nội dung. Hệ thống kiểm tra chặt (An toàn thì phải chọn lý do; Nhẹ thì không được có lý do; chỉ chấp nhận 10 mã an toàn), lưu lại, trả ra cho Creator/moderator xem, và giữ nguyên mức khi mục lỗi được "kế thừa" sang lần duyệt lại.

**Cần thêm / còn thiếu:**
- Đã có: `ChangeRequestPartDto`, `ModerationFindingService.PrepareAsync/Normalize`, kế thừa mục lỗi qua `PlanVerdictsAsync` (tạo bản mới với `PreviousFindingId`), `ModerationFindingDto` + `ToDto`, JSON `Feedback`/`ReviewFeedback` có mảng `parts`, hệ mã lỗi Part A (`FINDINGS_REQUIRED`…).
- Cần thêm: `severity`/`safetyReasons` trên DTO vào/ra; `StoryRejectionReasons.FindingSafetyCodes` (10 mã, public); kiểm tra + chuẩn hóa trong `Normalize`; 2 mã lỗi + thông điệp tiếng Việt; lưu `Severity`/`SafetyReasonsJson` khi tạo finding; sao chép sang bản kế thừa; thêm `severity`/`safetyReasons` vào JSON feedback (3 chỗ).
- Còn thiếu / ngoài phạm vi: hành vi gỡ/giữ công khai theo mức (Task 3); hiển thị phía Creator (Task 7); Báo cáo nội dung **không có** bước kế thừa (code hiện chỉ gọi `PrepareAsync`), nên chỉ Duyệt công khai dùng phần kế thừa.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/DTOs/PublicStoryReviewDtos.cs` (`ChangeRequestPartDto`, ~L279-286)
- Modify: `…/Moderation/DTOs/ModerationFindingDtos.cs` (`ModerationFindingDto`)
- Modify: `…/Moderation/StoryModerationParts.cs` (`StoryRejectionReasons`)
- Modify: `…/Moderation/ModerationFindingService.cs` (`PrepareAsync`, `Normalize`, `PlanVerdictsAsync`, `ToDto`, helper)
- Modify: `…/Common/Exceptions/UserFacingMessages.cs` (sau L133)
- Modify: `…/Moderation/Services/PublicStoryReviewService.Decision.cs` (L203-205, L220-226)
- Modify: `…/ContentReports/Services/ContentReportReviewService.Decision.cs` (L278, L312 — chỉ phần JSON part)
- Test: `tests/StoryPlatform.UnitTests/Common/UserFacingMessagesTests.cs`, `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationFindingServiceTests.cs`

**Interfaces:**
- Consumes: `FindingSeverity`, `ModerationReviewFinding.Severity/SafetyReasonsJson` (Task 1).
- Produces:
  - `ChangeRequestPartDto.Severity` (`string?`), `ChangeRequestPartDto.SafetyReasons` (`List<string>?`).
  - `ModerationFindingDto.Severity` (`FindingSeverity`, serialize dạng chuỗi), `ModerationFindingDto.SafetyReasons` (`IReadOnlyList<string>`).
  - `StoryRejectionReasons.FindingSafetyCodes` : `IReadOnlySet<string>` (public, đúng 10 mã).
  - `public static IReadOnlyList<string> ModerationFindingService.ReadSafetyReasons(string? json)`.
  - Mã lỗi `FINDING_SAFETY_REASON_REQUIRED`, `FINDING_SAFETY_REASON_INVALID` (ném `new BadRequestException(code, code)`).

- [ ] **Step 1: Viết test thất bại**

Thêm vào `UserFacingMessagesTests.cs` hai dòng vào Theory `Translate_ModerationFindingCodes_ReturnSpecificVietnamese`:

```csharp
    [InlineData("FINDING_SAFETY_REASON_REQUIRED", "Mục lỗi mức An toàn cần chọn ít nhất một lý do.")]
    [InlineData("FINDING_SAFETY_REASON_INVALID", "Lý do an toàn không hợp lệ cho mục lỗi này.")]
```

Thêm vào `ModerationFindingServiceTests.cs` (dùng đúng harness/helper như các test `PrepareAsync` hiện có để dựng story/version/cảnh; phần dưới ký hiệu `Prepare(parts)` = cuộc gọi `new ModerationFindingService(h.UnitOfWork.Object).PrepareAsync(story, version, parts, required: true)` mà các test đó đã dùng):

```csharp
    private static ChangeRequestPartDto Part(string? severity = null, params string[] reasons) => new()
    {
        PartType = "metadata", Note = "Cần sửa", Severity = severity, SafetyReasons = reasons.Length == 0 ? null : reasons.ToList()
    };

    [Fact]
    public async Task PrepareAsync_MissingSeverity_DefaultsToMinorWithNoReasons()
    {
        var set = await Prepare([Part()]);
        var finding = Assert.Single(set.Findings);
        Assert.Equal(FindingSeverity.Minor, finding.Severity);
        Assert.Null(finding.SafetyReasonsJson);
        Assert.Equal("Minor", Assert.Single(set.Parts).Severity);
    }

    [Fact]
    public async Task PrepareAsync_SafetyWithReasons_NormalizesTrimLowerDedupe()
    {
        var set = await Prepare([Part("safety", " Self_Harm ", "self_harm", "SEVERE_VIOLENCE")]);
        var finding = Assert.Single(set.Findings);
        Assert.Equal(FindingSeverity.Safety, finding.Severity);
        Assert.Equal(["self_harm", "severe_violence"], ModerationFindingService.ReadSafetyReasons(finding.SafetyReasonsJson));
    }

    [Fact]
    public async Task PrepareAsync_SafetyWithoutReasons_IsSafetyReasonRequired()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Prepare([Part("Safety")]));
        Assert.Equal("FINDING_SAFETY_REASON_REQUIRED", ex.Message);
        Assert.Equal("FINDING_SAFETY_REASON_REQUIRED", ex.ErrorCode);
    }

    [Theory]
    [InlineData("idea_deviation")]
    [InlineData("education_message")]
    [InlineData("not_a_code")]
    public async Task PrepareAsync_SafetyWithCodeOutsideTen_IsSafetyReasonInvalid(string code)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Prepare([Part("Safety", code)]));
        Assert.Equal("FINDING_SAFETY_REASON_INVALID", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_MinorWithReasons_IsSafetyReasonInvalid()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Prepare([Part("Minor", "self_harm")]));
        Assert.Equal("FINDING_SAFETY_REASON_INVALID", ex.Message);
    }

    [Fact]
    public async Task PrepareAsync_UnknownSeverity_IsModerationDecisionInvalid()
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => Prepare([Part("Critical")]));
        Assert.Equal("MODERATION_DECISION_INVALID", ex.Message);
    }

    [Fact]
    public void FindingSafetyCodes_AreExactlyTenAndExcludeMinorOnlyCodes()
    {
        Assert.Equal(10, StoryRejectionReasons.FindingSafetyCodes.Count);
        Assert.DoesNotContain("idea_deviation", StoryRejectionReasons.FindingSafetyCodes);
        Assert.DoesNotContain("education_message", StoryRejectionReasons.FindingSafetyCodes);
        Assert.Contains("psychological_impact", StoryRejectionReasons.FindingSafetyCodes);
    }
```

Thêm test kế thừa (cạnh test `PlanVerdictsAsync` hiện có; dựng finding của lần trước có `Severity = Safety`, `SafetyReasonsJson = "[\"self_harm\"]"` rồi gọi `PlanVerdictsAsync` với verdict `NotPassed`):

```csharp
    [Fact]
    public async Task PlanVerdictsAsync_CarriedFinding_KeepsSeverityAndReasons()
    {
        // Arrange: theo test carry-over sẵn có trong file, nhưng finding trước có Severity = Safety + SafetyReasonsJson
        // Act: PlanVerdictsAsync(current, currentVersion, [verdict NotPassed], FindingVerdictMode.RequestChanges)
        var carried = Assert.Single(plan.Carried);
        Assert.Equal(FindingSeverity.Safety, carried.Severity);
        Assert.Equal("[\"self_harm\"]", carried.SafetyReasonsJson);
    }
```

Thêm test `ToDto`:

```csharp
    [Fact]
    public void ToDto_ExposesSeverityAndReasons()
    {
        var dto = ModerationFindingService.ToDto(new ModerationReviewFinding
        {
            PartType = "metadata", Note = "x", Severity = FindingSeverity.Safety, SafetyReasonsJson = "[\"self_harm\"]"
        });
        Assert.Equal(FindingSeverity.Safety, dto.Severity);
        Assert.Equal(["self_harm"], dto.SafetyReasons);
    }
```

- [ ] **Step 2: Chạy, xác nhận thất bại**

`dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --filter "FullyQualifiedName~ModerationFindingServiceTests|FullyQualifiedName~UserFacingMessagesTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts`
Expected: FAIL (lỗi biên dịch: thuộc tính chưa có).

- [ ] **Step 3: DTO vào/ra**

`PublicStoryReviewDtos.cs`, trong `ChangeRequestPartDto` thêm:

```csharp
    /// <summary>"Minor" hoặc "Safety" (không phân biệt hoa thường); thiếu = Minor.</summary>
    public string? Severity { get; set; }

    /// <summary>Mã lý do an toàn; bắt buộc ≥ 1 khi Safety, phải rỗng khi Minor.</summary>
    public List<string>? SafetyReasons { get; set; }
```

`ModerationFindingDtos.cs`, trong `ModerationFindingDto` (cạnh `Verdict`, dùng cùng cách gắn `JsonStringEnumConverter` như thuộc tính enum `Verdict`):

```csharp
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FindingSeverity Severity { get; init; } = FindingSeverity.Minor;
    public IReadOnlyList<string> SafetyReasons { get; init; } = [];
```

- [ ] **Step 4: 10 mã an toàn**

`StoryModerationParts.cs`, trong `StoryRejectionReasons` (không đổi `SafetyCodes` private, không đổi `ArchiveReasonFor`):

```csharp
    /// <summary>
    /// 10 mã lý do cho mục lỗi mức An toàn. Khác tập <c>SafetyCodes</c> (7 mã, dùng phân loại lý do gỡ-và-khóa):
    /// thêm psychological_impact, misinformation, social_vices. idea_deviation và education_message chỉ dành cho mức Nhẹ.
    /// </summary>
    public static readonly IReadOnlySet<string> FindingSafetyCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "severe_violence", "sexual_content", "dangerous_behavior", "self_harm", "discrimination_hate",
        "bullying_abuse", "psychological_impact", "misinformation", "social_vices", "privacy_child_exploitation"
    };
```

Đối chiếu `Labels` (12 mã) có đủ nhãn cho 10 mã này; mã nào thiếu thì dừng và báo (không tự thêm).

- [ ] **Step 5: Mã lỗi + thông điệp**

`UserFacingMessages.cs`, ngay sau dòng `FINDINGS_UNANSWERED` (~L133):

```csharp
        ["FINDING_SAFETY_REASON_REQUIRED"] = "Mục lỗi mức An toàn cần chọn ít nhất một lý do.",
        ["FINDING_SAFETY_REASON_INVALID"] = "Lý do an toàn không hợp lệ cho mục lỗi này.",
```

- [ ] **Step 6: Chuẩn hóa/kiểm tra trong `ModerationFindingService`**

Thêm hằng cạnh các hằng lỗi Part A (`FindingsRequired`…):

```csharp
    private const string SafetyReasonRequired = "FINDING_SAFETY_REASON_REQUIRED";
    private const string SafetyReasonInvalid = "FINDING_SAFETY_REASON_INVALID";
```

Thêm helper tĩnh:

```csharp
    private static (FindingSeverity Severity, List<string> Reasons) NormalizeSeverity(ChangeRequestPartDto part)
    {
        var raw = part.Severity?.Trim();
        var severity = FindingSeverity.Minor;
        if (!string.IsNullOrEmpty(raw)
            && (!Enum.TryParse(raw, ignoreCase: true, out severity) || !Enum.IsDefined(severity)))
            throw new BadRequestException("MODERATION_DECISION_INVALID", "MODERATION_DECISION_INVALID");

        var reasons = (part.SafetyReasons ?? [])
            .Select(x => x?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (severity == FindingSeverity.Safety)
        {
            if (reasons.Count == 0) throw new BadRequestException(SafetyReasonRequired, SafetyReasonRequired);
            if (reasons.Any(x => !StoryRejectionReasons.FindingSafetyCodes.Contains(x)))
                throw new BadRequestException(SafetyReasonInvalid, SafetyReasonInvalid);
        }
        else if (reasons.Count > 0)
        {
            throw new BadRequestException(SafetyReasonInvalid, SafetyReasonInvalid);
        }
        return (severity, reasons);
    }

    /// <summary>Đọc mảng mã lý do từ <c>SafetyReasonsJson</c>; null/rỗng/JSON hỏng → danh sách rỗng.</summary>
    public static IReadOnlyList<string> ReadSafetyReasons(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }
```

Trong `Normalize(...)` (L338), ngay trước `return new ChangeRequestPartDto {...}` (L373) thay bằng:

```csharp
        var (severity, reasons) = NormalizeSeverity(part);
        return new ChangeRequestPartDto
        {
            PartType = type, PartId = id, Note = note, Quote = quote,
            Severity = severity.ToString(), SafetyReasons = reasons
        };
```
(đặt lời gọi `NormalizeSeverity(part)` **sau** các kiểm tra loại/vị trí/ghi chú/quote hiện có để thứ tự lỗi Part A không đổi).

Trong `PrepareAsync` (vòng `foreach`, khi tạo `new ModerationReviewFinding {...}`) thêm:

```csharp
                Severity = Enum.Parse<FindingSeverity>(part.Severity!),
                SafetyReasonsJson = part.SafetyReasons is { Count: > 0 } ? JsonSerializer.Serialize(part.SafetyReasons) : null,
```

Trong `PlanVerdictsAsync`, nơi tạo bản kế thừa `new ModerationReviewFinding { StoryId, StoryVersionId, PreviousFindingId, PartType, PartId = null, SceneIndex, Quote, TargetSnapshotJson, Note }` thêm:

```csharp
                Severity = previousFinding.Severity,
                SafetyReasonsJson = previousFinding.SafetyReasonsJson,
```
(dùng đúng tên biến mục lỗi trước trong vòng lặp ở đó).

Trong `ToDto` (object initializer) thêm:

```csharp
            Severity = finding.Severity,
            SafetyReasons = ReadSafetyReasons(finding.SafetyReasonsJson),
```

- [ ] **Step 7: JSON feedback có severity**

`PublicStoryReviewService.Decision.cs` L203-205: bản kế thừa chuyển thành part mang cả mức:

```csharp
            .Concat(carried.Select(f => new ChangeRequestPartDto
            {
                PartType = f.PartType, Quote = f.Quote, Note = f.Note,
                Severity = f.Severity.ToString(),
                SafetyReasons = ModerationFindingService.ReadSafetyReasons(f.SafetyReasonsJson).ToList()
            }))
```
và trong object `parts = parts.Select(part => new {...})` (L220-226) thêm hai trường:

```csharp
                severity = part.Severity ?? "Minor",
                safetyReasons = part.SafetyReasons ?? new List<string>()
```
`ContentReportReviewService.Decision.cs` L278 và L312: thêm cùng hai trường vào `new { partType = …, partId = …, quote = …, note = … }` của `drafts.Parts.Select(...)`.

- [ ] **Step 8: Chạy test, xác nhận PASS**

Lệnh Step 2, rồi toàn bộ nhóm liên quan để bắt hồi quy JSON feedback:
`dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --filter "FullyQualifiedName~Features.Moderation|FullyQualifiedName~Features.ContentReports|FullyQualifiedName~UserFacingMessagesTests" --artifacts-path <như trên>`
Expected: PASS. Test nào so chuỗi `Feedback` chính xác thì cập nhật kỳ vọng (thêm `severity`/`safetyReasons`), ghi lại tên test đã sửa.

---

### Task 3: Báo cáo nội dung — gỡ ngay hay giữ công khai + hạn sửa

**Việc này làm gì (nói dễ hiểu):** Khi moderator yêu cầu sửa từ một báo cáo nội dung: nếu có ít nhất một lỗi mức An toàn thì truyện bị gỡ khỏi thư viện ngay như hiện nay; nếu chỉ có lỗi Nhẹ và truyện đang công khai thì truyện **vẫn công khai** và Creator được 14 ngày để sửa và gửi lại. Kết quả trả về, thông báo cho Creator và nhật ký kiểm toán đều ghi rõ truyện được giữ hay bị gỡ và hạn sửa.

**Cần thêm / còn thiếu:**
- Đã có: `DecideRequestEditAsync` (gỡ truyện nếu đang công khai trong một transaction), kết quả `ContentReportDecisionResultDto`, thông báo `NotifyStoryCreatorChangesRequestedAsync`, audit `ContentReportChangesRequested`, mẫu options `GrayZoneOptions` (Application `TryAddSingleton`, Infrastructure `Bind` + `AddSingleton`).
- Cần thêm: `MinorRevisionOptions` + đăng ký + mục `Moderation:MinorRevision` trong `appsettings.json`; rẽ nhánh `hasSafety`; ghi `RevisionDueAt`; `KeptPublic`/`RevisionDueAt` trong kết quả; payload thông báo + audit có `keptPublic`, `revisionDueAt`; cập nhật các test cũ đang giả định "luôn gỡ".
- Còn thiếu / ngoài phạm vi: job nhắc/gỡ khi quá hạn (Task 4); cho Creator bắt đầu sửa khi truyện còn công khai (Task 5); báo cáo **không có** bước kế thừa mục lỗi nên `hasSafety` chỉ xét `drafts.Findings`; trang admin chỉnh `DeadlineDays` (spec §9 ngoài phạm vi).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/MinorRevisionOptions.cs`
- Modify: `…/ContentReports/Services/ContentReportReviewService.cs` (ctor), `…/ContentReportReviewService.Decision.cs` (`DecideRequestEditAsync` L247-406, `NotifyStoryCreatorChangesRequestedAsync` ~L665)
- Modify: `…/ContentReports/DTOs/ContentReportDtos.cs` (`ContentReportDecisionResultDto` L214-226)
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (~L135), `src/Core/StoryPlatform.Infrastructure/DependencyInjection.cs` (~L146-148), `src/Core/StoryPlatform.Api/appsettings.json` (không in nội dung file ra chat — có bí mật)
- Test: `tests/StoryPlatform.UnitTests/Features/ContentReports/ContentReportReviewServiceTests.cs`, `StoryArchiveConsequencesTests.cs`

**Interfaces:**
- Consumes: `FindingSeverity`, `ModerationItem.RevisionDueAt`, `ModerationReviewFinding.Severity` (Task 1–2).
- Produces:
  - `public sealed class MinorRevisionOptions { const string SectionName = "Moderation:MinorRevision"; int DeadlineDays = 14; int ReminderDaysBefore = 3; int EffectiveDeadlineDays; int EffectiveReminderDaysBefore; }`
  - `ContentReportReviewService(..., MinorRevisionOptions? minorRevisionOptions = null)` (tham số tùy chọn cuối ctor; null → `new()`).
  - `ContentReportDecisionResultDto.KeptPublic` (`bool`), `.RevisionDueAt` (`DateTime?`).

- [ ] **Step 1: Viết test thất bại + cập nhật test cũ**

Trong `ContentReportReviewServiceTests.cs`:

(a) Sửa test hiện có `DecideStoryAsync_RequestEditAndResubmit_UnpublishesAndTracksViolatedPartsAndTargetVersion` (~L943): part đổi thành lỗi An toàn để vẫn kiểm đường gỡ ngay:

```csharp
            Parts = [new ChangeRequestPartDto { PartType = "cover", Note = "Bìa cần chỉnh", Severity = "Safety", SafetyReasons = ["dangerous_behavior"] }],
```
Thêm cuối test: `Assert.False(result.KeptPublic); Assert.Null(result.RevisionDueAt); Assert.Null(item.RevisionDueAt);`

(b) Rà **mọi** test khác gọi `DecideStoryAsync` với `RequestEditAndResubmit` trên truyện đang công khai và kỳ vọng bị gỡ / handler archive chạy (tìm quanh L1231, L1237, L1382 và test dùng `archiveHandlers`, `unpublishedNow`, `story_unpublished`, `ChildRoadmapArchiveHandler`): thêm `Severity = "Safety", SafetyReasons = ["dangerous_behavior"]` vào part của chúng. Test chỉ kiểm lỗi 400/hợp lệ đầu vào thì giữ nguyên.

(c) Thêm test mới:

```csharp
    private static ContentReportStoryDecisionDto RequestEdit(params ChangeRequestPartDto[] parts) => new()
    {
        Outcome = StoryModerationOutcome.RequestEditAndResubmit, Parts = parts.ToList(), TargetVersionId = 50, Reason = "Cần sửa"
    };

    private static ChangeRequestPartDto Minor(string type = "cover") => new() { PartType = type, Note = "Chỉnh lại" };
    private static ChangeRequestPartDto Safety(string type = "metadata") =>
        new() { PartType = type, Note = "Nội dung nguy hiểm", Severity = "Safety", SafetyReasons = ["self_harm"] };

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AllMinorOnPublishedStory_KeepsPublicWithDueDate()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;
        story.ChildVisibleAt = DateTime.UtcNow.AddDays(-1);
        var handler = new Mock<IStoryArchiveHandler>();
        var sent = new List<(int Recipient, NotificationType Type, string? Payload)>();
        CaptureNotifications(sent);
        var sut = new ContentReportReviewService(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
            _consequences.Object, archiveHandlers: [handler.Object]);

        var result = await sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.True(result.KeptPublic);
        Assert.True(result.StoryPublished);
        Assert.True(story.IsPublished);
        Assert.NotNull(story.ChildVisibleAt);
        Assert.Null(story.UnpublishedAt);
        Assert.Equal(item.DecidedAt!.Value.AddDays(14), item.RevisionDueAt);
        Assert.Equal(item.RevisionDueAt, result.RevisionDueAt);
        Assert.Null(item.RevisionReminderSentAt);
        Assert.Equal(StoryModerationOutcome.RequestEditAndResubmit, story.ModerationOutcome);
        Assert.Equal(50, story.ModerationTargetVersionId);
        Assert.Equal(["cover"], result.ViolatedParts);
        handler.Verify(x => x.HandleAsync(It.IsAny<StoryArchiveContext>(), It.IsAny<CancellationToken>()), Times.Never);
        var notice = sent.Single(n => n.Recipient == ContentReportHarness.CreatorId && n.Type == NotificationType.ContentModerationResult);
        using var payload = JsonDocument.Parse(notice.Payload!);
        Assert.True(payload.RootElement.GetProperty("keptPublic").GetBoolean());
        Assert.True(payload.RootElement.TryGetProperty("revisionDueAt", out _));
        _h.Audit.Verify(a => a.LogAsync(It.IsAny<int?>(), "ContentReportChangesRequested", It.IsAny<string>(), item.Id,
            It.IsAny<object?>(), It.Is<object?>(o => o!.ToString()!.Contains("keptPublic")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AnySafety_UnpublishesAndHasNoDueDate()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = true;

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor(), Safety()));

        Assert.False(result.KeptPublic);
        Assert.False(story.IsPublished);
        Assert.Null(item.RevisionDueAt);
        Assert.Null(result.RevisionDueAt);
        Assert.Equal(item.DecidedAt, story.UnpublishedAt);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_AllMinorOnUnpublishedStory_NoDueDateAndNotKept()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        var story = _h.Stories.Single(x => x.Id == PublicStory);
        story.IsPublished = false;

        var result = await _sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.False(result.KeptPublic);
        Assert.Null(item.RevisionDueAt);
        Assert.False(story.IsPublished);
    }

    [Fact]
    public async Task DecideStoryAsync_RequestEdit_UsesConfiguredDeadlineDays()
    {
        var item = _h.AddReportItem(ContentReportReason.Inappropriate);
        _h.Stories.Single(x => x.Id == PublicStory).IsPublished = true;
        var sut = new ContentReportReviewService(_h.UnitOfWork.Object, _h.Audit.Object, _h.Notifications.Object,
            _consequences.Object, minorRevisionOptions: new MinorRevisionOptions { DeadlineDays = 7 });

        await sut.DecideStoryAsync(Moderator, item.Id, RequestEdit(Minor()));

        Assert.Equal(item.DecidedAt!.Value.AddDays(7), item.RevisionDueAt);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(500, 90)]
    [InlineData(14, 14)]
    public void MinorRevisionOptions_ClampsDeadlineDays(int configured, int expected) =>
        Assert.Equal(expected, new MinorRevisionOptions { DeadlineDays = configured }.EffectiveDeadlineDays);

    [Theory]
    [InlineData(14, -3, 0)]
    [InlineData(14, 3, 3)]
    [InlineData(14, 99, 13)]
    [InlineData(1, 3, 0)]
    public void MinorRevisionOptions_ClampsReminderBelowDeadline(int deadline, int reminder, int expected) =>
        Assert.Equal(expected, new MinorRevisionOptions { DeadlineDays = deadline, ReminderDaysBefore = reminder }.EffectiveReminderDaysBefore);
```
(cần `using System.Text.Json;` và `using StoryPlatform.Application.Features.Moderation;` nếu chưa có; nếu `LogAsync` có tham số tên `beforeState/afterState` thì đổi lời kiểm audit thành `Callback` capture `afterState` rồi `JsonSerializer.Serialize` và `Assert.Contains("keptPublic", …)` — chọn cách khớp chữ ký thật của `IAuditLogWriter`).

- [ ] **Step 2: Chạy, xác nhận thất bại**

`dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --filter "FullyQualifiedName~ContentReportReviewServiceTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts`
Expected: FAIL (lỗi biên dịch `MinorRevisionOptions`, `KeptPublic`).

- [ ] **Step 3: Options**

Tạo `src/Core/StoryPlatform.Application/Features/Moderation/MinorRevisionOptions.cs`:

```csharp
namespace StoryPlatform.Application.Features.Moderation;

/// <summary>
/// Cấu hình hạn sửa khi báo cáo nội dung chỉ có lỗi Nhẹ và truyện vẫn công khai.
/// Giá trị ngoài khoảng được kẹp về khoảng hợp lệ (cùng cách ModerationSweepWorker kẹp IntervalMinutes).
/// </summary>
public sealed class MinorRevisionOptions
{
    public const string SectionName = "Moderation:MinorRevision";

    /// <summary>Số ngày Creator có để sửa và gửi lại (1..90).</summary>
    public int DeadlineDays { get; set; } = 14;

    /// <summary>Nhắc trước hạn bao nhiêu ngày (0 = không nhắc; tối đa DeadlineDays - 1).</summary>
    public int ReminderDaysBefore { get; set; } = 3;

    public int EffectiveDeadlineDays => Math.Clamp(DeadlineDays, 1, 90);

    public int EffectiveReminderDaysBefore => Math.Clamp(ReminderDaysBefore, 0, EffectiveDeadlineDays - 1);
}
```

- [ ] **Step 4: Đăng ký + cấu hình**

Application `DependencyInjection.cs` (cạnh `services.TryAddSingleton(new GrayZoneOptions());`): `services.TryAddSingleton(new MinorRevisionOptions());`
Infrastructure `DependencyInjection.cs` (sau khối `grayZoneOptions`, ~L146-148):

```csharp
        var minorRevisionOptions = new MinorRevisionOptions();
        configuration.GetSection(MinorRevisionOptions.SectionName).Bind(minorRevisionOptions);
        services.AddSingleton(minorRevisionOptions);
```
`appsettings.json`: dùng `Edit` với neo duy nhất dòng `"AllowedHosts": "*",` (L8) → chèn ngay sau nó:

```json
  "Moderation": {
    "MinorRevision": { "DeadlineDays": 14, "ReminderDaysBefore": 3 }
  },
```
Trước khi chèn, Grep `"Moderation"` trong file để chắc chưa có khóa `Moderation` ở cấp gốc (tránh trùng khóa; nếu `Moderation:SweepWorker` đã nằm trong một khối `Moderation` ở cấp gốc thì thêm `MinorRevision` vào khối đó). **Không** in nội dung file ra chat.

- [ ] **Step 5: DTO kết quả**

`ContentReportDtos.cs`, `ContentReportDecisionResultDto` thêm:

```csharp
    /// <summary>true khi yêu cầu sửa chỉ có lỗi Nhẹ và truyện vẫn công khai.</summary>
    public bool KeptPublic { get; init; }

    /// <summary>Hạn Creator sửa và gửi lại (chỉ khi KeptPublic).</summary>
    public DateTime? RevisionDueAt { get; init; }
```
(dùng `set`/`init` theo đúng kiểu các thuộc tính khác trong lớp đó).

- [ ] **Step 6: Ctor service**

`ContentReportReviewService.cs`: thêm tham số tùy chọn **cuối** `MinorRevisionOptions? minorRevisionOptions = null` và field `private readonly MinorRevisionOptions _minorRevision;` gán `minorRevisionOptions ?? new MinorRevisionOptions()`. DI scoped hiện có (`AddScoped<IContentReportReviewService, ContentReportReviewService>()`) tự nhận singleton đã đăng ký.

- [ ] **Step 7: Logic quyết định**

`DecideRequestEditAsync` thay dòng `var unpublishedNow = story.IsPublished;` (L261) bằng:

```csharp
        // Có ít nhất một mục lỗi An toàn → gỡ ngay (như trước). Chỉ có lỗi Nhẹ và truyện đang công khai → giữ công khai + hạn sửa.
        var hasSafety = drafts.Findings.Any(f => f.Severity == FindingSeverity.Safety);
        var unpublishedNow = story.IsPublished && hasSafety;
        var keptPublic = story.IsPublished && !hasSafety;
        DateTime? revisionDueAt = keptPublic ? now.AddDays(_minorRevision.EffectiveDeadlineDays) : null;
```
Trong khối item (sau `item.RowVersion += 1;` trước `Update`) thêm:
```csharp
            item.RevisionDueAt = revisionDueAt;
            item.RevisionReminderSentAt = null;
```
Khối `if (unpublishedNow) {...}` (L290-296) **giữ nguyên** (nay chỉ chạy khi có Safety). Các trường `story.ModerationOutcome / ViolatedPartsJson / ModerationTargetVersionId` và `targetVersion.Moderation.*` giữ nguyên (ghi như hiện nay cho mọi nhánh).
Audit `afterState` thêm `keptPublic, revisionDueAt`. Hai nhánh `if (unpublishedNow && …)` / `else if (unpublishedNow)` archive handler giữ nguyên (không chạy khi giữ công khai). Khối realtime `story_unpublished` đã gắn `if (unpublishedNow)` — giữ.
Lời gọi thông báo: `NotifyStoryCreatorChangesRequestedAsync(context, violatedParts, targetVersion?.Id, reason, drafts.Findings.Count, keptPublic, revisionDueAt, cancellationToken)`; trong hàm ở ~L665 thêm hai tham số `bool keptPublic, DateTime? revisionDueAt` và thêm vào payload anonymous object `keptPublic, revisionDueAt` (giữ nguyên các khóa cũ, vẫn gửi bằng `NotificationType.ContentModerationResult`).
Kết quả trả về thêm `KeptPublic = keptPublic, RevisionDueAt = revisionDueAt` (`StoryPublished = story.IsPublished` giữ nguyên nên tự đúng).

- [ ] **Step 8: Chạy test, xác nhận PASS**

Lệnh Step 2, rồi cả nhóm: `--filter "FullyQualifiedName~Features.ContentReports"`. Expected: PASS. Nếu `StoryArchiveConsequencesTests` (L108 dựng service) hoặc test khác vỡ vì giả định "luôn gỡ" → thêm Safety cho part như Step 1(b); ghi lại danh sách test đã đổi.

---

### Task 4: Job nhắc hạn + gỡ khi quá hạn (`MinorRevisionSweepService`)

**Việc này làm gì (nói dễ hiểu):** Một công việc chạy nền (cùng nhịp 5 phút của job kiểm duyệt sẵn có) làm hai việc: (1) nhắc Creator khi còn 3 ngày là hết hạn sửa, đúng một lần; (2) khi quá hạn mà Creator chưa gửi lại bản sửa thì tự gỡ truyện khỏi thư viện và báo cho Creator. Nếu Creator đã gửi lại và đang chờ duyệt, hoặc bản sửa đã được duyệt, thì không gỡ.

**Cần thêm / còn thiếu:**
- Đã có: `ModerationSweepWorker` (vòng lặp 5 phút, mỗi lần dựng scope), mẫu xử lý từng mục trong transaction riêng + khóa theo truyện + bắt lỗi từng mục (`StoryTrashExpirationService`), `INotificationService.CreateAsync`, `IAuditLogWriter.LogAsync(null, …)` cho hệ thống, `RealtimeActivityEvent(... "story_unpublished" ...)`.
- Cần thêm: `NotificationType` 57, 58 (+ nhóm hiển thị); `IMinorRevisionSweepService`/`MinorRevisionSweepService` với `SendRemindersAsync` và `UnpublishExpiredAsync` (nhận `DateTime utcNow` để test được); đăng ký DI scoped; gọi từ worker; DBML cập nhật enum.
- Còn thiếu / ngoài phạm vi: kết quả khi Creator **bắt đầu sửa** (Task 5 gỡ truyện từ lúc đó nên job tự bỏ qua vì truyện không còn công khai); trang admin chỉnh cấu hình; không chạy archive handler khi gỡ do quá hạn (đúng spec: chỉ đổi các trường gỡ như bước 6.1, tiền lệ `DecideRemovalAsync`) — xem mục "Quyết định" cuối file.

**Files:**
- Modify: `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs`; `src/Core/StoryPlatform.Application/Features/Notifications/NotificationGroups.cs`; `Database/ai_storytelling_platform.dbml` (enum `NotificationType`, sau `CreatorPayoutAccountRequired`)
- Create: `src/Core/StoryPlatform.Application/Features/Moderation/Interfaces/IMinorRevisionSweepService.cs`; `src/Core/StoryPlatform.Application/Features/Moderation/Services/MinorRevisionSweepService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (cạnh L146); `src/Core/StoryPlatform.Infrastructure/BackgroundServices/ModerationSweepWorker.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/MinorRevisionSweepServiceTests.cs` (mới), `tests/StoryPlatform.UnitTests/Features/Notifications/NotificationGroupsTests.cs`

**Interfaces:**
- Consumes: `ModerationItem.RevisionDueAt/RevisionReminderSentAt` (Task 1), `MinorRevisionOptions` (Task 3).
- Produces:
  - `NotificationType.ContentRevisionDueSoon = 57`, `ContentRevisionExpiredUnpublished = 58` (payload `{ storyId, storyTitle, moderationItemId, revisionDueAt }`).
  - ```csharp
    public interface IMinorRevisionSweepService
    {
        Task<int> SendRemindersAsync(DateTime utcNow, CancellationToken ct = default);
        Task<int> UnpublishExpiredAsync(DateTime utcNow, CancellationToken ct = default);
    }
    ```
    (trả về số mục đã xử lý thành công).

- [ ] **Step 1: Thêm 2 giá trị enum + nhóm**

`NotificationType.cs` sau `CreatorPayoutAccountRequired = 56` (viết kèm `/// <summary>` giống các giá trị khác):

```csharp
    /// <summary>Báo Creator truyện còn công khai nhưng sắp hết hạn sửa lỗi Nhẹ.</summary>
    ContentRevisionDueSoon = 57,

    /// <summary>Báo Creator truyện đã bị gỡ khỏi thư viện vì quá hạn sửa lỗi Nhẹ.</summary>
    ContentRevisionExpiredUnpublished = 58
```
(sửa dấu phẩy cuối dòng 56 cho đúng). Cột `Type` là string(40), `ContentRevisionExpiredUnpublished` = 33 ký tự → **không cần migration**.
`NotificationGroups.For`: thêm hai kiểu vào nhánh `Stories` (`ContentReportResolved or StoryRatingPublished or StoryRatingModerated`): `or NotificationType.ContentRevisionDueSoon or NotificationType.ContentRevisionExpiredUnpublished`. DBML: thêm `ContentRevisionDueSoon` và `ContentRevisionExpiredUnpublished` vào `Enum NotificationType` sau `CreatorPayoutAccountRequired`.
Test: thêm vào Theory `For_ReturnsSpecGroup`:
```csharp
    [InlineData(NotificationType.ContentRevisionDueSoon, "stories")]
    [InlineData(NotificationType.ContentRevisionExpiredUnpublished, "stories")]
```

- [ ] **Step 2: Viết test job (thất bại)**

Tạo `tests/StoryPlatform.UnitTests/Features/Moderation/MinorRevisionSweepServiceTests.cs`, dùng `ContentReportHarness` (có `Items`, `Reports`, `Stories`, `Notifications`, `Audit`, `UnitOfWork`; truyện `PublicStoryId` mặc định công khai — đặt `IsPublished` tường minh trong từng test):

```csharp
using System.Text.Json;
using Moq;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class MinorRevisionSweepServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
    private const int StoryId = ContentReportHarness.PublicStoryId;

    private readonly ContentReportHarness _h = new();
    private readonly List<(int Recipient, NotificationType Type, string? Payload)> _sent = new();

    public MinorRevisionSweepServiceTests()
    {
        _h.Notifications
            .Setup(n => n.CreateAsync(It.IsAny<int>(), It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback<int, NotificationType, string?, CancellationToken>((r, t, p, _) => _sent.Add((r, t, p)))
            .ReturnsAsync((Notification?)null); // chỉnh kiểu trả về cho khớp chữ ký thật của INotificationService.CreateAsync
    }

    private MinorRevisionSweepService Sut(MinorRevisionOptions? options = null) =>
        new(_h.UnitOfWork.Object, _h.Notifications.Object, _h.Audit.Object, options ?? new MinorRevisionOptions());

    /// <summary>Báo cáo ChangesRequested kiểu "giữ công khai": hạn = decided + 14 ngày.</summary>
    private ModerationItem KeptPublicItem(DateTime dueAt, bool published = true)
    {
        var item = _h.AddReportItem();
        item.Status = ModerationItemStatus.ChangesRequested;
        item.DecidedAt = dueAt.AddDays(-14);
        item.RevisionDueAt = dueAt;
        _h.Stories.Single(s => s.Id == StoryId).IsPublished = published;
        return item;
    }

    private ModerationItem Resubmission(ModerationItem previous, ModerationItemStatus status, DateTime? decidedAt = null)
    {
        var item = new ModerationItem
        {
            Id = _h.Items.Max(x => x.Id) + 1, ItemType = ModerationItemType.PublicStoryReview, Status = status,
            StoryId = StoryId, StoryVersionId = 51, PreviousItemId = previous.Id, DecidedAt = decidedAt
        };
        _h.Items.Add(item);
        return item;
    }

    // ---- Nhắc hạn ----
    [Fact]
    public async Task SendReminders_InsideWindow_SendsOnceAndMarksSent()
    {
        var item = KeptPublicItem(Now.AddDays(2));
        var sut = Sut();

        Assert.Equal(1, await sut.SendRemindersAsync(Now));
        Assert.Equal(0, await sut.SendRemindersAsync(Now.AddMinutes(5)));

        var notice = Assert.Single(_sent);
        Assert.Equal((ContentReportHarness.CreatorId, NotificationType.ContentRevisionDueSoon), (notice.Recipient, notice.Type));
        using var payload = JsonDocument.Parse(notice.Payload!);
        Assert.Equal(item.Id, payload.RootElement.GetProperty("moderationItemId").GetInt32());
        Assert.Equal(StoryId, payload.RootElement.GetProperty("storyId").GetInt32());
        Assert.Equal(Now, item.RevisionReminderSentAt);
    }

    [Fact]
    public async Task SendReminders_BeforeWindow_DoesNothing()
    {
        KeptPublicItem(Now.AddDays(5));
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_ReminderDaysZero_NeverSends()
    {
        KeptPublicItem(Now.AddHours(1));
        Assert.Equal(0, await Sut(new MinorRevisionOptions { ReminderDaysBefore = 0 }).SendRemindersAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task SendReminders_AlreadyOverdue_DoesNotRemind()
    {
        KeptPublicItem(Now.AddMinutes(-1));
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_PendingResubmission_Skips()
    {
        var item = KeptPublicItem(Now.AddDays(2));
        Resubmission(item, ModerationItemStatus.Pending);
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    [Fact]
    public async Task SendReminders_StoryNoLongerPublic_Skips()
    {
        KeptPublicItem(Now.AddDays(2), published: false);
        Assert.Equal(0, await Sut().SendRemindersAsync(Now));
    }

    // ---- Gỡ khi quá hạn ----
    [Fact]
    public async Task UnpublishExpired_Overdue_UnpublishesNotifiesAndAudits()
    {
        var item = KeptPublicItem(Now.AddMinutes(-1));
        var story = _h.Stories.Single(s => s.Id == StoryId);
        story.ChildVisibleAt = Now.AddDays(-30);
        var tokenBefore = story.AuthoringRevisionToken;

        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));

        Assert.False(story.IsPublished);
        Assert.Equal(Now, story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.NotEqual(tokenBefore, story.AuthoringRevisionToken);
        Assert.NotNull(item.RevisionDueAt); // RevisionDueAt được giữ nguyên để Creator biết lý do
        var notice = Assert.Single(_sent);
        Assert.Equal(NotificationType.ContentRevisionExpiredUnpublished, notice.Type);
        _h.Audit.Verify(a => a.LogAsync(null, "ContentRevisionExpiredUnpublished", nameof(Story), StoryId,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnpublishExpired_NotYetDue_DoesNothing()
    {
        KeptPublicItem(Now.AddMinutes(1));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_PendingResubmission_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Pending);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ClaimedResubmission_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Claimed);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionApprovedAfterDecision_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Approved, decidedAt: item.DecidedAt!.Value.AddDays(3));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ApprovalFoundThroughResubmissionChain_DoesNotUnpublish()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        var first = Resubmission(item, ModerationItemStatus.ChangesRequested, decidedAt: item.DecidedAt!.Value.AddDays(2));
        Resubmission(first, ModerationItemStatus.Approved, decidedAt: item.DecidedAt!.Value.AddDays(5));
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionWithdrawnAfterDue_UnpublishesNextRun()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.Withdrawn);
        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));
        Assert.False(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
    }

    [Fact]
    public async Task UnpublishExpired_ResubmissionChangesRequestedAgain_Unpublishes()
    {
        var item = KeptPublicItem(Now.AddDays(-1));
        Resubmission(item, ModerationItemStatus.ChangesRequested, decidedAt: Now.AddHours(-1));
        Assert.Equal(1, await Sut().UnpublishExpiredAsync(Now));
    }

    [Fact]
    public async Task UnpublishExpired_StoryAlreadyUnpublished_Skips()
    {
        KeptPublicItem(Now.AddDays(-1), published: false);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task UnpublishExpired_SupersededByNewerChangesRequestedReport_Skips()
    {
        var old = KeptPublicItem(Now.AddDays(-1));
        var newer = _h.AddReportItem();
        newer.Status = ModerationItemStatus.ChangesRequested;
        newer.DecidedAt = Now.AddDays(-2);
        newer.RevisionDueAt = Now.AddDays(10);
        Assert.Equal(0, await Sut().UnpublishExpiredAsync(Now));
        Assert.True(_h.Stories.Single(s => s.Id == StoryId).IsPublished);
        Assert.NotNull(old.RevisionDueAt);
    }

    [Fact]
    public async Task UnpublishExpired_OneItemFailing_DoesNotBlockOthers()
    {
        KeptPublicItem(Now.AddDays(-1));
        var otherStory = _h.AddPublicStory(77, "6-8", Now.AddDays(-40));
        otherStory.IsPublished = true;
        var other = _h.AddReportItem(storyId: 77);
        other.Status = ModerationItemStatus.ChangesRequested;
        other.DecidedAt = Now.AddDays(-15);
        other.RevisionDueAt = Now.AddDays(-1);
        var first = true;
        _h.Notifications
            .Setup(n => n.CreateAsync(It.IsAny<int>(), NotificationType.ContentRevisionExpiredUnpublished,
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(() => first
                ? throw new InvalidOperationException("boom") // lần đầu lỗi → mục này rollback
                : Task.FromResult<Notification?>(null))       // chỉnh kiểu trả về cho khớp chữ ký thật
            .Callback(() => first = false);

        var processed = await Sut().UnpublishExpiredAsync(Now);

        Assert.Equal(1, processed);
        Assert.Equal(1, _h.Stories.Count(s => !s.IsPublished && (s.Id == StoryId || s.Id == 77)));
    }
}
```
Ghi chú cho người chạy: (1) chữ ký/kiểu trả về `INotificationService.CreateAsync` và `AddPublicStory`/`AddReportItem` lấy từ `ContentReportHarness` + `INotificationService` thật; chỉnh các dòng đã đánh dấu "chỉnh" cho khớp, không đổi ý nghĩa test. (2) Test "OneItemFailing" mô phỏng lỗi trong lúc xử lý một mục; vì harness dùng list dùng chung nên mục lỗi phải được hoàn tác trạng thái truyện — service gọi `RollbackTransactionAsync` + `DiscardTrackedChanges` (mock), nên khi xác nhận hãy đảm bảo kỳ vọng cuối dựa trên số mục `processed == 1` (đủ để chứng minh mục kia vẫn được xử lý); nếu kiểm trạng thái của truyện bị lỗi làm test chập chờn thì bỏ dòng `Assert.Equal(1, _h.Stories.Count…)`.

- [ ] **Step 3: Chạy, xác nhận thất bại**

`dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --filter "FullyQualifiedName~MinorRevisionSweepServiceTests|FullyQualifiedName~NotificationGroupsTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts`
Expected: FAIL (lỗi biên dịch: service chưa có).

- [ ] **Step 4: Interface + service**

`Features/Moderation/Interfaces/IMinorRevisionSweepService.cs`: khai báo như phần Interfaces ở trên (namespace `StoryPlatform.Application.Features.Moderation.Interfaces`).

`Features/Moderation/Services/MinorRevisionSweepService.cs`:

```csharp
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.Realtime;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Moderation.Services;

/// <summary>
/// Job cho yêu cầu sửa chỉ có lỗi Nhẹ (truyện vẫn công khai): nhắc trước hạn đúng một lần và gỡ truyện khi quá hạn
/// mà Creator chưa gửi lại. Mỗi mục chạy trong transaction riêng, một mục lỗi không chặn các mục khác.
/// </summary>
public sealed class MinorRevisionSweepService(
    IUnitOfWork uow,
    INotificationService notifications,
    IAuditLogWriter audit,
    MinorRevisionOptions options,
    IRealtimeActivityPublisher? activityPublisher = null,
    ILogger<MinorRevisionSweepService>? logger = null) : IMinorRevisionSweepService
{
    private const int MaxChainDepth = 10;

    public async Task<int> SendRemindersAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var days = options.EffectiveReminderDaysBefore;
        if (days <= 0) return 0;
        var windowEnd = utcNow.AddDays(days);
        var candidates = (await uow.Repository<ModerationItem>().FindAsync(
                x => x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.ChangesRequested
                     && x.RevisionDueAt != null && x.RevisionReminderSentAt == null && !x.IsDeleted
                     && x.RevisionDueAt > utcNow && x.RevisionDueAt <= windowEnd,
                cancellationToken: ct))
            .OrderBy(x => x.RevisionDueAt).ThenBy(x => x.Id)
            .Select(x => (x.Id, x.StoryId)).ToList();
        return await ProcessEachAsync(candidates, (id, storyId) => RemindOneAsync(id, storyId, utcNow, ct), ct);
    }

    public async Task<int> UnpublishExpiredAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var candidates = (await uow.Repository<ModerationItem>().FindAsync(
                x => x.ItemType == ModerationItemType.ContentReport && x.Status == ModerationItemStatus.ChangesRequested
                     && x.RevisionDueAt != null && x.RevisionDueAt <= utcNow && !x.IsDeleted,
                cancellationToken: ct))
            .OrderBy(x => x.RevisionDueAt).ThenBy(x => x.Id)
            .Select(x => (x.Id, x.StoryId)).ToList();
        return await ProcessEachAsync(candidates, (id, storyId) => ExpireOneAsync(id, storyId, utcNow, ct), ct);
    }

    private async Task<int> ProcessEachAsync(
        List<(int Id, int StoryId)> candidates, Func<int, int, Task<bool>> process, CancellationToken ct)
    {
        var done = 0;
        foreach (var (id, storyId) in candidates)
        {
            if (ct.IsCancellationRequested) break;
            await uow.BeginTransactionAsync(ct);
            try
            {
                await uow.AcquireTransactionLockAsync(storyId, ct);
                if (await process(id, storyId))
                {
                    await uow.SaveChangesAsync(ct);
                    await uow.CommitTransactionAsync(ct);
                    done++;
                }
                else
                {
                    await uow.RollbackTransactionAsync(CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                uow.DiscardTrackedChanges();
                logger?.LogWarning(ex, "Minor revision sweep failed for moderation item {ItemId}", id);
            }
        }
        return done;
    }

    private async Task<bool> RemindOneAsync(int itemId, int storyId, DateTime utcNow, CancellationToken ct)
    {
        var (item, story) = await LoadStillOpenAsync(itemId, storyId, ct);
        if (item is null || story is null
            || item.RevisionReminderSentAt != null
            || item.RevisionDueAt is not { } due || due <= utcNow
            || due > utcNow.AddDays(options.EffectiveReminderDaysBefore)
            || await HasPendingResubmissionAsync(item.Id, ct))
            return false;

        await notifications.CreateAsync(story.AuthorUserId, NotificationType.ContentRevisionDueSoon, Payload(story, item), ct);
        item.RevisionReminderSentAt = utcNow;
        item.RowVersion += 1;
        uow.Repository<ModerationItem>().Update(item);
        return true;
    }

    private async Task<bool> ExpireOneAsync(int itemId, int storyId, DateTime utcNow, CancellationToken ct)
    {
        var (item, story) = await LoadStillOpenAsync(itemId, storyId, ct);
        if (item is null || story is null
            || item.RevisionDueAt is not { } due || due > utcNow
            || await HasPendingResubmissionAsync(item.Id, ct)
            || await HasApprovedResubmissionAsync(item, ct))
            return false;

        story.IsPublished = false;
        story.UnpublishedAt = utcNow;
        story.ChildVisibleAt = null;
        story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
        uow.Repository<Story>().Update(story);
        // RevisionDueAt được giữ nguyên để Creator thấy lý do truyện bị gỡ.
        await audit.LogAsync(null, "ContentRevisionExpiredUnpublished", nameof(Story), story.Id,
            new { isPublished = true }, new { isPublished = false, moderationItemId = item.Id, revisionDueAt = due }, ct);
        await notifications.CreateAsync(story.AuthorUserId, NotificationType.ContentRevisionExpiredUnpublished, Payload(story, item), ct);
        if (activityPublisher != null)
        {
            await activityPublisher.PublishToAuthenticatedAsync(
                new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", story.Id, story.Id, null, null), ct);
        }
        return true;
    }

    /// <summary>Tải lại sau khi giữ khóa truyện; trả (null, null) nếu mục không còn hợp lệ.</summary>
    private async Task<(ModerationItem?, Story?)> LoadStillOpenAsync(int itemId, int storyId, CancellationToken ct)
    {
        var item = await uow.Repository<ModerationItem>().GetByIdAsync(itemId, ct);
        var story = await uow.Repository<Story>().GetByIdAsync(storyId, ct);
        if (item is null || item.IsDeleted || story is null || story.IsDeleted || !story.IsPublished
            || item.ItemType != ModerationItemType.ContentReport || item.Status != ModerationItemStatus.ChangesRequested
            || item.RevisionDueAt is null)
            return (null, null);
        // Có yêu cầu sửa mới hơn của cùng truyện → hạn của mục này đã bị thay thế.
        if (await uow.Repository<ModerationItem>().ExistsAsync(
                x => x.StoryId == storyId && x.ItemType == ModerationItemType.ContentReport
                     && x.Status == ModerationItemStatus.ChangesRequested && x.Id > itemId && !x.IsDeleted, ct))
            return (null, null);
        return (item, story);
    }

    private Task<bool> HasPendingResubmissionAsync(int itemId, CancellationToken ct) =>
        uow.Repository<ModerationItem>().ExistsAsync(
            x => x.PreviousItemId == itemId && x.ItemType == ModerationItemType.PublicStoryReview && !x.IsDeleted
                 && (x.Status == ModerationItemStatus.Pending || x.Status == ModerationItemStatus.Claimed), ct);

    /// <summary>Đi theo chuỗi gửi lại (PreviousItemId) từ mục này, tìm lần duyệt công khai Approved sau quyết định.</summary>
    private async Task<bool> HasApprovedResubmissionAsync(ModerationItem item, CancellationToken ct)
    {
        var seen = new HashSet<int> { item.Id };
        var frontier = new List<int> { item.Id };
        for (var depth = 0; depth < MaxChainDepth && frontier.Count > 0; depth++)
        {
            var ids = frontier;
            var next = (await uow.Repository<ModerationItem>().FindAsync(
                    x => x.PreviousItemId != null && ids.Contains(x.PreviousItemId.Value)
                         && x.ItemType == ModerationItemType.PublicStoryReview && !x.IsDeleted,
                    cancellationToken: ct)).ToList();
            if (next.Any(x => x.Status == ModerationItemStatus.Approved && x.DecidedAt > item.DecidedAt)) return true;
            frontier = next.Where(x => seen.Add(x.Id)).Select(x => x.Id).ToList();
        }
        return false;
    }

    private static string Payload(Story story, ModerationItem item) => JsonSerializer.Serialize(new
    {
        storyId = story.Id, storyTitle = story.Title, moderationItemId = item.Id, revisionDueAt = item.RevisionDueAt
    });
}
```
Đối chiếu khi gõ: `IRealtimeActivityPublisher.PublishToAuthenticatedAsync` và ctor `RealtimeActivityEvent(topic, action, id, storyId, itemType, actorUserId)` đúng như dùng ở `ContentReportReviewService.Decision.cs` L380-381 (actor `null` hợp lệ vì tham số `int?` — nếu là `int` thì dùng `0`); `INotificationService.CreateAsync(recipientId, type, payloadJson, ct)` theo L662; đổi `ExistsAsync` sang chữ ký thật (`ExistsAsync(predicate, ct)` như dùng ở `CreatorPublicationService` L489).

- [ ] **Step 5: Đăng ký DI + gọi từ worker**

Application `DependencyInjection.cs` cạnh `services.AddScoped<IModerationSweepService, ModerationSweepService>();`: `services.AddScoped<IMinorRevisionSweepService, MinorRevisionSweepService>();`
`ModerationSweepWorker.cs`: sau khối `try { ... }` hiện có (trước `Task.Delay`) thêm khối riêng để lỗi job cũ không chặn job này:

```csharp
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var minorRevision = scope.ServiceProvider.GetRequiredService<IMinorRevisionSweepService>();
                await minorRevision.SendRemindersAsync(DateTime.UtcNow, stoppingToken);
                await minorRevision.UnpublishExpiredAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Minor revision sweep iteration failed.");
            }
```
(thêm `using` đã có `StoryPlatform.Application.Features.Moderation.Interfaces`.)

- [ ] **Step 6: Chạy test, xác nhận PASS**

Lệnh Step 3 → Expected: PASS. Rồi `dotnet build StoryPlatform.sln --artifacts-path <như trên>` (Expected: 0 error) và `--filter "FullyQualifiedName~ModerationSweep"` để chắc job cũ không hỏng.

---

### Task 5: Cho Creator bắt đầu sửa khi truyện còn công khai-chờ-sửa-nhẹ

**Việc này làm gì (nói dễ hiểu):** Với yêu cầu sửa nhẹ, truyện vẫn đang công khai, nhưng hiện tại Creator không thể tạo bản sửa khi truyện còn công khai. Task này cho phép Creator bấm "Tạo bản chỉnh sửa" trong trường hợp đó. Để bản nháp chưa duyệt không bao giờ lộ tới bé, ngay khi Creator bắt đầu sửa thì truyện được gỡ khỏi thư viện; sau đó Creator gửi duyệt lại theo luồng bình thường.

**Cần thêm / còn thiếu:**
- Đã có: `CreateRevisionAsync` (chặn `MODERATOR_REMOVAL_REQUIRED` khi công khai), `ComputeCanCreateRevision` (false khi công khai), `DecideRemovalAsync` (tiền lệ gỡ truyện không chạy archive handler + phát `story_unpublished`), `Locked(storyId, …)`.
- Cần thêm: điều kiện "công khai-chờ-sửa-nhẹ" (truyện công khai + `ModerationOutcome == RequestEditAndResubmit` + `ModerationTargetVersionId == bản hiện tại` + yêu cầu sửa gần nhất là ContentReport có `RevisionDueAt`); cho phép tạo bản sửa trong điều kiện đó và gỡ truyện trong cùng transaction; audit `CreatorRevisionStartedWhilePublic`; phát realtime sau commit; `CanCreateRevision = true` trong status.
- Còn thiếu / ngoài phạm vi: phương án để bé tiếp tục đọc bản cũ trong khi Creator sửa (cần đổi đường đọc — ngoài spec); không áp dụng cho truyện công khai theo các nguyên nhân khác (vẫn `MODERATOR_REMOVAL_REQUIRED`).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Moderation/Services/CreatorPublicationService.cs` (`ComputeCanCreateRevision` L221, `GetStatusAsync` L163, `CreateRevisionAsync` L473)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs`

**Interfaces:**
- Consumes: `ModerationItem.RevisionDueAt` (Task 1), job Task 4 (tự bỏ qua truyện đã gỡ).
- Produces: `private static bool IsKeptPublicForRevision(Story story, StoryVersion current, IReadOnlyList<ModerationItem> allItems)`.

- [ ] **Step 1: Viết test thất bại**

Trong `CreatorPublicationServiceTests.cs` (fixture sẵn có: truyện công khai, bản 50 Approved, `h.Items` rỗng):

```csharp
    private ModerationItem GivenKeptPublicReport(bool withDue = true)
    {
        var story = h.Stories[0];
        story.IsPublished = true;
        story.ModerationOutcome = StoryModerationOutcome.RequestEditAndResubmit;
        story.ModerationTargetVersionId = VersionId;
        h.Versions[0].Moderation.ReviewStatus = VersionReviewStatus.ChangesRequested;
        var item = new ModerationItem
        {
            Id = 210, StoryId = StoryId, StoryVersionId = VersionId, ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.ChangesRequested, DecidedAt = DateTime.UtcNow.AddDays(-1),
            RevisionDueAt = withDue ? DateTime.UtcNow.AddDays(13) : null
        };
        h.Items.Add(item);
        return item;
    }

    [Fact]
    public async Task CreateRevision_KeptPublicForMinorRevision_AllowsAndUnpublishesAtStart()
    {
        GivenKeptPublicReport();

        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.True(status.AllowedActions.CanCreateRevision);

        var result = await service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId });

        var story = h.Stories[0];
        Assert.False(story.IsPublished);
        Assert.NotNull(story.UnpublishedAt);
        Assert.Null(story.ChildVisibleAt);
        Assert.Equal(2, h.Versions.Count(v => v.StoryId == StoryId));
        h.Audit.Verify(a => a.LogAsync(Creator, "CreatorRevisionStartedWhilePublic", It.IsAny<string>(), It.IsAny<int>(),
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task CreateRevision_PublishedWithoutMinorRevisionDue_StillRequiresModeratorRemoval()
    {
        GivenKeptPublicReport(withDue: false);
        var ex = await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        Assert.Equal("MODERATOR_REMOVAL_REQUIRED", ex.Message);
        Assert.True(h.Stories[0].IsPublished);
    }

    [Fact]
    public async Task CreateRevision_PublishedAfterSafetyOrOtherOutcome_StillBlocked()
    {
        h.Stories[0].IsPublished = true; // truyện công khai bình thường, không có yêu cầu sửa nào
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.CreateRevisionAsync(Creator, StoryId, new() { SourceVersionId = VersionId }));
        Assert.False((await service.GetStatusAsync(Creator, StoryId)).AllowedActions.CanCreateRevision);
    }
```
(`ConflictException.Message` = mã như các test Part A; nếu test cũ trong file kiểm bằng cách khác — dùng đúng cách đó.)

- [ ] **Step 2: Chạy, xác nhận thất bại**

`dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --filter "FullyQualifiedName~CreatorPublicationServiceTests" --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts`
Expected: FAIL (2 test đầu: vẫn ném `MODERATOR_REMOVAL_REQUIRED` / `CanCreateRevision == false`).

- [ ] **Step 3: Điều kiện dùng chung**

Trong `CreatorPublicationService.cs` thêm:

```csharp
    /// <summary>
    /// Truyện đang công khai theo yêu cầu sửa NHẸ: kết quả RequestEditAndResubmit nhắm đúng bản hiện tại và yêu cầu sửa
    /// gần nhất là báo cáo nội dung có hạn sửa. Chỉ trường hợp này mới được tạo bản sửa khi còn công khai.
    /// </summary>
    private static bool IsKeptPublicForRevision(Story story, StoryVersion current, IReadOnlyList<ModerationItem> allItems)
    {
        if (!story.IsPublished || story.ModerationOutcome != StoryModerationOutcome.RequestEditAndResubmit
            || story.ModerationTargetVersionId != current.Id)
            return false;
        var latest = allItems
            .Where(x => x.DecidedAt != null && !x.IsDeleted && ModerationFindingService.IsReviewDecision(x))
            .OrderByDescending(x => x.DecidedAt).ThenByDescending(x => x.Id).FirstOrDefault();
        return latest is { ItemType: ModerationItemType.ContentReport, Status: ModerationItemStatus.ChangesRequested, RevisionDueAt: not null };
    }
```
(`IsReviewDecision` là `static` trong `ModerationFindingService`; nếu không `public`/`internal` thì mở cho `internal`/`public static` — thay đổi nhỏ, ghi lại.)

`ComputeCanCreateRevision`: đổi điều kiện đầu thành

```csharp
        var keptPublic = IsKeptPublicForRevision(story, current, allItems);
        if (isLocked || (story.IsPublished && !keptPublic) || hasOpenModeration || story.Status == StoryStatus.Rejected)
            return false;
        if (keptPublic) return true;
```
(đặt `if (keptPublic) return true;` ngay sau khối chặn, trước phần `ModerationOutcome` hiện có).

- [ ] **Step 4: `CreateRevisionAsync`**

Thay dòng chặn `if (story.IsPublished || story.Status == StoryStatus.Rejected) throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");` bằng (sau khi đã có `versions`/`current`; chuyển dòng chặn xuống sau khi tính `current`):

```csharp
            if (story.Status == StoryStatus.Rejected) throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
            await EnsureNoOpenReview(storyId, ct);
            var versions = await uow.Repository<StoryVersion>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct);
            var current = versions.FirstOrDefault(x => x.IsCurrent) ?? throw new NotFoundException("StoryVersion");
            var storyItems = await uow.Repository<ModerationItem>().FindAsync(x => x.StoryId == storyId && !x.IsDeleted, cancellationToken: ct);
            var startedWhilePublic = IsKeptPublicForRevision(story, current, storyItems.ToList());
            if (story.IsPublished && !startedWhilePublic) throw new ConflictException("MODERATOR_REMOVAL_REQUIRED");
```
(giữ nguyên các dòng sau đó, bỏ bản `EnsureNoOpenReview`/`versions`/`current` cũ để không khai báo trùng.) Ngay sau khối `story.AuthoringRevisionToken = …; uow.Repository<Story>().Update(story);` thêm:

```csharp
            if (startedWhilePublic)
            {
                // Bản nháp chưa duyệt không được lộ tới bé: gỡ khỏi thư viện từ lúc Creator bắt đầu sửa (không chạy archive handler).
                story.IsPublished = false;
                story.UnpublishedAt = _clock.GetUtcNow().UtcDateTime;
                story.ChildVisibleAt = null;
                uow.Repository<Story>().Update(story);
                await audit.LogAsync(userId, "CreatorRevisionStartedWhilePublic", nameof(Story), storyId, null,
                    new { storyId, versionId = revision.Id, unpublishedAt = story.UnpublishedAt }, ct);
            }
```
và sau khi `Locked(...)` hoàn tất (nơi hàm công khai trả kết quả), nếu `activityPublisher != null` và truyện vừa gỡ thì `PublishToAuthenticatedAsync(new RealtimeActivityEvent(RealtimeTopics.CommunityLibrary, "story_unpublished", storyId, storyId, null, userId))`. Cách làm: lưu cờ `startedWhilePublic` ra biến ngoài lambda (bool đóng gói) rồi `await` kết quả `Locked`, sau đó phát sự kiện — theo mẫu `DecideRemovalAsync` (~L455-470) phát sau khi commit.

- [ ] **Step 5: Chạy test, xác nhận PASS**

Lệnh Step 2 → PASS, rồi cả nhóm `--filter "FullyQualifiedName~Features.Moderation"` (các test cũ `MODERATOR_REMOVAL_REQUIRED`, L96/L129/L211 phải vẫn pass). Rồi Grep xác nhận không còn chỗ nào khác giả định "đang công khai ⇒ không sửa" trong luồng gửi lại: `PublicStorySubmissionService` L123 vẫn chặn khi `IsPublished` — đúng, vì sau Task này truyện đã bị gỡ trước khi gửi lại.

---

### Task 6: Creator thấy hạn sửa + dữ liệu cho dòng tóm tắt + test thứ tự ưu tiên

**Việc này làm gì (nói dễ hiểu):** Trả thêm thông tin để Creator biết truyện còn công khai và phải gửi lại trước ngày nào (ở màn trạng thái truyện và danh sách báo cáo của họ). Với moderator, trả thêm "truyện đang công khai không" và số ngày hạn mặc định để màn quyết định hiện đúng câu "sẽ bị gỡ ngay" hay "vẫn công khai, hạn sửa đến ngày …". Thêm một test khóa lại quy tắc: báo cáo có lý do an toàn luôn được xếp ưu tiên cao nhất trong hàng đợi.

**Cần thêm / còn thiếu:**
- Đã có: `CreatorPublicationStatus`, `CreatorContentReportDto`, `FindLatestChangesRequestedAsync`, `ModerationQueuePolicy.GetPriority` (báo cáo `SafetyConcern` → High) và các test hiện có cho nó (`ModerationQueueServiceTests` Theory ~L72-81, `EnqueueAsync_SafetyConcernReport_IsHighPriority` ~L112, `ListAsync_Moderator_HidesOwnItemsAndSortsHighPriorityThenSoonestSla` ~L458).
- Cần thêm: `RevisionDueAt` trên hai DTO Creator; `ReportedStoryDto.IsPublished` và `ContentReportDetailDto.MinorRevisionDeadlineDays` (bổ sung ngoài danh sách DTO của spec vì Frontend cần để hiển thị dòng tóm tắt — xem mục "Quyết định"); một test ghim thứ tự hàng đợi (gộp enqueue 2 báo cáo rồi kiểm thứ tự).
- Còn thiếu / ngoài phạm vi: không đổi `GetPriority`; test ghim chỉ bổ sung vì ba test sẵn có đã phủ từng phần.

**Files:**
- Modify: `…/Moderation/DTOs/CreatorPublicationDtos.cs`; `…/Moderation/Services/CreatorPublicationService.cs` (`GetStatusAsync` ~L187-188; `ListContentReportsAsync` ~L616-680)
- Modify: `…/ContentReports/DTOs/ContentReportDtos.cs` (`ReportedStoryDto`, `ContentReportDetailDto`), `…/ContentReports/ReportedContentBuilder.cs` (`BuildStory`), `…/ContentReports/Services/ContentReportReviewService.cs` (`GetDetailAsync` ~L99)
- Test: `tests/StoryPlatform.UnitTests/Features/Moderation/CreatorPublicationServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/ContentReports/ContentReportReviewServiceTests.cs`, `tests/StoryPlatform.UnitTests/Features/Moderation/ModerationQueueServiceTests.cs`

**Interfaces:**
- Consumes: `ModerationItem.RevisionDueAt`, `MinorRevisionOptions` (Task 1, 3).
- Produces: `CreatorPublicationStatus.RevisionDueAt` (`DateTime?`, init), `CreatorContentReportDto.RevisionDueAt` (`DateTime?`, init), `ReportedStoryDto.IsPublished` (`bool`), `ContentReportDetailDto.MinorRevisionDeadlineDays` (`int`).

- [ ] **Step 1: Viết test thất bại**

`CreatorPublicationServiceTests.cs` (dùng `GivenKeptPublicReport` từ Task 5):

```csharp
    [Fact]
    public async Task PublicationStatus_KeptPublicReport_ExposesRevisionDueAt()
    {
        var item = GivenKeptPublicReport();
        var status = await service.GetStatusAsync(Creator, StoryId);
        Assert.Equal(item.RevisionDueAt, status.RevisionDueAt);
    }

    [Fact]
    public async Task PublicationStatus_NoMinorRevisionRequest_RevisionDueAtIsNull()
    {
        Assert.Null((await service.GetStatusAsync(Creator, StoryId)).RevisionDueAt);
    }

    [Fact]
    public async Task PublicationStatus_AfterLaterApproval_RevisionDueAtIsNull()
    {
        var item = GivenKeptPublicReport();
        h.Items.Add(new ModerationItem { Id = 211, StoryId = StoryId, StoryVersionId = VersionId,
            ItemType = ModerationItemType.PublicStoryReview, Status = ModerationItemStatus.Approved,
            DecidedAt = item.DecidedAt!.Value.AddHours(1), PreviousItemId = item.Id });
        Assert.Null((await service.GetStatusAsync(Creator, StoryId)).RevisionDueAt);
    }
```
và cho danh sách báo cáo (theo cách các test `ListContentReportsAsync` hiện có dựng report/item/story): item `ChangesRequested` có `RevisionDueAt` là mục gần nhất của truyện → `CreatorContentReportDto.RevisionDueAt` = giá trị đó; report bị thay bằng yêu cầu mới hơn / `Dismissed` → `null`:

```csharp
    [Fact]
    public async Task ListContentReports_ChangesRequestedWithDue_ExposesRevisionDueAt()
    {
        // Dựng 1 ContentReport + ModerationItem(ChangesRequested, RevisionDueAt = due) cho truyện của Creator
        // như test ListContentReports sẵn có; gọi service.ListContentReportsAsync(Creator).
        Assert.Equal(due, Assert.Single(list).RevisionDueAt);
    }
```
`ContentReportReviewServiceTests.cs`:

```csharp
    [Fact]
    public async Task GetDetailAsync_ExposesStoryPublishedFlagAndDeadlineDays()
    {
        var item = _h.AddReportItem();
        _h.Stories.Single(x => x.Id == PublicStory).IsPublished = true;
        var detail = await _sut.GetDetailAsync(Moderator, item.Id /* thêm đối số như các test GetDetail hiện có */);
        Assert.True(detail.Story!.IsPublished);
        Assert.Equal(14, detail.MinorRevisionDeadlineDays);
    }
```
`ModerationQueueServiceTests.cs` (ghim thứ tự — theo cách test ~L458 bắt `capturedFilter`/`capturedOrder` rồi chạy in-memory):

```csharp
    [Fact]
    public async Task Queue_SafetyConcernReport_SortsBeforeOtherReports()
    {
        // Enqueue báo cáo Inappropriate (id nhỏ hơn) rồi báo cáo SafetyConcern bằng _sut.EnqueueAsync(...)
        // như EnqueueAsync_SafetyConcernReport_IsHighPriority; sau đó ListAsync(Moderator, …) như test ~L458.
        Assert.Equal(safetyItemId, ordered.First().Id);
    }
```
(điền thân test theo đúng helper của hai test mẫu; mục đích: ghim rằng `SafetyConcern` luôn đứng đầu, không phụ thuộc thứ tự tạo.)

- [ ] **Step 2: Chạy, xác nhận thất bại**

`dotnet test … --filter "FullyQualifiedName~CreatorPublicationServiceTests|FullyQualifiedName~ContentReportReviewServiceTests|FullyQualifiedName~ModerationQueueServiceTests" --artifacts-path <như trên>` → FAIL (biên dịch).

- [ ] **Step 3: DTO**

`CreatorPublicationDtos.cs`: thêm `public DateTime? RevisionDueAt { get; init; }` vào `CreatorPublicationStatus` (cạnh `AnsweredFindingCount`) và `CreatorContentReportDto` (cạnh `AnsweredFindingCount`).
`ContentReportDtos.cs`: `ReportedStoryDto` thêm `public bool IsPublished { get; set; }` (đúng kiểu accessor của các thuộc tính cùng lớp); `ContentReportDetailDto` thêm `public int MinorRevisionDeadlineDays { get; set; }`.
`ReportedContentBuilder.BuildStory`: thêm `IsPublished = story.IsPublished,` (cạnh `IsArchived`).
`ContentReportReviewService.GetDetailAsync` (~L99, nơi tạo `new ContentReportDetailDto { … }`): thêm `MinorRevisionDeadlineDays = _minorRevision.EffectiveDeadlineDays,`.

- [ ] **Step 4: Logic trạng thái**

`GetStatusAsync`, ngay sau chỗ gán `FindingCount`/`AnsweredFindingCount` (~L187-188), tính từ item gần nhất (đã có `ModerationFindingService` ở đó — dùng chính biến/lệnh gọi `ListLatestRoundAsync` hiện có; thêm lệnh gọi mới):

```csharp
        var latestChanges = await new ModerationFindingService(uow).FindLatestChangesRequestedAsync(storyId, ct);
        … RevisionDueAt = latestChanges is { ItemType: ModerationItemType.ContentReport } ? latestChanges.RevisionDueAt : null,
```
(gán vào object initializer của `CreatorPublicationStatus` cạnh hai thuộc tính finding.)

`ListContentReportsAsync`: trước `return reports.Select(...)` thêm

```csharp
        var findingService = new ModerationFindingService(uow);
        var effectiveItemIds = new HashSet<int>();
        foreach (var storyId in items.Values.Where(x => x.Status == ModerationItemStatus.ChangesRequested && x.RevisionDueAt != null)
                     .Select(x => x.StoryId).Distinct())
        {
            if (await findingService.FindLatestChangesRequestedAsync(storyId, ct) is { } latest) effectiveItemIds.Add(latest.Id);
        }
```
và trong object initializer của `CreatorContentReportDto` thêm
`RevisionDueAt = item != null && state == "ChangesRequested" && effectiveItemIds.Contains(item.Id) ? item.RevisionDueAt : null,`
(lambda của `Select` là đồng bộ, nên phần `await` nằm **trước** `Select` như trên).

- [ ] **Step 5: Chạy test, xác nhận PASS**

Lệnh Step 2 → PASS. Rồi chạy toàn bộ `dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --artifacts-path <như trên>`; ghi nhận chỉ còn 2 lỗi môi trường đã biết (`SeedDataAlignmentTests`, `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`).

---

### Task 7: Frontend (repo `E:\Capstone\AI_Storytelling_Frontend`, gốc package `src`)

**Việc này làm gì (nói dễ hiểu):** Trên màn hình moderator, mỗi mục lỗi có công tắc "Nhẹ / An toàn"; chọn "An toàn" thì phải tích ít nhất một lý do an toàn. Dòng tóm tắt dưới form báo trước hệ quả: truyện bị gỡ ngay hay vẫn công khai đến hạn sửa. Creator thấy nhãn mức độ và lý do cho từng mục lỗi, một banner "Truyện vẫn đang công khai, cần gửi lại trước dd/mm (còn N ngày)", và nếu truyện bị gỡ vì quá hạn thì thấy đúng lý do đó. Thông báo mới (nhắc hạn, gỡ do quá hạn) cũng hiển thị và dẫn đúng tới truyện.

**Cần thêm / còn thiếu:**
- Đã có: `ChangePartsEditor` (mỗi hàng chọn loại/vị trí/ghi chú), `validateChangeParts` → `B.ChangeRequestPartDto`, `ContentReportReviewPanel`, `FindingVerdictsSection`, `CreatorFindingsPanel`/`CreatorFindingsEntry`, `CreatorMyStories` (notice + `parseReviewFeedback`), `CreatorContentReports` (`STATE_VIEW`), `REJECTION_REASON_OPTIONS`, `lib/notifications.ts`, test `moderationFindings.test.tsx` (283 dòng) và `notifications.test.ts`.
- Cần thêm: file `findingSeverity.tsx` dùng chung; công tắc + chọn lý do ở `ChangePartsEditor`; `severity`/`safetyReasons` chỉ gửi khi An toàn (payload Nhẹ y hệt cũ → test `toEqual` cũ không vỡ); dòng tóm tắt + câu xác nhận có điều kiện; nhãn + sắp "An toàn" lên đầu; banner hạn; nhãn thông báo 57/58; kiểu dữ liệu trong `backendContracts.ts`; test mới.
- Còn thiếu / ngoài phạm vi: màn admin chỉnh số ngày hạn (spec §9); `CreatorMyStories.tsx` đã 736 dòng (vượt giới hạn ~250) — chỉ chèn thêm tối thiểu 1 import + 1 dòng render, **không** tách file ở task này; Frontend là repo riêng nên Backend triển khai trước (trường mới đều tùy chọn, Frontend cũ không vỡ).

**Files:** (đường dẫn tính từ `E:\Capstone\AI_Storytelling_Frontend\src\app\`)
- Create: `features/staff/findingSeverity.tsx`
- Modify: `types/backendContracts.ts`; `features/staff/ChangePartsEditor.tsx`; `features/staff/changeRequestOptions.ts`; `features/staff/ContentReportReviewPanel.tsx`; `features/staff/FindingVerdictsSection.tsx`; `features/staff/CreatorFindingsPanel.tsx`; `features/staff/CreatorMyStories.tsx`; `features/staff/CreatorContentReports.tsx`; `features/staff/CreatorReportDetailDialog.tsx`; `lib/notifications.ts`
- Test: `E:\Capstone\AI_Storytelling_Frontend\src\tests\unit\staff\moderationFindings.test.tsx`, `src\tests\unit\lib\notifications.test.ts`

**Interfaces:**
- Consumes (Backend): `ChangeRequestPartDto.severity/safetyReasons`; `ModerationFindingDto.severity/safetyReasons`; `ContentReportDecisionResultDto.keptPublic/revisionDueAt`; `CreatorPublicationStatus.revisionDueAt`; `CreatorContentReportDto.revisionDueAt`; `ReportedStoryDto.isPublished`; `ContentReportDetailDto.minorRevisionDeadlineDays`; thông báo `content_revision_due_soon`, `content_revision_expired_unpublished` (qua `notificationKey`).
- Produces (`findingSeverity.tsx`): `FindingSeverity`, `FINDING_SAFETY_CODES`, `FINDING_SAFETY_OPTIONS`, `severityOf`, `sortSafetyFirst`, `safetyReasonLabels`, `SeverityBadge`, `formatDueDate`, `daysLeft`, `dueSummaryLine`, `RevisionDueBanner`.

**Quy tắc FE phải theo (`src/AGENTS.md`):** chỉ dùng token màu có sẵn (không hex mới), cỡ chữ `--fs-*`, chữ Việt có dấu, icon `lucide-react`, không mock trong `app/`, mỗi component ≤ ~250 dòng, import theo alias `@/app/...`. Trước khi viết đọc lại `src/AGENTS.md` và 1–2 component cùng thư mục để bắt chước lớp CSS/token (badge, pill, field).

- [ ] **Step 1: Viết test thất bại**

Thêm vào `moderationFindings.test.tsx` (dùng `vitest` + `renderToStaticMarkup` và helper `finding()`, `row()` sẵn có trong file):

```tsx
import {
  FINDING_SAFETY_CODES, FINDING_SAFETY_OPTIONS, SeverityBadge, RevisionDueBanner,
  dueSummaryLine, daysLeft, sortSafetyFirst, severityOf,
} from '@/app/features/staff/findingSeverity';

describe('findingSeverity helpers', () => {
  it('has exactly the 10 safety codes and options for each', () => {
    expect(FINDING_SAFETY_CODES).toHaveLength(10);
    expect(FINDING_SAFETY_OPTIONS.map((o) => o.value).sort()).toEqual([...FINDING_SAFETY_CODES].sort());
    expect(FINDING_SAFETY_OPTIONS.map((o) => o.value)).not.toContain('idea_deviation');
  });
  it('treats missing severity as Minor and sorts Safety first (stable)', () => {
    expect(severityOf({})).toBe('Minor');
    const sorted = sortSafetyFirst([
      { id: 1, severity: 'Minor' }, { id: 2, severity: 'Safety' }, { id: 3 }, { id: 4, severity: 'Safety' },
    ]);
    expect(sorted.map((x) => x.id)).toEqual([2, 4, 1, 3]);
  });
  it('renders a Safety badge with reason labels', () => {
    const html = renderToStaticMarkup(<SeverityBadge severity="Safety" reasons={['self_harm']} />);
    expect(html).toContain('An toàn');
  });
  it('summary line: any Safety on a published story => removed now', () => {
    expect(dueSummaryLine({ hasSafety: true, storyPublished: true, deadlineDays: 14, now: new Date('2026-12-20T00:00:00Z') }))
      .toBe('Truyện sẽ bị gỡ khỏi thư viện ngay');
  });
  it('summary line: only Minor on a published story => stays public with due date', () => {
    expect(dueSummaryLine({ hasSafety: false, storyPublished: true, deadlineDays: 14, now: new Date('2026-12-20T00:00:00Z') }))
      .toBe('Truyện vẫn công khai, hạn sửa đến 03/01');
  });
  it('summary line: unpublished story => no extra sentence', () => {
    expect(dueSummaryLine({ hasSafety: false, storyPublished: false, deadlineDays: 14, now: new Date() })).toBeNull();
  });
  it('banner shows due date and days left only while the story is public', () => {
    const now = new Date('2026-12-20T00:00:00Z');
    const html = renderToStaticMarkup(<RevisionDueBanner revisionDueAt="2026-12-30T00:00:00Z" isPublished now={now} />);
    expect(html).toContain('Truyện vẫn đang công khai, cần gửi lại trước 30/12 (còn 10 ngày)');
    expect(renderToStaticMarkup(<RevisionDueBanner revisionDueAt="2026-12-30T00:00:00Z" isPublished={false} now={now} />))
      .not.toContain('còn');
    expect(daysLeft('2026-12-30T00:00:00Z', now)).toBe(10);
  });
  it('banner explains the removal reason once the due date has passed and the story is unpublished', () => {
    const html = renderToStaticMarkup(
      <RevisionDueBanner revisionDueAt="2026-12-10T00:00:00Z" isPublished={false} now={new Date('2026-12-20T00:00:00Z')} />);
    expect(html).toContain('quá hạn');
  });
});
```
và (cạnh test `validateChangeParts` sẵn có, dùng `row()`/cấu hình của test đó) kiểm payload:

```tsx
it('validateChangeParts omits severity for Minor and sends it for Safety', () => {
  // dùng cùng configs/targetsFor như test validateChangeParts hiện có
  const minor = validateChangeParts([row({ note: 'x' })], configs, targetsFor, 0);
  expect(minor.parts?.[0]).not.toHaveProperty('severity');
  const safety = validateChangeParts([row({ note: 'x', severity: 'Safety', safetyReasons: ['self_harm'] })], configs, targetsFor, 0);
  expect(safety.parts?.[0]).toMatchObject({ severity: 'Safety', safetyReasons: ['self_harm'] });
  const missing = validateChangeParts([row({ note: 'x', severity: 'Safety', safetyReasons: [] })], configs, targetsFor, 0);
  expect(missing.error).toMatch(/lý do/i);
});
```
(đối chiếu dạng trả về thật của `validateChangeParts` ở `changeRequestOptions.ts` rồi chỉnh tên trường `parts`/`error` cho khớp.)

Thêm vào `notifications.test.ts`:

```ts
it('describes minor-revision reminder and expiry notifications and routes the creator to the story', () => {
  const base = { id: 1, status: 'Unread', group: 'stories', createdAt: '2026-12-20T00:00:00Z' } as never;
  const due = { ...base, type: 'ContentRevisionDueSoon', payload: JSON.stringify({ storyId: 7, storyTitle: 'Chú mèo', moderationItemId: 3, revisionDueAt: '2026-12-23T00:00:00Z' }) };
  const gone = { ...base, type: 'ContentRevisionExpiredUnpublished', payload: JSON.stringify({ storyId: 7, storyTitle: 'Chú mèo', moderationItemId: 3, revisionDueAt: '2026-12-23T00:00:00Z' }) };
  expect(notificationText(due)).toContain('Chú mèo');
  expect(notificationText(gone)).toContain('đã bị gỡ');
  expect(staffNotificationAction(gone, 'ContentCreator')).toEqual({ page: 'my-stories', target: 7 });
});
```

- [ ] **Step 2: Chạy, xác nhận thất bại**

Tại `E:\Capstone\AI_Storytelling_Frontend\src`: `npm test -- moderationFindings notifications`
Expected: FAIL (import `findingSeverity` không tồn tại).

- [ ] **Step 3: Kiểu dữ liệu**

`types/backendContracts.ts`: `ChangeRequestPartDto` (L455) thêm `severity?: 'Minor' | 'Safety'; safetyReasons?: string[];`; `ModerationFindingDto` (L469) thêm `severity?: 'Minor' | 'Safety'; safetyReasons?: string[];`; `ContentReportDecisionResultDto` (L606) thêm `keptPublic?: boolean; revisionDueAt?: string | null;`; `ReportedStoryDto` (L1974) thêm `isPublished?: boolean;`; `ContentReportDetailDto` (L633) thêm `minorRevisionDeadlineDays?: number;`; `CreatorPublicationStatus` (L2870) và `CreatorContentReportDto` (L3651) thêm `revisionDueAt?: string | null;`. (Tất cả tùy chọn để FE chạy được với BE cũ.)

- [ ] **Step 4: File dùng chung `findingSeverity.tsx`**

```tsx
import { AlertTriangle, CalendarClock, Info } from 'lucide-react';
import { REJECTION_REASON_OPTIONS } from '@/app/features/staff/ModerationStoryOutcomeFields';

export type FindingSeverity = 'Minor' | 'Safety';

/** 10 mã lý do an toàn của mục lỗi (idea_deviation / education_message chỉ dành cho mức Nhẹ). */
export const FINDING_SAFETY_CODES = [
  'severe_violence', 'sexual_content', 'dangerous_behavior', 'self_harm', 'discrimination_hate',
  'bullying_abuse', 'psychological_impact', 'misinformation', 'social_vices', 'privacy_child_exploitation',
] as const;

export const FINDING_SAFETY_OPTIONS = REJECTION_REASON_OPTIONS.filter((o) =>
  (FINDING_SAFETY_CODES as readonly string[]).includes(o.value));

export const severityOf = (f: { severity?: string | null }): FindingSeverity =>
  f.severity === 'Safety' ? 'Safety' : 'Minor';

/** Sắp mục An toàn lên đầu, giữ nguyên thứ tự gốc trong mỗi nhóm. */
export function sortSafetyFirst<T extends { severity?: string | null }>(list: readonly T[]): T[] {
  return [...list].sort((a, b) => Number(severityOf(b) === 'Safety') - Number(severityOf(a) === 'Safety'));
}

export const safetyReasonLabels = (codes?: readonly string[] | null): string[] =>
  (codes ?? []).map((c) => FINDING_SAFETY_OPTIONS.find((o) => o.value === c)?.label ?? c);

export function SeverityBadge({ severity, reasons }: { severity?: string | null; reasons?: readonly string[] | null }) {
  const safety = severityOf({ severity }) === 'Safety';
  const labels = safety ? safetyReasonLabels(reasons) : [];
  return (
    <span className={`pill ${safety ? 'danger' : 'muted'}`}>
      {safety ? <AlertTriangle className="ic" aria-hidden="true" /> : <Info className="ic" aria-hidden="true" />}
      {safety ? 'An toàn' : 'Nhẹ'}
      {labels.length > 0 ? ` · ${labels.join(', ')}` : ''}
    </span>
  );
}

const pad = (n: number) => String(n).padStart(2, '0');
export const formatDueDate = (iso: string | Date): string => {
  const d = typeof iso === 'string' ? new Date(iso) : iso;
  return `${pad(d.getUTCDate())}/${pad(d.getUTCMonth() + 1)}`;
};
const DAY_MS = 24 * 60 * 60 * 1000;
export const daysLeft = (iso: string, now: Date = new Date()): number =>
  Math.max(0, Math.ceil((new Date(iso).getTime() - now.getTime()) / DAY_MS));

/** Dòng báo hệ quả dưới form quyết định (null = không cần dòng thêm, truyện đang không công khai). */
export function dueSummaryLine(o: { hasSafety: boolean; storyPublished: boolean; deadlineDays: number; now: Date }): string | null {
  if (!o.storyPublished) return null;
  if (o.hasSafety) return 'Truyện sẽ bị gỡ khỏi thư viện ngay';
  return `Truyện vẫn công khai, hạn sửa đến ${formatDueDate(new Date(o.now.getTime() + o.deadlineDays * DAY_MS))}`;
}

export function RevisionDueBanner({ revisionDueAt, isPublished, now = new Date() }:
  { revisionDueAt?: string | null; isPublished: boolean; now?: Date }) {
  if (!revisionDueAt) return null;
  if (isPublished) {
    return (
      <p className="creator-report-callout warn" role="status">
        <CalendarClock className="ic" aria-hidden="true" />
        Truyện vẫn đang công khai, cần gửi lại trước {formatDueDate(revisionDueAt)} (còn {daysLeft(revisionDueAt, now)} ngày)
      </p>
    );
  }
  if (new Date(revisionDueAt).getTime() <= now.getTime()) {
    return (
      <p className="creator-report-callout danger" role="status">
        <AlertTriangle className="ic" aria-hidden="true" />
        Truyện đã bị gỡ vì quá hạn sửa ({formatDueDate(revisionDueAt)}) mà chưa gửi lại. Hãy sửa theo góp ý rồi gửi duyệt lại.
      </p>
    );
  }
  return null;
}
```
Lớp CSS (`pill`, `danger`, `muted`, `warn`, `creator-report-callout`) phải lấy đúng tên đang dùng trong `CreatorContentReports.tsx` / `CreatorReportDetailDialog.tsx` (`pill ${view.tone}`, `creator-report-callout ${view.tone}`); nếu `danger`/`warn`/`muted` không tồn tại thì dùng tone tương đương có sẵn trong `STATE_VIEW`. Không thêm màu mới. Test ngày dựa trên UTC nên dùng `getUTC*` như trên; nếu Frontend đang hiển thị ngày theo giờ địa phương ở nơi khác thì đổi cả helper lẫn kỳ vọng test cho nhất quán (ghi lại).

- [ ] **Step 5: Biên tập mục lỗi (moderator)**

`changeRequestOptions.ts`: `ChangePartDraft` thêm `severity: 'Minor' | 'Safety'; safetyReasons: string[]`; `newPartDraft` khởi tạo `severity: 'Minor', safetyReasons: []`; trong `validateChangeParts`, khi tạo `B.ChangeRequestPartDto` cho hàng: nếu `row.severity === 'Safety'` thì lỗi "Mục lỗi mức An toàn cần chọn ít nhất một lý do." nếu `safetyReasons.length === 0`, ngược lại thêm `severity: 'Safety', safetyReasons: [...]`; hàng Nhẹ **không** thêm hai khóa (giữ `toEqual` cũ).
`ChangePartsEditor.tsx`: mỗi hàng thêm nhóm nút chọn "Nhẹ" / "An toàn" (mặc định Nhẹ; `patch(key, { severity })`, đổi sang Nhẹ thì xóa `safetyReasons`); khi An toàn hiện danh sách checkbox `FINDING_SAFETY_OPTIONS` (đa chọn → `patch(key, { safetyReasons })`). Nếu file vượt ~250 dòng thì tách phần chọn mức thành component nhỏ trong cùng `findingSeverity.tsx`.
`ContentReportReviewPanel.tsx`: tính `hasSafety = partRows.some(r => r.severity === 'Safety')`; dưới `partsSlot` hiển thị `dueSummaryLine({ hasSafety, storyPublished: d.story?.isPublished === true, deadlineDays: d.minorRevisionDeadlineDays ?? 14, now: new Date() })` khi chọn kết quả "Yêu cầu sửa"; sửa câu xác nhận trong `submitStoryOutcome` (đang nói luôn "sẽ tạm ngừng hiển thị công khai (nếu đang đăng)") thành có điều kiện: có Safety → giữ câu cũ; chỉ Nhẹ và truyện đang công khai → "Truyện vẫn công khai, Creator có {N} ngày để sửa và gửi lại."; truyện không công khai → bỏ vế công khai.
Màn Duyệt truyện (`ChangePartsEditor` dùng chung) tự có công tắc; severity được lưu nhưng **không** gỡ/đặt hạn (spec 6.3) — thêm một dòng chú thích nhỏ "Mức độ chỉ để ghi nhận ở màn này" nếu có chỗ phù hợp (tùy chọn).

- [ ] **Step 6: Hiển thị cho moderator duyệt lại và Creator**

`FindingVerdictsSection.tsx`: danh sách mục lỗi lần trước dùng `sortSafetyFirst(...)` và hiển thị `<SeverityBadge severity={f.severity} reasons={f.safetyReasons} />` cạnh vị trí (`FindingsReadOnlyList` cũng vậy). Cập nhật `FINDING_PART_LABELS` không cần đổi.
`CreatorFindingsPanel.tsx`: mỗi mục lỗi hiện `SeverityBadge` (nhãn + lý do); danh sách sắp An toàn trước. `CreatorFindingsEntry` (thẻ tóm tắt) nhận thêm prop `revisionDueAt` và `isPublished` và render `<RevisionDueBanner …/>` ở đầu.
`CreatorMyStories.tsx`: truyền `revisionDueAt={pub?.revisionDueAt}` + `isPublished` cho `CreatorFindingsEntry` (~L702, 1 dòng); `parseReviewFeedback` đọc thêm `severity`/`safetyReasons` của từng part và `CreatorModerationNotice` hiển thị `SeverityBadge`; khi `pub?.isPublished && pub.revisionDueAt` thì `needsRevision`/nút "Tạo bản chỉnh sửa" vẫn bật nhờ `pub.allowedActions.canCreateRevision === true` từ Backend (Task 5) — **không** sửa logic `needsRevision` nếu `canCreateRevisionFromPub` đã tôn trọng `allowedActions`; nếu `needsRevision` đang loại trừ truyện công khai (`!(pub ? pub.isPublished : sel.isPublished)`) thì nới đúng điều kiện này khi `pub.revisionDueAt != null && pub.allowedActions?.canCreateRevision`.
`CreatorContentReports.tsx`: `STATE_VIEW.ChangesRequested.note` hiện cố định "Truyện tạm ngừng công khai…"; đổi thành hàm/nhánh theo báo cáo: nếu `it.revisionDueAt` → "Truyện vẫn công khai, cần sửa và gửi lại trước {dd/mm}." (dùng `formatDueDate`), ngược lại giữ câu cũ; thẻ báo cáo hiện thêm dòng hạn sửa khi có `revisionDueAt`. `CreatorReportDetailDialog.tsx` (nhận `view.note`) hiển thị đúng note đã chọn và thêm hàng "Hạn sửa" trong danh sách chi tiết khi có `revisionDueAt`.

- [ ] **Step 7: Thông báo**

`lib/notifications.ts`:
- `TEXT`: `content_revision_due_soon: "Truyện của bạn sắp hết hạn sửa"`, `content_revision_expired_unpublished: "Truyện của bạn đã bị gỡ vì quá hạn sửa"`.
- `detailedText`: thêm `case "content_revision_due_soon": return \`Truyện${titleQuoted || " của bạn"} sắp hết hạn sửa${due ? ` (hạn ${due})` : ""}, hãy gửi lại bản sửa\`;` và `case "content_revision_expired_unpublished": return \`Truyện${titleQuoted || " của bạn"} đã bị gỡ khỏi thư viện vì quá hạn sửa\`;` (lấy `due` từ `p.revisionDueAt` bằng `formatDueDate` nếu là chuỗi hợp lệ).
- `CREATOR_STORY_NOTIFICATION_KEYS` thêm hai khóa trên (để `staffNotificationAction` đưa Creator tới `my-stories` + `storyId`).
- `notificationTarget` (khu phụ huynh): thêm `|| key === "content_revision_due_soon" || key === "content_revision_expired_unpublished"` vào dòng trả `"created"`.

- [ ] **Step 8: Chạy test + lint + typecheck**

`npm test -- moderationFindings notifications` → PASS; `npm test` (toàn bộ) → PASS; `npx tsc --noEmit` và `npm run lint` (script có trong `package.json`; dùng đúng tên script thật) → 0 lỗi mới. Mở trang bằng `npm run dev` nếu cần kiểm trực quan: màn quyết định báo cáo (công tắc, dòng tóm tắt), màn Creator (banner), không lỗi console. Nếu không chạy được trình duyệt thì ghi rõ "chưa kiểm trực quan".

---

### Task 8: Tài liệu test API + kiểm tra tổng

**Việc này làm gì (nói dễ hiểu):** Cập nhật trang hướng dẫn test API của tính năng "mục lỗi theo vị trí" bằng một bước mới cho mức độ lỗi (Nhẹ/An toàn, hạn sửa, nhắc hạn, gỡ khi quá hạn), để người test thao tác được từng trường hợp. Sau cùng chạy toàn bộ build + test và rà lại danh sách file đã đổi.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/moderation-findings-api-test-guide.html` (đã dựng từ template, có Task 4–9 của Part A, helper `J()`, `A()`, `RMO`, `MOD1`, `CRE`, `E_*`) và `docs/api/_template-api-test-guide.html`.
- Cần thêm: một Step mới (vd `id: "t10"`, `title: "Task 10 — Mức độ lỗi: Nhẹ / An toàn và hạn sửa"`) với API `POST /api/v1/ContentReportReview/{itemId}/story-decision` (đúng route thật — xem Controller), `GET /api/v1/creator/stories/{storyId}/findings`, `GET …/publication` (trạng thái có `revisionDueAt`), API kiểm thủ công (SQL) cho job (`p` bắt đầu bằng `(`), và test case đủ nhánh; cập nhật `#chung` (mã lỗi mới, dữ liệu seed, id kế tiếp, thứ tự chạy) và khóa `localStorage` giữ nguyên tên của trang.
- Còn thiếu / ngoài phạm vi: không sửa phần engine; không viết trang mới (dùng trang hiện có theo CLAUDE.md §13).

**Files:**
- Modify: `docs/api/moderation-findings-api-test-guide.html` (chỉ `<title>`/header/`#chung` và phần dữ liệu `STEPS`, `SEEDAPI`, `VAR_DEFS`, `CONTROLLER_ROUTES` nếu cần; **không** đụng engine bên dưới dòng `HẾT PHẦN DỮ LIỆU`)

- [ ] **Step 1: Đọc route/seed thật**

Mở `ContentReportReviewController` để lấy route + body chính xác của quyết định báo cáo (`story-decision`/tương đương) và Controller Creator (`creator/stories/{id}/findings`, `…/publication`); đọc `Database/Seed` để chọn báo cáo/truyện công khai (mục ContentReport Pending như mục 28 của truyện Creator 21 phiên bản 26, đang công khai) làm dữ liệu cho test; **không** in `appsettings`.

- [ ] **Step 2: Thêm bước Task 10**

Theo khuôn Task 5 hiện có (copy cấu trúc `apis[]`/`tests[]`), mỗi test case `[loại, tình huống, kết quả mong đợi, dữ liệu, body?]` với kết quả tính từ code ở Task 2–6:
1. `ok` — Chỉ lỗi Nhẹ, truyện công khai → 200, `data.keptPublic = true`, `data.storyPublished = true`, `data.revisionDueAt = decidedAt + 14 ngày`; Creator `GET …/publication` có `revisionDueAt`, truyện vẫn công khai.
2. `ok` — Có một mục `severity:"Safety"`, `safetyReasons:["self_harm"]` → 200, `keptPublic = false`, `storyPublished = false`, `revisionDueAt = null`.
3. `ok` — Chỉ lỗi Nhẹ nhưng truyện đã gỡ → `keptPublic = false`, không có hạn.
4. `neg` — `severity:"Safety"` không có `safetyReasons` → 400 `"Mục lỗi mức An toàn cần chọn ít nhất một lý do."` + `errors=["FINDING_SAFETY_REASON_REQUIRED"]`.
5. `neg` — `safetyReasons:["idea_deviation"]` với Safety → 400 `"Lý do an toàn không hợp lệ cho mục lỗi này."` + `FINDING_SAFETY_REASON_INVALID`; `severity:"Minor"` kèm `safetyReasons:["self_harm"]` → cùng lỗi.
6. `neg` — `severity:"Critical"` → 400 `MODERATION_DECISION_INVALID` (câu tiếng Việt của mã này theo `UserFacingMessages`).
7. `edge` — thiếu `severity` → coi là Minor; mã trùng/hoa-thường (`" SELF_HARM "`, `"self_harm"`) → chuẩn hóa còn một mã.
8. `ok` — Creator `GET …/findings` thấy `severity`, `safetyReasons` từng mục.
9. `ok` — Creator `POST …/revision` khi truyện công khai-chờ-sửa-nhẹ (Task 5) → 200, truyện bị gỡ ngay (`isPublished = false`); truyện công khai không có yêu cầu sửa → 409 `MODERATOR_REMOVAL_REQUIRED`.
10. `todo`/thủ công (`p` bắt đầu bằng `(`) — Job: đặt `RevisionDueAt` về `now + 2 ngày` bằng SQL rồi chờ chu kỳ 5 phút → Creator nhận thông báo `ContentRevisionDueSoon` đúng một lần (`RevisionReminderSentAt` được ghi); đặt `RevisionDueAt` về quá khứ → truyện bị gỡ + thông báo `ContentRevisionExpiredUnpublished`; có mục `PublicStoryReview` Pending với `PreviousItemId` = mục này → không gỡ.
Ghi rõ test phụ thuộc thứ tự / cần DB vừa seed; id mục lỗi kế tiếp tính từ Part A (hai dòng seed id 1–2 ⇒ mục lỗi hệ thống sinh đầu tiên id 3). Mật khẩu chỉ dùng mật khẩu demo của seed như template.

- [ ] **Step 3: Cập nhật `#chung`**

Thêm ba dòng vào "Mã lỗi mới và nội dung thật trả về" (hai mã mới + ghi chú severity), một dòng trong "Dữ liệu seed" (cột `Severity` = Minor cho 2 dòng seed), và thêm "Task 10" vào dòng "Lưu ý thứ tự" (chạy sau Task 9, DB vừa seed). Đổi `<title>`/header sub cho đúng phạm vi mới nếu cần.

- [ ] **Step 4: Kiểm trang**

Mở file trong trình duyệt (preview): không lỗi console; số API/test case hiển thị đúng; vài request JSON dựng ra đúng tài khoản/URL/body (đặc biệt test 1, 2, 4). Nếu không mở được trình duyệt thì ghi rõ "chưa kiểm trực quan".

- [ ] **Step 5: Kiểm tra tổng**

- `dotnet build StoryPlatform.sln --artifacts-path C:/Users/Admin/AppData/Local/Temp/claude/s/904488823163/scratchpad/sdd/artifacts` → 0 error.
- `dotnet test tests/StoryPlatform.UnitTests/StoryPlatform.UnitTests.csproj --artifacts-path <như trên>` và `dotnet test tests/StoryPlatform.IntegrationTests/StoryPlatform.IntegrationTests.csproj --artifacts-path <như trên>` → chỉ còn lỗi môi trường đã biết (`SeedDataAlignmentTests`, `ModerationRubricTests.SeedDraftDefinitionHashMatchesRuntimeCanonicalization`); nếu `SeedDataAlignmentTests` được chạy được từ thư mục thường (không dùng `--artifacts-path`) thì chạy lại để xác nhận seed `104` vẫn khớp.
- FE: `npm test`, `npx tsc --noEmit` trong `E:\Capstone\AI_Storytelling_Frontend\src`.
- `git status` + `git diff --stat` ở **cả hai repo**: chỉ gồm các file trong bảng File Structure; `models.json` còn untracked và không bị đụng; không có file tạm/log/backup; không commit. Báo cáo theo mẫu CLAUDE.md §11 (Created / Modified / Deleted / Tests / Notes).

---

## Ánh xạ spec → Task (self-review)

| Spec | Task |
|---|---|
| §3–4 enum, 4 cột, migration, DBML, seed | 1 |
| §5 đầu vào/đầu ra, 10 mã, mã lỗi + thông điệp, chuẩn hóa, kế thừa, JSON Feedback | 2 |
| §6.1 quyết định báo cáo (gỡ ngay / giữ + hạn), kết quả, thông báo, audit; options + appsettings | 3 |
| §6.2 job nhắc + gỡ quá hạn, NotificationType 57/58, worker | 4 |
| §6.3 `PrepareAsync` lưu severity cho Duyệt công khai (không gỡ/không hạn) | 2 (dùng chung `PrepareAsync`; Duyệt công khai không có nhánh gỡ nên đã đúng) |
| Ưu tiên hàng đợi (test ghim) | 6 |
| `revisionDueAt` trên Creator DTO | 6 |
| §7 Frontend | 7 |
| §8 test (chuẩn hóa/quyết định/job/ưu tiên/mô hình/`SeedDataAlignmentTests`/API guide) | 1–8 |
| Lỗ hổng "vẫn công khai nhưng Creator không sửa được" (phát hiện thêm) | 5 (spec §6.2a) |

## Quyết định / sai lệch giữa spec và code (đã chọn)

1. **Tên theo code thật:** `ModerationReviewFinding` (không phải `ModerationFinding`), `BadRequestException(code, code)`, `PlanVerdictsAsync`/`ApplyVerdictPlan`.
2. **Báo cáo nội dung không có bước kế thừa mục lỗi** (code chỉ gọi `PrepareAsync`), nên "mục mới + mục kế thừa" của spec 6.1 chỉ áp dụng cho Duyệt công khai; `hasSafety` ở báo cáo xét `drafts.Findings`.
3. **Task 5 (bắt đầu sửa khi còn công khai ⇒ gỡ lúc bắt đầu sửa)** là bổ sung ngoài spec, cần xác nhận; xem đầu file.
4. **Options kẹp giá trị** (không ném lỗi cấu hình) về `1..90` và `0..DeadlineDays-1`.
5. **Job gỡ do quá hạn không chạy archive handler** (đúng spec: chỉ đổi các trường gỡ như 6.1 bước 2; tiền lệ `DecideRemovalAsync`). Hệ quả: mục lộ trình/phiên đọc dang dở của bé không bị dọn như nhánh `Inappropriate`/`SafetyConcern` của 6.1; bé không đọc được truyện vì không còn công khai. Nếu muốn dọn giống nhánh cũ → quyết định riêng.
6. **Job bỏ qua mục đã bị yêu cầu sửa mới hơn thay thế** (thêm phòng thủ ngoài spec, có test) để hạn cũ không gỡ nhầm khi có yêu cầu sửa mới hơn của cùng truyện.
7. **Nhóm thông báo** 57/58 xếp vào nhóm `stories` (spec không nói; mặc định sẽ rơi vào `account`).
8. **Bổ sung DTO ngoài danh sách spec §5** để Frontend hiển thị dòng tóm tắt: `ReportedStoryDto.IsPublished`, `ContentReportDetailDto.MinorRevisionDeadlineDays`.
9. **Test ưu tiên hàng đợi** chỉ là test ghim gộp; ba test sẵn có đã phủ phần lớn quy tắc `SafetyConcern → High`.
10. **`revisionDueAt` của `CreatorPublicationStatus`** = hạn của yêu cầu sửa gần nhất nếu đó là ContentReport (null sau khi có quyết định mới hơn, như duyệt lại được chấp thuận); Frontend suy ra "gỡ vì quá hạn" từ `revisionDueAt <= now && !isPublished`.
