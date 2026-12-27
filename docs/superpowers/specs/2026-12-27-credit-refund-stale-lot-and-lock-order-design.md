# Thiết kế: hoàn lượt AI đúng số dư và thống nhất thứ tự khoá

Ngày: 2026-12-27. Phạm vi: chỉ Backend (`AI_Storytelling_Backend`). Trạng thái: đã duyệt và code xong ngày 2026-12-27 trên nhánh `fix/credit-refund-stale-lot`.

Căn cứ: code `origin/main` tại `06b158c6`. Phải code trên nhánh mới tách từ `origin/main`; nhánh `fix/admin-stats-misleading` cũ hơn ở phần lượt.

## 1. Lý do

### 1.1 Hoàn lượt làm sai số dư (đã tái hiện)

`TokenQuotaService.RefundUsagesAsync` khoá theo tài khoản rồi đọc lô bằng `GetByIdAsync`. Hàm này dùng `DbSet.FindAsync`, nên nếu lô đã được đọc hoặc sửa trước đó trong cùng `DbContext` thì trả về **bản trong bộ nhớ**, không đọc lại database. Sau đó `Remaining` cũ được cộng thêm và ghi đè số dư thật.

Ví dụ đã chạy bằng test (lô có 5 lượt):

| Bước | Số dư đúng | Thực tế |
|---|---|---|
| Truyện A giữ 1 lượt, bắt đầu gọi AI | 4 | 4 |
| Truyện B (request khác) giữ 1 lượt cùng lô | 3 | 3 |
| Truyện A lỗi, hoàn 1 lượt trong cùng request | **4** | **5** |

Hoàn bằng `DbContext` mới thì ra đúng 4.

Nơi có thể gặp:
- `CreatorManualLearningService` và `CreatorManualListeningService`: giữ lượt, gọi AI, lỗi thì hoàn, tất cả trong một request.
- `ReleaseStaleHoldsAsync`: một `DbContext` xử lý lần lượt nhiều truyện, nên lô của truyện trước còn trong bộ nhớ.

Sai lệch có thể theo cả hai chiều. Nếu giữa hai bước có một lượt khác được **hoàn** vào cùng lô thì người dùng bị mất lượt.

`RefundLockedSubmissionAsync` (lượt gửi duyệt) đã đọc thẳng database đúng cách. Chỉ `RefundUsagesAsync` còn sót.

### 1.2 Thứ tự khoá ngược nhau (suy ra từ code, chưa tái hiện)

| Thao tác | Thứ tự khoá |
|---|---|
| Thử lại, sinh lại, duyệt dàn ý, thử lại nội dung, bỏ truyện, job lỗi, dọn lượt treo | truyện → tài khoản |
| `TopUpStoryAiBudgetAsync` (dùng thêm 1 lượt) | **tài khoản → truyện** |

Hai thao tác trên cùng truyện chạy cùng lúc có thể chờ nhau. PostgreSQL sẽ huỷ một transaction (`40P01`) và người dùng thấy lỗi 500. Transaction bị huỷ được rollback nên không mất lượt.

## 2. Mục tiêu

1. Hoàn lượt luôn cộng vào số dư đang có trong database, đọc **sau khi** đã khoá tài khoản.
2. Mọi thao tác khoá cả truyện và tài khoản trả lượt đều khoá truyện trước, tài khoản sau.

## 3. Không làm

- Không ghi chi phí AI của Tale. Phần đó có spec riêng.
- Không đổi quy tắc trả, giữ, trừ lượt; không đổi ngân sách token, API, DTO, schema hay frontend.
- Không đổi `GetByIdAsync` của `GenericRepository`. Nhiều luồng khác dựa vào hành vi này.
- Không sửa số dư đã sai trong quá khứ. Xem mục 9.
- Không tách không gian khoá của tài khoản và truyện. Hai loại đang dùng chung dãy số, nên truyện số 5 và tài khoản số 5 dùng chung một khoá. Trường hợp trùng số vẫn có thể gây chờ hoặc deadlock hiếm. Muốn tách phải đổi đồng thời luồng thanh toán, chi trả và xét cấp nhà sáng tạo.

## 4. Phản mục tiêu (sửa xong mà xảy ra là sai)

- Hoàn hai lượt cùng một lô trong một lần gọi mà chỉ cộng một.
- Lượt đã trừ hoặc đã trả được trả thêm lần nữa.
- Lô hết hạn được hồi sinh, hoặc quy tắc gia hạn `RefundGrace` thay đổi.
- Bấm "dùng thêm 1 lượt" hai lần mà mất hai lượt.

## 5. Phương án cho lỗi hoàn lượt

