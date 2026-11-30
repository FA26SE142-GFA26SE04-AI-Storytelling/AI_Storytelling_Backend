# Hết lượt đọc thư viện thì kích hoạt ngay chu kỳ đã trả tiền — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Phụ huynh Gói Đọc đã hết lượt đọc thư viện và đã trả tiền gia hạn thì bé đọc tiếp được ngay. Chu kỳ đang chờ được kích hoạt lúc thanh toán xong, hoặc lúc bé mở truyện chạm giới hạn.

**Architecture:** Thêm một thao tác `ActivateNextCycleIfLibraryExhaustedAsync` trong `SubscriptionService`. Thao tác này chạy trong giao dịch của nơi gọi, dưới khóa `userId`. Gọi nó từ nhánh gia hạn sớm của `ApplyMonthlyPlanAsync`, và từ `ChildReadingService.EnsureWeeklyLibraryAllowanceAsync` ngay trước khi báo hết lượt. Thêm hàm đếm dùng chung `IPlanUsageService.CountLibraryUsageAsync`. Frontend sửa câu xác nhận gia hạn.

**Tech Stack:** .NET 10, EF Core (PostgreSQL), xUnit; Next.js, TypeScript, Vitest.

**Spec:** `docs/superpowers/specs/2026-11-30-activate-next-cycle-when-library-exhausted-design.md`.

## Global Constraints

- Nhánh `feat/activate-next-cycle-when-exhausted` đã có ở cả hai repo. Codex không tạo branch, không commit, không push.
- Không đổi API, DTO, schema. Không migration.
- Không kích hoạt khi chu kỳ đang chạy còn lượt. Không đổi luật nâng gói, mức Miễn phí, thông báo hết lượt khi chưa gia hạn.
- Thao tác kích hoạt không tự mở giao dịch DB. Phải lấy khóa `userId` rồi đọc lại trạng thái sau khi có khóa.
- Test cũ hỏng vì luật mới thì dừng và báo, không sửa kỳ vọng.
- Không đọc `appsettings.*.json`, `.env`.

Task 1 làm trước Task 2 (cùng repo Backend). Task 3 (Frontend) chạy song song được với Task 1–2. Task 4 do Claude làm.

---

### Task 1: Backend — thao tác kích hoạt sớm và dùng nó khi thanh toán

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh trả tiền gia hạn Gói Đọc lúc đã dùng hết lượt đọc thư viện, hệ thống dừng chu kỳ cũ và bắt đầu chu kỳ vừa mua ngay lập tức, với đủ số lượt mới. Nếu lúc trả tiền vẫn còn lượt thì vẫn xếp chu kỳ mới chạy sau như trước, để phụ huynh không mất ngày nào.

**Cần thêm / còn thiếu:**
- Đã có:
  - `SubscriptionService.ApplyPaidTransactionAsync`: giao dịch DB và khóa `userId`, `IsAlreadyAppliedAsync`, `AdvanceCyclesAsync`.
  - Nhánh gia hạn sớm và đoạn "dời nối tiếp" khi nâng gói trong `ApplyMonthlyPlanAsync`.
  - `IPlanBenefitService.GetForUserAsync` (đã gồm hạn mức riêng của Admin).
  - Các hàm đếm của `IPlanUsageService`.
  - Câu lệnh `switch` theo `LibraryLimitRule` trong `TokenQuotaService.BuildQuotaAsync`.
- Cần thêm:
  - `IPlanUsageService.CountLibraryUsageAsync(ownerUserId, benefits)`.
  - `ISubscriptionService.ActivateNextCycleIfLibraryExhaustedAsync(userId, now)` theo spec mục 4.1, 4.2, 4.4.
  - Gọi thao tác này trong nhánh gia hạn sớm, sau khi tạo chu kỳ `Scheduled`.
  - Phụ thuộc DI mới cho `SubscriptionService`.
- Còn thiếu / ngoài phạm vi: kích hoạt khi bé mở truyện (Task 2); Frontend (Task 3).

**Files:**
- Modify:
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/Interfaces/IPlanUsageService.cs`
  - `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanUsageService.cs`
  - `src/Core/StoryPlatform.Application/Features/Payments/Interfaces/ISubscriptionService.cs`
  - `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs`
  - `src/Core/StoryPlatform.Application/DependencyInjection.cs`, chỉ khi cần
  - `TokenQuotaService.cs`, không bắt buộc: chỉ đổi sang hàm đếm chung, không đổi hành vi
- Test:
  - `tests/StoryPlatform.UnitTests/Features/Payments/SubscriptionServiceTests.cs`
  - `tests/StoryPlatform.UnitTests/Features/PlanBenefits/PlanUsageServiceTests.cs` (cho hàm đếm chung)

- [ ] **Step 1: Test fail.** Bảy test của `SubscriptionServiceTests` ở spec mục 8, và một test cho `CountLibraryUsageAsync` với từng quy tắc. Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~SubscriptionService|FullyQualifiedName~PlanUsage"` phải FAIL hoặc không biên dịch được.
- [ ] **Step 2: Implement.** Kiểm cách `AcquireTransactionLockAsync` hiện thực trong `UnitOfWork` để chắc rằng gọi lại cùng khóa trong một giao dịch không tự chặn chính nó.
- [ ] **Step 3: Chạy** filter ở Step 1 phải PASS. Sau đó chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Payment|FullyQualifiedName~Subscription|FullyQualifiedName~TokenQuota|FullyQualifiedName~PlanBenefit"` phải PASS. `dotnet build StoryPlatform.sln` phải 0 lỗi.

