# Quản lý huy hiệu (Moderator tạo, Admin duyệt) — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Moderator tạo và sửa được huy hiệu cho trẻ. Huy hiệu chỉ đến tay trẻ sau khi Admin duyệt. Hệ thống trao huy hiệu theo danh mục trong DB, không dùng danh sách viết cứng trong code nữa.

**Architecture:** Thêm bảng `badge_definitions` (entity `BadgeDefinition`) làm danh mục huy hiệu. Bảng `badges` giữ nguyên, vẫn ghi việc bé đã nhận huy hiệu nào, và nối với danh mục qua `badges.BadgeCode = badge_definitions.Code`. Mỗi huy hiệu có `CriteriaType` (một trong 5 loại khớp 4 điểm trao trong `ChildRewardService`) và `Threshold`. Luồng duyệt chép theo mẫu Sự kiện: `Draft → PendingApproval → Active → Retired`. Admin từ chối thì trả về `Draft` kèm lý do.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit + Moq.

**Spec:** Thiết kế đã chốt trong hội thoại ngày 2026-12-11 (không có file spec riêng). Tóm tắt nằm ở mục Global Constraints bên dưới.

## Global Constraints

- **Không đổi tên, không đổi schema** bảng `badges` và entity `Badge` (người dùng chọn cách A).
- Trạng thái: `Draft = 1`, `PendingApproval = 2`, `Active = 3`, `Retired = 4`. Chỉ `Active` mới được trao. Huy hiệu `Retired` không trao nữa, nhưng bé đã nhận thì **không bao giờ bị thu hồi** và vẫn thấy trên màn của mình.
- Loại điều kiện (`BadgeCriteriaType`): `StoriesCompleted = 1` (ngưỡng 1–1000), `StreakDays = 2` (1–365), `QuizPerfectRun = 3` (luôn 1), `WordsCollected = 4` (1–10000), `RoadmapFinished = 5` (luôn 1).
- Moderator chỉ tạo, sửa, xóa và gửi duyệt bản `Draft`. Huy hiệu đã `Active` không sửa được. Muốn đổi thì tạo bản mới, Admin duyệt bản mới rồi ngừng (`retire`) bản cũ.
- Chỉ Admin duyệt (`PendingApproval → Active`), từ chối (`PendingApproval → Draft`, bắt buộc có lý do) và ngừng (`Active → Retired`).
- Quyền mới: `Permissions.Moderation.BadgeManage = "badge.manage"` (role Moderator), `Permissions.Admin.BadgeApprove = "badge.approve"` (role Administrator).
- Thông báo mới: `BadgeApprovalRequested = 51` (gửi mọi Admin đang hoạt động), `BadgeApprovalDecided = 52` (gửi Moderator đã gửi duyệt). `NotificationType.cs` và `NotificationGroups.cs` **đang có thay đổi chưa commit của người dùng** (giá trị `CreatorContentReported = 50`): chỉ thêm vào sau, không ghi đè.
- Mọi bước ghi `IAuditLogWriter` với `entityType = "BadgeDefinition"`.
- 7 huy hiệu hiện có giữ nguyên `Code`, được seed sẵn ở trạng thái `Active`. Nhờ vậy test cũ và dữ liệu bé đã nhận vẫn đúng.
- Message lỗi trả cho client viết bằng tiếng Việt, chép nguyên văn từ plan này.
- Lệnh chạy: `dotnet build StoryPlatform.slnx`, `dotnet test tests/StoryPlatform.UnitTests`.

## Review Focus

1. Trẻ chỉ nhận huy hiệu `Active`. Bản `Draft`, `PendingApproval` hay `Retired` không bao giờ được trao (Task 2).
2. Huy hiệu `Retired` mà bé đã nhận vẫn hiện trên màn của bé. Huy hiệu `Retired` bé chưa nhận và mọi bản nháp thì bị ẩn (Task 2).
3. Thứ tự `NewBadgeCodes` của các test cũ không đổi, ví dụ `[FirstStory, Bookworm, Streak3]` (Task 2).
4. Không duyệt được hai huy hiệu `Active` trùng cả `CriteriaType` lẫn `Threshold` (Task 4).
5. Moderator không gọi được API duyệt, và Admin không gọi được API tạo hay sửa (Task 5).

## File Structure

| File | Trách nhiệm |
|---|---|
| `src/Core/StoryPlatform.Domain/Enums/BadgeEnums.cs` (mới) | `BadgeCriteriaType`, `BadgeDefinitionStatus` |
| `src/Core/StoryPlatform.Domain/Entities/BadgeDefinition.cs` (mới) | Entity danh mục huy hiệu |
| `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/BadgeDefinitionConfiguration.cs` (mới) | Bảng, cột, index |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddBadgeDefinitions.cs` (mới, do `dotnet ef` sinh) | Tạo bảng và seed 7 huy hiệu |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/BadgeCatalog.cs` (sửa) | Chỉ còn hằng mã và `Defaults` (dữ liệu mặc định cho test và tài liệu) |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildRewardService.cs` (sửa) | Trao huy hiệu theo danh mục trong DB |
| `src/Core/StoryPlatform.Application/Features/Badges/DTOs/BadgeDefinitionDtos.cs` (mới) | Request/response |
| `src/Core/StoryPlatform.Application/Features/Badges/Interfaces/IBadgeDefinitionService.cs` (mới) | Interface |
| `src/Core/StoryPlatform.Application/Features/Badges/Services/BadgeDefinitionService.cs` (mới) | Soạn, gửi duyệt, duyệt, ngừng |
| `src/Core/StoryPlatform.Api/Controllers/ModerationBadgesController.cs` (mới) | API cho Moderator |
| `src/Core/StoryPlatform.Api/Controllers/AdminBadgesController.cs` (mới) | API cho Admin |
| `tests/StoryPlatform.UnitTests/Features/Badges/BadgeDefinitionServiceTests.cs` (mới) | Test service |
| `tests/StoryPlatform.UnitTests/Features/Badges/BadgeControllersAuthorizationTests.cs` (mới) | Test phân quyền controller |

---

### Task 1: Bảng danh mục huy hiệu và seed 7 huy hiệu có sẵn

**Việc này làm gì (nói dễ hiểu):**
Tạo chỗ lưu "danh sách các loại huy hiệu" trong cơ sở dữ liệu. Hiện danh sách này nằm cứng trong code. Bảng mới chứa tên, lời khen, cách đạt, ảnh, điều kiện và trạng thái duyệt của từng huy hiệu. 7 huy hiệu đang dùng được chép sẵn vào bảng ở trạng thái "đang hoạt động", nên trẻ không thấy gì thay đổi.

**Cần thêm / còn thiếu:**
- Đã có: bảng `badges` (bé đã nhận huy hiệu nào), entity `Badge`, `BaseEntity` (`Id`, `CreatedAt`, `UpdatedAt`, `IsDeleted`), cách lưu enum dạng chuỗi `varchar(30)`.
- Cần thêm: enum `BadgeCriteriaType` và `BadgeDefinitionStatus`; entity, configuration và `DbSet` của `BadgeDefinition`; migration tạo bảng `badge_definitions` và seed 7 dòng; ghi chú trong `.dbml`; sửa seed `30_badges.sql` (đang dùng 6 mã không tồn tại).
- Còn thiếu / ngoài phạm vi: logic trao huy hiệu (Task 2), API (Task 3–5).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/BadgeEnums.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/BadgeDefinition.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/BadgeDefinitionConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs:88` (thêm `DbSet` ngay dưới `Badges`)
- Create: `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddBadgeDefinitions.cs` (+ `.Designer.cs`); Modify: `ApplicationDbContextModelSnapshot.cs`
- Modify: `Database/ai_storytelling_platform.dbml`, `Database/Seed/30_badges.sql`

**Interfaces:**
- Produces: `BadgeDefinition` (các thuộc tính ở Step 2), `BadgeCriteriaType`, `BadgeDefinitionStatus`, `ApplicationDbContext.BadgeDefinitions`.

- [ ] **Step 1: Tạo enum**

```csharp
// src/Core/StoryPlatform.Domain/Enums/BadgeEnums.cs
namespace StoryPlatform.Domain.Enums;

/// <summary>Điều kiện trao huy hiệu; mỗi loại khớp một điểm trao trong ChildRewardService.</summary>
public enum BadgeCriteriaType
{
    StoriesCompleted = 1,
    StreakDays = 2,
    QuizPerfectRun = 3,
    WordsCollected = 4,
    RoadmapFinished = 5
}

/// <summary>Moderator soạn (Draft) và gửi duyệt; chỉ Admin đưa sang Active hoặc Retired.</summary>
public enum BadgeDefinitionStatus
{
    Draft = 1,
    PendingApproval = 2,
    Active = 3,
    Retired = 4
}
```

- [ ] **Step 2: Tạo entity**

```csharp
// src/Core/StoryPlatform.Domain/Entities/BadgeDefinition.cs
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>Danh mục huy hiệu. Bé nhận huy hiệu được ghi ở bảng badges, nối qua Badge.BadgeCode = Code.</summary>
public class BadgeDefinition : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public BadgeCriteriaType CriteriaType { get; set; }
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
    public BadgeDefinitionStatus Status { get; set; } = BadgeDefinitionStatus.Draft;

    /// <summary>Null với 7 huy hiệu seed sẵn.</summary>
    public int? CreatedByUserId { get; set; }
    public int? UpdatedByUserId { get; set; }
    public int? SubmittedByUserId { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime? RetiredAt { get; set; }
}
```

- [ ] **Step 3: Configuration và DbSet**

