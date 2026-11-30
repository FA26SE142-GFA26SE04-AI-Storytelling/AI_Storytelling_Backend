# 2B — Đăng ký lộ trình của bé — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Mỗi lần phụ huynh chép một bộ mẫu cho bé tạo một đăng ký (`ChildRoadmapEnrollment`) có trạng thái `NotStarted → InProgress → Completed` hoặc `Cancelled`, tự cập nhật theo tiến độ đọc; phụ huynh xem tiến độ từng lộ trình và hủy được.

**Architecture:** Thêm bảng `child_roadmap_enrollments` và 3 cột tùy chọn (`EnrollmentId`, `Phase`, `FocusInteractionType`) vào `child_roadmap_items`; dòng thời gian và luật chặng giữ nguyên. Một hàm tĩnh `ChildRoadmapEnrollments.RecomputeAsync` tính lại trạng thái, được gọi ở các chỗ đổi trạng thái truyện của bé. Chép bộ tạo đăng ký; một service mới đọc và hủy đăng ký.

**Tech Stack:** .NET, EF Core + PostgreSQL (Npgsql), xUnit + Moq.

**Spec:** `docs/superpowers/specs/2026-11-29-child-roadmap-enrollments-design.md`

## Global Constraints

- Trạng thái đăng ký: `ChildRoadmapEnrollmentStatus { NotStarted = 1, InProgress = 2, Completed = 3, Cancelled = 4 }`, lưu dạng chuỗi.
- Mỗi bé chỉ một đăng ký đang mở (`NotStarted` / `InProgress`) cho mỗi bộ mẫu; bộ đã xong hoặc đã hủy đăng ký lại được.
- Mọi ghi lộ trình của một bé nằm trong giao dịch có khóa `AcquireTransactionLockAsync(-childProfileId)`.
- `FindAsync` trả bản **không theo dõi**: muốn sửa phải `GetByIdAsync` lấy bản theo dõi, rồi `Update` + `SaveChangesAsync`.
- Hoàn thành không đòi điểm tối thiểu; `Skipped` / `Removed` không làm giảm tiến độ.
- Thông báo lỗi nguyên văn: `"Bé đang học lộ trình này rồi."`, `"Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa."`, `"Trạng thái không hợp lệ."`; mã bỏ qua `already_enrolled`.
- Không đổi luật chặng, không đổi API đọc lộ trình của bé (`GET /ChildRoadmap/{childProfileId}`, `MyRoadmap`).
- Không tạo file ngoài danh sách trong từng task. Không commit (người dùng tự commit). Không in nội dung `appsettings.*.json` / connection string.

---

### Task 1: Bảng đăng ký, cột mới và migration

**Việc này làm gì (nói dễ hiểu):**
Cho cơ sở dữ liệu chỗ để ghi nhớ "bé này đang học lộ trình mẫu nào, đến đâu rồi" và gắn từng truyện trong lộ trình của bé vào đúng đăng ký. Các truyện đã được chép từ bộ mẫu trước đây được tự gom vào đăng ký tương ứng để không mất lịch sử.

**Cần thêm / còn thiếu:**
- Đã có: `ChildRoadmapItem` (đã có `SourceReadingRoadmapId`), `ChildRoadmapItemConfiguration`, `ApplicationDbContext`.
- Cần thêm: enum `ChildRoadmapEnrollmentStatus`, entity + configuration `ChildRoadmapEnrollment`, 3 cột mới trên `ChildRoadmapItem`, migration có backfill.
- Còn thiếu / ngoài phạm vi: logic dùng các cột này (Task 2–5); seed (Task 6).

