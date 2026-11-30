# Hết lượt đọc thư viện thì kích hoạt ngay chu kỳ đã trả tiền — thiết kế

Ngày: 2026-11-30 · Trạng thái: đã triển khai (Codex), Claude đã review và chạy test; chờ chủ repo commit

## 1. Vì sao cần sửa

Phụ huynh dùng Gói Đọc hết lượt đọc thư viện của chu kỳ, rồi mua lại Gói Đọc để bé đọc tiếp. Hiện tại, giao dịch mới được coi là **gia hạn sớm** (`SubscriptionService.ApplyMonthlyPlanAsync`): chu kỳ mới được xếp `Scheduled` sau chu kỳ đang chạy. Chu kỳ đang chạy giữ hạn mức đã chốt và đã hết, nên bé vẫn bị chặn với thông báo "… Lượt đọc mới có lại từ ngày … nếu gia hạn gói", dù phụ huynh đã gia hạn.

Trường hợp thật trên production (30/11/2026): tài khoản có chu kỳ Gói Đọc 29/11 → 29/12, đã dùng hết 24/24 lượt, mua lại lúc 20:41 ngày 30/11. Trang hiện "Tiếp theo: Gói Đọc từ 29/12/2026", và bé không đọc được truyện thư viện nào trong gần một tháng.

Con đường duy nhất để đọc ngay hiện là nâng lên Gói Sáng tạo, giá gấp đôi. Phụ huynh có cảm giác trả tiền mà không được gì, hoặc bị ép nâng cấp.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Khi chu kỳ đang chạy **đã hết lượt đọc thư viện** và tài khoản **đã có chu kỳ trả tiền đang chờ**, chu kỳ đang chờ được kích hoạt ngay để bé đọc tiếp.
- Áp cho cả giao dịch mới và các chu kỳ đang chờ có sẵn trên production, không cần bước sửa dữ liệu riêng.
- Trang mua gói nói đúng gói mới bắt đầu lúc nào trước khi phụ huynh trả tiền.

**Không làm**
- Không đổi luật gia hạn sớm khi chu kỳ đang chạy **còn lượt**: vẫn xếp sau, không mất ngày.
- Không đổi luật nâng Gói Đọc lên Gói Sáng tạo: vẫn có hiệu lực ngay.
- Không bán gói thêm lượt đọc thư viện.
- Không đổi cách đếm lượt đọc thư viện, quy tắc `Opens` / `Reads` / `NewStories`, miễn trừ do sự kiện, hay hạn mức riêng do Admin đặt.
- Không đổi thông báo hết lượt khi **chưa** có chu kỳ chờ.

**Phản mục tiêu**
- Kích hoạt chu kỳ chờ khi chu kỳ đang chạy vẫn còn lượt, làm phụ huynh mất ngày.
- Hai yêu cầu đồng thời (bé mở truyện và webhook thanh toán) kích hoạt hai lần, hoặc tạo hai chu kỳ `Active` chồng nhau.
- Cấp trùng lượt AI của chu kỳ.
- Chu kỳ chờ thứ hai trở đi bị chồng ngày lên chu kỳ vừa kích hoạt.
- Lỗi khi kích hoạt làm hỏng lần mở truyện hoặc lần ghi nhận thanh toán.

## 3. Phương án

| Phương án | Kết luận |
|---|---|
| A ban đầu: chỉ xét lúc thanh toán, kèm bước sửa dữ liệu cho chu kỳ đang chờ có sẵn | Loại. Không xử lý được trường hợp gia hạn lúc còn lượt rồi sau đó mới hết, và cần thêm bước sửa dữ liệu một lần |
| B: mua lại lúc nào cũng bắt đầu ngay | Loại. Phụ huynh gia hạn sớm khi còn lượt sẽ mất ngày |
| C: giữ xếp lịch nhưng dùng trước lượt của chu kỳ sau | Loại. Rối và khó giải thích |
| **A gộp: một luật kích hoạt, xét ở hai thời điểm (thanh toán xong, và bé mở truyện chạm giới hạn)** | **Chọn** (người dùng duyệt 30/11) |

## 4. Quy tắc nghiệp vụ

### 4.1 Điều kiện kích hoạt

Thao tác "kích hoạt sớm" cho tài khoản phụ huynh `userId` tại thời điểm `now` chỉ chạy khi thỏa **tất cả**:

1. Có chu kỳ `Active` còn hạn (`StartAt <= now < EndAt`) của gói có giới hạn lượt đọc thư viện theo chu kỳ, tức `PlanBenefitsDto.NewLibraryStoriesPeriod == CyclePeriod` và `WeeklyNewLibraryStories != null`. Thực tế đây là Gói Đọc. Gói Sáng tạo có `null` nên không bao giờ thỏa.
2. Số lượt đã dùng trong chu kỳ đó **lớn hơn hoặc bằng** hạn mức hiệu lực. Hạn mức lấy từ `IPlanBenefitService.GetForUserAsync`, đã gồm hạn mức riêng của Admin. Số đã dùng đếm theo đúng quy tắc của giao dịch (`Opens` / `Reads` / `NewStories`), giống `TokenQuotaService.BuildQuotaAsync`.
3. Có ít nhất một chu kỳ `Scheduled` của tài khoản.

### 4.2 Việc kích hoạt làm

Gọi chu kỳ `Scheduled` sớm nhất (theo `StartAt`) là `next`:
- Chu kỳ đang chạy: `Status = Superseded`, cập nhật `UpdatedAt`. Không sửa `StartAt` và `EndAt` để giữ lịch sử.
- `next`: `Status = Active`, `StartAt = now`, `EndAt = now.AddMonths(1)`, cập nhật `UpdatedAt`.
- Các chu kỳ `Scheduled` còn lại dời nối tiếp sau `next`, mỗi chu kỳ dài 1 tháng, giữ thứ tự cũ. Cách làm giống đoạn "dời nối tiếp sau chu kỳ mới" khi nâng gói trong `ApplyMonthlyPlanAsync`.
- Cấp lượt AI của chu kỳ `next` giống `AdvanceCyclesAsync`: `GrantAsync(userId, CreditSource.Cycle, payment.AiCredits ?? plan.AiCredits, next.EndAt, next.PaymentId)`. `GrantAsync` đã chống cấp trùng theo `PaymentId` nên an toàn khi gọi lại. Gói Đọc hiện cấp 0 lượt AI.
- Sau kích hoạt, hạn mức đọc thư viện lấy từ giao dịch của `next` (`NewLibraryStoriesLimit`, `LibraryLimitRule`). Số đã dùng đếm từ `next.StartAt = now`, nên bắt đầu từ 0.
- Ghi log thông tin (`ILogger`): `userId`, id chu kỳ cũ, id chu kỳ mới, thời điểm.

### 4.3 Hai thời điểm xét

**(a) Thanh toán Gói Đọc thành công.** Trong `ApplyMonthlyPlanAsync`, nhánh gia hạn sớm (`current != null && !isUpgrade`): vẫn tạo chu kỳ `Scheduled` như hiện tại, rồi gọi thao tác kích hoạt sớm, trong cùng giao dịch DB và dưới cùng khóa `AcquireTransactionLockAsync(userId)`. Nếu chu kỳ đang chạy đã hết lượt, chu kỳ vừa mua bắt đầu ngay. Nếu còn lượt, mọi thứ giữ như cũ.

**(b) Bé mở truyện thư viện và chạm giới hạn.** Trong `ChildReadingService.EnsureWeeklyLibraryAllowanceAsync`, ngay trước khi ném lỗi hết lượt (`counted >= limit`), với kỳ tính theo chu kỳ (`NewLibraryStoriesPeriod == CyclePeriod`):
1. Gọi thao tác kích hoạt sớm cho `ownerUserId`.
2. Nếu đã kích hoạt: lấy lại quyền lợi và đếm lại theo kỳ mới, rồi tiếp tục luồng mở truyện bình thường. Bé đọc được, không báo hết lượt.
3. Nếu không kích hoạt (không có chu kỳ chờ): ném lỗi như hiện tại, giữ nguyên câu thông báo.

Kỳ theo tuần của mức Miễn phí không đổi.

### 4.4 Giao dịch và khóa