```csharp
// src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/BadgeDefinitionConfiguration.cs
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class BadgeDefinitionConfiguration : IEntityTypeConfiguration<BadgeDefinition>
{
    public void Configure(EntityTypeBuilder<BadgeDefinition> builder)
    {
        builder.ToTable("badge_definitions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(300);
        builder.Property(x => x.HowToEarn).IsRequired().HasMaxLength(300);
        builder.Property(x => x.IconUrl).HasMaxLength(500);
        builder.Property(x => x.RejectionReason).HasMaxLength(500);
        builder.Property(x => x.CriteriaType).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);

        // Bản nháp đã xóa mềm chưa từng được trao nên cho dùng lại mã.
        builder.HasIndex(x => x.Code).IsUnique().HasFilter("\"IsDeleted\" = false");
        builder.HasIndex(x => new { x.Status, x.CriteriaType });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

Trong `ApplicationDbContext.cs`, ngay dưới dòng `public DbSet<Badge> Badges => Set<Badge>();` thêm:

```csharp
    public DbSet<BadgeDefinition> BadgeDefinitions => Set<BadgeDefinition>();
```

Kiểm tra `OnModelCreating` có `ApplyConfigurationsFromAssembly` hay không. Nếu các configuration được gọi từng cái một thì thêm `new BadgeDefinitionConfiguration().Configure(...)` theo cùng cách.

- [ ] **Step 4: Sinh migration**

Run: `dotnet ef migrations add AddBadgeDefinitions --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`
Expected: tạo `<ts>_AddBadgeDefinitions.cs`, chỉ có `CreateTable("badge_definitions")` và 2 index. Nếu migration có thay đổi khác thì dừng lại báo người dùng, vì đó là thay đổi model chưa migrate của người khác.

- [ ] **Step 5: Thêm seed vào cuối `Up` của migration**

Viết SQL cứng, không gọi `BadgeCatalog`, để lịch sử migration không đổi khi code đổi:

```csharp
        migrationBuilder.Sql("""
            INSERT INTO badge_definitions ("Code", "Name", "Description", "HowToEarn", "CriteriaType", "Threshold", "DisplayOrder", "Status", "CreatedAt", "IsDeleted")
            SELECT v.code, v.name, v.description, v.how, v.criteria, v.threshold, v.display_order, 'Active', NOW(), false
            FROM (VALUES
                ('FIRST_STORY_COMPLETED', 'Truyện đầu tiên', 'Bé đã đọc xong truyện đầu tiên!', 'Đọc xong 1 truyện nhé!', 'StoriesCompleted', 1, 1),
                ('BOOKWORM', 'Mọt sách', 'Bé đã đọc xong 5 truyện khác nhau!', 'Đọc xong 5 truyện khác nhau nhé!', 'StoriesCompleted', 5, 2),
                ('STREAK_3_DAYS', 'Đọc 3 ngày liền', 'Bé đã đọc truyện 3 ngày liên tiếp!', 'Đọc truyện 3 ngày liên tiếp nhé!', 'StreakDays', 3, 3),
                ('STREAK_7_DAYS', 'Đọc 7 ngày liền', 'Bé đã đọc truyện 7 ngày liên tiếp!', 'Đọc truyện 7 ngày liên tiếp nhé!', 'StreakDays', 7, 4),
                ('QUIZ_CHAMPION', 'Nhà vô địch câu hỏi', 'Bé trả lời khớp hết các câu hỏi của một truyện!', 'Trả lời đúng hết câu hỏi của một truyện nhé!', 'QuizPerfectRun', 1, 5),
                ('WORD_COLLECTOR_50', 'Nhà sưu tầm từ', 'Bé đã lưu 50 từ vào Sổ tay!', 'Lưu 50 từ vào Sổ tay nhé!', 'WordsCollected', 50, 6),
                ('ROADMAP_FINISHER', 'Về đích lộ trình', 'Bé đã đọc hết các truyện bố mẹ chọn!', 'Đọc hết các truyện bố mẹ chọn nhé!', 'RoadmapFinished', 1, 7)
            ) AS v(code, name, description, how, criteria, threshold, display_order)
            WHERE NOT EXISTS (SELECT 1 FROM badge_definitions d WHERE d."Code" = v.code AND d."IsDeleted" = false);
            """);
```

`Down` chỉ cần `DropTable("badge_definitions")` như EF đã sinh.

- [ ] **Step 6: Sửa seed `Database/Seed/30_badges.sql`**

Thay 6 mã không tồn tại bằng mã thật, giữ nguyên `Id` và `ChildProfileId`: dòng 2 `'BOOKWORM'`, dòng 3 `'WORD_COLLECTOR_50'`, dòng 4 giữ `'QUIZ_CHAMPION'`, dòng 5 giữ `'STREAK_7_DAYS'`, dòng 6 giữ `'BOOKWORM'`, dòng 7 `'STREAK_3_DAYS'`, dòng 8 `'ROADMAP_FINISHER'`, dòng 9 `'FIRST_STORY_COMPLETED'`, dòng 10 `'QUIZ_CHAMPION'`. Mỗi `ChildProfileId` khác nhau nên không đụng index unique `(ChildProfileId, BadgeCode)`.

- [ ] **Step 7: Cập nhật `.dbml`**

Thêm `Note: 'Huy hiệu bé đã nhận; định nghĩa nằm ở badge_definitions (nối qua BadgeCode = Code)'` vào `Table badges`. Thêm `Table badge_definitions` với đủ cột ở Step 2, ghi `CriteriaType` và `Status` là `varchar(30)`, cùng 2 index (`Code` unique với filter `IsDeleted = false`, và `(Status, CriteriaType)`). Thêm `Ref: badges.BadgeCode > badge_definitions.Code` dạng ghi chú logic (không có FK thật).

- [ ] **Step 8: Build**

Run: `dotnet build StoryPlatform.slnx`
Expected: Build succeeded.

---

### Task 2: Trao huy hiệu theo danh mục trong DB

**Việc này làm gì (nói dễ hiểu):**
Khi bé đọc xong truyện, trả lời hết câu hỏi, lưu từ mới hay hoàn thành lộ trình, hệ thống tra bảng danh mục để biết huy hiệu nào đang hoạt động và bé đã đủ điều kiện chưa. Huy hiệu mới được Admin duyệt sẽ tự có hiệu lực mà không phải sửa code. Màn "Huy hiệu của bé" chỉ hiện huy hiệu đang hoạt động, cộng thêm những huy hiệu đã ngừng mà bé từng nhận, và có thêm ảnh cùng dòng "cách đạt".

**Cần thêm / còn thiếu:**
- Đã có: 4 điểm trao trong `ChildRewardService` (`OnStoryCompletedAsync`, `OnQuizAnsweredAsync`, `OnWordCollectedAsync`, `OnRoadmapFinishedAsync`), `AwardBadgesAsync` (không trao trùng), telemetry `BadgeUnlocked`, `GetSummaryAsync`, `ReadingHarness`.
- Cần thêm: hàm `AwardEligibleAsync` đọc `BadgeDefinition` đang `Active` theo `CriteriaType` và so với `Threshold`; `GetSummaryAsync` đọc danh mục; thêm `HowToEarn` và `IconUrl` vào `ChildBadgeDto` (chỉ thêm trường, không phá client cũ); `BadgeCatalog.Defaults` để harness seed danh mục.
- Còn thiếu / ngoài phạm vi: không trao bù cho trẻ đã đủ điều kiện từ trước khi huy hiệu được duyệt; bé sẽ nhận ở lần hoạt động tiếp theo của đúng loại điều kiện đó. Không lọc theo độ tuổi.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/BadgeCatalog.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/RewardPolicy.cs:11-14` (xóa 4 hằng ngưỡng)
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildRewardService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ReadingSessions/DTOs/ChildRewardDtos.cs:51-58`
- Modify: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ReadingHarness.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildRewardServiceTests.cs`

**Interfaces:**
- Consumes: `BadgeDefinition`, `BadgeCriteriaType`, `BadgeDefinitionStatus` (Task 1).
- Produces: `BadgeCatalog.Defaults : IReadOnlyList<BadgeDefault>`; `ChildBadgeDto.HowToEarn : string`, `ChildBadgeDto.IconUrl : string?`. Chữ ký public của `IChildRewardService` không đổi.

- [ ] **Step 1: Đổi `BadgeCatalog`**

```csharp
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ReadingSessions;

/// <summary>Dữ liệu mặc định của 7 huy hiệu, khớp seed trong migration AddBadgeDefinitions.</summary>
public sealed record BadgeDefault(
    string Code, string Name, string Description, string HowToEarn,
    BadgeCriteriaType CriteriaType, int Threshold, int DisplayOrder);

/// <summary>Mã của các huy hiệu có sẵn. Danh mục thật nằm ở bảng badge_definitions do Moderator quản lý.</summary>
public static class BadgeCatalog
{
    public const string FirstStory = "FIRST_STORY_COMPLETED";
    public const string Bookworm = "BOOKWORM";
    public const string Streak3 = "STREAK_3_DAYS";
    public const string Streak7 = "STREAK_7_DAYS";
    public const string QuizChampion = "QUIZ_CHAMPION";
    public const string WordCollector50 = "WORD_COLLECTOR_50";
    public const string RoadmapFinisher = "ROADMAP_FINISHER";

    public static readonly IReadOnlyList<BadgeDefault> Defaults = new List<BadgeDefault>
    {
        new(FirstStory, "Truyện đầu tiên", "Bé đã đọc xong truyện đầu tiên!", "Đọc xong 1 truyện nhé!", BadgeCriteriaType.StoriesCompleted, 1, 1),
        new(Bookworm, "Mọt sách", "Bé đã đọc xong 5 truyện khác nhau!", "Đọc xong 5 truyện khác nhau nhé!", BadgeCriteriaType.StoriesCompleted, 5, 2),
        new(Streak3, "Đọc 3 ngày liền", "Bé đã đọc truyện 3 ngày liên tiếp!", "Đọc truyện 3 ngày liên tiếp nhé!", BadgeCriteriaType.StreakDays, 3, 3),
        new(Streak7, "Đọc 7 ngày liền", "Bé đã đọc truyện 7 ngày liên tiếp!", "Đọc truyện 7 ngày liên tiếp nhé!", BadgeCriteriaType.StreakDays, 7, 4),
        new(QuizChampion, "Nhà vô địch câu hỏi", "Bé trả lời khớp hết các câu hỏi của một truyện!", "Trả lời đúng hết câu hỏi của một truyện nhé!", BadgeCriteriaType.QuizPerfectRun, 1, 5),
        new(WordCollector50, "Nhà sưu tầm từ", "Bé đã lưu 50 từ vào Sổ tay!", "Lưu 50 từ vào Sổ tay nhé!", BadgeCriteriaType.WordsCollected, 50, 6),
        new(RoadmapFinisher, "Về đích lộ trình", "Bé đã đọc hết các truyện bố mẹ chọn!", "Đọc hết các truyện bố mẹ chọn nhé!", BadgeCriteriaType.RoadmapFinished, 1, 7)
    };
}
```

