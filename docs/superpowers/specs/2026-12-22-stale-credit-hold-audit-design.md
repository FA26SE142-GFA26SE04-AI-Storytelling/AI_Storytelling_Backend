# Worker trả lượt giữ quá hạn: ghi nhật ký đúng và báo cho phụ huynh

Ngày: 22/12/2026. Phát hiện khi chạy local ca "Worker dọn lượt đang giữ quá hạn" trong `docs/api/credit-token-impact-api-test-guide.html` (Task 7).

## 1. Lý do

Mỗi 15 phút, `SubscriptionCycleWorker` gọi `TokenQuotaService.ReleaseStaleHoldsAsync` để chốt lượt AI đang giữ của các truyện bỏ dở quá `StaleCreditHoldDays` (mặc định 7 ngày). Tuỳ trường hợp, lượt được trả về hoặc bị trừ hẳn. Sau khi chốt, worker:

- ghi nhật ký cho từng lượt: `StoryCreditHoldReleased` nếu lượt được trả, `StoryCreditHoldSettled` nếu lượt bị trừ;
- gửi thông báo `StoryCreditReleased` cho người có lượt được trả.

**Quan sát trên local (DB vừa seed, Core API ở nhánh main sau PR #354):**

- Lượt 4 của truyện 2006 (parent_demo2, job dàn ý lỗi hệ thống) đã được trả trong DB: `Settlement = Refunded`, có `RefundedAt`, và `totalRemaining` của phụ huynh tăng từ 0 lên 1.
- Nhưng nhật ký lại ghi `StoryCreditHoldSettled` với `AfterState = {"consumedAt":null,"refunded":false,...}`. Giao diện Admin vì vậy hiện "Trừ lượt AI của truyện bỏ dở".
- Phụ huynh không nhận được thông báo `StoryCreditReleased`.

**Nguyên nhân:**

- `ReleaseStaleHoldsAsync` đọc danh sách `held` bằng `FindHeldStoryUsagesAsync`, rồi gọi `SettleStoryCreditAsync(_unitOfWork, storyId, ct)`.
- Hàm này lại gọi `FindHeldStoryUsagesAsync` lần nữa để có danh sách riêng, rồi đặt `RefundedAt` / `ConsumedAt` trên danh sách đó.
- `GenericRepository.FindAsync` đọc bằng `AsNoTracking()`, nên hai lần đọc trả về hai bộ đối tượng khác nhau.
- Danh sách `held` của worker vì vậy không bao giờ có `RefundedAt` hay `ConsumedAt`. Hệ quả:
  - mọi lượt đều rơi vào nhánh `StoryCreditHoldSettled`, với `consumedAt = null` và `refunded = false`;
  - danh sách `refunded` luôn rỗng, nên không gửi thông báo nào.

Unit test hiện có (`Sweep_AbandonedHoldOlderThanTheLimit_IsRefundedNotifiedAndAudited` trong `TokenQuotaServiceTests.cs`) vẫn pass. Lý do là `InMemoryUnitOfWork` trả về cùng một đối tượng cho mọi lần đọc, nên không tái hiện được `AsNoTracking`.

**Ảnh hưởng thật:**
- Phụ huynh hoặc Creator không biết mình đã được trả lượt.
- Admin đọc nhật ký sẽ hiểu ngược: lượt được trả nhưng nhật ký ghi là đã trừ.
- Với lượt bị trừ thật, nhật ký vẫn ghi `consumedAt = null`, tức là thiếu thời điểm trừ.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Lượt được trả: nhật ký `StoryCreditHoldReleased` có `refundedAt` thật, và người dùng nhận đúng một thông báo `StoryCreditReleased` cho mỗi truyện, với `credits` bằng tổng `Amount` của các lượt được trả.
- Lượt bị trừ: nhật ký `StoryCreditHoldSettled` có `consumedAt` thật và `refunded = false`.
- Có test chạy trên PostgreSQL thật, với repository thật, để tái hiện lỗi này.

**Không làm**
- Không đổi quy tắc trả hay trừ lượt (`AbandonOutcomeAsync`, `SettleHeldAsync`).
- Không đổi điều kiện chọn truyện quá hạn: ngưỡng thời gian, truyện đang bận, khoá truyện.
- Không đổi `GenericRepository` (bỏ `AsNoTracking` sẽ ảnh hưởng mọi nơi đọc dữ liệu).
- Không đổi tên action, `EntityType`, nội dung `BeforeState`, hay payload thông báo, trừ việc điền đúng giá trị.
- Không sửa các nơi gọi `SettleStoryCreditAsync` hoặc `ReleaseStoryCreditAsync` khác. Đã rà: không nơi nào đọc lại `RefundedAt` / `ConsumedAt` của danh sách mình giữ sau khi chốt.

**Phản mục tiêu**
- Không được trả hoặc trừ một lượt hai lần. Ví dụ: không gọi chốt hai lần, không cộng lô bằng tay ở worker.
- Không được gửi thông báo trả lượt cho lượt bị trừ.
- Không được để thông báo hoặc nhật ký được commit khi phần chốt lượt bị rollback (giữ nguyên trong cùng transaction như hiện nay).

## 3. Phương án đã chọn

Worker chốt đúng những đối tượng mà nó đã đọc và kiểm tra.

- Thêm một overload tĩnh trong `TokenQuotaService.AiBudget.cs`:
  ```csharp
  public static async Task<StoryCreditSettlement> SettleStoryCreditAsync(
      IUnitOfWork unitOfWork, int storyId, IReadOnlyList<CreditUsage> held, CancellationToken ct)
  ```
  Overload này gọi `SettleHeldAsync(unitOfWork, held, h => AbandonOutcomeAsync(unitOfWork, storyId, h, ct), ct)` với chính danh sách `held` được truyền vào.
- Overload cũ `SettleStoryCreditAsync(IUnitOfWork, int, CancellationToken)` giữ nguyên hành vi, nhưng gọi overload mới với `await FindHeldStoryUsagesAsync(...)`, để chỉ còn một đường chốt.
- Trong `ReleaseStaleHoldsAsync`, thay `await SettleStoryCreditAsync(_unitOfWork, storyId, cancellationToken);` bằng lời gọi overload mới, truyền `held`.
- `SettleHeldAsync` và `RefundUsagesAsync` đã đặt `ConsumedAt` / `RefundedAt` / `Settlement` thẳng trên các đối tượng được truyền vào và gọi `Update(...)`. Vì vậy sau khi chốt, `held` của worker có giá trị thật, và đoạn ghi nhật ký cùng thông báo phía sau chạy đúng mà không cần sửa.

**Phương án đã loại**
- *Đọc lại các lượt theo Id sau khi chốt:* tốn thêm một truy vấn, và vẫn để worker kiểm tra trên một bộ đối tượng nhưng chốt trên bộ khác.
- *Dùng `StoryCreditSettlement` (chỉ có số lượng) để suy ra lượt nào được trả:* không biết được lượt cụ thể khi truyện có nhiều lượt vừa trả vừa trừ (`AbandonOutcome.Charge` trả lượt không ngân sách và trừ lượt có ngân sách).
- *Bỏ `AsNoTracking` trong repository:* thay đổi rộng, ngoài phạm vi.

## 4. Quy tắc nghiệp vụ

1. Với mỗi lượt trong `held` sau khi chốt:
   - `RefundedAt != null` → ghi `StoryCreditHoldReleased`, `AfterState.refundedAt` = giá trị thật.
   - Ngược lại (lượt bị trừ, `ConsumedAt != null`) → ghi `StoryCreditHoldSettled`, `AfterState.consumedAt` = giá trị thật, `refunded = false`.
2. Thông báo `StoryCreditReleased`: mỗi người dùng có ít nhất một lượt được trả trong truyện nhận đúng một thông báo cho truyện đó, `credits` = tổng `Amount` các lượt được trả của người đó. Lượt bị trừ không tạo thông báo.
3. Số truyện được xử lý (giá trị trả về) không đổi.

## 5. File cần sửa

- `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.AiBudget.cs`: thêm overload, cho overload cũ gọi overload mới.
- `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs`: `ReleaseStaleHoldsAsync` truyền `held` vào overload mới.
- Test mới: `tests/StoryPlatform.IntegrationTests/Postgres/StaleCreditHoldPostgresTests.cs` (xem mục 7).
- `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`: chỉ thêm test nếu cần (mục 7). Không sửa kỳ vọng test cũ.

## 6. Trường hợp biên

| Trường hợp | Kỳ vọng |
|---|---|
| Truyện có 1 lượt ngân sách, job dàn ý/nội dung gần nhất lỗi do hệ thống | Trả lượt; nhật ký `StoryCreditHoldReleased` có `refundedAt`; 1 thông báo `credits = 1` |
| Truyện có 1 lượt ngân sách, AI đã tạo nội dung (job gần nhất thành công) | Trừ lượt; nhật ký `StoryCreditHoldSettled` có `consumedAt` khác null; không thông báo |
| Truyện có 1 lượt ngân sách và 1 lượt không ngân sách, outcome `Charge` | Lượt không ngân sách được trả (Released + thông báo `credits` = Amount của nó), lượt ngân sách bị trừ (Settled có `consumedAt`) |
| Truyện còn job Pending/Processing | Bỏ qua như cũ, không nhật ký, không thông báo |
| Chạy worker lần hai | Không xử lý lại, không nhật ký hay thông báo trùng |
| Không có `_auditLogWriter` hoặc `_notifications` (null) | Vẫn chốt lượt như cũ, không lỗi |

## 7. Test cần viết (viết trước, chạy thấy fail rồi mới sửa)

**Integration test trên PostgreSQL thật** (bắt buộc; đây là test duy nhất tái hiện được lỗi): file mới `tests/StoryPlatform.IntegrationTests/Postgres/StaleCreditHoldPostgresTests.cs`.
- Dùng `[PostgresFact]` và `AuthoringGuidePostgresFixture` giống `SubscriptionPostgresTests.cs`. Tạo `UnitOfWork(context)` thật và `new TokenQuotaService(uow, audit.Object, notifications: notifications.Object)`, với `audit` và `notifications` là fake viết tay ghi lại lời gọi (dự án IntegrationTests không có Moq; theo cách `SubscriptionPostgresTests` dùng `NoNotifications`).
- Dữ liệu tối thiểu: một phụ huynh, một lô lượt còn hạn, một truyện Parent, một `CreditUsage` `StoryRequest` đang giữ (có `TokenBudget`, `LotId` trỏ lô).
  - `CreatedAt` / `UpdatedAt` của lượt và truyện lùi 8 ngày.
  - Một `StoryGenerationJob` `GenerateOutline` ở trạng thái `Failed`, `FailureSource = System`.
- Test 1: `ReleaseStaleHolds_SystemFailure_LogsReleasedAndNotifies`.
  - Gọi `ReleaseStaleHoldsAsync(DateTime.UtcNow, TimeSpan.FromDays(7))`, kết quả = 1.
  - Đọc lại từ DB: lượt có `RefundedAt` và `Settlement = Refunded`; lô được cộng lại.
  - `audit.Verify(... "StoryCreditHoldReleased" ...)` đúng 1 lần, `AfterState` có `refundedAt` khác null.
  - `audit.Verify(... "StoryCreditHoldSettled" ...)` 0 lần.
  - `notifications.Verify(CreateAsync(userId, StoryCreditReleased, json chứa "credits":1, ...))` đúng 1 lần.
  - **Trước khi sửa, test này phải fail** (nhật ký Settled và không có thông báo).
- Test 2: `ReleaseStaleHolds_AiProducedContent_LogsSettledWithConsumedAt`.
  - Job gần nhất `Completed` (AI đã tạo), các điều kiện khác như test 1.
  - DB: lượt có `ConsumedAt` và `Settlement = AbandonedCharged`.
  - Nhật ký `StoryCreditHoldSettled` có `AfterState.consumedAt` khác null; không có thông báo.
  - Trước khi sửa: fail vì `consumedAt` null.

Để kiểm `AfterState`, có thể dùng `It.Is<object?>(o => JsonSerializer.Serialize(o).Contains(...))`, hoặc callback lưu tham số.

**Unit test:** giữ nguyên các test `Sweep_*` hiện có; tất cả phải pass. Không đổi `InMemoryUnitOfWork`.

**Lệnh chạy**
- `dotnet build StoryPlatform.slnx`
- `dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota"`
- `dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~StaleCreditHoldPostgresTests"`: cần biến môi trường `STORYPLATFORM_TEST_PG`. Thiếu biến này thì test bị skip, và phải báo rõ là chưa chạy được.
- Cuối cùng chạy toàn bộ `dotnet test tests/StoryPlatform.UnitTests`.

## 8. Tài liệu cần cập nhật (Claude làm sau khi review)

`docs/api/credit-token-impact-api-test-guide.html`, Task 7:
- đổi dòng "LỖI: nhật ký và thông báo khi worker trả lượt" thành ca `ok`, với kết quả nhật ký `StoryCreditHoldReleased` và thông báo;
- chạy lại ca này trên local để kiểm.

## 9. Ràng buộc

- Giữ mọi thao tác trong transaction và khoá truyện hiện có. Không đổi thứ tự khoá (truyện trước, tài khoản sau trong `RefundUsagesAsync`).
- Không commit, không push. Không đọc hoặc in `appsettings.*.json`, `.env` hay chuỗi kết nối. Chuỗi kết nối test lấy từ biến môi trường, không ghi vào file.
- Code theo quy ước hiện có: comment tiếng Việt ngắn, không thêm thư viện.