- Thao tác kích hoạt sớm **không tự mở giao dịch DB**. Nó chạy trong giao dịch của nơi gọi: `ApplyPaidTransactionAsync` ở (a), `StartAsync` ở (b).
- Thao tác này lấy khóa `AcquireTransactionLockAsync(userId)`, cùng khóa với `ApplyPaidTransactionAsync`, để thanh toán và mở truyện đồng thời không kích hoạt hai lần. Sau khi có khóa, phải **đọc lại** trạng thái chu kỳ rồi mới quyết định.
- Thứ tự khóa ở (b): `StartAsync` đã giữ khóa tài khoản `-(1_000_000_000 + ownerUserId)` và khóa truyện trước, rồi mới lấy khóa `userId`. Ở (a) chỉ có khóa `userId`, không lấy hai khóa kia. Như vậy không tạo vòng khóa ngược. Builder phải kiểm cách `AcquireTransactionLockAsync` hiện thực (advisory lock theo giao dịch) để chắc chắn lấy lại cùng khóa trong một giao dịch là an toàn.
- Nếu kích hoạt ném lỗi ở (b): để lỗi lan ra như lỗi mở truyện, và giao dịch rollback như hiện tại. Không nuốt lỗi.

**Quyết định sau review (2026-11-30), thay cho phần về khóa `userId` ở trên.** `UnitOfWork.AcquireTransactionLockAsync` dùng `pg_advisory_xact_lock` với một dải khóa số chung. Khóa `userId` và khóa truyện `storyId` vì vậy có thể trùng số. Với thứ tự cũ (`StartAsync`: tài khoản → truyện → `userId`; thanh toán: `userId` → …), hai luồng có thể chờ vòng nhau. Sửa như sau:
- Thao tác kích hoạt lấy **khóa tài khoản** `-(1_000_000_000 + userId)`, đúng khóa `StartAsync` đang giữ, thay vì khóa `userId`. Nên đặt khóa này thành một hằng hoặc hàm dùng chung để hai nơi không tự gõ lại công thức.
- `ApplyPaidTransactionAsync` lấy khóa tài khoản `-(1_000_000_000 + userId)` **trước**, rồi mới lấy khóa `userId` như hiện có.
- Mọi luồng chạm tới kích hoạt đều bắt đầu bằng khóa tài khoản, nên chỉ xếp hàng chứ không tạo vòng khóa.
- `pg_advisory_xact_lock` cho phép một giao dịch lấy lại khóa nó đang giữ, nên lời gọi kích hoạt từ trong `StartAsync` không tự chặn.

### 4.5 Chu kỳ đang chờ có sẵn trên production

Không có migration hay bước sửa dữ liệu. Lần đầu bé của tài khoản đó mở truyện thư viện sau khi deploy, (b) tự kích hoạt chu kỳ đang chờ. Trang tài khoản của phụ huynh vẫn hiện "24/24" cho tới lúc đó. Đây là hệ quả đã chấp nhận: phụ huynh thường sẽ cho bé mở truyện và thấy bé đọc được.

## 5. Giao diện (Frontend)

### 5.1 Câu xác nhận trước khi thanh toán

Sửa `action()` trong `app/features/account/PaymentSection.tsx`, nhánh `cur.planType === plan.planType` (gia hạn):
- **Chu kỳ đang chạy là gói có giới hạn theo chu kỳ và đã hết lượt** (`quota.benefits.weeklyNewLibraryStories != null`, `quota.benefits.newLibraryStoriesPeriod === 'Cycle'` theo giá trị thật của hằng `CyclePeriod`, và `quota.newLibraryStoriesUsed >= quota.benefits.weeklyNewLibraryStories`), và **chưa có chu kỳ tiếp theo** (`!quota.nextPlan`):
  > Gia hạn {tên gói} ({giá}): bạn đã dùng hết lượt đọc thư viện, nên chu kỳ mới bắt đầu ngay khi thanh toán xong.
- **Ngược lại:** giữ câu hiện tại "… chu kỳ mới bắt đầu sau ngày {end}, lượt hiện tại giữ nguyên." Thêm vế: "Nếu dùng hết lượt trước ngày đó, chu kỳ mới sẽ bắt đầu ngay để bé đọc tiếp."

Nếu đã có `nextPlan` mà vẫn mua thêm, chu kỳ mới được nối sau `nextPlan`. Câu hiện tại đã dùng `nextPlan.endAt` nên vẫn đúng.