Xóa `BadgeInfo` và `BadgeCatalog.All`. Trong `RewardPolicy.cs` xóa `WordCollectorCount`, `BookwormStoryCount`, `ShortStreakDays`, `LongStreakDays`. Trước khi xóa, chạy `grep -rn "WordCollectorCount\|BookwormStoryCount\|ShortStreakDays\|LongStreakDays\|BadgeCatalog.All\|BadgeInfo" src tests`: chỉ được còn chỗ dùng trong `ChildRewardService.cs`.

- [ ] **Step 2: Seed danh mục trong `ReadingHarness`**

Thêm field `public readonly List<BadgeDefinition> BadgeDefinitions = new();`. Trong constructor, gọi `Back(BadgeDefinitions);` cạnh `Back(Badges);`. Sau các lệnh `Back(...)`, thêm:

```csharp
        foreach (var (item, index) in BadgeCatalog.Defaults.Select((d, i) => (d, i)))
        {
            BadgeDefinitions.Add(new BadgeDefinition
            {
                Id = index + 1, Code = item.Code, Name = item.Name, Description = item.Description,
                HowToEarn = item.HowToEarn, CriteriaType = item.CriteriaType, Threshold = item.Threshold,
                DisplayOrder = item.DisplayOrder, Status = BadgeDefinitionStatus.Active
            });
        }
```

Thêm `using StoryPlatform.Application.Features.ReadingSessions;` nếu chưa có.

- [ ] **Step 3: Viết test mới (fail)**

Thêm vào `ChildRewardServiceTests.cs`:

```csharp
    // ---- Danh mục huy hiệu do Moderator quản lý ----

    private BadgeDefinition Define(string code, BadgeCriteriaType type, int threshold,
        BadgeDefinitionStatus status = BadgeDefinitionStatus.Active, int displayOrder = 100)
    {
        var row = new BadgeDefinition
        {
            Id = _h.BadgeDefinitions.Max(d => d.Id) + 1, Code = code, Name = code, Description = "d",
            HowToEarn = "h", IconUrl = $"https://cdn.test/{code}.png", CriteriaType = type,
            Threshold = threshold, DisplayOrder = displayOrder, Status = status
        };
        _h.BadgeDefinitions.Add(row);
        return row;
    }

    [Fact]
    public async Task ApprovedBadge_IsAwardedWhenThresholdReached()
    {
        Define("TWO_STORIES", BadgeCriteriaType.StoriesCompleted, 2);

        var first = await _sut.OnStoryCompletedAsync(Completed(storyId: 1), isRetake: false);
        var second = await _sut.OnStoryCompletedAsync(Completed(storyId: 2), isRetake: false);

        Assert.DoesNotContain("TWO_STORIES", first.NewBadgeCodes);
        Assert.Contains("TWO_STORIES", second.NewBadgeCodes);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task NonActiveBadge_IsNeverAwarded(BadgeDefinitionStatus status)
    {
        Define("ONE_STORY_X", BadgeCriteriaType.StoriesCompleted, 1, status);

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.DoesNotContain("ONE_STORY_X", outcome.NewBadgeCodes);
        Assert.DoesNotContain(_h.Badges, b => b.BadgeCode == "ONE_STORY_X");
    }

    [Fact]
    public async Task RetiredDefaultBadge_StopsBeingAwarded()
    {
        _h.BadgeDefinitions.Single(d => d.Code == BadgeCatalog.FirstStory).Status = BadgeDefinitionStatus.Retired;

        var outcome = await _sut.OnStoryCompletedAsync(Completed(), isRetake: false);

        Assert.Empty(outcome.NewBadgeCodes);
    }

    [Fact]
    public async Task Summary_ShowsActiveAndEarnedRetired_HidesDraftAndUnearnedRetired_InDisplayOrder()
    {
        Define("DRAFT_X", BadgeCriteriaType.StreakDays, 2, BadgeDefinitionStatus.Draft, displayOrder: 0);
        Define("RETIRED_EARNED", BadgeCriteriaType.StreakDays, 30, BadgeDefinitionStatus.Retired, displayOrder: 0);
        Define("RETIRED_UNEARNED", BadgeCriteriaType.StreakDays, 31, BadgeDefinitionStatus.Retired, displayOrder: 0);
        _h.Badges.Add(new Badge { Id = 99, ChildProfileId = ReadingHarness.Child, BadgeCode = "RETIRED_EARNED", EarnedAt = DateTime.UtcNow });

        var summary = await _sut.GetSummaryAsync(ReadingHarness.Child);

        var codes = summary.Badges.Select(b => b.Code).ToList();
        Assert.Equal("RETIRED_EARNED", codes[0]);
        Assert.Equal(8, codes.Count);
        Assert.DoesNotContain("DRAFT_X", codes);
        Assert.DoesNotContain("RETIRED_UNEARNED", codes);
        var retired = summary.Badges[0];
        Assert.True(retired.Earned);
        Assert.Equal("h", retired.HowToEarn);
        Assert.Equal("https://cdn.test/RETIRED_EARNED.png", retired.IconUrl);
    }
```

Thêm `using StoryPlatform.Domain.Enums;` nếu thiếu (file đã có).

- [ ] **Step 4: Chạy test, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRewardServiceTests"`
Expected: 4 test mới FAIL (badge không được trao hoặc `HowToEarn` không tồn tại → lỗi biên dịch). Nếu lỗi biên dịch thì làm Step 6 (DTO) trước rồi chạy lại để thấy fail đúng lý do.

- [ ] **Step 5: Sửa `ChildRewardService`**

Thay khối chọn huy hiệu ở 4 hàm public:

```csharp
// OnStoryCompletedAsync — thay đoạn từ `var wanted = ...` đến `var newBadges = await AwardBadgesAsync(childId, wanted, ct);`
        var newBadges = await AwardEligibleAsync(childId, new Dictionary<BadgeCriteriaType, int>
        {
            [BadgeCriteriaType.StoriesCompleted] = completedStories,
            [BadgeCriteriaType.StreakDays] = achievement.StreakDays
        }, ct);

// OnQuizAnsweredAsync
        var newBadges = perfectRunJustCompleted
            ? await AwardEligibleAsync(childId, new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.QuizPerfectRun] = 1 }, ct)
            : new List<string>();

// OnWordCollectedAsync
        var newBadges = await AwardEligibleAsync(childId,
            new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.WordsCollected] = wordsInNotebook }, ct);

// OnRoadmapFinishedAsync
        var newBadges = await AwardEligibleAsync(session.ChildProfileId,
            new Dictionary<BadgeCriteriaType, int> { [BadgeCriteriaType.RoadmapFinished] = 1 }, ct);
```

Thêm hàm private ngay trên `AwardBadgesAsync`:

```csharp
    /// <summary>Trao các huy hiệu đang Active có loại điều kiện trong progress và đã đủ ngưỡng.</summary>
    private async Task<List<string>> AwardEligibleAsync(
        int childId, IReadOnlyDictionary<BadgeCriteriaType, int> progress, CancellationToken ct)
    {
        var types = progress.Keys.ToList();
        var eligible = (await _unitOfWork.Repository<BadgeDefinition>().FindAsync(
                d => d.Status == BadgeDefinitionStatus.Active && !d.IsDeleted && types.Contains(d.CriteriaType),
                cancellationToken: ct))
            .Where(d => progress[d.CriteriaType] >= d.Threshold)
            // Giữ đúng thứ tự cũ: FirstStory, Bookworm, Streak3, Streak7.
            .OrderBy(d => d.CriteriaType).ThenBy(d => d.Threshold).ThenBy(d => d.Id)
            .Select(d => d.Code)
            .ToList();
        return eligible.Count == 0 ? new List<string>() : await AwardBadgesAsync(childId, eligible, ct);
    }
```

Thay phần `Badges = BadgeCatalog.All.Select(...)` trong `GetSummaryAsync`:

```csharp
        var definitions = (await _unitOfWork.Repository<BadgeDefinition>().FindAsync(
                d => !d.IsDeleted
                     && (d.Status == BadgeDefinitionStatus.Active || d.Status == BadgeDefinitionStatus.Retired),
                cancellationToken: ct))
            .Where(d => d.Status == BadgeDefinitionStatus.Active || earned.ContainsKey(d.Code))
            .OrderBy(d => d.DisplayOrder).ThenBy(d => d.Id)
            .ToList();
```

và trong object trả về:

```csharp
            Badges = definitions.Select(d => new ChildBadgeDto
            {
                Code = d.Code,
                Name = d.Name,
                Description = d.Description,
                HowToEarn = d.HowToEarn,
                IconUrl = d.IconUrl,
                Earned = earned.ContainsKey(d.Code),
                EarnedAt = earned.TryGetValue(d.Code, out var at) ? at : null
            }).ToList()
```

- [ ] **Step 6: Thêm trường vào `ChildBadgeDto`**

```csharp
public class ChildBadgeDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    /// <summary>Gợi ý cho bé cách đạt huy hiệu chưa có.</summary>
    public string HowToEarn { get; set; } = string.Empty;
    /// <summary>Null thì app dùng ảnh mặc định.</summary>
    public string? IconUrl { get; set; }
    public bool Earned { get; set; }
    public DateTime? EarnedAt { get; set; }
}
```

- [ ] **Step 7: Chạy test cho pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ReadingSessions|FullyQualifiedName~ChildRoadmaps"`
Expected: PASS hết, kể cả test cũ (thứ tự `NewBadgeCodes` không đổi). Test cũ nào fail thì sửa code, không sửa kỳ vọng của test.

---

### Task 3: Moderator soạn huy hiệu và gửi duyệt

**Việc này làm gì (nói dễ hiểu):**
Moderator tạo một huy hiệu mới ở dạng nháp: đặt mã, tên, lời khen, cách đạt, ảnh, chọn loại điều kiện và ngưỡng. Họ sửa hoặc xóa bản nháp thoải mái. Khi xong thì bấm "gửi duyệt": bản nháp bị khóa và mọi Admin nhận được thông báo. Moderator cũng xem được danh sách huy hiệu cùng số bé đã nhận mỗi cái.

**Cần thêm / còn thiếu:**
- Đã có: `IUnitOfWork`, `IAuditLogWriter`, `INotificationService.CreateAsync`, `PagedResult<T>`, các exception `BadRequestException`, `ConflictException`, `NotFoundException`, mẫu thông báo cho nhóm người dùng ở `RoadmapTemplateService.Submission.cs`.
- Cần thêm: DTO; `IBadgeDefinitionService`; `BadgeDefinitionService` với `ListAsync`, `GetAsync`, `CreateAsync`, `UpdateAsync`, `DeleteAsync`, `SubmitAsync`, `CriteriaTypes`; `NotificationType.BadgeApprovalRequested = 51`; đăng ký DI.
- Còn thiếu / ngoài phạm vi: Admin duyệt, từ chối, ngừng (Task 4); API (Task 5); API upload ảnh (Moderator dán URL ảnh đã có; nếu cần endpoint upload thì làm task riêng).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/Badges/DTOs/BadgeDefinitionDtos.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Badges/Interfaces/IBadgeDefinitionService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/Badges/Services/BadgeDefinitionService.cs`
- Modify: `src/Core/StoryPlatform.Domain/Enums/NotificationType.cs` (thêm sau `CreatorContentReported = 50`)
- Modify: `src/Core/StoryPlatform.Application/Features/Notifications/NotificationGroups.cs` (thêm vào nhánh `=> Moderation`)
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (cạnh dòng 124)
- Test: `tests/StoryPlatform.UnitTests/Features/Badges/BadgeDefinitionServiceTests.cs`

**Interfaces:**
- Consumes: `BadgeDefinition` và các enum (Task 1).
- Produces:
  - `IBadgeDefinitionService` với các chữ ký ở Step 3. Task 4 thêm `DecideAsync` và `RetireAsync` vào cùng interface.
  - `BadgeDefinitionWriteRequest`, `BadgeDefinitionDto`, `BadgeCriteriaTypeDto`, `BadgeDecisionRequest`, `BadgeRetireRequest`.
  - `NotificationType.BadgeApprovalRequested`, `NotificationType.BadgeApprovalDecided`.

- [ ] **Step 1: DTO**

```csharp
// src/Core/StoryPlatform.Application/Features/Badges/DTOs/BadgeDefinitionDtos.cs
namespace StoryPlatform.Application.Features.Badges.DTOs;

public sealed class BadgeDefinitionWriteRequest
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    /// <summary>Tên enum BadgeCriteriaType, ví dụ "StoriesCompleted".</summary>
    public string CriteriaType { get; set; } = string.Empty;
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
}

public sealed record BadgeDecisionRequest(bool Approved, string? Reason);
public sealed record BadgeRetireRequest(string? Reason);

public sealed record BadgeCriteriaTypeDto(string Code, string Name, int MinThreshold, int MaxThreshold);