**Files:**
- Create: `src/Core/StoryPlatform.Domain/Enums/ChildRoadmapEnrollmentStatus.cs`
- Create: `src/Core/StoryPlatform.Domain/Entities/ChildRoadmapEnrollment.cs`
- Modify: `src/Core/StoryPlatform.Domain/Entities/ChildRoadmapItem.cs`
- Create: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ChildRoadmapEnrollmentConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ChildRoadmapItemConfiguration.cs`
- Modify: `src/Core/StoryPlatform.Infrastructure/Persistence/ApplicationDbContext.cs` (sau `ChildRoadmapItems`)
- Create (sinh bằng EF): `src/Core/StoryPlatform.Infrastructure/Migrations/20261202100000_AddChildRoadmapEnrollments.cs` và `.Designer.cs`; cập nhật `ApplicationDbContextModelSnapshot.cs`
- Test: `tests/StoryPlatform.IntegrationTests/ChildRoadmapSchemaModelTests.cs`

**Interfaces:**
- Produces:
  - `enum ChildRoadmapEnrollmentStatus { NotStarted = 1, InProgress = 2, Completed = 3, Cancelled = 4 }`
  - `ChildRoadmapEnrollment : BaseEntity { int ChildProfileId; ChildProfile? ChildProfile; int ReadingRoadmapId; ReadingRoadmap? ReadingRoadmap; ChildRoadmapEnrollmentStatus Status; int EnrolledByUserId; UserAccount? EnrolledByUser; DateTime EnrolledAt; DateTime? StartedAt; DateTime? CompletedAt; DateTime? CancelledAt; int? CancelledByUserId; UserAccount? CancelledByUser; }`
  - `ChildRoadmapItem`: `int? EnrollmentId; ChildRoadmapEnrollment? Enrollment; RoadmapPhase? Phase; ListeningInteractionType? FocusInteractionType;`
  - `DbSet<ChildRoadmapEnrollment> ChildRoadmapEnrollments`

- [ ] **Step 1: Write the failing test** — thêm vào `ChildRoadmapSchemaModelTests` (trong lớp, trước `CreateModelOnlyContext`):

```csharp
    [Fact]
    public void ChildRoadmapEnrollment_maps_to_its_table_with_one_open_enrollment_per_child_and_roadmap()
    {
        Assert.Equal(
            new[] { "NotStarted", "InProgress", "Completed", "Cancelled" },
            Enum.GetNames<ChildRoadmapEnrollmentStatus>());

        using var context = CreateModelOnlyContext();
        var entity = context.Model.FindEntityType(typeof(ChildRoadmapEnrollment))!;

        Assert.Equal("child_roadmap_enrollments", entity.GetTableName());
        Assert.Equal(30, entity.FindProperty(nameof(ChildRoadmapEnrollment.Status))!.GetMaxLength());
        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted,
            entity.FindProperty(nameof(ChildRoadmapEnrollment.Status))!.GetDefaultValue());
        Assert.All(entity.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));

        var unique = entity.GetIndexes().Single(index =>
            index.IsUnique
            && index.Properties.Select(p => p.Name).SequenceEqual(
                new[] { nameof(ChildRoadmapEnrollment.ChildProfileId), nameof(ChildRoadmapEnrollment.ReadingRoadmapId) }));
        Assert.Contains("'NotStarted'", unique.GetFilter());
        Assert.Contains("'InProgress'", unique.GetFilter());
    }

    [Fact]
    public void ChildRoadmapItem_links_to_an_enrollment_and_keeps_phase_and_focus_as_strings()
    {
        using var context = CreateModelOnlyContext();
        var entity = context.Model.FindEntityType(typeof(ChildRoadmapItem))!;

        Assert.True(entity.FindProperty(nameof(ChildRoadmapItem.EnrollmentId))!.IsNullable);
        Assert.Equal(30, entity.FindProperty(nameof(ChildRoadmapItem.Phase))!.GetMaxLength());
        Assert.Equal(40, entity.FindProperty(nameof(ChildRoadmapItem.FocusInteractionType))!.GetMaxLength());
        Assert.Contains(entity.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(ChildRoadmapEnrollment)
                                                         && key.DeleteBehavior == DeleteBehavior.Restrict);
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ChildRoadmapSchemaModelTests"`
Expected: FAIL — build error, `ChildRoadmapEnrollment` / `ChildRoadmapEnrollmentStatus` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`src/Core/StoryPlatform.Domain/Enums/ChildRoadmapEnrollmentStatus.cs`:
```csharp
namespace StoryPlatform.Domain.Enums;

/// <summary>Trạng thái một lộ trình mẫu bé đã được đăng ký học. Lưu dạng chuỗi. Completed và Cancelled là trạng thái kết thúc.</summary>
public enum ChildRoadmapEnrollmentStatus
{
    NotStarted = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4
}
```

`src/Core/StoryPlatform.Domain/Entities/ChildRoadmapEnrollment.cs`:
```csharp
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Domain.Entities;

/// <summary>
/// Một lần bé được đăng ký học một bộ truyện mẫu (chép bộ vào lộ trình của bé). Các truyện chép từ bộ mang
/// <see cref="ChildRoadmapItem.EnrollmentId"/> của đăng ký này. Bộ mẫu đã công khai không sửa tại chỗ (sửa tạo bản nhân bản
/// có Id mới) nên <see cref="ReadingRoadmapId"/> là phiên bản bé đã đăng ký.
/// </summary>
public class ChildRoadmapEnrollment : BaseEntity
{
    public int ChildProfileId { get; set; }
    public virtual ChildProfile? ChildProfile { get; set; }

    public int ReadingRoadmapId { get; set; }
    public virtual ReadingRoadmap? ReadingRoadmap { get; set; }

    public ChildRoadmapEnrollmentStatus Status { get; set; } = ChildRoadmapEnrollmentStatus.NotStarted;

    public int EnrolledByUserId { get; set; }
    public virtual UserAccount? EnrolledByUser { get; set; }

    public DateTime EnrolledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>Null khi hệ thống tự hủy (không còn truyện nào đọc được và chưa đọc xong truyện nào).</summary>
    public int? CancelledByUserId { get; set; }
    public virtual UserAccount? CancelledByUser { get; set; }
}
```

`ChildRoadmapItem.cs` — thêm trước `AddedByUserId`:
```csharp
    /// <summary>Đăng ký lộ trình mẫu mà dòng này thuộc về; null với truyện thêm tay, điều ước hoặc bộ chép trước khi có đăng ký.</summary>
    public int? EnrollmentId { get; set; }
    public virtual ChildRoadmapEnrollment? Enrollment { get; set; }

    /// <summary>Giai đoạn Làm quen / Rèn luyện / Vận dụng chép từ bộ mẫu lúc chép.</summary>
    public RoadmapPhase? Phase { get; set; }

    /// <summary>Tương tác trọng tâm chép từ bộ mẫu lúc chép.</summary>
    public ListeningInteractionType? FocusInteractionType { get; set; }

```

`ChildRoadmapEnrollmentConfiguration.cs`:
```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Infrastructure.Persistence.Configurations;

public class ChildRoadmapEnrollmentConfiguration : IEntityTypeConfiguration<ChildRoadmapEnrollment>
{
    public void Configure(EntityTypeBuilder<ChildRoadmapEnrollment> builder)
    {
        builder.ToTable("child_roadmap_enrollments");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30).IsRequired()
            .HasDefaultValue(ChildRoadmapEnrollmentStatus.NotStarted)
            .HasSentinel(ChildRoadmapEnrollmentStatus.NotStarted);

        builder.HasOne(x => x.ChildProfile).WithMany().HasForeignKey(x => x.ChildProfileId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReadingRoadmap).WithMany().HasForeignKey(x => x.ReadingRoadmapId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.EnrolledByUser).WithMany().HasForeignKey(x => x.EnrolledByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CancelledByUser).WithMany().HasForeignKey(x => x.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);

        // Mỗi bé chỉ một đăng ký đang mở cho mỗi bộ mẫu; đã xong hoặc đã hủy thì đăng ký lại được.
        builder.HasIndex(x => new { x.ChildProfileId, x.ReadingRoadmapId })
            .IsUnique()
            .HasFilter("\"Status\" IN ('NotStarted', 'InProgress') AND NOT \"IsDeleted\"");

        builder.HasIndex(x => new { x.ChildProfileId, x.Status });

        builder.HasQueryFilter(x => !x.IsDeleted);
    }
}
```

`ChildRoadmapItemConfiguration.cs` — thêm sau dòng `builder.Property(x => x.Note).HasMaxLength(500);`:
```csharp
        builder.Property(x => x.Phase).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.FocusInteractionType).HasConversion<string>().HasMaxLength(40);
```
và sau dòng `RemovedByUser`:
```csharp
        builder.HasOne(x => x.Enrollment).WithMany().HasForeignKey(x => x.EnrollmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.EnrollmentId);
```

`ApplicationDbContext.cs` — sau `ChildRoadmapItems`:
```csharp
    public DbSet<ChildRoadmapEnrollment> ChildRoadmapEnrollments => Set<ChildRoadmapEnrollment>();
```

- [ ] **Step 4: Generate the migration and add the backfill**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet ef migrations add AddChildRoadmapEnrollments --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api --no-build`

Đổi tên hai file sinh ra thành tiền tố `20261202100000_` (xếp sau migration mới nhất `20261202090000_AddRoadmapSkills`) và sửa `[Migration("20261202100000_AddChildRoadmapEnrollments")]` trong `.Designer.cs`.

Trong `Up`, **sau** mọi lệnh `CreateTable` / `AddColumn` / `CreateIndex` do EF sinh, thêm:
```csharp
            // Gom các truyện đã chép từ bộ mẫu thành đăng ký: mỗi cặp (bé, bộ) một đăng ký, trạng thái suy ra từ các truyện.
            migrationBuilder.Sql(@"
INSERT INTO child_roadmap_enrollments
    (""ChildProfileId"", ""ReadingRoadmapId"", ""Status"", ""EnrolledByUserId"", ""EnrolledAt"", ""StartedAt"",
     ""CompletedAt"", ""CancelledAt"", ""CreatedAt"", ""IsDeleted"")
SELECT g.""ChildProfileId"", g.""SourceReadingRoadmapId"",
       CASE
           WHEN g.live > 0 AND (g.opened > 0 OR g.done > 0) THEN 'InProgress'
           WHEN g.live > 0 THEN 'NotStarted'
           WHEN g.done > 0 THEN 'Completed'
           ELSE 'Cancelled'
       END,
       g.enrolled_by, g.enrolled_at,
       CASE WHEN g.opened > 0 OR g.done > 0 THEN COALESCE(g.started_at, g.enrolled_at) END,
       CASE WHEN g.live = 0 AND g.done > 0 THEN COALESCE(g.completed_at, g.enrolled_at) END,
       CASE WHEN g.live = 0 AND g.done = 0 THEN COALESCE(g.ended_at, g.enrolled_at) END,
       g.enrolled_at, false
FROM (
    SELECT i.""ChildProfileId"", i.""SourceReadingRoadmapId"",
           COUNT(*) FILTER (WHERE i.""Status"" IN ('Waiting', 'Open')) AS live,
           COUNT(*) FILTER (WHERE i.""Status"" = 'Open') AS opened,
           COUNT(*) FILTER (WHERE i.""Status"" = 'Completed') AS done,
           (ARRAY_AGG(i.""AddedByUserId"" ORDER BY i.""CreatedAt"", i.""Id""))[1] AS enrolled_by,
           MIN(i.""CreatedAt"") AS enrolled_at,
           MIN(i.""OpenedAt"") AS started_at,
           MAX(i.""CompletedAt"") AS completed_at,
           MAX(COALESCE(i.""RemovedAt"", i.""SkippedAt"")) AS ended_at
    FROM child_roadmap_items i
    WHERE i.""SourceReadingRoadmapId"" IS NOT NULL AND NOT i.""IsDeleted""
    GROUP BY i.""ChildProfileId"", i.""SourceReadingRoadmapId""
) g;

UPDATE child_roadmap_items i
SET ""EnrollmentId"" = e.""Id""
FROM child_roadmap_enrollments e
WHERE i.""SourceReadingRoadmapId"" = e.""ReadingRoadmapId""
  AND i.""ChildProfileId"" = e.""ChildProfileId""
  AND NOT i.""IsDeleted""
  AND i.""EnrollmentId"" IS NULL;");
```
`Down` do EF sinh đã bỏ cột và bảng; không cần sửa.

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~ChildRoadmapSchemaModelTests"`
Expected: PASS. Chạy thêm `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~MigrationTests"`: các test kiểm snapshot khớp model phải PASS (nếu fail do thiếu snapshot cập nhật thì chạy lại lệnh `migrations add` rồi đổi tên lại theo Step 4).

---

### Task 2: Tính lại trạng thái đăng ký

**Việc này làm gì (nói dễ hiểu):**
Viết "bộ não" quyết định một lộ trình của bé đang ở trạng thái nào: chưa bắt đầu, đang học, đã xong hay bị hủy. Nó chỉ nhìn các truyện thuộc lộ trình đó: còn truyện đang mở là đang học; hết truyện mà đã đọc xong ít nhất một truyện là hoàn thành (không đòi điểm); hết truyện mà chưa đọc truyện nào là bị hủy.

**Cần thêm / còn thiếu:**
- Đã có: `ChildRoadmapItemStatus`, `ChildRoadmapHarness`.
- Cần thêm: lớp `ChildRoadmapEnrollments.RecomputeAsync`; harness có `Enrollments` và `AddEnrollment`.
- Còn thiếu / ngoài phạm vi: gọi hàm này đúng chỗ (Task 4).

**Files:**
- Create: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEnrollments.cs`
- Modify: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapHarness.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapEnrollmentsTests.cs` (create)

**Interfaces:**
- Consumes: entity và enum của Task 1.
- Produces: `static Task ChildRoadmapEnrollments.RecomputeAsync(IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)`. Harness: `List<ChildRoadmapEnrollment> Enrollments`, `ChildRoadmapEnrollment AddEnrollment(int id, int childId, int roadmapId, ChildRoadmapEnrollmentStatus status = NotStarted, DateTime? startedAt = null)`.

- [ ] **Step 1: Extend the harness**

Trong `ChildRoadmapHarness`: thêm `public readonly List<ChildRoadmapEnrollment> Enrollments = new();`, gọi `Back(Enrollments);` ngay sau `Back(Items);`, và thêm:
```csharp
    public ChildRoadmapEnrollment AddEnrollment(
        int id, int childId, int roadmapId,
        ChildRoadmapEnrollmentStatus status = ChildRoadmapEnrollmentStatus.NotStarted, DateTime? startedAt = null)
    {
        var enrollment = new ChildRoadmapEnrollment
        {
            Id = id, ChildProfileId = childId, ReadingRoadmapId = roadmapId, Status = status,
            EnrolledByUserId = ParentId, EnrolledAt = DateTime.UtcNow.AddDays(-1), StartedAt = startedAt
        };
        Enrollments.Add(enrollment);
        return enrollment;
    }
```

- [ ] **Step 2: Write the failing test** — `ChildRoadmapEnrollmentsTests.cs`:

```csharp
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapEnrollmentsTests
{
    private readonly ChildRoadmapHarness _h = new();

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;

    private ChildRoadmapItem Add(int id, int storyId, ChildRoadmapItemStatus status, int enrollmentId = 1, int childId = Child)
    {
        var item = _h.AddItem(id, childId, storyId, status);
        item.EnrollmentId = enrollmentId;
        return item;
    }

    private Task Recompute(int childId = Child) =>
        ChildRoadmapEnrollments.RecomputeAsync(_h.UnitOfWork.Object, childId, CancellationToken.None);

    private ChildRoadmapEnrollment Enrollment(int id = 1) => _h.Enrollments.Single(e => e.Id == id);

    [Fact]
    public async Task OpenStep_MakesTheEnrollmentInProgressAndStampsStartedAtOnce()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Open);
        Add(2, 11, ChildRoadmapItemStatus.Waiting);

        await Recompute();

        var enrollment = Enrollment();
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, enrollment.Status);
        var started = enrollment.StartedAt;
        Assert.NotNull(started);

        await Recompute();
        Assert.Equal(started, enrollment.StartedAt);
    }

    [Fact]
    public async Task OnlyWaitingSteps_AndNothingStartedYet_StaysNotStarted()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Waiting);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Enrollment().Status);
        Assert.Null(Enrollment().StartedAt);
        _h.UnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WaitingStepsAfterSomethingStarted_AreInProgress(bool hasStartedAt, bool hasCompletedStep)
    {
        _h.AddEnrollment(1, Child, 1, startedAt: hasStartedAt ? DateTime.UtcNow.AddHours(-2) : null);
        Add(1, 10, ChildRoadmapItemStatus.Waiting);
        if (hasCompletedStep)
        {
            Add(2, 11, ChildRoadmapItemStatus.Completed);
        }

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Enrollment().Status);
        Assert.NotNull(Enrollment().StartedAt);
    }

    [Fact]
    public async Task NoLiveStepsAndAtLeastOneCompleted_IsCompleted_EvenWithSkippedAndRemovedSteps()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-1));
        Add(1, 10, ChildRoadmapItemStatus.Completed);
        Add(2, 11, ChildRoadmapItemStatus.Skipped);
        Add(3, 12, ChildRoadmapItemStatus.Removed);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment().Status);
        Assert.NotNull(Enrollment().CompletedAt);
        Assert.Null(Enrollment().CancelledAt);
    }

    [Fact]
    public async Task NoLiveStepsAndNothingCompleted_IsCancelledBySystem()
    {
        _h.AddEnrollment(1, Child, 1);
        Add(1, 10, ChildRoadmapItemStatus.Removed);
        Add(2, 11, ChildRoadmapItemStatus.Skipped);

        await Recompute();

        var enrollment = Enrollment();
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.NotNull(enrollment.CancelledAt);
        Assert.Null(enrollment.CancelledByUserId);
        Assert.Null(enrollment.CompletedAt);
    }

    [Fact]
    public async Task FinishedEnrollmentsAndOtherChildrenAreNotTouched()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.Completed);
        _h.AddEnrollment(2, Child, 2, ChildRoadmapEnrollmentStatus.Cancelled);
        _h.AddEnrollment(3, OtherChild, 3);
        Add(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Add(2, 11, ChildRoadmapItemStatus.Open, enrollmentId: 2);
        Add(3, 12, ChildRoadmapItemStatus.Open, enrollmentId: 3, childId: OtherChild);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment(1).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Enrollment(2).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Enrollment(3).Status);
    }

    [Fact]
    public async Task EachEnrollmentIsJudgedOnlyByItsOwnSteps()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddEnrollment(2, Child, 2);
        Add(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Add(2, 11, ChildRoadmapItemStatus.Completed, enrollmentId: 2);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Enrollment(1).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, Enrollment(2).Status);
    }

    [Fact]
    public async Task StepsWithoutEnrollment_AreIgnored()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open);

        await Recompute();

        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Enrollment().Status);
    }
}
```
(thêm `using Moq;` ở đầu file.)

- [ ] **Step 3: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmapEnrollmentsTests"`
Expected: FAIL — build error, `ChildRoadmapEnrollments` không tồn tại.

- [ ] **Step 4: Write minimal implementation** — `ChildRoadmapEnrollments.cs`:

```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

/// <summary>
/// Trạng thái đăng ký lộ trình của bé (spec 2026-11-29 mục 4). Gọi trong giao dịch đã khóa theo bé, sau khi đổi trạng thái truyện.
/// Hoàn thành không đòi điểm tối thiểu; truyện bỏ qua hoặc gỡ không làm giảm tiến độ.
/// </summary>
public static class ChildRoadmapEnrollments
{
    public static async Task RecomputeAsync(
        IUnitOfWork unitOfWork, int childProfileId, CancellationToken cancellationToken)
    {
        var enrollmentRepository = unitOfWork.Repository<ChildRoadmapEnrollment>();
        var active = await enrollmentRepository.FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId
                          && (enrollment.Status == ChildRoadmapEnrollmentStatus.NotStarted
                              || enrollment.Status == ChildRoadmapEnrollmentStatus.InProgress),
            cancellationToken: cancellationToken);
        if (active.Count == 0)
        {
            return;
        }

        var enrollmentIds = active.Select(enrollment => enrollment.Id).ToList();
        var items = await unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
            item => item.ChildProfileId == childProfileId
                    && item.EnrollmentId != null && enrollmentIds.Contains(item.EnrollmentId.Value),
            cancellationToken: cancellationToken);

        var now = DateTime.UtcNow;
        var changed = false;
        foreach (var candidate in active)
        {
            var mine = items.Where(item => item.EnrollmentId == candidate.Id).ToList();
            var hasOpen = mine.Any(item => item.Status == ChildRoadmapItemStatus.Open);
            var hasWaiting = mine.Any(item => item.Status == ChildRoadmapItemStatus.Waiting);
            var hasCompleted = mine.Any(item => item.Status == ChildRoadmapItemStatus.Completed);

            // FindAsync trả bản không theo dõi: lấy bản đang theo dõi trước khi sửa.
            var enrollment = await enrollmentRepository.GetByIdAsync(candidate.Id, cancellationToken);
            if (enrollment == null || enrollment.IsDeleted)
            {
                continue;
            }

            var before = enrollment.Status;
            if (hasOpen || (hasWaiting && (enrollment.StartedAt.HasValue || hasCompleted)))
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.InProgress;
                enrollment.StartedAt ??= now;
            }
            else if (hasWaiting)
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.NotStarted;
            }
            else if (hasCompleted)
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.Completed;
                enrollment.StartedAt ??= now;
                enrollment.CompletedAt = now;
            }
            else
            {
                enrollment.Status = ChildRoadmapEnrollmentStatus.Cancelled;
                enrollment.CancelledAt = now;
                enrollment.CancelledByUserId = null;
            }

            if (enrollment.Status != before || enrollment.StartedAt != candidate.StartedAt)
            {
                enrollmentRepository.Update(enrollment);
                changed = true;
            }
        }

        if (changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
```
Lưu ý: so sánh `enrollment.StartedAt != candidate.StartedAt` trong test dùng cùng một đối tượng (harness trả cùng instance) nên sẽ luôn bằng nhau; điều kiện `enrollment.Status != before` đã đủ cho các ca trong bộ test. Với EF thật `candidate` là bản không theo dõi nên so sánh `StartedAt` chính xác.

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmapEnrollmentsTests"`
Expected: PASS. Nếu ca `OpenStep_MakesTheEnrollmentInProgress…` báo `SaveChangesAsync` không được gọi lần đầu thì kiểm lại: trạng thái đổi `NotStarted → InProgress` phải đặt `changed = true`.

---

### Task 3: Chép bộ mẫu tạo đăng ký

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh chép một bộ mẫu cho bé, hệ thống tạo luôn một đăng ký, gắn các truyện vừa chép vào đăng ký đó, kèm giai đoạn và tương tác trọng tâm của bộ. Nếu bé đang học đúng bộ này rồi thì báo "Bé đang học lộ trình này rồi." (cả ở bước xem trước). Học xong hoặc đã hủy thì chép lại được.

**Cần thêm / còn thiếu:**
- Đã có: `RoadmapLibraryService.PreviewAsync/CopyAsync`, `ChildRoadmapInserter`, `ChildRoadmapAdvancer`, `ChildRoadmapSkipCodes`.
- Cần thêm: `already_enrolled`, `EnrollmentId` trên kết quả từng bé, `Phase` / `Focus` / `EnrollmentId` qua `NewRoadmapStep` / `InsertRequest`, tạo đăng ký khi chép.
- Còn thiếu / ngoài phạm vi: hủy và API đọc đăng ký (Task 5).

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Interfaces/IChildRoadmapInserter.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapInserter.cs` (khối `new ChildRoadmapItem { … }` quanh dòng 105)
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/DTOs/ChildRoadmapDtos.cs` (`ChildRoadmapSkipCodes`)
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/DTOs/RoadmapLibraryDtos.cs` (`RoadmapChildPlanDto`)
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/RoadmapLibraryService.Copy.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/RoadmapLibraryServiceTests.cs`

**Interfaces:**
- Consumes: Task 1 và 2 (`ChildRoadmapEnrollment`, harness `Enrollments`).
- Produces:
  - `NewRoadmapStep(int StoryId, int? ExpectedDays, string? Note, RoadmapPhase? Phase = null, ListeningInteractionType? Focus = null)`
  - `InsertRequest(…, int? StageNumber = null, int? EnrollmentId = null)`
  - `ChildRoadmapSkipCodes.AlreadyEnrolled = "already_enrolled"`
  - `RoadmapChildPlanDto.EnrollmentId (int?)`

- [ ] **Step 1: Write the failing tests** — thêm vào `RoadmapLibraryServiceTests` (lớp đã có `_h`, `_sut`, `Published(...)`, `Copy(...)`, `Owner`, `Child`):

```csharp
    private void SetTemplatePhases(int roadmapId)
    {
        var rows = _h.RoadmapItems.Where(item => item.ReadingRoadmapId == roadmapId).OrderBy(item => item.Position).ToList();
        rows[0].Phase = RoadmapPhase.Familiarize;
        rows[0].FocusInteractionType = ListeningInteractionType.EventOrdering;
        rows[1].Phase = RoadmapPhase.Practice;
        rows[1].FocusInteractionType = ListeningInteractionType.TrueFalse;
    }

    [Fact]
    public async Task Copy_CreatesAnEnrollment_TagsTheCopiedStepsAndStartsIt()
    {
        Published(1, 5, 10, 11);
        SetTemplatePhases(1);

        var result = await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        var child = Assert.Single(result.Children);
        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal("Copied", child.Outcome);
        Assert.Equal(enrollment.Id, child.EnrollmentId);
        Assert.Equal((Child, 1, Owner), (enrollment.ChildProfileId, enrollment.ReadingRoadmapId, enrollment.EnrolledByUserId));
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, enrollment.Status);
        Assert.NotNull(enrollment.StartedAt);
        var steps = _h.Items.Where(item => item.ChildProfileId == Child).OrderBy(item => item.StoryId).ToList();
        Assert.All(steps, item => Assert.Equal(enrollment.Id, item.EnrollmentId));
        Assert.Equal([RoadmapPhase.Familiarize, RoadmapPhase.Practice], steps.Select(item => item.Phase!.Value));
        Assert.Equal([ListeningInteractionType.EventOrdering, ListeningInteractionType.TrueFalse],
            steps.Select(item => item.FocusInteractionType!.Value));
    }

    [Fact]
    public async Task Copy_WhileTheChildIsAlreadyReadingAnotherStory_LeavesTheEnrollmentNotStarted()
    {
        _h.AddItem(1, Child, 12, ChildRoadmapItemStatus.Open);
        Published(1, 5, 10, 11);

        await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }));

        Assert.Equal(ChildRoadmapEnrollmentStatus.NotStarted, Assert.Single(_h.Enrollments).Status);
        Assert.Null(_h.Enrollments[0].StartedAt);
    }

    [Fact]
    public async Task Copy_SameTemplateWhileEnrollmentIsActive_IsSkippedAsAlreadyEnrolled_AlsoInPreview()
    {
        Published(1, 5, 10, 11);
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress);

        var preview = (await _sut.PreviewAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();
        var copy = (await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.All(new[] { preview, copy }, child =>
        {
            Assert.Equal("Skipped", child.Outcome);
            Assert.Equal(ChildRoadmapSkipCodes.AlreadyEnrolled, child.SkipCode);
            Assert.Equal("Bé đang học lộ trình này rồi.", child.Message);
        });
        Assert.Single(_h.Enrollments);
        Assert.Empty(_h.Items);
    }

    [Theory]
    [InlineData(ChildRoadmapEnrollmentStatus.Completed)]
    [InlineData(ChildRoadmapEnrollmentStatus.Cancelled)]
    public async Task Copy_AgainAfterTheEnrollmentIsFinished_IsAllowed(ChildRoadmapEnrollmentStatus finished)
    {
        Published(1, 5, 10, 11);
        _h.AddEnrollment(1, Child, 1, finished);

        var child = (await _sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.Equal("Copied", child.Outcome);
        Assert.Equal(2, _h.Enrollments.Count);
        Assert.Equal(2, child.EnrollmentId);
    }

    [Fact]
    public async Task Copy_WhenNothingIsActuallyInserted_CancelsTheNewEnrollmentAndReportsSkipped()
    {
        Published(1, 5, 10, 11);
        var inserter = new Mock<IChildRoadmapInserter>();
        inserter.Setup(i => i.InsertAsync(It.IsAny<InsertRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new InsertedStep(10, 0, false, false), new InsertedStep(11, 0, false, false)]);
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        var sut = new RoadmapLibraryService(
            _h.UnitOfWork.Object,
            new ChildProfileAccessGuard(_h.UnitOfWork.Object),
            eligibility,
            inserter.Object,
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);

        var child = (await sut.CopyAsync(Owner, 1, Copy(new[] { Child }))).Children.Single();

        Assert.Equal("Skipped", child.Outcome);
        Assert.Equal(RoadmapLibrarySkipCodes.NoValidStory, child.SkipCode);
        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.Null(enrollment.CancelledByUserId);
    }
```
(thêm `using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;` nếu chưa có.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapLibraryServiceTests"`
Expected: FAIL — build error (`AlreadyEnrolled`, `EnrollmentId` chưa có).

- [ ] **Step 3: Write minimal implementation**

`IChildRoadmapInserter.cs`:
```csharp
public sealed record NewRoadmapStep(
    int StoryId, int? ExpectedDays, string? Note,
    RoadmapPhase? Phase = null, ListeningInteractionType? Focus = null);

public sealed record InsertRequest(
    int ChildProfileId,
    int ActorUserId,
    IReadOnlyList<NewRoadmapStep> Steps,
    RoadmapInsertPosition Position,
    ChildRoadmapItemSource Source,
    int? SourceReadingRoadmapId,
    bool MoveExisting,
    int? StageNumber = null,
    int? EnrollmentId = null);
```

`ChildRoadmapInserter.cs` — trong khối `new ChildRoadmapItem {…}` thêm sau `ExpectedDays = step.ExpectedDays`:
```csharp
                ExpectedDays = step.ExpectedDays,
                EnrollmentId = request.EnrollmentId,
                Phase = step.Phase,
                FocusInteractionType = step.Focus
```
(xóa dấu `,`/chấm dứt cũ của dòng `ExpectedDays` cho khớp cú pháp.)

`ChildRoadmapDtos.cs` — trong `ChildRoadmapSkipCodes` thêm `public const string AlreadyEnrolled = "already_enrolled";`

`RoadmapLibraryDtos.cs` — trong `RoadmapChildPlanDto` thêm:
```csharp
    /// <summary>Có khi Outcome = "Copied": đăng ký lộ trình vừa tạo cho bé.</summary>
    public int? EnrollmentId { get; set; }
```

`RoadmapLibraryService.Copy.cs`:
1. `MessageFor`: thêm `ChildRoadmapSkipCodes.AlreadyEnrolled => "Bé đang học lộ trình này rồi.",` (trước dòng `_ =>`).
2. `PlanForChildAsync` — ngay sau khối kiểm `child.Status != ChildProfileStatus.Active`:
```csharp
        var alreadyEnrolled = await _unitOfWork.Repository<ChildRoadmapEnrollment>().ExistsAsync(
            enrollment => enrollment.ChildProfileId == childId
                          && enrollment.ReadingRoadmapId == context.Roadmap.Id
                          && (enrollment.Status == ChildRoadmapEnrollmentStatus.NotStarted
                              || enrollment.Status == ChildRoadmapEnrollmentStatus.InProgress),
            cancellationToken);
        if (alreadyEnrolled)
        {
            return SkippedChild(childId, ChildRoadmapSkipCodes.AlreadyEnrolled);
        }
```
3. `CopyForChildAsync` — thay phần dựng `steps` và khối giao dịch:
```csharp
        var steps = plan.Steps.Where(step => step.Action == "Copy")
            .Select(step =>
            {
                var templateItem = context.Items.FirstOrDefault(item => item.StoryId == step.StoryId);
                return new NewRoadmapStep(step.StoryId, step.Days, null, templateItem?.Phase, templateItem?.FocusInteractionType);
            }).ToList();

        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(-childId, cancellationToken);
            var enrollment = new ChildRoadmapEnrollment
            {
                ChildProfileId = childId,
                ReadingRoadmapId = context.Roadmap.Id,
                Status = ChildRoadmapEnrollmentStatus.NotStarted,
                EnrolledByUserId = actorUserId,
                EnrolledAt = DateTime.UtcNow
            };
            await _unitOfWork.Repository<ChildRoadmapEnrollment>().AddAsync(enrollment, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            var inserted = await _inserter.InsertAsync(new InsertRequest(
                childId,
                actorUserId,
                steps,
                position,
                ChildRoadmapItemSource.TemplateCopy,
                context.Roadmap.Id,
                MoveExisting: false,
                EnrollmentId: enrollment.Id), cancellationToken);
            if (!inserted.Any(step => step.Created))
            {
                // Không truyện nào được chèn (phòng khi dữ liệu đổi giữa lúc xem trước và lúc chép): không giữ đăng ký rỗng.
                var tracked = await _unitOfWork.Repository<ChildRoadmapEnrollment>()
                    .GetByIdAsync(enrollment.Id, cancellationToken);
                tracked!.Status = ChildRoadmapEnrollmentStatus.Cancelled;
                tracked.CancelledAt = DateTime.UtcNow;
                _unitOfWork.Repository<ChildRoadmapEnrollment>().Update(tracked);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await _unitOfWork.CommitTransactionAsync(cancellationToken);
                plan.Outcome = "Skipped";
                plan.SkipCode = RoadmapLibrarySkipCodes.NoValidStory;
                plan.Message = "Bộ này không có truyện nào chép được cho bé.";
                return plan;
            }

            await _advancer.AdvanceAsync(childId, cancellationToken);
            plan.EnrollmentId = enrollment.Id;
```
rồi giữ nguyên phần `_auditLogWriter.LogAsync(…)` (thêm `enrollmentId = enrollment.Id,` vào `afterState`), `_notifier.NotifyOtherSupervisorsAsync(…)`, `CommitTransactionAsync`, `catch` như cũ. (Xóa các dòng `await _unitOfWork.AcquireTransactionLockAsync(-childId…)`, `await _inserter.InsertAsync(…)`, `await _advancer.AdvanceAsync(…)` cũ vì đã nằm ở đoạn mới.)

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapLibraryServiceTests|FullyQualifiedName~ChildRoadmap"`
Expected: PASS. Ca `Copy_CreatesAnEnrollment…` mong `InProgress` vì `AdvanceAsync` mở truyện đầu và (từ Task 4) tự tính lại trạng thái; nếu Task 4 chưa làm, ca này sẽ báo `NotStarted` — làm Task 4 xong chạy lại.

---

### Task 4: Tính lại trạng thái ở mọi chỗ đổi trạng thái truyện

**Việc này làm gì (nói dễ hiểu):**
Cho trạng thái đăng ký tự đúng khi mọi thứ thay đổi: khi bé đọc xong truyện, khi phụ huynh gỡ truyện hay làm trống lộ trình, khi truyện bị lưu trữ và khi chặng kế được mở. Không cần ai bấm cập nhật.

**Cần thêm / còn thiếu:**
- Đã có: `ChildRoadmapAdvancer`, `ChildRoadmapProgressRecorder`, `ChildRoadmapService.RemoveAsync/ClearAsync`, `ChildRoadmapArchiveHandler`.
- Cần thêm: gọi `ChildRoadmapEnrollments.RecomputeAsync` ở 4 chỗ này.
- Còn thiếu / ngoài phạm vi: thông báo khi hoàn thành một lộ trình.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapAdvancer.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapProgressRecorder.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapService.Manage.cs`
- Modify: `src/Core/StoryPlatform.Application/Features/ContentReports/Services/ChildRoadmapArchiveHandler.cs`
- Test: `ChildRoadmapProgressRecorderTests.cs`, `ChildRoadmapServiceTests.cs`, `ChildRoadmapArchiveHandlerTests.cs`, `ChildRoadmapAdvancerTests.cs`

**Interfaces:**
- Consumes: `ChildRoadmapEnrollments.RecomputeAsync(IUnitOfWork, int, CancellationToken)` (Task 2).

- [ ] **Step 1: Write the failing tests**

`ChildRoadmapProgressRecorderTests` (dùng `Session`, `Item`, `_sut`):
```csharp
    [Fact]
    public async Task CompletingTheLastStepOfAnEnrollment_CompletesTheEnrollment_WithoutNeedingAScore()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-1));
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open).EnrollmentId = 1;
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, enrollment.Status);
        Assert.NotNull(enrollment.CompletedAt);
    }

    [Fact]
    public async Task CompletingOneStep_KeepsTheEnrollmentInProgressWhileAnotherStepRemains()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Open).EnrollmentId = 1;
        _h.AddItem(2, Child, 11, ChildRoadmapItemStatus.Waiting).EnrollmentId = 1;
        Session(10);

        await _sut.RecordSessionCompletedAsync(1, false);

        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, Assert.Single(_h.Enrollments).Status);
        Assert.Equal(ChildRoadmapItemStatus.Open, _h.Items.Single(item => item.Id == 2).Status);
    }