| Phương án | Đánh giá |
|---|---|
| **A. Đọc lô bằng `FirstOrDefaultAsync` sau khi khoá, mỗi lô đọc một lần** | **Chọn.** Sửa một chỗ, bao hết các nơi gọi, giống cách `RefundLockedSubmissionAsync` đang làm |
| B. Gọi `DiscardTrackedChanges()` trước khi hoàn | Loại: có thể làm mất thay đổi chưa lưu của nơi gọi |
| C. `UPDATE ... SET "Remaining" = "Remaining" + n` | Loại: bỏ qua bộ nhớ của `DbContext`, và phải thêm hàm mới vào repository |
| D. Thêm cột chống ghi đè (concurrency token) cho `credit_lots` | Loại: cần migration và xử lý lỗi xung đột ở mọi luồng dùng lượt |

## 6. Thay đổi

### 6.1 `TokenQuotaService.RefundUsagesAsync` (`TokenQuotaService.cs`)

- Giữ nguyên phần khoá theo từng `UserId`.
- Sau khi khoá, lấy lô bằng `FirstOrDefaultAsync(item => item.Id == usage.LotId)`. Hàm này đọc `AsNoTracking` nên luôn lấy số trong database.
- **Mỗi lô chỉ đọc một lần trong một lần gọi**, giữ trong một `Dictionary<int, CreditLot?>` cục bộ. Vòng lặp chỉ lưu ở cuối, nên nếu đọc lại lô cho lượt thứ hai thì sẽ ra số cũ và mất phép cộng của lượt đầu.
- Phần còn lại giữ nguyên: gia hạn, lô không tồn tại, `RefundedAt`, `Settlement`, một lần `SaveChangesAsync` ở cuối.
- Thêm chú thích ngắn nói vì sao không dùng `GetByIdAsync`.

`GenericRepository.Update` đã tự chép giá trị vào bản đang theo dõi nếu có, nên không phát sinh lỗi trùng khoá.

### 6.2 `TokenQuotaService.TopUpStoryAiBudgetAsync` (`TokenQuotaService.AiBudget.cs`)

- Đổi thứ tự hai lệnh khoá: `storyId` trước, `userId` sau.
- Vẫn đọc lượt hiện hành **sau khi có đủ hai khoá**, như hiện nay.
- Sửa chú thích để ghi rõ thứ tự chung: truyện → tài khoản trả lượt.

### 6.3 Quy ước chung

Thứ tự khoá khi cần nhiều khoá: hoạt động AI của tài khoản (`AcquireAccountAiActivityLockAsync`) → khoá `-userId` nếu có → truyện → tài khoản trả lượt. Các nơi gọi khác đã theo thứ tự này. Ghi quy ước vào chú thích của `HoldStoryCreditForRetryAsync` trong `ITokenQuotaService`.

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Request khác giữ lượt cùng lô trong lúc truyện A gọi AI, rồi A lỗi | Số dư chỉ tăng 1 so với database |
| Request khác hoàn lượt vào cùng lô trong lúc đó | Không mất lượt vừa hoàn |
| Truyện có hai lượt đang giữ cùng lô | Cộng đủ 2 |
| Hai lượt đang giữ ở hai lô | Mỗi lô cộng 1 |
| Lô gốc hết hạn, lỗi không do người dùng | Tạo lô `RefundGrace` như cũ, lô gốc không đổi |
| Lô không còn (đã xoá mềm) | Như hiện tại: không cộng, lượt vẫn được đánh dấu đã trả |
| Gọi hoàn lần thứ hai | Không đổi gì, vì không còn lượt đang giữ |
| Dọn lượt treo hai truyện cùng lô, giữa hai truyện có request giữ lượt | Số dư đúng theo database |
| Bấm "dùng thêm 1 lượt" cùng lúc với "Thử lại" | Chạy lần lượt, không deadlock do ngược thứ tự |
| Bấm "dùng thêm 1 lượt" hai lần cùng lúc | Chỉ dùng thêm 1 lượt |

Về dòng "lô đã xoá mềm": `FindAsync` cũng áp dụng query filter khi đọc database, nên hành vi không đổi, trừ khi lô còn nằm trong bộ nhớ.

## 8. Phạm vi file và test

**File được sửa**
- `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.cs`
- `src/Core/StoryPlatform.Application/Features/TokenQuota/Services/TokenQuotaService.AiBudget.cs`
- `src/Core/StoryPlatform.Application/Features/TokenQuota/Interfaces/ITokenQuotaService.cs` (chỉ chú thích)
- `tests/StoryPlatform.UnitTests/Features/TokenQuota/TokenQuotaServiceTests.cs`
- Tạo mới: `tests/StoryPlatform.UnitTests/Features/TokenQuota/CreditRefundPersistenceTests.cs`