public sealed class BadgeDefinitionDto
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string HowToEarn { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    public string CriteriaType { get; set; } = string.Empty;
    public int Threshold { get; set; }
    public int DisplayOrder { get; set; }
    public string Status { get; set; } = string.Empty;
    /// <summary>Số bé đã nhận huy hiệu này.</summary>
    public int EarnedCount { get; set; }
    public int? CreatedByUserId { get; set; }
    public int? SubmittedByUserId { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public int? ReviewedByUserId { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
    public DateTime? RetiredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
```

Kiểm tra kiểu `BaseEntity.UpdatedAt` (`DateTime?` theo dbml) và chỉnh cho khớp nếu khác.

- [ ] **Step 2: Thông báo**

Trong `NotificationType.cs`, sau `CreatorContentReported = 50` (thêm dấu phẩy sau 50):

```csharp
    /// <summary>Moderator vừa gửi một huy hiệu mới chờ Admin duyệt.</summary>
    BadgeApprovalRequested = 51,
    /// <summary>Admin đã duyệt hoặc từ chối huy hiệu Moderator gửi.</summary>
    BadgeApprovalDecided = 52
```

Trong `NotificationGroups.cs`, thêm `or NotificationType.BadgeApprovalRequested` và `or NotificationType.BadgeApprovalDecided` vào nhánh `=> Moderation`. Không đụng các dòng người dùng đang sửa.

- [ ] **Step 3: Interface**

```csharp
// src/Core/StoryPlatform.Application/Features/Badges/Interfaces/IBadgeDefinitionService.cs
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.Badges.DTOs;

namespace StoryPlatform.Application.Features.Badges.Interfaces;

public interface IBadgeDefinitionService
{
    IReadOnlyList<BadgeCriteriaTypeDto> CriteriaTypes();
    Task<PagedResult<BadgeDefinitionDto>> ListAsync(string? status, string? criteriaType, int pageIndex, int pageSize, CancellationToken ct = default);
    Task<BadgeDefinitionDto> GetAsync(int id, CancellationToken ct = default);
    Task<BadgeDefinitionDto> CreateAsync(int moderatorId, BadgeDefinitionWriteRequest request, CancellationToken ct = default);
    Task<BadgeDefinitionDto> UpdateAsync(int moderatorId, int id, BadgeDefinitionWriteRequest request, CancellationToken ct = default);
    Task DeleteAsync(int moderatorId, int id, CancellationToken ct = default);
    Task<BadgeDefinitionDto> SubmitAsync(int moderatorId, int id, CancellationToken ct = default);
}
```

- [ ] **Step 4: Viết test (fail)**

```csharp
// tests/StoryPlatform.UnitTests/Features/Badges/BadgeDefinitionServiceTests.cs
using System.Linq.Expressions;
using Moq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Services;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Badges;

public class BadgeDefinitionServiceTests
{
    private const int ModeratorId = 7;
    private const int AdminId = 1;

    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly Mock<INotificationService> _notifications = new();
    private readonly List<BadgeDefinition> _definitions = new();
    private readonly List<Badge> _badges = new();
    private readonly List<UserAccount> _users = new();
    private readonly BadgeDefinitionService _sut;

    public BadgeDefinitionServiceTests()
    {
        Wire(_definitions); Wire(_badges); Wire(_users);
        _users.Add(new UserAccount { Id = AdminId, Role = UserRole.Administrator, Status = AccountStatus.Active });
        _users.Add(new UserAccount { Id = 2, Role = UserRole.Administrator, Status = AccountStatus.Locked });
        _users.Add(new UserAccount { Id = ModeratorId, Role = UserRole.Moderator, Status = AccountStatus.Active });
        _sut = new BadgeDefinitionService(_uow.Object, _audit.Object, _notifications.Object);
    }

    private void Wire<T>(List<T> rows) where T : BaseEntity
    {
        var repo = new Mock<IGenericRepository<T>>();
        repo.Setup(r => r.FindAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, string? _, CancellationToken _) => (IReadOnlyList<T>)rows.Where(p.Compile()).ToList());
        repo.Setup(r => r.FirstOrDefaultAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, string? _, CancellationToken _) => rows.FirstOrDefault(p.Compile()));
        repo.Setup(r => r.ExistsAsync(It.IsAny<Expression<Func<T, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<T, bool>> p, CancellationToken _) => rows.Any(p.Compile()));
        repo.Setup(r => r.AddAsync(It.IsAny<T>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((T e, CancellationToken _) => { e.Id = rows.Count == 0 ? 1 : rows.Max(x => x.Id) + 1; rows.Add(e); return e; });
        _uow.Setup(u => u.Repository<T>()).Returns(repo.Object);
    }

    private static BadgeDefinitionWriteRequest Request(string code = "READ_TEN", string criteria = "StoriesCompleted", int threshold = 10) => new()
    {
        Code = code, Name = "Đọc 10 truyện", Description = "Bé đã đọc 10 truyện!", HowToEarn = "Đọc xong 10 truyện nhé!",
        IconUrl = "https://cdn.test/read-ten.png", CriteriaType = criteria, Threshold = threshold, DisplayOrder = 8
    };

    private BadgeDefinition Seed(BadgeDefinitionStatus status, string code = "READ_TEN",
        BadgeCriteriaType type = BadgeCriteriaType.StoriesCompleted, int threshold = 10)
    {
        var row = new BadgeDefinition { Id = _definitions.Count + 1, Code = code, Name = "n", Description = "d",
            HowToEarn = "h", CriteriaType = type, Threshold = threshold, Status = status, SubmittedByUserId = ModeratorId };
        _definitions.Add(row);
        return row;
    }

    [Fact]
    public async Task Create_ValidRequest_SavesDraftNormalizesCodeAndAudits()
    {
        var dto = await _sut.CreateAsync(ModeratorId, Request(code: " read_ten "));

        Assert.Equal("READ_TEN", dto.Code);
        Assert.Equal("Draft", dto.Status);
        Assert.Equal(ModeratorId, _definitions.Single().CreatedByUserId);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(a => a.LogAsync(ModeratorId, "BadgeCreated", "BadgeDefinition", dto.Id, null, It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_DuplicateCode_Conflict()
    {
        Seed(BadgeDefinitionStatus.Active);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.CreateAsync(ModeratorId, Request()));
        Assert.Equal("Mã huy hiệu đã tồn tại.", ex.Message);
    }

    [Theory]
    [InlineData("AB", "Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).")]
    [InlineData("READ-TEN", "Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).")]
    public async Task Create_BadCode_BadRequest(string code, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(ModeratorId, Request(code: code)));
        Assert.Equal(message, ex.Message);
    }

    [Theory]
    [InlineData("Unknown", 1, "Loại điều kiện không hợp lệ.")]
    [InlineData("StoriesCompleted", 0, "Ngưỡng phải từ 1 đến 1000.")]
    [InlineData("StoriesCompleted", 1001, "Ngưỡng phải từ 1 đến 1000.")]
    [InlineData("StreakDays", 366, "Ngưỡng phải từ 1 đến 365.")]
    [InlineData("WordsCollected", 10001, "Ngưỡng phải từ 1 đến 10000.")]
    [InlineData("QuizPerfectRun", 2, "Loại điều kiện này chỉ nhận ngưỡng 1.")]
    [InlineData("RoadmapFinished", 3, "Loại điều kiện này chỉ nhận ngưỡng 1.")]
    public async Task Create_BadCriteria_BadRequest(string criteria, int threshold, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() =>
            _sut.CreateAsync(ModeratorId, Request(criteria: criteria, threshold: threshold)));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Create_BlankNameOrNonHttpIcon_BadRequest()
    {
        var blank = Request(); blank.Name = " ";
        Assert.Equal("Tên huy hiệu là bắt buộc và tối đa 100 ký tự.",
            (await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(ModeratorId, blank))).Message);

        var icon = Request(); icon.IconUrl = "ftp://x/y.png";
        Assert.Equal("Ảnh huy hiệu phải là đường dẫn http(s) tối đa 500 ký tự.",
            (await Assert.ThrowsAsync<BadRequestException>(() => _sut.CreateAsync(ModeratorId, icon))).Message);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Active)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task UpdateDeleteSubmit_NonDraft_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        Assert.Equal("Chỉ sửa được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.UpdateAsync(ModeratorId, row.Id, Request()))).Message);
        Assert.Equal("Chỉ xóa được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.DeleteAsync(ModeratorId, row.Id))).Message);
        Assert.Equal("Chỉ gửi duyệt được huy hiệu ở trạng thái nháp.",
            (await Assert.ThrowsAsync<ConflictException>(() => _sut.SubmitAsync(ModeratorId, row.Id))).Message);
    }

    [Fact]
    public async Task Update_Draft_ChangesFields_AndAllowsKeepingOwnCode()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        var dto = await _sut.UpdateAsync(ModeratorId, row.Id, Request(threshold: 12));
        Assert.Equal(12, dto.Threshold);
        Assert.Equal(ModeratorId, row.UpdatedByUserId);
    }

    [Fact]
    public async Task Delete_Draft_SoftDeletes()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        await _sut.DeleteAsync(ModeratorId, row.Id);
        Assert.True(row.IsDeleted);
    }

    [Fact]
    public async Task Submit_Draft_LocksAndNotifiesActiveAdminsOnly()
    {
        var row = Seed(BadgeDefinitionStatus.Draft);
        row.RejectionReason = "lý do cũ";

        var dto = await _sut.SubmitAsync(ModeratorId, row.Id);

        Assert.Equal("PendingApproval", dto.Status);
        Assert.Equal(ModeratorId, row.SubmittedByUserId);
        Assert.NotNull(row.SubmittedAt);
        Assert.Null(row.RejectionReason);
        _notifications.Verify(n => n.CreateAsync(AdminId, NotificationType.BadgeApprovalRequested, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateAsync(2, It.IsAny<NotificationType>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task List_FiltersByStatus_AndCountsEarned()
    {
        Seed(BadgeDefinitionStatus.Active, code: "AAA");
        Seed(BadgeDefinitionStatus.Draft, code: "BBB");
        _badges.Add(new Badge { Id = 1, ChildProfileId = 1, BadgeCode = "AAA" });
        _badges.Add(new Badge { Id = 2, ChildProfileId = 2, BadgeCode = "AAA" });

        var page = await _sut.ListAsync("Active", null, 1, 20);

        var item = Assert.Single(page.Items);
        Assert.Equal(2, item.EarnedCount);
        Assert.Equal(1, page.TotalCount);
    }

    [Theory]
    [InlineData("Bogus", null, 1, 20, "Trạng thái không hợp lệ.")]
    [InlineData(null, "Bogus", 1, 20, "Loại điều kiện không hợp lệ.")]
    [InlineData(null, null, 0, 20, "Tham số phân trang không hợp lệ.")]
    [InlineData(null, null, 1, 101, "Tham số phân trang không hợp lệ.")]
    public async Task List_BadQuery_BadRequest(string? status, string? criteria, int pageIndex, int pageSize, string message)
    {
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(status, criteria, pageIndex, pageSize));
        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public async Task Get_Missing_NotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(404));
    }
}
```

Kiểm tra tên enum thật của trạng thái tài khoản (`AccountStatus.Active` / `Locked`) và tên trường `UserAccount.Role` / `Status` trong `src/Core/StoryPlatform.Domain`, rồi chỉnh test cho khớp nếu khác. Mẫu `RoadmapTemplateService.Submission.cs:48-51` dùng `user.Role == UserRole.Moderator`, `user.Status == AccountStatus.Active`, `user.LockedUntil`.

- [ ] **Step 5: Chạy test, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeDefinitionServiceTests"`
Expected: lỗi biên dịch "BadgeDefinitionService not found".

- [ ] **Step 6: Viết service (phần Moderator)**

```csharp
// src/Core/StoryPlatform.Application/Features/Badges/Services/BadgeDefinitionService.cs
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;
using StoryPlatform.Application.Features.Notifications.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.Badges.Services;

/// <summary>Moderator soạn và gửi duyệt huy hiệu; Admin duyệt, từ chối, ngừng. Bé chỉ nhận huy hiệu Active.</summary>
public sealed class BadgeDefinitionService(
    IUnitOfWork uow, IAuditLogWriter audit, INotificationService? notifications = null) : IBadgeDefinitionService
{
    private const string Entity = nameof(BadgeDefinition);
    private static readonly Regex CodePattern = new("^[A-Z0-9_]{3,100}$", RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<BadgeCriteriaType, (string Name, int Max)> Criteria =
        new Dictionary<BadgeCriteriaType, (string, int)>
        {
            [BadgeCriteriaType.StoriesCompleted] = ("Số truyện khác nhau đã đọc xong", 1000),
            [BadgeCriteriaType.StreakDays] = ("Số ngày đọc liên tiếp", 365),
            [BadgeCriteriaType.QuizPerfectRun] = ("Trả lời đúng hết câu hỏi của một truyện", 1),
            [BadgeCriteriaType.WordsCollected] = ("Số từ trong Sổ tay", 10000),
            [BadgeCriteriaType.RoadmapFinished] = ("Hoàn thành lộ trình bố mẹ chọn", 1)
        };

    public IReadOnlyList<BadgeCriteriaTypeDto> CriteriaTypes() =>
        Criteria.Select(c => new BadgeCriteriaTypeDto(c.Key.ToString(), c.Value.Name, 1, c.Value.Max)).ToList();

    public async Task<PagedResult<BadgeDefinitionDto>> ListAsync(
        string? status, string? criteriaType, int pageIndex, int pageSize, CancellationToken ct = default)
    {
        if (pageIndex < 1 || pageSize is < 1 or > 100) throw new BadRequestException("Tham số phân trang không hợp lệ.");
        BadgeDefinitionStatus? statusFilter = status is null ? null
            : Enum.TryParse<BadgeDefinitionStatus>(status, true, out var s) && Enum.IsDefined(s) ? s
            : throw new BadRequestException("Trạng thái không hợp lệ.");
        BadgeCriteriaType? typeFilter = criteriaType is null ? null : ParseCriteria(criteriaType);

        // Danh mục nhỏ (vài chục dòng) nên lọc và phân trang trong bộ nhớ.
        var rows = (await uow.Repository<BadgeDefinition>().FindAsync(d => !d.IsDeleted
                    && (statusFilter == null || d.Status == statusFilter)
                    && (typeFilter == null || d.CriteriaType == typeFilter), cancellationToken: ct))
            .OrderBy(d => d.Status).ThenBy(d => d.DisplayOrder).ThenBy(d => d.Id).ToList();
        var page = rows.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToList();
        var counts = await EarnedCountsAsync(page.Select(d => d.Code).ToList(), ct);
        return new PagedResult<BadgeDefinitionDto>
        {
            Items = page.Select(d => ToDto(d, counts.GetValueOrDefault(d.Code))).ToList(),
            PageIndex = pageIndex, PageSize = pageSize, TotalCount = rows.Count
        };
    }

    public async Task<BadgeDefinitionDto> GetAsync(int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        return ToDto(row, (await EarnedCountsAsync([row.Code], ct)).GetValueOrDefault(row.Code));
    }

    public async Task<BadgeDefinitionDto> CreateAsync(int moderatorId, BadgeDefinitionWriteRequest request, CancellationToken ct = default)
    {
        var row = new BadgeDefinition { Status = BadgeDefinitionStatus.Draft, CreatedByUserId = moderatorId, CreatedAt = DateTime.UtcNow };
        await ApplyAsync(row, request, ct);
        await uow.Repository<BadgeDefinition>().AddAsync(row, ct);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeCreated", Entity, row.Id, null, Snapshot(row), ct);
        return ToDto(row, 0);
    }

    public async Task<BadgeDefinitionDto> UpdateAsync(int moderatorId, int id, BadgeDefinitionWriteRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ sửa được huy hiệu ở trạng thái nháp.");
        var before = Snapshot(row);
        await ApplyAsync(row, request, ct);
        row.UpdatedByUserId = moderatorId;
        row.UpdatedAt = DateTime.UtcNow;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeUpdated", Entity, row.Id, before, Snapshot(row), ct);
        return ToDto(row, 0);
    }

    public async Task DeleteAsync(int moderatorId, int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ xóa được huy hiệu ở trạng thái nháp.");
        row.IsDeleted = true;
        row.UpdatedByUserId = moderatorId;
        row.UpdatedAt = DateTime.UtcNow;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeDeleted", Entity, row.Id, Snapshot(row), null, ct);
    }

    public async Task<BadgeDefinitionDto> SubmitAsync(int moderatorId, int id, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Draft) throw new ConflictException("Chỉ gửi duyệt được huy hiệu ở trạng thái nháp.");
        row.Status = BadgeDefinitionStatus.PendingApproval;
        row.SubmittedByUserId = moderatorId;
        row.SubmittedAt = DateTime.UtcNow;
        row.RejectionReason = null;
        row.UpdatedAt = row.SubmittedAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(moderatorId, "BadgeSubmittedForApproval", Entity, row.Id,
            new { status = BadgeDefinitionStatus.Draft.ToString() }, new { status = row.Status.ToString() }, ct);

        if (notifications is not null)
        {
            var now = DateTime.UtcNow;
            var admins = await uow.Repository<UserAccount>().FindAsync(u => u.Role == UserRole.Administrator
                && u.Status == AccountStatus.Active && !u.IsDeleted && (u.LockedUntil == null || u.LockedUntil <= now),
                cancellationToken: ct);
            var payload = JsonSerializer.Serialize(new { badgeId = row.Id, code = row.Code, name = row.Name, submittedByUserId = moderatorId });
            foreach (var admin in admins)
                await notifications.CreateAsync(admin.Id, NotificationType.BadgeApprovalRequested, payload, ct);
        }

        return ToDto(row, 0);
    }

    private async Task ApplyAsync(BadgeDefinition row, BadgeDefinitionWriteRequest r, CancellationToken ct)
    {
        var code = (r.Code ?? string.Empty).Trim().ToUpperInvariant();
        if (!CodePattern.IsMatch(code))
            throw new BadRequestException("Mã huy hiệu chỉ gồm chữ in hoa, số và dấu gạch dưới (3–100 ký tự).");
        var name = Required(r.Name, 100, "Tên huy hiệu là bắt buộc và tối đa 100 ký tự.");
        var description = Required(r.Description, 300, "Mô tả là bắt buộc và tối đa 300 ký tự.");
        var how = Required(r.HowToEarn, 300, "Cách đạt là bắt buộc và tối đa 300 ký tự.");
        var icon = string.IsNullOrWhiteSpace(r.IconUrl) ? null : r.IconUrl.Trim();
        if (icon is not null && (icon.Length > 500 || !Uri.TryCreate(icon, UriKind.Absolute, out var uri)
                                 || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            throw new BadRequestException("Ảnh huy hiệu phải là đường dẫn http(s) tối đa 500 ký tự.");
        var type = ParseCriteria(r.CriteriaType);
        var max = Criteria[type].Max;
        if (max == 1 && r.Threshold != 1) throw new BadRequestException("Loại điều kiện này chỉ nhận ngưỡng 1.");
        if (r.Threshold < 1 || r.Threshold > max) throw new BadRequestException($"Ngưỡng phải từ 1 đến {max}.");
        if (r.DisplayOrder is < 0 or > 1000) throw new BadRequestException("Thứ tự hiển thị phải từ 0 đến 1000.");
        var rowId = row.Id;
        if (await uow.Repository<BadgeDefinition>().ExistsAsync(d => d.Code == code && !d.IsDeleted && d.Id != rowId, ct))
            throw new ConflictException("Mã huy hiệu đã tồn tại.");

        row.Code = code; row.Name = name; row.Description = description; row.HowToEarn = how; row.IconUrl = icon;
        row.CriteriaType = type; row.Threshold = r.Threshold; row.DisplayOrder = r.DisplayOrder;
    }

    private static string Required(string? value, int max, string message)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > max) throw new BadRequestException(message);
        return trimmed;
    }

    private static BadgeCriteriaType ParseCriteria(string? value) =>
        Enum.TryParse<BadgeCriteriaType>(value, true, out var t) && Enum.IsDefined(t) && !int.TryParse(value, out _)
            ? t : throw new BadRequestException("Loại điều kiện không hợp lệ.");

    private async Task<BadgeDefinition> RowAsync(int id, CancellationToken ct) =>
        await uow.Repository<BadgeDefinition>().FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, cancellationToken: ct)
        ?? throw new NotFoundException(Entity, id);

    private async Task<Dictionary<string, int>> EarnedCountsAsync(List<string> codes, CancellationToken ct) =>
        codes.Count == 0 ? new() : (await uow.Repository<Badge>().FindAsync(b => codes.Contains(b.BadgeCode) && !b.IsDeleted, cancellationToken: ct))
            .GroupBy(b => b.BadgeCode).ToDictionary(g => g.Key, g => g.Count());

    private static object Snapshot(BadgeDefinition d) => new
    {
        d.Code, d.Name, d.Description, d.HowToEarn, d.IconUrl, criteriaType = d.CriteriaType.ToString(),
        d.Threshold, d.DisplayOrder, status = d.Status.ToString()
    };

    private static BadgeDefinitionDto ToDto(BadgeDefinition d, int earned) => new()
    {
        Id = d.Id, Code = d.Code, Name = d.Name, Description = d.Description, HowToEarn = d.HowToEarn, IconUrl = d.IconUrl,
        CriteriaType = d.CriteriaType.ToString(), Threshold = d.Threshold, DisplayOrder = d.DisplayOrder,
        Status = d.Status.ToString(), EarnedCount = earned, CreatedByUserId = d.CreatedByUserId,
        SubmittedByUserId = d.SubmittedByUserId, SubmittedAt = d.SubmittedAt, ReviewedByUserId = d.ReviewedByUserId,
        ReviewedAt = d.ReviewedAt, RejectionReason = d.RejectionReason, RetiredAt = d.RetiredAt,
        CreatedAt = d.CreatedAt, UpdatedAt = d.UpdatedAt
    };
}
```

Kiểm tra `NotFoundException(string, object)` có đúng chữ ký không (rubric gọi `new NotFoundException("ModerationRubricVersion", id)`). Kiểm tra `UserAccount.LockedUntil` có tồn tại không: nếu không thì bỏ điều kiện đó.

- [ ] **Step 7: Đăng ký DI**

Trong `src/Core/StoryPlatform.Application/DependencyInjection.cs`, cạnh dòng `services.AddScoped<IContentCategoryService, ContentCategoryService>();`:

```csharp
        services.AddScoped<IBadgeDefinitionService, BadgeDefinitionService>();
```

Thêm `using StoryPlatform.Application.Features.Badges.Interfaces;` và `using StoryPlatform.Application.Features.Badges.Services;`.

- [ ] **Step 8: Chạy test cho pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeDefinitionServiceTests"`
Expected: PASS.

---

### Task 4: Admin duyệt, từ chối và ngừng huy hiệu

**Việc này làm gì (nói dễ hiểu):**
Admin mở huy hiệu đang chờ duyệt rồi chọn "duyệt" hoặc "từ chối". Duyệt thì huy hiệu bắt đầu được trao cho trẻ. Từ chối thì phải ghi lý do, huy hiệu quay về dạng nháp để Moderator sửa, và Moderator nhận thông báo. Admin cũng có thể "ngừng" một huy hiệu đang hoạt động: từ đó không ai nhận thêm, nhưng trẻ đã có vẫn giữ.

**Cần thêm / còn thiếu:**
- Đã có: `BadgeDefinitionService` (Task 3), mẫu duyệt Sự kiện `EventManagementService.DecideApprovalAsync`.
- Cần thêm: `DecideAsync` (chặn trùng `CriteriaType` + `Threshold` với huy hiệu `Active` khác), `RetireAsync`, thông báo `BadgeApprovalDecided` cho người gửi.
- Còn thiếu / ngoài phạm vi: mở lại huy hiệu đã ngừng (không làm; muốn dùng lại thì tạo bản mới). Thu hồi huy hiệu của trẻ (không bao giờ làm).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/Badges/Interfaces/IBadgeDefinitionService.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/Badges/Services/BadgeDefinitionService.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Badges/BadgeDefinitionServiceTests.cs`

**Interfaces:**
- Consumes: `BadgeDecisionRequest`, `BadgeRetireRequest`, `NotificationType.BadgeApprovalDecided` (Task 3).
- Produces: `Task<BadgeDefinitionDto> DecideAsync(int adminId, int id, BadgeDecisionRequest request, CancellationToken ct = default)`; `Task<BadgeDefinitionDto> RetireAsync(int adminId, int id, BadgeRetireRequest request, CancellationToken ct = default)`.

- [ ] **Step 1: Viết test (fail)**

Thêm vào `BadgeDefinitionServiceTests.cs`:

```csharp
    [Fact]
    public async Task Approve_Pending_BecomesActive_AndNotifiesSubmitter()
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null));

        Assert.Equal("Active", dto.Status);
        Assert.Equal(AdminId, row.ReviewedByUserId);
        Assert.NotNull(row.ReviewedAt);
        _audit.Verify(a => a.LogAsync(AdminId, "BadgeApproved", "BadgeDefinition", row.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
        _notifications.Verify(n => n.CreateAsync(ModeratorId, NotificationType.BadgeApprovalDecided, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Reject_WithReason_ReturnsToDraftWithReason()
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(false, "  Tên chưa phù hợp với trẻ  "));

        Assert.Equal("Draft", dto.Status);
        Assert.Equal("Tên chưa phù hợp với trẻ", row.RejectionReason);
        _audit.Verify(a => a.LogAsync(AdminId, "BadgeRejected", "BadgeDefinition", row.Id, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Reject_WithoutReason_BadRequest(string? reason)
    {
        var row = Seed(BadgeDefinitionStatus.PendingApproval);
        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(false, reason)));
        Assert.Equal("Cần ghi lý do khi từ chối huy hiệu (tối đa 500 ký tự).", ex.Message);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.Active)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task Decide_NotPending_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null)));
        Assert.Equal("Chỉ duyệt được huy hiệu đang chờ duyệt.", ex.Message);
    }

    [Fact]
    public async Task Approve_SameCriteriaAndThresholdAsActive_Conflict()
    {
        Seed(BadgeDefinitionStatus.Active, code: "OLD_TEN");
        var row = Seed(BadgeDefinitionStatus.PendingApproval, code: "NEW_TEN");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null)));

        Assert.Equal("Đã có huy hiệu đang hoạt động cùng loại điều kiện và ngưỡng.", ex.Message);
        Assert.Equal(BadgeDefinitionStatus.PendingApproval, row.Status);
    }

    [Fact]
    public async Task Approve_SameCriteriaAsRetired_IsAllowed()
    {
        Seed(BadgeDefinitionStatus.Retired, code: "OLD_TEN");
        var row = Seed(BadgeDefinitionStatus.PendingApproval, code: "NEW_TEN");

        var dto = await _sut.DecideAsync(AdminId, row.Id, new BadgeDecisionRequest(true, null));

        Assert.Equal("Active", dto.Status);
    }

    [Fact]
    public async Task Retire_Active_SetsRetired_KeepsEarnedBadges()
    {
        var row = Seed(BadgeDefinitionStatus.Active);
        _badges.Add(new Badge { Id = 1, ChildProfileId = 1, BadgeCode = row.Code });

        var dto = await _sut.RetireAsync(AdminId, row.Id, new BadgeRetireRequest("Thay bằng bản mới"));

        Assert.Equal("Retired", dto.Status);
        Assert.NotNull(row.RetiredAt);
        Assert.False(_badges.Single().IsDeleted);
        Assert.Equal(1, dto.EarnedCount);
    }

    [Theory]
    [InlineData(BadgeDefinitionStatus.Draft)]
    [InlineData(BadgeDefinitionStatus.PendingApproval)]
    [InlineData(BadgeDefinitionStatus.Retired)]
    public async Task Retire_NotActive_Conflict(BadgeDefinitionStatus status)
    {
        var row = Seed(status);
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.RetireAsync(AdminId, row.Id, new BadgeRetireRequest(null)));
        Assert.Equal("Chỉ ngừng được huy hiệu đang hoạt động.", ex.Message);
    }