```

`ChildRoadmapServiceTests`:
```csharp
    [Fact]
    public async Task Remove_TheOnlyRemainingStepOfAnEnrollment_CancelsIt_WhenNothingWasReadYet()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Waiting).EnrollmentId = 1;

        await _sut.RemoveAsync(Owner, Child, 1);

        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Assert.Single(_h.Enrollments).Status);
    }

    [Fact]
    public async Task Clear_FinishesEnrollmentsAccordingToWhatWasAlreadyRead()
    {
        _h.AddEnrollment(1, Child, 1, ChildRoadmapEnrollmentStatus.InProgress, DateTime.UtcNow.AddDays(-1));
        _h.AddEnrollment(2, Child, 2);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Completed).EnrollmentId = 1;
        _h.AddItem(2, Child, 11, ChildRoadmapItemStatus.Open).EnrollmentId = 1;
        _h.AddItem(3, Child, 12, ChildRoadmapItemStatus.Waiting).EnrollmentId = 2;

        await _sut.ClearAsync(Owner, Child);

        Assert.Equal(ChildRoadmapEnrollmentStatus.Completed, _h.Enrollments.Single(e => e.Id == 1).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, _h.Enrollments.Single(e => e.Id == 2).Status);
    }
```

`ChildRoadmapArchiveHandlerTests` (advancer là mock nên chứng minh handler tự tính lại):
```csharp
    [Fact]
    public async Task HandleAsync_ArchivingTheOnlyStoryOfAnEnrollment_CancelsItWithoutTheAdvancer()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, ArchivedStory, ChildRoadmapItemStatus.Waiting).EnrollmentId = 1;

        await _sut.HandleAsync(Context());

        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, Assert.Single(_h.Enrollments).Status);
    }
