# Credit Settlement Follow-ups Implementation Plan

**Goal:** Hoàn thiện 4 điểm ở mục 13 của spec: nguồn lỗi và mở lại dàn ý, giới hạn khi lượt đã trừ, trả lượt khi gói hết hạn, chi phí của lần xác định nguồn lỗi.

**Architecture:** Giữ nguyên cấu trúc hiện có. Mọi quy tắc lượt nằm trong `TokenQuotaService`; nguồn lỗi nằm trong `BlockedContentAttributor`; web đọc `GET ai-budget` và nguồn lỗi trong tiến trình.

**Tech Stack:** .NET 10, EF Core, xUnit, Moq; Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-15-credit-settlement-by-failure-source-design.md`, mục 13.

Người thực hiện: Claude (người dùng cho phép trong tin nhắn duyệt ngày 16/12/2026). Không commit.

## Global Constraints

- Không migration mới, không đổi ngưỡng an toàn, 250.000 token, 5 lỗi, 60 phút. Gia hạn lượt: 7 ngày, một lần.
- Không sửa kỳ vọng của test cũ ngoài các ca job nội dung với dàn ý không sửa tay trong `BlockedContentAttributorTests`.
- Nội dung bị chặn không bao giờ thành phiên bản hiện hành.

## Review Focus

- Truyện có lượt `Completed` hoặc `ToppedUp` mới hơn một lượt `AbandonedCharged` cũ: không mở lại lượt cũ.
- Truyện đã từ chối hoặc dàn ý đầu bị chặn do người dùng: không cho dùng thêm lượt.
- Bấm thử lại học liệu trùng khoá: không tính thêm lần.
- Lô gốc còn lượt thừa đã hết hạn: không sống lại khi trả lượt.
- Dàn ý sửa hai lần liên tiếp: so với phiên bản AI viết, không so với lần sửa trước.

## Task 1: Nguồn lỗi bước nội dung và chi phí

Files: `AiUsageContext.cs`, `BlockedContentAttributor.cs`, `StoryAiTokenRecorder.cs`; test `BlockedContentAttributorTests`, `StoryAiTokenRecorderTests`.

- `AiUsageContext.Begin(int storyId, int? jobId, bool excludedFromBudget = false)`, `static bool ExcludedFromBudget`.
- Job `GenerateContent`: chỉ quét phần dàn ý `HumanEdited` khác phiên bản AI gần nhất trước đó.

## Task 2: Mở lại dàn ý

Files: `OutlineService.cs`; test `OutlineServiceTests`.

- `EditAsync` nhận dàn ý đã duyệt khi đủ điều kiện ở 13.1; không đổi chữ nào: `409 OUTLINE_NOT_CHANGED`.

## Task 3: Giới hạn khi lượt đã trừ

Files: `TokenQuotaService(.AiBudget).cs`, `ContentGenerationService.LearningRetry.cs`, `.Repair.cs`; test `TokenQuotaServiceTests`, `LearningBatchPersistenceTests`.

- `FindCurrentBudgetedAsync`: lượt đang giữ, hoặc lượt chưa trả mới nhất là `AbandonedCharged` của truyện còn ở `Draft`/`OutlineReview` và không bị chặn do người dùng ở dàn ý đầu.
- `EnsureArtifactRetryAllowedAsync(IUnitOfWork, int storyId, DateTime now, CancellationToken)`; `MaxArtifactRetries = 5`.

## Task 4: Trả lượt khi gói hết hạn

Files: `CreditSource.cs`, `TokenQuotaService*.cs`, `StoryAiBudgetDto.cs`, `AIStoryInputService.cs`, `GrayZoneWorkflowService.cs`, hai finalizer, `RevenueStatisticsService.cs`, `AdminStatisticsService.Creators.cs`; test tương ứng.

- `ReleaseStoryCreditAsync(IUnitOfWork, int storyId, CancellationToken, bool extendExpired = false)`.
- `StoryAiBudgetDto.RefundUsableUntil` (UTC, null khi không hết hạn hoặc không được trả).

## Task 5: Web

Files theo mục 13.6. Xem trên trình duyệt bằng API giả.

## Task 6: Tài liệu và kiểm tra toàn bộ

- Build solution, unit test, integration test, AI test; web test, lint, build.