```

- [ ] **Step 2: Chạy test, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeDefinitionServiceTests"`
Expected: lỗi biên dịch "DecideAsync not found".

- [ ] **Step 3: Thêm vào interface**

```csharp
    Task<BadgeDefinitionDto> DecideAsync(int adminId, int id, BadgeDecisionRequest request, CancellationToken ct = default);
    Task<BadgeDefinitionDto> RetireAsync(int adminId, int id, BadgeRetireRequest request, CancellationToken ct = default);
```

- [ ] **Step 4: Viết 2 hàm trong service**

```csharp
    public async Task<BadgeDefinitionDto> DecideAsync(int adminId, int id, BadgeDecisionRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.PendingApproval) throw new ConflictException("Chỉ duyệt được huy hiệu đang chờ duyệt.");
        var reason = request.Reason?.Trim();
        if (!request.Approved && (string.IsNullOrEmpty(reason) || reason.Length > 500))
            throw new BadRequestException("Cần ghi lý do khi từ chối huy hiệu (tối đa 500 ký tự).");
        if (request.Approved)
        {
            var (type, threshold, rowId) = (row.CriteriaType, row.Threshold, row.Id);
            if (await uow.Repository<BadgeDefinition>().ExistsAsync(d => d.Id != rowId && !d.IsDeleted
                    && d.Status == BadgeDefinitionStatus.Active && d.CriteriaType == type && d.Threshold == threshold, ct))
                throw new ConflictException("Đã có huy hiệu đang hoạt động cùng loại điều kiện và ngưỡng.");
        }

        row.Status = request.Approved ? BadgeDefinitionStatus.Active : BadgeDefinitionStatus.Draft;
        row.RejectionReason = request.Approved ? null : reason;
        row.ReviewedByUserId = adminId;
        row.ReviewedAt = DateTime.UtcNow;
        row.UpdatedAt = row.ReviewedAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(adminId, request.Approved ? "BadgeApproved" : "BadgeRejected", Entity, row.Id,
            new { status = BadgeDefinitionStatus.PendingApproval.ToString() },
            new { status = row.Status.ToString(), reason = row.RejectionReason }, ct);

        if (notifications is not null && row.SubmittedByUserId is int submitter)
        {
            var payload = JsonSerializer.Serialize(new { badgeId = row.Id, code = row.Code, name = row.Name, approved = request.Approved, reason = row.RejectionReason });
            await notifications.CreateAsync(submitter, NotificationType.BadgeApprovalDecided, payload, ct);
        }

        return ToDto(row, 0);
    }

    public async Task<BadgeDefinitionDto> RetireAsync(int adminId, int id, BadgeRetireRequest request, CancellationToken ct = default)
    {
        var row = await RowAsync(id, ct);
        if (row.Status != BadgeDefinitionStatus.Active) throw new ConflictException("Chỉ ngừng được huy hiệu đang hoạt động.");
        var reason = request.Reason?.Trim();
        if (reason is { Length: > 500 }) throw new BadRequestException("Lý do ngừng tối đa 500 ký tự.");
        row.Status = BadgeDefinitionStatus.Retired;
        row.RetiredAt = DateTime.UtcNow;
        row.UpdatedAt = row.RetiredAt;
        uow.Repository<BadgeDefinition>().Update(row);
        await uow.SaveChangesAsync(ct);
        await audit.LogAsync(adminId, "BadgeRetired", Entity, row.Id,
            new { status = BadgeDefinitionStatus.Active.ToString() }, new { status = row.Status.ToString(), reason }, ct);
        // Không đụng bảng badges: bé đã nhận thì giữ.
        return ToDto(row, (await EarnedCountsAsync([row.Code], ct)).GetValueOrDefault(row.Code));
    }
```