```

`ChildRoadmapAdvancerTests` (đã có `_h`, `_sut = new ChildRoadmapAdvancer(...)`, hằng `Child`):
```csharp
    [Fact]
    public async Task Advance_OpeningTheFirstStoryOfAnEnrollment_StartsIt()
    {
        _h.AddEnrollment(1, Child, 1);
        _h.AddItem(1, Child, 10, ChildRoadmapItemStatus.Waiting).EnrollmentId = 1;

        await _sut.AdvanceAsync(Child);

        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, enrollment.Status);
        Assert.NotNull(enrollment.StartedAt);
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmap"`
Expected: FAIL — các ca mới báo trạng thái đăng ký không đổi.

- [ ] **Step 3: Write minimal implementation**

`ChildRoadmapAdvancer.cs` — đổi tên thân hàm hiện có thành `AdvanceCoreAsync` (private) và thêm:
```csharp
    public async Task<ChildRoadmapItem?> AdvanceAsync(int childProfileId, CancellationToken cancellationToken = default)
    {
        var opened = await AdvanceCoreAsync(childProfileId, cancellationToken);
        await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childProfileId, cancellationToken);
        return opened;
    }

    private async Task<ChildRoadmapItem?> AdvanceCoreAsync(int childProfileId, CancellationToken cancellationToken)
    {
        // … thân hàm AdvanceAsync cũ, giữ nguyên …
    }
```