**Bổ sung (2026-11-30).** Vế "Nếu dùng hết lượt trước ngày đó, chu kỳ mới sẽ bắt đầu ngay để bé đọc tiếp." chỉ thêm khi gói đang chạy có giới hạn lượt đọc thư viện theo chu kỳ (`benefits.weeklyNewLibraryStories != null` và `benefits.newLibraryStoriesPeriod === 'Cycle'`). Gia hạn Gói Sáng tạo (không giới hạn) chỉ hiện câu cũ: "Gia hạn {tên gói} ({giá}): chu kỳ mới bắt đầu sau ngày {end}, lượt hiện tại giữ nguyên."

### 5.2 Không đổi

- Thông báo hết lượt trên màn hình của bé: đã có chu kỳ chờ thì bé được kích hoạt và đọc luôn, nên câu cũ chỉ còn hiện khi chưa gia hạn. Câu đó đúng.
- Pill "Tiếp theo: …" trên trang tài khoản.

## 6. File cần sửa

### Backend (`AI_Storytelling_Backend`)

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Features/Payments/Interfaces/ISubscriptionService.cs` | Thêm `Task<bool> ActivateNextCycleIfLibraryExhaustedAsync(int userId, DateTime now, CancellationToken ct = default)`. Trả `true` nếu đã kích hoạt. Tên do builder chọn nếu có tên rõ hơn. |
| `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs` | Hiện thực mục 4.1, 4.2, 4.4. Gọi từ nhánh gia hạn sớm của `ApplyMonthlyPlanAsync` (mục 4.3a). Thêm phụ thuộc `IPlanBenefitService` và `IPlanUsageService` qua constructor, theo cách DI hiện có. |
| `src/Core/StoryPlatform.Application/Features/PlanBenefits/Interfaces/IPlanUsageService.cs` + `.../Services/PlanUsageService.cs` | Thêm `Task<int> CountLibraryUsageAsync(int ownerUserId, PlanBenefitsDto benefits, CancellationToken ct = default)`, chọn hàm đếm theo `LibraryLimitRule` giống `TokenQuotaService.BuildQuotaAsync`. Được (không bắt buộc) đổi `TokenQuotaService` và `ChildReadingService` sang dùng hàm này, miễn không đổi hành vi. |
| `src/Core/StoryPlatform.Application/Features/ReadingSessions/Services/ChildReadingService.cs` | Mục 4.3b. Thêm phụ thuộc `ISubscriptionService` (nullable, giống các phụ thuộc tùy chọn khác của service này nếu đó là quy ước). |
| `src/Core/StoryPlatform.Application/DependencyInjection.cs` | Chỉ sửa nếu cần đăng ký phụ thuộc mới. Kiểm không tạo vòng phụ thuộc DI giữa `SubscriptionService`, `PlanBenefitService`, `PlanUsageService`, `TokenQuotaService`. |

Không đổi API, DTO hay schema. Không cần migration.

### Frontend (`AI_Storytelling_Frontend/src`)

| File | Thay đổi |
|---|---|
| `app/features/account/PaymentSection.tsx` | Hàm `action()` theo mục 5.1. Kiểm tên trường thật trong `MyQuotaDto` của Frontend (`app/types/…`) và giá trị thật của kỳ theo chu kỳ trước khi so sánh. |

## 7. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Gói Đọc hết lượt, mua lại Gói Đọc | Chu kỳ mới `Active` từ lúc thanh toán, đủ 1 tháng, đếm lại từ 0. Chu kỳ cũ `Superseded` |
| Gói Đọc còn lượt, mua lại | Xếp `Scheduled` sau chu kỳ hiện tại, như cũ |
| Đã có chu kỳ chờ, chu kỳ hiện tại vừa dùng hết lượt, bé mở truyện mới | Kích hoạt chu kỳ chờ, bé đọc được, lượt mới đã dùng là 1 |
| Hết lượt, không có chu kỳ chờ, bé mở truyện | Báo hết lượt như cũ |
| Hai chu kỳ chờ (mua 2 lần), hết lượt | Chu kỳ chờ sớm nhất bắt đầu ngay, chu kỳ thứ hai dời ngay sau nó |
| Gói Sáng tạo (không giới hạn) có chu kỳ chờ | Không kích hoạt |
| Mức Miễn phí hết lượt tuần | Không đổi |
| Hạn mức riêng của Admin = 40, đã dùng 24 | Chưa hết lượt, không kích hoạt |
| Thanh toán và mở truyện cùng lúc | Chỉ một bên kích hoạt; bên kia đọc lại trạng thái và thấy đã kích hoạt |
| Webhook thanh toán bị gọi lại hai lần | `IsAlreadyAppliedAsync` chặn như hiện tại; không kích hoạt thêm |
| Đọc tiếp truyện đang dở trong ngày khi đã hết lượt | Vẫn không tính lượt và đọc được như cũ; không cần kích hoạt |

## 8. Test

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

### Backend — `tests/StoryPlatform.UnitTests/Features/Payments/SubscriptionServiceTests.cs`
- `RenewReading_WhenLibraryExhausted_StartsNewCycleImmediately`: chu kỳ hiện tại dùng 24/24, thanh toán Gói Đọc mới. Chu kỳ cũ `Superseded`, chu kỳ mới `Active` với `StartAt == now` và `EndAt == now.AddMonths(1)`.
- `RenewReading_WhenLibraryNotExhausted_StaysScheduled`: dùng 10/24. Chu kỳ mới `Scheduled` từ `current.EndAt`, như cũ.
- `RenewReading_AdminOverrideAboveUsage_IsNotExhausted`: override 40, dùng 24. Vẫn `Scheduled`.
- `ActivateNext_ShiftsLaterScheduledCycles`: hai chu kỳ chờ. Chu kỳ thứ hai bắt đầu đúng `EndAt` của chu kỳ vừa kích hoạt.
- `ActivateNext_CreativePlan_DoesNothing`.
- `ActivateNext_NoScheduledCycle_ReturnsFalse`.
- `ActivateNext_GrantsCycleCreditsOnce`: gọi hai lần, chỉ cấp một lần.

### Backend — `tests/StoryPlatform.UnitTests/Features/ReadingSessions/ChildReadingLibraryLimitTests.cs`
- `Start_LibraryExhausted_WithScheduledCycle_ActivatesAndOpens`: bé mở được truyện, chu kỳ chờ thành `Active`, lượt đã dùng là 1.
- `Start_LibraryExhausted_WithoutScheduledCycle_StillBlocked`: thông báo y như câu hiện tại.
- `Start_LibraryNotExhausted_DoesNotActivate`.

### Backend — integration
Thêm vào test luồng thanh toán / đọc thư viện có sẵn trong `tests/StoryPlatform.IntegrationTests` (tìm bằng `grep -rln "LibraryLimit\|SubscriptionPostgres\|account-payment\|ApplyPaid" tests/StoryPlatform.IntegrationTests`):
- Gói Đọc hết lượt, có chu kỳ `Scheduled`. Trẻ gọi `POST` mở truyện thư viện → 200, không phải 403.

Test cũ không được hỏng. Nếu một test cũ hỏng vì luật mới (ví dụ test kỳ vọng gia hạn khi hết lượt vẫn `Scheduled`), **dừng và báo**, không sửa kỳ vọng.

### Frontend — `tests/unit/account/paymentSectionLibraryLimit.test.tsx`
- Gói Đọc, dùng 24/24, chưa có `nextPlan`: câu xác nhận gia hạn chứa "bắt đầu ngay khi thanh toán xong".
- Dùng 10/24: câu chứa "bắt đầu sau ngày" và "sẽ bắt đầu ngay để bé đọc tiếp".

### Lệnh chạy

```
# Backend
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests

# Frontend (AI_Storytelling_Frontend/src)
npm test        # coreCompletion.test.ts đang fail sẵn trên main, ngoài phạm vi
npm run build
```

## 9. Tài liệu cần cập nhật (Claude viết sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: mục về gia hạn và chu kỳ, và mục hạn mức thư viện. Thêm luật kích hoạt sớm khi hết lượt, gồm hai thời điểm xét.
- `../docs/report5/package_design.md`: phần gia hạn Gói Đọc và hạn mức đọc thư viện.

## 10. Ràng buộc khi triển khai

- Nhánh `feat/activate-next-cycle-when-exhausted` đã có ở cả hai repo. Codex không tạo branch, không commit, không push.
- Chỉ sửa file ở mục 6 và test ở mục 8.
- Không áp thay đổi lên DB thật.
- Không đọc `appsettings.*.json`, `.env`, connection string.
- Deploy: Backend trước hay sau đều được, vì không đổi API. Câu xác nhận ở Frontend chỉ đúng hoàn toàn khi Backend mới đã lên.