- [ ] **Step 5: Chạy test cho pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeDefinitionServiceTests"`
Expected: PASS.

---

### Task 5: Quyền và API cho Moderator / Admin

**Việc này làm gì (nói dễ hiểu):**
Mở các đường API để màn quản trị gọi tới. Moderator có bộ API riêng để xem, tạo, sửa, xóa nháp và gửi duyệt. Admin có bộ API riêng để xem, duyệt, từ chối và ngừng. Mỗi bên chỉ gọi được phần của mình. Hai quyền mới được tự động cấp cho đúng vai trò khi hệ thống khởi động.

**Cần thêm / còn thiếu:**
- Đã có: `HasPermission`, `BaseApiController.HandleResult`, `PermissionCatalog`, `DefaultRolePermissions` (seeder tự cấp quyền mới cho role đã có quyền), mẫu test phân quyền `ContentCategoryControllerAuthorizationTests`.
- Cần thêm: `Permissions.Moderation.BadgeManage`, `Permissions.Admin.BadgeApprove`; khai báo trong catalog và bản gán mặc định; `ModerationBadgesController`; `AdminBadgesController`; test phân quyền.
- Còn thiếu / ngoài phạm vi: giao diện Frontend/Mobile; file HTML hướng dẫn test API trong `docs/api/` (nếu cần thì làm từ template theo CLAUDE.md mục 13, ở bước riêng).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/Permissions.cs:50-51` và `:80`
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/PermissionCatalog.cs` (cạnh dòng `CategoryManage` và `EventApprove`)
- Modify: `src/Core/StoryPlatform.Application/Features/AccessControl/DefaultRolePermissions.cs` (nhánh `RoleCodes.Moderator` ở dòng ~56 và `RoleCodes.Administrator` ở dòng ~66)
- Create: `src/Core/StoryPlatform.Api/Controllers/ModerationBadgesController.cs`
- Create: `src/Core/StoryPlatform.Api/Controllers/AdminBadgesController.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/Badges/BadgeControllersAuthorizationTests.cs`; cập nhật test ma trận quyền trong `tests/StoryPlatform.UnitTests/Features/AccessControl/` nếu test khóa danh sách quyền