`ChildRoadmapProgressRecorder.cs` — ngay sau khối `if (wasOpen) { … } else { … }` (trước `await _auditLogWriter.LogAsync(null, "ChildRoadmapStepCompleted"…`):
```csharp
            await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childId, cancellationToken);
```

`ChildRoadmapService.Manage.cs`:
- `RemoveAsync`: sau khối `if (wasOpen) { await _advancer.AdvanceAsync(…); }`:
```csharp
            await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childProfileId, cancellationToken);
```
- `ClearAsync`: ngay sau `await _unitOfWork.SaveChangesAsync(cancellationToken);` (đứng trước `LogAsync(… "ChildRoadmapCleared" …)`):
```csharp
            await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childProfileId, cancellationToken);
```

`ChildRoadmapArchiveHandler.cs` — trong vòng `foreach (var childProfileId in skipped…Distinct())`, sau `RenumberWaitingAsync`:
```csharp
            await ChildRoadmapEnrollments.RecomputeAsync(_unitOfWork, childProfileId, cancellationToken);
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmap"`
Expected: PASS, gồm cả `Copy_CreatesAnEnrollment…` của Task 3 (nay trả `InProgress`).

---

### Task 5: Xem tiến độ và hủy đăng ký (service + API)

**Việc này làm gì (nói dễ hiểu):**
Phụ huynh xem danh sách lộ trình bé đang học hoặc đã học (tên, kỹ năng, tuổi, đã đọc bao nhiêu trên tổng số truyện), mở chi tiết từng lộ trình và hủy một lộ trình đang học. Hủy thì các truyện chưa đọc của lộ trình đó được gỡ, truyện đã đọc giữ nguyên.

**Cần thêm / còn thiếu:**
- Đã có: `IChildProfileAccessGuard.EnsureOwnerAsync`, `ChildRoadmapController`, `RoadmapSkillDtos`, `RoadmapStages`, `ChildRoadmapNotifier`.
- Cần thêm: DTO, `IChildRoadmapEnrollmentService` + `ChildRoadmapEnrollmentService`, 3 action trong `ChildRoadmapController`, đăng ký DI, snapshot phân quyền.
- Còn thiếu / ngoài phạm vi: màn hình bé xem theo đăng ký, thông báo khi hoàn thành.

**Files:**
- Modify: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/DTOs/ChildRoadmapDtos.cs` (thêm DTO ở cuối file)
- Create: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Interfaces/IChildRoadmapEnrollmentService.cs`
- Create: `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEnrollmentService.cs`
- Modify: `src/Core/StoryPlatform.Application/DependencyInjection.cs` (cạnh `IChildRoadmapService`)
- Modify: `src/Core/StoryPlatform.Api/Controllers/ChildRoadmapController.cs`
- Modify: `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`
- Modify: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapControllerTests.cs`
- Test: `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/ChildRoadmapEnrollmentServiceTests.cs` (create)

**Interfaces:**
- Consumes: Task 1–4; `RoadmapSkillDtos.DomainOrNull`, `RoadmapSkillDtos.ForCodes`, `RoadmapSkillDto`, `RoadmapDomainDto` (2A, namespace `StoryPlatform.Application.Features.RoadmapTemplates.DTOs`).
- Produces:
  - `ChildRoadmapEnrollmentDto`, `ChildRoadmapEnrollmentStoryDto`, `ChildRoadmapEnrollmentDetailDto : ChildRoadmapEnrollmentDto` (trường như spec mục 6.1).
  - `IChildRoadmapEnrollmentService { Task<List<ChildRoadmapEnrollmentDto>> ListAsync(int actorUserId, int childProfileId, string? status, CancellationToken ct = default); Task<ChildRoadmapEnrollmentDetailDto> GetAsync(int actorUserId, int childProfileId, int enrollmentId, CancellationToken ct = default); Task<ChildRoadmapEnrollmentDetailDto> CancelAsync(int actorUserId, int childProfileId, int enrollmentId, CancellationToken ct = default); }`
  - `ChildRoadmapEnrollmentService(IUnitOfWork, IChildProfileAccessGuard, IChildRoadmapAdvancer, IChildRoadmapNotifier, IAuditLogWriter)`.

- [ ] **Step 1: Write the failing tests** — `ChildRoadmapEnrollmentServiceTests.cs`:

```csharp
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ChildRoadmaps.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ChildRoadmaps;

public class ChildRoadmapEnrollmentServiceTests
{
    private readonly ChildRoadmapHarness _h = new();
    private readonly ChildRoadmapEnrollmentService _sut;

    private const int Child = ChildRoadmapHarness.Child;
    private const int OtherChild = ChildRoadmapHarness.OtherChild;
    private const int Owner = ChildRoadmapHarness.ParentId;
    private const int Stranger = ChildRoadmapHarness.StrangerId;

    public ChildRoadmapEnrollmentServiceTests()
    {
        var eligibility = new ChildRoadmapEligibility(_h.UnitOfWork.Object);
        _sut = new ChildRoadmapEnrollmentService(
            _h.UnitOfWork.Object,
            new ChildProfileAccessGuard(_h.UnitOfWork.Object),
            new ChildRoadmapAdvancer(_h.UnitOfWork.Object, eligibility),
            new ChildRoadmapNotifier(_h.UnitOfWork.Object, _h.Notifications.Object),
            _h.Audit.Object);
    }

    private ChildRoadmapEnrollment Seed(int roadmapId = 1, ChildRoadmapEnrollmentStatus status = ChildRoadmapEnrollmentStatus.InProgress)
    {
        var roadmap = _h.AddTemplate(roadmapId, AgeBand.Age_6_8, 5, RoadmapTemplateStatus.Published, 10, 11, 12);
        roadmap.TargetAge = 7;
        roadmap.Domain = SkillDomain.Thinking;
        roadmap.OutcomeGoal = "Mục tiêu";
        _h.RoadmapSkills.Add(new ReadingRoadmapSkill { Id = roadmapId, ReadingRoadmapId = roadmapId, SkillCode = "Sequencing" });
        return _h.AddEnrollment(roadmapId, Child, roadmapId, status, DateTime.UtcNow.AddDays(-2));
    }

    private ChildRoadmapItem Step(int id, int storyId, ChildRoadmapItemStatus status, int enrollmentId = 1, int childId = Child)
    {
        var item = _h.AddItem(id, childId, storyId, status);
        item.EnrollmentId = enrollmentId;
        item.Phase = RoadmapPhase.Practice;
        item.FocusInteractionType = ListeningInteractionType.EventOrdering;
        return item;
    }