---

### Task 2: Backend — kích hoạt khi bé mở truyện chạm giới hạn

**Việc này làm gì (nói dễ hiểu):**
Khi bé bấm mở một truyện thư viện mà gia đình đã hết lượt, trước khi báo "đã hết lượt", hệ thống xem phụ huynh đã trả tiền gia hạn chưa. Nếu đã trả, chu kỳ mới bắt đầu ngay và bé đọc được luôn. Cách này cũng tự sửa cho các tài khoản đã lỡ mua trước khi có luật mới.

**Cần thêm / còn thiếu:**
- Đã có:
  - `ChildReadingService.StartAsync`: giao dịch, khóa tài khoản và khóa truyện.
  - `EnsureWeeklyLibraryAllowanceAsync`: đếm lượt và ném `ForbiddenException` với câu cố định.
  - Thao tác kích hoạt từ Task 1.
- Cần thêm: gọi kích hoạt trước khi ném lỗi theo spec mục 4.3b. Nếu đã kích hoạt thì lấy lại quyền lợi, đếm lại và cho mở truyện. Thêm phụ thuộc `ISubscriptionService`.
- Còn thiếu / ngoài phạm vi: Frontend (Task 3).

**Files:**
- Modify:
  - `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs`
  - `DependencyInjection.cs`, chỉ khi cần
- Test:
  - `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildReadingLibraryLimitTests.cs`
  - Một integration test theo spec mục 8, đặt trong file test có sẵn của `tests/StoryPlatform.IntegrationTests`

- [ ] **Step 1: Test fail.** Ba unit test ở spec mục 8 và một integration test. Chạy `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~ChildReadingLibraryLimit"` phải FAIL.
- [ ] **Step 2: Implement.**
- [ ] **Step 3: Chạy**:
  - `dotnet build StoryPlatform.sln` → 0 lỗi.
  - `dotnet test tests/StoryPlatform.UnitTests` → pass.
  - `dotnet test tests/StoryPlatform.IntegrationTests` → pass. Nếu sandbox báo `Cannot open log for source '.NET Runtime'` thì ghi lại; Claude sẽ tự chạy.

---

### Task 3: Frontend — câu xác nhận gia hạn nói đúng lúc bắt đầu

**Việc này làm gì (nói dễ hiểu):**
Trước khi trả tiền gia hạn Gói Đọc, phụ huynh đọc được đúng điều sẽ xảy ra. Nếu đã hết lượt đọc, câu xác nhận ghi gói mới bắt đầu ngay. Nếu còn lượt, câu ghi gói mới bắt đầu sau ngày hết hạn, kèm lời hứa rằng hết lượt sớm thì gói mới sẽ bắt đầu ngay.

**Cần thêm / còn thiếu:**
- Đã có: `action()` trong `PaymentSection.tsx`, với `quota.plan`, `quota.nextPlan`, `quota.benefits` và `quota.newLibraryStoriesUsed`.
- Cần thêm: hai câu ở spec mục 5.1.
- Còn thiếu / ngoài phạm vi: thông báo trên màn hình của bé (không đổi).

**Files** (tính từ `AI_Storytelling_Frontend/src`):
- Modify: `app/features/account/PaymentSection.tsx`
- Test: `tests/unit/account/paymentSectionLibraryLimit.test.tsx`

- [ ] **Step 1: Test fail.** Hai test ở spec mục 8 phần Frontend. Chạy `npm test -- tests/unit/account` phải FAIL.
- [ ] **Step 2: Implement.** Kiểm tên trường thật trong type `MyQuotaDto` của Frontend.
- [ ] **Step 3: Chạy** `npm test`: chỉ được fail `coreCompletion.test.ts`. `npm run build` nếu lỗi Google Fonts trong sandbox thì ghi lại.

---

### Task 4 (Claude): Review, kiểm chứng, tài liệu

- [ ] **Step 1:** `git status`, `git diff` ở hai repo, đối chiếu spec. Đặc biệt kiểm khóa, giao dịch, đọc lại sau khóa, và không kích hoạt khi còn lượt.
- [ ] **Step 2:** Tự chạy mọi lệnh ở spec mục 8.
- [ ] **Step 3:** Cập nhật tài liệu theo spec mục 9.