**Interfaces:**
- Consumes: `IBadgeDefinitionService` (Task 3–4).
- Produces (HTTP):
  - `GET /api/v1/moderation/badges?status=&criteriaType=&pageIndex=1&pageSize=20`, `GET /api/v1/moderation/badges/{id}`, `GET /api/v1/moderation/badges/criteria-types`, `POST /api/v1/moderation/badges` (201), `PUT /api/v1/moderation/badges/{id}`, `DELETE /api/v1/moderation/badges/{id}`, `POST /api/v1/moderation/badges/{id}/submit-approval`
  - `GET /api/v1/admin/badges?status=PendingApproval...`, `GET /api/v1/admin/badges/{id}`, `POST /api/v1/admin/badges/{id}/decision` body `{ "approved": true, "reason": null }`, `POST /api/v1/admin/badges/{id}/retire` body `{ "reason": "..." }`

- [ ] **Step 1: Viết test phân quyền (fail)**

Chép nguyên hàm `IsAuthorizedAsync` của `ContentCategoryControllerAuthorizationTests`, nhưng nhận thêm tham số `Type controller` thay cho `typeof(ContentCategoryController)`:

```csharp
// tests/StoryPlatform.UnitTests/Features/Badges/BadgeControllersAuthorizationTests.cs
public class BadgeControllersAuthorizationTests
{
    [Theory]
    [InlineData(UserRole.Moderator, true)]
    [InlineData(UserRole.Administrator, false)]
    [InlineData(UserRole.User, false)]
    public async Task ModerationActions_ModeratorOnly(UserRole role, bool expected)
    {
        foreach (var action in new[]
                 {
                     nameof(ModerationBadgesController.List), nameof(ModerationBadgesController.Get),
                     nameof(ModerationBadgesController.CriteriaTypes), nameof(ModerationBadgesController.Create),
                     nameof(ModerationBadgesController.Update), nameof(ModerationBadgesController.Delete),
                     nameof(ModerationBadgesController.Submit)
                 })
            Assert.Equal(expected, await IsAuthorizedAsync(typeof(ModerationBadgesController), action, role));
    }

    [Theory]
    [InlineData(UserRole.Administrator, true)]
    [InlineData(UserRole.Moderator, false)]
    [InlineData(UserRole.User, false)]
    public async Task AdminActions_AdministratorOnly(UserRole role, bool expected)
    {
        foreach (var action in new[]
                 {
                     nameof(AdminBadgesController.List), nameof(AdminBadgesController.Get),
                     nameof(AdminBadgesController.Decide), nameof(AdminBadgesController.Retire)
                 })
            Assert.Equal(expected, await IsAuthorizedAsync(typeof(AdminBadgesController), action, role));
    }

    // IsAuthorizedAsync(Type controller, string actionName, UserRole role): chép thân hàm từ
    // ContentCategoryControllerAuthorizationTests, thay typeof(ContentCategoryController) bằng `controller`.
}
```

Đọc toàn bộ `ContentCategoryControllerAuthorizationTests.IsAuthorizedAsync` (từ dòng 46 trở đi) và chép đủ thân hàm vào file mới trước khi chạy.

- [ ] **Step 2: Chạy test, thấy fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeControllersAuthorizationTests"`
Expected: lỗi biên dịch "ModerationBadgesController not found".

- [ ] **Step 3: Thêm quyền**

`Permissions.cs`, lớp `Moderation` (sau `EventManage`):

```csharp
        public const string BadgeManage = "badge.manage";
```

Lớp `Admin` (sau `EventApprove`):

```csharp
        public const string BadgeApprove = "badge.approve";
```

`PermissionCatalog.cs`:

```csharp
        P(Permissions.Moderation.BadgeManage, ModerationGroup, "Soạn, sửa, xóa nháp và gửi duyệt huy hiệu cho trẻ"),
        // ... trong khối Admin, sau EventApprove:
        P(Permissions.Admin.BadgeApprove, AdminGroup, "Duyệt, từ chối và ngừng huy hiệu cho trẻ"),
```

`DefaultRolePermissions.cs`: thêm `Permissions.Moderation.BadgeManage` vào `Set([...])` của `RoleCodes.Moderator` (cạnh `Permissions.Moderation.EventManage`), và `Permissions.Admin.BadgeApprove` vào set của `RoleCodes.Administrator` (cạnh `Permissions.Admin.EventApprove`). `PermissionCatalogSeeder` tự cấp quyền mới cho role đã có quyền ở lần khởi động tới, không cần migration.

- [ ] **Step 4: Controller Moderator**

```csharp
// src/Core/StoryPlatform.Api/Controllers/ModerationBadgesController.cs
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Moderator soạn huy hiệu cho trẻ và gửi Admin duyệt.</summary>
[HasPermission(Permissions.Moderation.BadgeManage)]
[Route("api/v1/moderation/badges")]
public sealed class ModerationBadgesController(IBadgeDefinitionService service) : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<BadgeDefinitionDto>>>> List(
        [FromQuery] string? status, [FromQuery] string? criteriaType, CancellationToken ct, int pageIndex = 1, int pageSize = 20) =>
        HandleResult(await service.ListAsync(status, criteriaType, pageIndex, pageSize, ct), "Lấy danh sách huy hiệu thành công.");

    [HttpGet("criteria-types")]
    public ActionResult<ApiResponse<IReadOnlyList<BadgeCriteriaTypeDto>>> CriteriaTypes() =>
        HandleResult(service.CriteriaTypes(), "Lấy loại điều kiện thành công.");

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Get(int id, CancellationToken ct) =>
        HandleResult(await service.GetAsync(id, ct), "Lấy huy hiệu thành công.");

    [HttpPost]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Create([FromBody] BadgeDefinitionWriteRequest request, CancellationToken ct)
    {
        var result = await service.CreateAsync(GetCurrentUserId(), request, ct);
        return StatusCode(StatusCodes.Status201Created, ApiResponse<BadgeDefinitionDto>.Ok(result, "Tạo huy hiệu nháp thành công."));
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Update(int id, [FromBody] BadgeDefinitionWriteRequest request, CancellationToken ct) =>
        HandleResult(await service.UpdateAsync(GetCurrentUserId(), id, request, ct), "Cập nhật huy hiệu thành công.");

    [HttpDelete("{id:int}")]
    public async Task<ActionResult<ApiResponse<object?>>> Delete(int id, CancellationToken ct)
    {
        await service.DeleteAsync(GetCurrentUserId(), id, ct);
        return HandleResult<object?>(null, "Xóa huy hiệu nháp thành công.");
    }

    [HttpPost("{id:int}/submit-approval")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Submit(int id, CancellationToken ct) =>
        HandleResult(await service.SubmitAsync(GetCurrentUserId(), id, ct), "Đã gửi huy hiệu chờ Admin duyệt.");
}
```

Kiểm tra namespace của `ApiResponse<T>` trong `ContentCategoryController.cs` và thêm `using` cho khớp.

- [ ] **Step 5: Controller Admin**

```csharp
// src/Core/StoryPlatform.Api/Controllers/AdminBadgesController.cs
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.Badges.DTOs;
using StoryPlatform.Application.Features.Badges.Interfaces;

namespace StoryPlatform.Api.Controllers;

/// <summary>Admin duyệt, từ chối và ngừng huy hiệu do Moderator gửi.</summary>
[HasPermission(Permissions.Admin.BadgeApprove)]
[Route("api/v1/admin/badges")]
public sealed class AdminBadgesController(IBadgeDefinitionService service) : BaseApiController
{
    [HttpGet]
    public async Task<ActionResult<ApiResponse<PagedResult<BadgeDefinitionDto>>>> List(
        [FromQuery] string? status, [FromQuery] string? criteriaType, CancellationToken ct, int pageIndex = 1, int pageSize = 20) =>
        HandleResult(await service.ListAsync(status, criteriaType, pageIndex, pageSize, ct), "Lấy danh sách huy hiệu thành công.");

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Get(int id, CancellationToken ct) =>
        HandleResult(await service.GetAsync(id, ct), "Lấy huy hiệu thành công.");

    [HttpPost("{id:int}/decision")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Decide(int id, [FromBody] BadgeDecisionRequest request, CancellationToken ct) =>
        HandleResult(await service.DecideAsync(GetCurrentUserId(), id, request, ct),
            request.Approved ? "Đã duyệt huy hiệu." : "Đã từ chối huy hiệu.");

    [HttpPost("{id:int}/retire")]
    public async Task<ActionResult<ApiResponse<BadgeDefinitionDto>>> Retire(int id, [FromBody] BadgeRetireRequest request, CancellationToken ct) =>
        HandleResult(await service.RetireAsync(GetCurrentUserId(), id, request, ct), "Đã ngừng huy hiệu.");
}
```

- [ ] **Step 6: Chạy test phân quyền và test AccessControl**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~BadgeControllersAuthorizationTests|FullyQualifiedName~AccessControl"`
Expected: test phân quyền huy hiệu PASS. Nếu test ma trận quyền (ví dụ `PermissionCatalogTests`, `PermissionCatalogSeederTests`) fail vì danh sách quyền bị khóa cứng, chỉ thêm `badge.manage` (Moderator) và `badge.approve` (Administrator) vào kỳ vọng của test đó. Không đổi kỳ vọng nào khác.

- [ ] **Step 7: Build và chạy toàn bộ test**

Run: `dotnet build StoryPlatform.slnx` rồi `dotnet test tests/StoryPlatform.UnitTests`
Expected: Build succeeded, toàn bộ test PASS.

- [ ] **Step 8: Kiểm tra working tree**

Run: `git status` và `git diff --stat`
Expected: chỉ có các file đã liệt kê trong 5 task. Các thay đổi chưa commit có sẵn của người dùng (`CreatorPublication*`, `ContentReport*`, `NotificationType.cs`, `NotificationGroups.cs`, `.dbml`) vẫn còn nguyên. Ở `NotificationType.cs`, `NotificationGroups.cs` và `.dbml` chỉ có thêm phần của plan này.