**Test cần viết trước**

`InMemoryUnitOfWork` trả cùng một đối tượng cho mọi lần đọc nên **không bắt được lỗi này**. Các test 1–4 phải dùng `UnitOfWork` và `GenericRepository` thật trên SQLite trong bộ nhớ:
- Dùng lại `CreatorManualMediaPersistenceTests.Db`.
- SQLite không có `pg_advisory_xact_lock`: đăng ký hàm giả bằng `SqliteConnection.CreateFunction("pg_advisory_xact_lock", (long key) => 0L)` trên từng kết nối.
- Test cần nhiều `DbContext` thì dùng một database `Mode=Memory;Cache=Shared` có tên riêng cho từng test, mỗi context một kết nối.

| # | Test | Kỳ vọng | Trước khi sửa |
|---|---|---|---|
| 1 | `Release_KeepsHoldMadeByAnotherRequest`: lô 5; A giữ, B giữ bằng context khác, A hoàn bằng context cũ | Còn 4 | Fail (5) |
| 2 | `Release_KeepsRefundMadeByAnotherRequest`: lô 5; B giữ rồi A giữ, B hoàn bằng context khác, A hoàn bằng context cũ | Còn 5 | Fail (4) |
| 3 | `Release_TwoHoldsOnSameLot_ReturnsBoth`: lô còn 3, hai lượt đang giữ cùng lô | Còn 5 | Pass; chặn cách sửa đọc lại lô trong vòng lặp |
| 4 | `ReleaseStaleHolds_SecondStory_SeesHoldMadeBetweenStories`: hai truyện treo cùng lô; một context khác giữ 1 lượt sau khi truyện đầu đã commit | Số dư tính cả lượt vừa giữ | Fail |
| 5 | `TopUp_LocksStoryBeforePayer` trong `TokenQuotaServiceTests`: hết ngân sách, gọi dùng thêm lượt, kiểm thứ tự trong `_store.Calls` với id truyện khác id tài khoản | `lock:{storyId}` đứng trước `lock:{OwnerId}` | Fail |

Với test 4, chèn thao tác giữ lượt qua `INotificationService` giả hoặc một `IUnitOfWork` bọc ngoài, ngay sau lần commit đầu. Không thêm điểm móc vào code chạy thật.

Không sửa kỳ vọng của test cũ. Test cũ hỏng thì dừng và báo.

**Lệnh kiểm chứng**

```
dotnet build StoryPlatform.slnx
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~TokenQuota|FullyQualifiedName~Credit|FullyQualifiedName~Budget"
dotnet test StoryPlatform.slnx
```

Test Postgres chỉ chạy khi có `STORYPLATFORM_TEST_PG`. Nếu bị bỏ qua thì ghi rõ trong báo cáo, nhất là `StaleCreditHoldPostgresTests`.

**Đã thử trước:** Claude áp dụng 6.1 và 6.2 trên bản sao tạm ngoài repo. Test 1 chuyển từ fail sang pass, test 3 pass, và 844 unit test liên quan đều pass.

**Kết quả triển khai:** đủ 5 test; test 1, 2, 4, 5 fail trước khi sửa và pass sau khi sửa. Toàn bộ test của solution pass; 80 test bị bỏ qua, gồm các test Postgres. Test 4 chèn thao tác bằng `DbTransactionInterceptor` ngay sau lần commit đầu.

## 9. Triển khai và tài liệu

- Không có migration, không cần deploy AI API hay frontend. Lượt đang giữ lúc triển khai không bị ảnh hưởng.
- Số dư đã sai trước đó không tự sửa. Nếu muốn soát, so `Total - Remaining` của từng lô với tổng `Amount` của các dòng `credit_usages` thuộc lô đó có `RefundedAt` null. Lượt được gia hạn sang lô `RefundGrace` làm lô gốc lệch một cách hợp lệ, nên phải xem riêng. Đây là việc chỉ đọc và cần người dùng yêu cầu.
- Tài liệu (Claude làm sau khi code xong): thêm ghi chú vào mục 4.5 bước 1 của `2026-12-13-story-ai-token-budget-design.md` rằng thứ tự khoá đổi thành truyện → tài khoản.

## 10. Ràng buộc

- Claude viết code cho riêng task này, theo cho phép của người dùng ngày 2026-12-27.
- Không commit, push, tạo branch hay worktree nếu người dùng không yêu cầu.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
- Không đụng tới luồng duyệt nội dung hay guardrail an toàn trẻ em.