    [Fact]
    public async Task List_ReturnsProgressSkillsAndCounts_NewestFirst()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.Completed).EnrolledAt = DateTime.UtcNow;
        Step(1, 10, ChildRoadmapItemStatus.Completed);
        Step(2, 11, ChildRoadmapItemStatus.Open);
        Step(3, 12, ChildRoadmapItemStatus.Skipped);
        Step(4, 13, ChildRoadmapItemStatus.Removed);

        var list = await _sut.ListAsync(Owner, Child, null);

        Assert.Equal([2, 1], list.Select(e => e.Id));
        var first = list.Single(e => e.Id == 1);
        Assert.Equal("InProgress", first.Status);
        Assert.Equal((1, 7, 1), (first.RoadmapId, first.TargetAge!.Value, first.Skills.Count));
        Assert.Equal("Thinking", first.Domain!.Code);
        Assert.Equal("Mục tiêu", first.OutcomeGoal);
        Assert.Equal((2, 1, 1, 1), (first.TotalCount, first.CompletedCount, first.SkippedCount, first.RemovedCount));
    }

    [Fact]
    public async Task List_FiltersByStatusCaseInsensitively_AndRejectsUnknownStatus()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.Cancelled);

        var cancelled = await _sut.ListAsync(Owner, Child, "cancelled");
        Assert.Equal([2], cancelled.Select(e => e.Id));

        var ex = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(Owner, Child, "Nope"));
        Assert.Equal("Trạng thái không hợp lệ.", ex.Message);
        await Assert.ThrowsAsync<BadRequestException>(() => _sut.ListAsync(Owner, Child, "2"));
    }

    [Fact]
    public async Task Get_ReturnsStoriesWithPhaseAndFocus_AndOtherChildsEnrollmentIsNotFound()
    {
        Seed(1);
        Step(1, 10, ChildRoadmapItemStatus.Open);
        _h.AddEnrollment(5, OtherChild, 1);

        var detail = await _sut.GetAsync(Owner, Child, 1);

        var story = Assert.Single(detail.Stories);
        Assert.Equal(("Open", "Practice", "EventOrdering", 10), (story.Status, story.Phase, story.FocusInteractionType, story.StoryId));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(Owner, Child, 5));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(Owner, Child, 999));
    }

    [Fact]
    public async Task OnlyTheProfileOwnerCanListGetOrCancel()
    {
        Seed(1);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(Stranger, Child, null));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.GetAsync(Stranger, Child, 1));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.CancelAsync(Stranger, Child, 1));
    }

    [Fact]
    public async Task Cancel_RemovesUnreadStepsKeepsReadOnes_AndRecordsWhoCancelled()
    {
        Seed(1);
        Step(1, 10, ChildRoadmapItemStatus.Completed);
        Step(2, 11, ChildRoadmapItemStatus.Open);
        Step(3, 12, ChildRoadmapItemStatus.Waiting);

        var detail = await _sut.CancelAsync(Owner, Child, 1);

        var enrollment = Assert.Single(_h.Enrollments);
        Assert.Equal(ChildRoadmapEnrollmentStatus.Cancelled, enrollment.Status);
        Assert.Equal(Owner, enrollment.CancelledByUserId);
        Assert.NotNull(enrollment.CancelledAt);
        Assert.Equal(ChildRoadmapItemStatus.Completed, _h.Items.Single(i => i.Id == 1).Status);
        Assert.All(_h.Items.Where(i => i.Id is 2 or 3), i =>
        {
            Assert.Equal(ChildRoadmapItemStatus.Removed, i.Status);
            Assert.Equal(Owner, i.RemovedByUserId);
        });
        Assert.Equal("Cancelled", detail.Status);
        Assert.Equal((1, 1, 0, 2), (detail.TotalCount, detail.CompletedCount, detail.SkippedCount, detail.RemovedCount));
        _h.UnitOfWork.Verify(u => u.AcquireTransactionLockAsync(-Child, It.IsAny<CancellationToken>()), Times.Once);
        _h.Audit.Verify(a => a.LogAsync(
            Owner, "ChildRoadmapEnrollmentCancelled", nameof(ChildRoadmapEnrollment), 1,
            It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Cancel_OpensTheNextStageOfAnotherEnrollment()
    {
        Seed(1);
        Seed(2, ChildRoadmapEnrollmentStatus.NotStarted);
        Step(1, 10, ChildRoadmapItemStatus.Open, enrollmentId: 1);
        Step(2, 11, ChildRoadmapItemStatus.Waiting, enrollmentId: 2);

        await _sut.CancelAsync(Owner, Child, 1);

        Assert.Equal(ChildRoadmapItemStatus.Open, _h.Items.Single(i => i.Id == 2).Status);
        Assert.Equal(ChildRoadmapEnrollmentStatus.InProgress, _h.Enrollments.Single(e => e.Id == 2).Status);
    }

    [Theory]
    [InlineData(ChildRoadmapEnrollmentStatus.Completed)]
    [InlineData(ChildRoadmapEnrollmentStatus.Cancelled)]
    public async Task Cancel_FinishedEnrollment_IsConflict(ChildRoadmapEnrollmentStatus status)
    {
        Seed(1, status);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => _sut.CancelAsync(Owner, Child, 1));

        Assert.Equal("Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa.", ex.Message);
    }
}
```
(thêm `using Moq;`.) Thêm vào `ChildRoadmapControllerTests`: đổi dòng so sánh thành
`Assert.Equal(new[] { "AddStory", "CancelEnrollment", "Clear", "Get", "GetEnrollment", "ListEnrollments", "Remove", "Reorder" }, methods);` và đổi tên test cho đúng (`…WithTheEightActions`).

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmapEnrollmentServiceTests|FullyQualifiedName~ChildRoadmapControllerTests"`
Expected: FAIL — build error, `ChildRoadmapEnrollmentService` không tồn tại.

- [ ] **Step 3: Write minimal implementation**

`ChildRoadmapDtos.cs` — thêm cuối file (namespace và `using` đã có; thêm `using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;` nếu chưa có):
```csharp
public class ChildRoadmapEnrollmentDto
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public int RoadmapId { get; set; }
    public string RoadmapName { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public RoadmapDomainDto? Domain { get; set; }
    public List<RoadmapSkillDto> Skills { get; set; } = new();
    public string? OutcomeGoal { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime EnrolledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }

    /// <summary>Số truyện của đăng ký không tính truyện đã bỏ qua hoặc gỡ.</summary>
    public int TotalCount { get; set; }
    public int CompletedCount { get; set; }
    public int SkippedCount { get; set; }
    public int RemovedCount { get; set; }
}

public class ChildRoadmapEnrollmentStoryDto
{
    public int ItemId { get; set; }
    public int StoryId { get; set; }
    public string? Title { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Position { get; set; }
    public string? Phase { get; set; }
    public string? FocusInteractionType { get; set; }
    public DateTime? OpenedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class ChildRoadmapEnrollmentDetailDto : ChildRoadmapEnrollmentDto
{
    public List<ChildRoadmapEnrollmentStoryDto> Stories { get; set; } = new();
}
```

`IChildRoadmapEnrollmentService.cs`:
```csharp
namespace StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;

public interface IChildRoadmapEnrollmentService
{
    Task<List<ChildRoadmapEnrollmentDto>> ListAsync(
        int actorUserId, int childProfileId, string? status, CancellationToken cancellationToken = default);

    Task<ChildRoadmapEnrollmentDetailDto> GetAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);

    Task<ChildRoadmapEnrollmentDetailDto> CancelAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default);
}
```

`ChildRoadmapEnrollmentService.cs` (xem constructor / `using` của `ChildRoadmapService` để chép đúng namespace các interface `IChildProfileAccessGuard`, `IAuditLogWriter`):
```csharp
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.ChildRoadmaps.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildRoadmaps.Services;

public class ChildRoadmapEnrollmentService : IChildRoadmapEnrollmentService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _guard;
    private readonly IChildRoadmapAdvancer _advancer;
    private readonly IChildRoadmapNotifier _notifier;
    private readonly IAuditLogWriter _auditLogWriter;

    public ChildRoadmapEnrollmentService(
        IUnitOfWork unitOfWork,
        IChildProfileAccessGuard guard,
        IChildRoadmapAdvancer advancer,
        IChildRoadmapNotifier notifier,
        IAuditLogWriter auditLogWriter)
    {
        _unitOfWork = unitOfWork;
        _guard = guard;
        _advancer = advancer;
        _notifier = notifier;
        _auditLogWriter = auditLogWriter;
    }

    public async Task<List<ChildRoadmapEnrollmentDto>> ListAsync(
        int actorUserId, int childProfileId, string? status, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        ChildRoadmapEnrollmentStatus? wanted = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var name = Enum.GetNames<ChildRoadmapEnrollmentStatus>().FirstOrDefault(candidate =>
                string.Equals(candidate, status.Trim(), StringComparison.OrdinalIgnoreCase));
            if (name == null)
            {
                throw new BadRequestException("Trạng thái không hợp lệ.");
            }

            wanted = Enum.Parse<ChildRoadmapEnrollmentStatus>(name);
        }

        var enrollments = await _unitOfWork.Repository<ChildRoadmapEnrollment>().FindAsync(
            enrollment => enrollment.ChildProfileId == childProfileId && !enrollment.IsDeleted
                          && (wanted == null || enrollment.Status == wanted),
            cancellationToken: cancellationToken);
        var ordered = enrollments.OrderByDescending(enrollment => enrollment.EnrolledAt)
            .ThenByDescending(enrollment => enrollment.Id).ToList();
        var result = new List<ChildRoadmapEnrollmentDto>();
        foreach (var enrollment in ordered)
        {
            result.Add(await BuildAsync(enrollment, includeStories: false, cancellationToken));
        }

        return result;
    }

    public async Task<ChildRoadmapEnrollmentDetailDto> GetAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var enrollment = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
        return (ChildRoadmapEnrollmentDetailDto)await BuildAsync(enrollment, includeStories: true, cancellationToken);
    }

    public async Task<ChildRoadmapEnrollmentDetailDto> CancelAsync(
        int actorUserId, int childProfileId, int enrollmentId, CancellationToken cancellationToken = default)
    {
        await _guard.EnsureOwnerAsync(childProfileId, actorUserId, cancellationToken);
        var enrollment = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
        if (enrollment.Status is not (ChildRoadmapEnrollmentStatus.NotStarted or ChildRoadmapEnrollmentStatus.InProgress))
        {
            throw new ConflictException("Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa.");
        }

        var itemRepository = _unitOfWork.Repository<ChildRoadmapItem>();
        var enrollmentRepository = _unitOfWork.Repository<ChildRoadmapEnrollment>();
        var removedCount = 0;
        await _unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            await _unitOfWork.AcquireTransactionLockAsync(-childProfileId, cancellationToken);
            var before = enrollment.Status;
            var unread = await itemRepository.FindAsync(
                item => item.ChildProfileId == childProfileId && item.EnrollmentId == enrollmentId
                        && (item.Status == ChildRoadmapItemStatus.Waiting || item.Status == ChildRoadmapItemStatus.Open),
                cancellationToken: cancellationToken);
            var now = DateTime.UtcNow;
            foreach (var candidate in unread)
            {
                // FindAsync trả bản không theo dõi: lấy bản đang theo dõi trước khi sửa.
                var tracked = await itemRepository.GetByIdAsync(candidate.Id, cancellationToken);
                tracked!.Status = ChildRoadmapItemStatus.Removed;
                tracked.RemovedAt = now;
                tracked.RemovedByUserId = actorUserId;
                itemRepository.Update(tracked);
                removedCount++;
            }

            var trackedEnrollment = await enrollmentRepository.GetByIdAsync(enrollmentId, cancellationToken);
            trackedEnrollment!.Status = ChildRoadmapEnrollmentStatus.Cancelled;
            trackedEnrollment.CancelledAt = now;
            trackedEnrollment.CancelledByUserId = actorUserId;
            enrollmentRepository.Update(trackedEnrollment);
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            await RoadmapStages.RenumberWaitingAsync(_unitOfWork, childProfileId, cancellationToken);
            await _advancer.AdvanceAsync(childProfileId, cancellationToken);

            await _auditLogWriter.LogAsync(
                actorUserId, "ChildRoadmapEnrollmentCancelled", nameof(ChildRoadmapEnrollment), enrollmentId,
                beforeState: new { status = before.ToString() },
                afterState: new
                {
                    status = ChildRoadmapEnrollmentStatus.Cancelled.ToString(),
                    childProfileId,
                    roadmapId = enrollment.ReadingRoadmapId,
                    removedItems = removedCount
                },
                cancellationToken: cancellationToken);
            await _notifier.NotifyOtherSupervisorsAsync(
                childProfileId, actorUserId, NotificationType.RoadmapStoryRemoved,
                new { childProfileId, enrollmentId, cancelled = true, count = removedCount }, cancellationToken);
            await _unitOfWork.CommitTransactionAsync(cancellationToken);
        }
        catch
        {
            await _unitOfWork.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }

        var after = await LoadAsync(childProfileId, enrollmentId, cancellationToken);
        return (ChildRoadmapEnrollmentDetailDto)await BuildAsync(after, includeStories: true, cancellationToken);
    }

    private async Task<ChildRoadmapEnrollment> LoadAsync(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var enrollment = await _unitOfWork.Repository<ChildRoadmapEnrollment>().GetByIdAsync(enrollmentId, cancellationToken);
        if (enrollment == null || enrollment.IsDeleted || enrollment.ChildProfileId != childProfileId)
        {
            throw new NotFoundException("Đăng ký lộ trình", enrollmentId);
        }

        return enrollment;
    }

    private async Task<ChildRoadmapEnrollmentDto> BuildAsync(
        ChildRoadmapEnrollment enrollment, bool includeStories, CancellationToken cancellationToken)
    {
        var roadmap = await _unitOfWork.Repository<ReadingRoadmap>()
            .GetByIdAsync(enrollment.ReadingRoadmapId, cancellationToken);
        var skillCodes = (await _unitOfWork.Repository<ReadingRoadmapSkill>().FindAsync(
                skill => skill.ReadingRoadmapId == enrollment.ReadingRoadmapId && !skill.IsDeleted,
                cancellationToken: cancellationToken))
            .Select(skill => skill.SkillCode);
        var items = (await _unitOfWork.Repository<ChildRoadmapItem>().FindAsync(
                item => item.EnrollmentId == enrollment.Id && !item.IsDeleted, cancellationToken: cancellationToken))
            .OrderBy(item => item.Position).ThenBy(item => item.Id).ToList();

        var dto = includeStories ? new ChildRoadmapEnrollmentDetailDto() : new ChildRoadmapEnrollmentDto();
        dto.Id = enrollment.Id;
        dto.ChildProfileId = enrollment.ChildProfileId;
        dto.RoadmapId = enrollment.ReadingRoadmapId;
        dto.RoadmapName = roadmap?.Name ?? string.Empty;
        dto.TargetAge = roadmap?.TargetAge;
        dto.Domain = RoadmapSkillDtos.DomainOrNull(roadmap?.Domain);
        dto.Skills = RoadmapSkillDtos.ForCodes(skillCodes);
        dto.OutcomeGoal = roadmap?.OutcomeGoal;
        dto.Status = enrollment.Status.ToString();
        dto.EnrolledAt = enrollment.EnrolledAt;
        dto.StartedAt = enrollment.StartedAt;
        dto.CompletedAt = enrollment.CompletedAt;
        dto.CancelledAt = enrollment.CancelledAt;
        dto.SkippedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Skipped);
        dto.RemovedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Removed);
        dto.TotalCount = items.Count - dto.SkippedCount - dto.RemovedCount;
        dto.CompletedCount = items.Count(item => item.Status == ChildRoadmapItemStatus.Completed);

        if (dto is ChildRoadmapEnrollmentDetailDto detail)
        {
            var storyIds = items.Select(item => item.StoryId).Distinct().ToList();
            var stories = (await _unitOfWork.Repository<Story>().FindAsync(
                story => storyIds.Contains(story.Id), cancellationToken: cancellationToken)).ToDictionary(story => story.Id);
            detail.Stories = items.Select(item => new ChildRoadmapEnrollmentStoryDto
            {
                ItemId = item.Id,
                StoryId = item.StoryId,
                Title = stories.GetValueOrDefault(item.StoryId)?.Title,
                Status = item.Status.ToString(),
                Position = item.Position,
                Phase = item.Phase?.ToString(),
                FocusInteractionType = item.FocusInteractionType?.ToString(),
                OpenedAt = item.OpenedAt,
                CompletedAt = item.CompletedAt
            }).ToList();
        }

        return dto;
    }
}
```

`DependencyInjection.cs` — sau dòng `services.AddScoped<IChildRoadmapService, ChildRoadmapService>();`:
```csharp
        services.AddScoped<IChildRoadmapEnrollmentService, ChildRoadmapEnrollmentService>();
```

`ChildRoadmapController.cs` — đổi constructor và thêm 3 action:
```csharp
    private readonly IChildRoadmapService _roadmapService;
    private readonly IChildRoadmapEnrollmentService _enrollmentService;

    public ChildRoadmapController(
        IChildRoadmapService roadmapService, IChildRoadmapEnrollmentService enrollmentService)
    {
        _roadmapService = roadmapService;
        _enrollmentService = enrollmentService;
    }

    [HttpGet("{childProfileId:int}/enrollments")]
    public async Task<ActionResult<ApiResponse<List<ChildRoadmapEnrollmentDto>>>> ListEnrollments(
        int childProfileId, [FromQuery] string? status, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.ListAsync(GetCurrentUserId(), childProfileId, status, cancellationToken);
        return HandleResult(result, "Lấy danh sách lộ trình của con thành công.");
    }

    [HttpGet("{childProfileId:int}/enrollments/{enrollmentId:int}")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapEnrollmentDetailDto>>> GetEnrollment(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.GetAsync(GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Lấy chi tiết lộ trình của con thành công.");
    }

    [HttpPost("{childProfileId:int}/enrollments/{enrollmentId:int}/cancel")]
    public async Task<ActionResult<ApiResponse<ChildRoadmapEnrollmentDetailDto>>> CancelEnrollment(
        int childProfileId, int enrollmentId, CancellationToken cancellationToken)
    {
        var result = await _enrollmentService.CancelAsync(GetCurrentUserId(), childProfileId, enrollmentId, cancellationToken);
        return HandleResult(result, "Đã hủy lộ trình của con.");
    }
```

`endpoint-authorization.snapshot.json` — thêm ba mục (mỗi mục giá trị `["User"]`):
```json
  "ChildRoadmapController.CancelEnrollment#POST {childProfileId:int}/enrollments/{enrollmentId:int}/cancel": [
    "User"
  ],
```
(đặt trước `ChildRoadmapController.Clear#…`), và
```json
  "ChildRoadmapController.GetEnrollment#GET {childProfileId:int}/enrollments/{enrollmentId:int}": [
    "User"
  ],
  "ChildRoadmapController.ListEnrollments#GET {childProfileId:int}/enrollments": [
    "User"
  ],
```
(đặt sau `ChildRoadmapController.Get#GET {childProfileId:int}` và trước `ChildRoadmapController.Remove#…`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet build StoryPlatform.sln` rồi `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildRoadmap|FullyQualifiedName~Authorization"`
Expected: PASS. Nếu `Matrix_matches_snapshot` báo khác tên khóa, sao chép đúng khóa từ thông báo "Actual" vào snapshot.

---

### Task 6: Dữ liệu seed

**Việc này làm gì (nói dễ hiểu):**
Cho môi trường demo có sẵn vài đăng ký lộ trình của bé để thử API ngay: Bé An (chưa bắt đầu) và Bé Chi (đang học), cùng thuộc bộ mẫu 5 như các truyện đã chép trong dữ liệu seed hiện có. Script nạp seed cũng được sửa để chấp nhận số thứ tự 3 chữ số vì đây là bảng thứ 100.

**Cần thêm / còn thiếu:**
- Đã có: `Database/Seed/47_child_roadmap_items.sql` (dòng 4 và 5 chép từ bộ 5), `Seed-Database.ps1`, `SeedDataAlignmentTests`.
- Cần thêm: `100_child_roadmap_enrollments.sql`; script nạp hiểu số 3 chữ số và sắp xếp theo số; test kiểm seed.
- Còn thiếu / ngoài phạm vi: seed dữ liệu cho phần 3.

**Files:**
- Modify: `Database/Seed-Database.ps1` (dòng ~138 sắp xếp, ~145 mẫu tên file, phần mô tả `.DESCRIPTION`)
- Create: `Database/Seed/100_child_roadmap_enrollments.sql`
- Modify: `tests/StoryPlatform.UnitTests/SeedDataAlignmentTests.cs`

**Interfaces:**
- Consumes: bảng và cột của Task 1.

- [ ] **Step 1: Write the failing test** — thêm vào `SeedDataAlignmentTests` (cạnh test `RoadmapSkillSeed_…`):

```csharp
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

        var sql = File.ReadAllText(Path.Combine(database, "Seed", "100_child_roadmap_enrollments.sql"));
        Assert.Contains("INSERT INTO child_roadmap_enrollments", sql);
        // Bé An (1) có bước chờ chép từ bộ 5 trong khi đang đọc truyện khác: NotStarted. Bé Chi (3) có bước mở chép từ bộ 5: InProgress.
        Assert.Matches(@"\(1, 1, 5, 'NotStarted'", sql);
        Assert.Matches(@"\(2, 3, 5, 'InProgress'", sql);
        Assert.Contains(@"UPDATE child_roadmap_items SET ""EnrollmentId"" = 1 WHERE ""Id"" = 4", sql);
        Assert.Contains(@"UPDATE child_roadmap_items SET ""EnrollmentId"" = 2 WHERE ""Id"" = 5", sql);
    }
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignmentTests"`
Expected: FAIL — `SeedInserts_Match…` báo thiếu seed cho `child_roadmap_enrollments`; test mới báo không tìm thấy file `100_…`.

- [ ] **Step 3: Write minimal implementation**

`Seed-Database.ps1`:
- Dòng sắp xếp: đổi `Sort-Object Name)` ở dòng `$seedFiles = @(Get-ChildItem … | Sort-Object Name)` thành sắp theo số thứ tự đứng đầu tên file:
```powershell
    $seedFiles = @(Get-ChildItem -LiteralPath $SeedDirectory -Filter "*.sql" -File |
        Sort-Object { if ($_.Name -match '^(\d+)_') { [int]$Matches[1] } else { [int]::MaxValue } }, Name)
```
- Mẫu tên file: đổi `'^(?<order>\d{2})_(?<table>[a-z][a-z0-9_]*)\.sql$'` thành `'^(?<order>\d{2,3})_(?<table>[a-z][a-z0-9_]*)\.sql$'`; sửa thông báo lỗi tương ứng thành `'<STT-2-3-chu-so>_<ten_bang>.sql'`.
- Cập nhật câu mô tả ở phần `.DESCRIPTION` thành `"<thu-tu-2-3-chu-so>_<ten-bang>.sql"`.
(Đọc 20 dòng quanh các vị trí này trước khi sửa để giữ đúng khoảng trắng.)

`Database/Seed/100_child_roadmap_enrollments.sql`:
```sql
-- 100. child_roadmap_enrollments (2): đăng ký lộ trình mẫu của bé, khớp các truyện đã chép từ bộ 5 ở 47_child_roadmap_items.sql.
-- Bé An (Id 1, parent_demo1): bước Id 4 đang chờ vì bé còn đang đọc truyện khác -> NotStarted.
-- Bé Chi (Id 3, parent_demo2): bước Id 5 đang mở -> InProgress.
INSERT INTO child_roadmap_enrollments (
    "Id", "ChildProfileId", "ReadingRoadmapId", "Status", "EnrolledByUserId", "EnrolledAt", "StartedAt",
    "CompletedAt", "CancelledAt", "CancelledByUserId", "CreatedAt", "IsDeleted"
)
VALUES
    (1, 1, 5, 'NotStarted', 2, NOW() - INTERVAL '3 days', NULL, NULL, NULL, NULL, NOW() - INTERVAL '3 days', false),
    (2, 3, 5, 'InProgress', 3, NOW() - INTERVAL '4 days', NOW() - INTERVAL '1 day', NULL, NULL, NULL, NOW() - INTERVAL '4 days', false)
ON CONFLICT ("Id") DO NOTHING;

-- Gắn các bước đã chép từ bộ 5 vào đăng ký (47_ nạp trước file này).
UPDATE child_roadmap_items SET "EnrollmentId" = 1 WHERE "Id" = 4 AND "EnrollmentId" IS NULL;
UPDATE child_roadmap_items SET "EnrollmentId" = 2 WHERE "Id" = 5 AND "EnrollmentId" IS NULL;
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SeedDataAlignmentTests"`
Expected: PASS (bao gồm ca kiểm số bảng seed khớp model).
Nếu có PostgreSQL local được phép dùng: chạy `Database/Seed-Database.ps1` để xác nhận nạp đủ 100 file; nếu không, ghi rõ "chưa nạp seed thật" trong báo cáo.

---

### Task 7: Tài liệu test API, build và test toàn bộ

**Việc này làm gì (nói dễ hiểu):**
Viết trang hướng dẫn test các API đăng ký lộ trình theo template của dự án để người test bấm theo từng ca, rồi build và chạy toàn bộ test để chắc không làm hỏng chỗ khác.

**Cần thêm / còn thiếu:**
- Đã có: `docs/api/_template-api-test-guide.html`, tài khoản seed (`parent_demo1` Id 2, `parent_demo2` Id 3, `moderator_demo1` Id 11).
- Cần thêm: `docs/api/dang-ky-lo-trinh-api-test-guide.html` (thư mục `docs/api` bị `.gitignore` nhưng file vẫn tạo trên máy, giống file 2A).
- Còn thiếu / ngoài phạm vi: test API của spec 3.

**Files:**
- Create: `docs/api/dang-ky-lo-trinh-api-test-guide.html` (copy từ template)

- [ ] **Step 1: Copy the template and rename storage keys**

Run (Bash): `cp docs/api/_template-api-test-guide.html docs/api/dang-ky-lo-trinh-api-test-guide.html && sed -i 's/TEMPLATE-guide-vars/dang-ky-lo-trinh-guide-vars/g; s/TEMPLATE-guide-checks/dang-ky-lo-trinh-guide-checks/g' docs/api/dang-ky-lo-trinh-api-test-guide.html`

- [ ] **Step 2: Fill the data section only** (theo CLAUDE.md mục 13: chỉ sửa `<title>`, `<header>`, `#chung` và phần dữ liệu tới `HẾT PHẦN DỮ LIỆU`)

Nội dung, đối chiếu lại với seed và code đã làm trước khi điền mã HTTP / message:
- `#chung`: tài khoản `parent_demo1` (Id 2, con Bé An Id 1), `parent_demo2` (Id 3, con Bé Chi Id 3); seed: đăng ký 1 (Bé An, bộ 5, `NotStarted`, truyện 10 ở bước Id 4) và đăng ký 2 (Bé Chi, bộ 5, `InProgress`, truyện 6 ở bước Id 5); id kế tiếp của đăng ký là `3`; migration `AddChildRoadmapEnrollments` và 100 file seed.
- Task "Danh sách và chi tiết": `GET /api/v1/ChildRoadmap/1/enrollments` (parent_demo1) → 1 mục, `status "NotStarted"`, `roadmapId 5`, `targetAge 9`, `skills [Inconsistency]`, `totalCount 1`, `completedCount 0`; `?status=inprogress` → rỗng; `?status=Nope` → 400 `"Trạng thái không hợp lệ."`; `GET /api/v1/ChildRoadmap/3/enrollments/2` (parent_demo2) → `stories` gồm truyện 6 `Open`; đăng ký của bé khác trong URL → 404; người lạ → 403; không token → 401.
- Task "Chép bộ tạo đăng ký": `POST /api/v1/RoadmapLibrary/1/copy` với `{ "childProfileIds": [1], "position": "End" }` (parent_demo1) → kiểm `children[0].enrollmentId` (= `<NEW_ID>`, mặc định 3) và `GET …/enrollments` có thêm một đăng ký; chép lại cùng bộ → `children[0].skipCode "already_enrolled"` / `"Bé đang học lộ trình này rồi."`; ghi chú truyện bộ 1 là truyện phụ huynh trong seed nên có thể `Skipped` — nếu vậy dùng bộ 5 với bé chưa đăng ký (Bé Bình Id 2) và ghi rõ kết quả thật.
- Task "Hủy đăng ký": `POST /api/v1/ChildRoadmap/3/enrollments/2/cancel` (parent_demo2) → 200, `status "Cancelled"`, `removedCount 1`; hủy lần hai → 409 `"Lộ trình này đã hoàn thành hoặc đã hủy nên không hủy được nữa."`; người lạ → 403; không token → 401. Ghi rõ test hủy làm đổi dữ liệu (chạy sau cùng).
- Task SQL: `(SQL)` kiểm bảng `child_roadmap_enrollments` có 2 dòng seed, cột `EnrollmentId` của `child_roadmap_items` dòng 4 và 5, unique index chỉ còn đăng ký đang mở.

- [ ] **Step 3: Verify in the browser**

Mở file trong Browser pane: không lỗi console, số API / test case hiển thị đúng, vài request JSON dựng đúng tài khoản / URL / body.

- [ ] **Step 4: Full build and test**

Run: `dotnet build StoryPlatform.sln`
Expected: Build succeeded, 0 error.
Run: `dotnet test StoryPlatform.sln`
Expected: toàn bộ PASS. Nếu có test ngoài phạm vi fail, ghi lại kèm kết quả và kiểm xem có phải do thay đổi này không (đặc biệt `EndpointAuthorizationMatrixTests`, các test kiểm migration, và `ChildRoadmapSchemaModelTests`).

- [ ] **Step 5: Verify the working tree**

Run: `git status` và `git diff --stat`
Expected: chỉ các file trong plan này (cộng migration sinh ra) thay đổi; không có file rác.
