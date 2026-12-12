# Gói bổ sung có quyền lợi và chốt quyền lợi theo giao dịch — Thiết kế

Ngày: 2026-12-12 · Phạm vi: Backend (Core API) + Frontend (trang quản trị Gói dịch vụ, trang mua gói của phụ huynh)

## 1. Lý do

Admin tạo gói ở `/staff/plans`. Hiện tại:

- **Gói bổ sung (`PlanType.AddOn`) chỉ cộng lượt AI.** Không bán thêm được hồ sơ trẻ, lượt đọc thư viện hay lượt trợ lý viết. Số hồ sơ trẻ tối đa chỉ lấy từ gói chu kỳ (`PlanBenefitService.GetForUserAsync`).
- **Sửa quyền lợi gói làm ảnh hưởng ngay người đã mua.** Form ghi "Áp dụng cho giao dịch tạo sau khi lưu", nhưng chỉ `NewLibraryStoriesLimit` (hạn mức đọc thư viện) và `AiCredits` được chốt trên `PaymentTransaction`. `MaxChildProfiles`, `CanCopyRoadmapTemplates`, `ReadAloudPerMonth` và `WritingAssistPerDay` được đọc trực tiếp từ `SubscriptionPlan`. Ví dụ: admin hạ Gói Đọc từ 4 xuống 2 hồ sơ thì phụ huynh đang dùng bị khóa 2 hồ sơ ngay.
- **Tạo được gói trả tiền mà không có gì.** Add-on với 0 lượt AI, Gói Creator với 0 lượt AI và 0 lượt gửi duyệt.
- **Thiếu giới hạn trên** cho giá, số lượt và số hồ sơ. Tên gói được trùng nhau.
- Khi sửa, `UpdatePlanAsync` ghi `SubmitCredits` vào cả gói không phải Creator.
- Mua Add-on sát ngày hết chu kỳ thì phần mua thêm hết hạn gần như ngay, nhưng người mua không được báo rõ.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
1. Gói bổ sung cộng thêm được một hoặc nhiều quyền lợi: lượt AI (đã có), hồ sơ trẻ, lượt đọc thư viện trong chu kỳ, lượt trợ lý viết mỗi ngày.
2. Phần cộng thêm **hết hạn theo chu kỳ** (người dùng đã chốt), giống lượt AI của Add-on hiện nay.
3. Quyền lợi của mọi giao dịch được chốt lúc tạo giao dịch. Sửa gói chỉ áp dụng cho giao dịch tạo sau đó.
4. Kiểm tra dữ liệu gói đầy đủ: gói phải có ít nhất một thứ để bán, có giới hạn trên, tên không trùng, trường không thuộc loại gói thì bị từ chối.
5. Phụ huynh thấy rõ Add-on cộng gì và hiệu lực đến ngày nào trước khi mua.

**Không làm**
- Không làm gói theo quý hoặc năm. Chu kỳ vẫn cố định 1 tháng.
- Không làm Add-on cho đọc to (`ReadAloudPerMonth`), vì quyền lợi này hiện chỉ lưu và chưa chặn.
- Không thêm quy tắc so sánh thứ bậc giữa Gói Đọc và Gói Sáng tạo (mục 5 của bản rà soát). Đây là quyết định kinh doanh, không phải kiểm tra tính hợp lệ của dữ liệu.
- Không đổi luật nâng hoặc hạ gói. Chỉ Đọc → Sáng tạo là nâng ngay, các trường hợp khác xếp lịch.
- Không làm Add-on cho Creator. Add-on vẫn chỉ dành cho phụ huynh.
- Không làm tự động gia hạn hay tự trừ tiền.

**Phản mục tiêu** (xảy ra thì coi như làm hỏng)
- Phụ huynh đang dùng gói bị mất quyền lợi đã trả tiền vì admin sửa gói.
- Hồ sơ trẻ hoặc dữ liệu đọc bị xóa khi phần mua thêm hết hạn. Hồ sơ dư phải chuyển sang chỉ xem như hiện nay (`ReadingSlotService`).
- Lượt AI của Add-on cũ chạy khác đi so với hiện tại.
- Giao dịch cũ (trước migration) bị đổi quyền lợi.

## 3. Phương án

| Cách | Mô tả | Đánh giá |
|---|---|---|
| **A (đã chọn)** | Thêm cột cố định cho phần cộng thêm của Add-on trên `SubscriptionPlan`. Chốt các cột quyền lợi trên `PaymentTransaction`. Thêm bảng `UserAddOn` ghi các Add-on đã áp dụng. | Rõ ràng, dễ test, không đụng tới cấu trúc quyền lợi của gói chu kỳ. Thêm loại quyền lợi mới về sau cần migration. |
| B | Bảng quyền lợi dạng dòng `(PlanId, BenefitKey, Value)`. | Linh hoạt, nhưng phải viết lại quyền lợi của gói chu kỳ, chuyển dữ liệu cũ và mất kiểm tra kiểu. Quá lớn. |
| C | Dùng `CreditLot` với loại lượt mới cho hồ sơ trẻ. | Hồ sơ là sức chứa, không bị trừ dần như lượt AI. Lẫn nghĩa, dễ sai khi tính số dư AI. Loại. |

Người dùng chọn **A**.

## 4. Mô hình dữ liệu

### 4.1 `SubscriptionPlan` — thêm 3 cột (int, NOT NULL, default 0)

| Cột | Ý nghĩa | Chỉ có nghĩa với |
|---|---|---|
| `AddOnChildProfiles` | Số hồ sơ trẻ cộng thêm | AddOn |
| `AddOnLibraryStories` | Số lượt đọc thư viện cộng thêm vào hạn mức của chu kỳ | AddOn |
| `AddOnWritingAssistPerDay` | Số lượt trợ lý viết cộng thêm mỗi ngày | AddOn |

Lượt AI của Add-on vẫn dùng `AiCredits`.

### 4.2 `PaymentTransaction` — thêm cột chốt quyền lợi (tất cả nullable)

Giá trị `null` nghĩa là giao dịch tạo trước migration, khi đó đọc từ gói như hiện nay.

| Cột | Ghi khi | Nguồn |
|---|---|---|
| `MaxChildProfiles` int? | Gói Reading/Creative | `plan.MaxChildProfiles` |
| `CanCopyRoadmapTemplates` bool? | Gói Reading/Creative | `plan.CanCopyRoadmapTemplates` |
| `ReadAloudPerMonth` int? | Gói Reading/Creative | `plan.ReadAloudPerMonth` |
| `WritingAssistPerDay` int? | Gói Reading/Creative | `plan.WritingAssistPerDay` |
| `AddOnChildProfiles` int? | AddOn | `plan.AddOnChildProfiles` |
| `AddOnLibraryStories` int? | AddOn | `plan.AddOnLibraryStories` |
| `AddOnWritingAssistPerDay` int? | AddOn | `plan.AddOnWritingAssistPerDay` |

`ReadAloudPerMonth` của gói vốn nullable, với nghĩa `null` = không giới hạn. Vì vậy cột chốt cần phân biệt "chưa chốt" và "không giới hạn". **Quyết định:** thêm `bool BenefitsSnapshotted` (default false), đặt true cho mọi giao dịch Reading/Creative tạo sau migration. Khi `BenefitsSnapshotted = true` thì đọc 4 cột chốt, kể cả khi `ReadAloudPerMonth = null` (không giới hạn). Khi false thì đọc từ gói. Các cột AddOn không cần cờ này vì `null` chỉ xuất hiện ở giao dịch không phải AddOn hoặc giao dịch cũ (= 0).

### 4.3 Bảng mới `UserAddOn`

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `Id` | int PK | theo `BaseEntity` |
| `UserId` | int FK → UserAccount | |
| `PaymentId` | int FK → PaymentTransaction, **unique** | chống áp một giao dịch hai lần |
| `SubscriptionId` | int? FK → UserSubscription | chu kỳ mà Add-on gắn vào; null nếu lúc áp không còn chu kỳ |
| `ChildProfiles` | int | chốt từ giao dịch |
| `LibraryStories` | int | chốt từ giao dịch |
| `WritingAssistPerDay` | int | chốt từ giao dịch |
| `StartAt` | DateTime (UTC) | thời điểm áp |
| `ExpiresAt` | DateTime (UTC) | |
| `CreatedAt` / `UpdatedAt` | | theo `BaseEntity` |

Index: `(UserId, ExpiresAt)`.

Chỉ tạo dòng `UserAddOn` khi ít nhất một trong 3 số lớn hơn 0. Add-on chỉ có lượt AI thì chạy như cũ, chỉ tạo `CreditLot`.

Migration EF mới, không có backfill. Add-on đã bán trước đây chỉ có lượt AI, đã nằm trong `CreditLot`.

## 5. Quy tắc nghiệp vụ

### 5.1 Tạo gói (`CreatePlanAsync`)

Giữ các kiểm tra hiện có (tên, đối tượng, loại gói khớp đối tượng, giá > 0, số lượt không âm, gói chu kỳ phải có `Benefits`), thêm:

| # | Quy tắc | Thông báo (400) |
|---|---|---|
| R1 | Tên gói không trùng với bất kỳ gói nào khác, kể cả gói ngừng bán. So sánh sau khi trim, không phân biệt hoa thường. | "Tên gói đã tồn tại." (409 Conflict) |
| R2 | `PriceVnd` ≤ 100.000.000 | "Giá gói không được vượt quá 100.000.000đ." |
| R3 | `AiCredits` ≤ 100.000; `SubmitCredits` ≤ 100.000 | "Số lượt không được vượt quá 100.000." |
| R4 | Gói chu kỳ: `MaxChildProfiles` từ 1 đến 20; `WeeklyNewLibraryStories` (nếu có) ≤ 10.000; `ReadAloudPerMonth` (nếu có) ≤ 10.000; `WritingAssistPerDay` ≤ 1.000 | "Quyền lợi vượt giới hạn cho phép." |
| R5 | AddOn: mỗi trường cộng thêm ≥ 0; `AddOnChildProfiles` ≤ 10; `AddOnLibraryStories` ≤ 10.000; `AddOnWritingAssistPerDay` ≤ 1.000 | "Quyền lợi cộng thêm vượt giới hạn cho phép." |
| R6 | AddOn: `AiCredits + AddOnChildProfiles + AddOnLibraryStories + AddOnWritingAssistPerDay > 0` | "Gói bổ sung phải cộng thêm ít nhất một quyền lợi." |
| R7 | CreatorPack: `AiCredits + SubmitCredits > 0` | "Gói nhà sáng tạo phải có lượt AI hoặc lượt gửi duyệt." |
| R8 | Gửi trường mới không thuộc loại gói thì bị từ chối: `AddOnBenefits` khác null với gói không phải AddOn; `SubmitCredits > 0` với gói không phải CreatorPack. `Benefits` gửi kèm AddOn/CreatorPack vẫn **bị bỏ qua** như hiện nay (quyết định 2026-12-12, xem ghi chú dưới bảng). | "Gói {loại} không có trường {tên}." |

> Quyết định khi triển khai (2026-12-12, Claude): test cũ `CreatePlan_AddOn_IgnoresBenefits` khẳng định `Benefits` gửi kèm Add-on bị bỏ qua chứ không báo lỗi. Để không phá hành vi đang có với client cũ, R8 không từ chối `Benefits` với AddOn/CreatorPack; chỉ từ chối hai trường hợp mới ở trên. `{loại}` là tên hiển thị tiếng Việt (Gói Đọc, Gói Sáng tạo, Gói bổ sung, Gói nhà sáng tạo); `{tên}` là `AddOnBenefits` hoặc `SubmitCredits`.

Mức trần ở R2–R5 là lựa chọn của Claude để chặn lỗi gõ nhầm. Người dùng có thể đổi.

### 5.2 Sửa gói (`UpdatePlanAsync`)

- Áp lại R1 (bỏ qua chính gói đang sửa), R2–R7. R8 cũng áp dụng: `AddOnBenefits` chỉ nhận với AddOn, `Benefits` chỉ nhận với gói chu kỳ.
- `SubmitCredits` chỉ ghi khi gói là CreatorPack (sửa lỗi ở `PaymentService.cs:467`). Với gói khác, gửi `SubmitCredits > 0` thì bị từ chối theo R8, còn `null` hoặc 0 thì bỏ qua.
- `AddOnBenefits` để `null` thì giữ nguyên, giống `Benefits`.
- Kiểm tra trên bản nháp trước, giống cách đang làm với `Benefits`, để dữ liệu sai không ghi một phần.
- Kiểm tra R6/R7 trên **giá trị sau khi sửa** (ví dụ: sửa AiCredits về 0 mà gói không còn quyền lợi nào thì bị từ chối).
- Không đổi được `PlanType` hay `Audience`, như hiện nay.
- Audit log (`AuditState`) thêm 3 cột AddOn.

### 5.3 Tạo giao dịch (`CreateTransactionAsync`)

- Chốt các cột ở 4.2 theo loại gói.
- **Mua Add-on khi chu kỳ sắp hết:** nếu `active.EndAt <= now + TransactionTtl` (15 phút) thì từ chối với 409: "Chu kỳ hiện tại sắp kết thúc. Hãy gia hạn gói trước khi mua Gói bổ sung." Mục đích là không để tiền về sau khi chu kỳ đã hết.
- Các kiểm tra hiện có (gói ngừng bán, sai đối tượng, chưa có gói, đang có giao dịch chờ) giữ nguyên.

### 5.4 Áp giao dịch Add-on đã thanh toán (`SubscriptionService.ApplyPaidTransactionAsync`)

```
active = GetActiveAsync(userId, now)
expiresAt = active?.EndAt ?? paidAt.AddMonths(1)        // giữ nguyên như hiện tại
GrantAsync(AI, CreditsFor(transaction, plan), expiresAt)   // giữ nguyên, kể cả khi = 0
nếu tổng 3 số cộng thêm (lấy từ giao dịch, null → 0) > 0:
    thêm UserAddOn { SubscriptionId = active?.Id, StartAt = now, ExpiresAt = expiresAt, ... }
```

- `TokenQuotaService.GrantAsync` bỏ qua khi `amount <= 0` (không tạo `CreditLot`). Vì vậy Add-on 0 lượt AI (chỉ có hồ sơ) không có lô nào để `IsAlreadyAppliedAsync` nhận ra. `IsAlreadyAppliedAsync` **phải kiểm thêm** `UserAddOn.PaymentId`. Index unique trên `UserAddOn.PaymentId` là lớp chặn thứ hai.

### 5.5 Vòng đời của phần cộng thêm

Một `UserAddOn` **còn hiệu lực** khi `StartAt <= now < ExpiresAt`.

| Sự kiện | Xử lý |
|---|---|
| Chu kỳ hết hạn bình thường | `ExpiresAt` = `EndAt` của chu kỳ nên Add-on tự hết. Không cần job. |
| Nâng Đọc → Sáng tạo (`ApplyMonthlyPlanAsync`, `isUpgrade`) | Giống lượt AI: mọi `UserAddOn` còn hiệu lực chuyển sang chu kỳ mới (`ExpiresAt = started.EndAt`, `SubscriptionId = started.Id`). |
| Gia hạn sớm hoặc hạ gói (xếp lịch) | Không đổi. Add-on hết cùng chu kỳ đang dùng. |
| Chu kỳ mới được kích hoạt sớm vì hết lượt đọc thư viện (`ActivateNextCycleIfLibraryExhaustedAsync`) | Giữ `ExpiresAt` như cũ, giống lượt AI hiện nay. Hồ sơ trẻ và trợ lý viết cộng thêm vẫn dùng được đến `ExpiresAt`. **Lượt đọc thư viện cộng thêm thì không mang sang**, vì nó thuộc hạn mức của chu kỳ cũ, đã dùng hết nên mới kích hoạt sớm (xem 5.6). |
| Lúc áp không còn chu kỳ (`active == null`, ví dụ admin đánh dấu đã trả muộn) | `SubscriptionId = null`, hiệu lực 1 tháng từ lúc trả. Hồ sơ trẻ và trợ lý viết cộng vào mức Miễn phí. Lượt đọc thư viện cộng thêm không áp dụng (mức Miễn phí tính theo tuần). Chấp nhận vì rất hiếm sau khi có quy tắc 5.3. |

### 5.6 Tính quyền lợi (`PlanBenefitService.GetForUserAsync`)

Thứ tự tính cho phụ huynh (Creator giữ nguyên, không cộng Add-on):

1. Lấy quyền lợi gốc:
   - Có chu kỳ đang hiệu lực: nếu `payment.BenefitsSnapshotted` thì đọc 4 cột chốt trên giao dịch, ngược lại đọc từ gói. Hạn mức thư viện đọc từ `payment.NewLibraryStoriesLimit` như hiện nay.
   - Không có chu kỳ: dùng mức Miễn phí như hiện nay.
2. Tải các `UserAddOn` còn hiệu lực của người dùng.
3. `MaxChildProfiles += Σ ChildProfiles`
4. `WritingAssistPerDay += Σ WritingAssistPerDay`
5. Lượt đọc thư viện: chỉ cộng `Σ LibraryStories` của các Add-on có `SubscriptionId == cycle.Id` (chu kỳ đang dùng). Nếu hạn mức gốc là `null` (không giới hạn) thì vẫn là `null`.
6. Áp `WeeklyNewLibraryStoriesOverride` sau cùng (`Math.Max`) như hiện nay.

Thêm 3 trường hiển thị vào `PlanBenefitsDto`: `AddOnChildProfiles`, `AddOnLibraryStories`, `AddOnWritingAssistPerDay` (phần đã cộng), để giao diện ghi được "4 + 1 hồ sơ".

Vì `ChildProfileService.EnsureProfileSlotAvailableAsync`, `ReadingSlotService.LoadAsync`, `ChildReadingService`, `StoryAssistanceService`, `OutlineExpansionService` và `ActivateNextCycleIfLibraryExhaustedAsync` đều đọc từ `GetForUserAsync`, nên **không phải sửa các service này**. Khi phần mua thêm hết hạn, hồ sơ dư tự chuyển sang chỉ xem theo logic có sẵn.

Lưu ý `ActivateNextCycleIfLibraryExhaustedAsync`: hạn mức `limit` lấy từ benefits nên đã gồm lượt cộng thêm. Chu kỳ mới chỉ kích hoạt sớm khi dùng hết cả phần mua thêm. Đó là hành vi mong muốn.

### 5.7 DTO và API

- `CreateSubscriptionPlanRequestDto`, `UpdateSubscriptionPlanRequestDto`, `AdminSubscriptionPlanDto`: thêm `AddOnBenefits` kiểu `AddOnBenefitsDto? { int ChildProfiles; int LibraryStories; int WritingAssistPerDay }`. Khi tạo AddOn mà để `null` thì coi như cả 3 = 0 (để client cũ chỉ gửi lượt AI vẫn chạy). Khi sửa mà để `null` thì giữ nguyên.
- `SubscriptionPlanDto` (danh sách gói cho phụ huynh): thêm `AddOnBenefits` (chỉ có với AddOn) và `AddOnExpiresAt` (DateTime?, = `EndAt` của chu kỳ đang dùng, chỉ có với AddOn khi mua được).
- Với AddOn khi chu kỳ sắp hết (5.3): `IsPurchasable = false`, `LockedReason` = thông báo ở 5.3.
- Không thêm endpoint mới. Route giữ nguyên.

## 6. Frontend

### 6.1 Form tạo/sửa gói (`CreatePlanDialog.tsx`, form sửa trong `AdminSystem.tsx`)

- Loại gói = Gói bổ sung: hiện mục **"Quyền lợi cộng thêm"** với 4 ô: Lượt AI (ô hiện có), Hồ sơ trẻ, Lượt đọc thư viện trong chu kỳ, Lượt trợ lý viết mỗi ngày. Có dòng ghi chú: "Hết hạn cùng chu kỳ gói hiện tại của phụ huynh".
- Kiểm tra phía client giống R2–R7: báo lỗi ngay tại ô và khóa nút Lưu khi tất cả bằng 0.
- Gói Đọc / Sáng tạo: giữ mục "Quyền lợi gói", thêm `max` theo R4.
- Gói nhà sáng tạo: báo lỗi khi cả lượt AI và lượt gửi duyệt bằng 0.
- Lỗi trùng tên (409) từ server hiển thị dưới ô Tên gói.
- Câu "Áp dụng cho giao dịch tạo sau khi lưu" sau thay đổi này mới đúng. Chuyển câu này lên đầu mục quyền lợi để áp cho mọi trường.

### 6.2 Bảng gói (`PlanBenefitChips` trong `AdminSystem.tsx`)

- Add-on hiện chip cho từng phần cộng thêm lớn hơn 0 (ví dụ "+1 hồ sơ", "+20 lượt đọc", "+5 trợ lý/ngày") thay cho "—".

### 6.3 Trang mua gói của phụ huynh (`PaymentSection.tsx`)

- Danh sách quyền lợi của Add-on (dòng 37) và câu xác nhận mua (dòng 52) liệt kê mọi phần cộng thêm lớn hơn 0, không chỉ lượt AI. Ví dụ: "Thêm 1 hồ sơ trẻ, 2 lượt tạo truyện AI, hết hạn cùng gói ngày 05/01/2027".
- Dùng `addOnExpiresAt` từ API để hiện ngày hết hạn.
- Nơi đang hiện quyền lợi hiện tại (nếu có) ghi rõ phần cộng thêm, ví dụ "4 + 1 hồ sơ".

Kiểu dữ liệu ở `backendContracts.ts` và `planSettings.ts` cập nhật theo DTO mới.

## 7. Trường hợp biên (phải có test)

| # | Tình huống | Kỳ vọng |
|---|---|---|
| E1 | Tạo AddOn chỉ có hồ sơ (AI = 0, ChildProfiles = 1) | Hợp lệ |
| E2 | Tạo AddOn với tất cả = 0 | 400, R6 |
| E3 | Tạo CreatorPack 0 AI, 0 gửi duyệt | 400, R7 |
| E4 | Tạo gói trùng tên (khác hoa thường, có khoảng trắng thừa) | 409 |
| E5 | Sửa gói giữ nguyên tên của chính nó | Hợp lệ |
| E6 | Gửi `AddOnBenefits` cho gói Reading | 400, R8 |
| E7 | Gửi `SubmitCredits = 5` khi sửa AddOn | 400, R8; gói không đổi |
| E8 | Admin hạ `MaxChildProfiles` của Gói Đọc từ 4 xuống 2 sau khi phụ huynh đã mua | Phụ huynh vẫn có 4 hồ sơ đến hết chu kỳ đó; chu kỳ gia hạn mua sau khi sửa có 2 |
| E9 | Giao dịch cũ (`BenefitsSnapshotted = false`) | Quyền lợi đọc từ gói như hiện nay |
| E10 | Gói chốt `ReadAloudPerMonth = null` | Hiểu là không giới hạn, không quay về đọc từ gói |
| E11 | Mua Add-on +1 hồ sơ khi đang có Gói Đọc 4 hồ sơ | `MaxChildProfiles = 5`; tạo được hồ sơ thứ 5 |
| E12 | Hai Add-on +1 hồ sơ còn hiệu lực | `MaxChildProfiles = base + 2` |
| E13 | Add-on hết hạn khi có 5 hồ sơ, gói cho 4 | Tạo hồ sơ mới bị chặn (409); 1 hồ sơ chuyển chỉ xem theo `ReadingSlotService`; không xóa gì |
| E14 | Nâng Đọc → Sáng tạo khi có Add-on | `UserAddOn.ExpiresAt` và `SubscriptionId` chuyển sang chu kỳ mới |
| E15 | Gia hạn sớm (xếp lịch) khi có Add-on | Add-on vẫn hết cùng chu kỳ hiện tại |
| E16 | Kích hoạt sớm chu kỳ kế vì hết lượt đọc | Hồ sơ/trợ lý cộng thêm vẫn đến `ExpiresAt`; lượt đọc cộng thêm không cộng vào chu kỳ mới |
| E17 | Add-on +20 lượt đọc, gói 60 lượt | Hạn mức chu kỳ = 80; kích hoạt sớm chỉ khi dùng đủ 80 |
| E18 | Add-on +20 lượt đọc khi hạn mức gói là không giới hạn | Vẫn không giới hạn |
| E19 | Add-on +5 trợ lý/ngày, gói 5/ngày | Lượt thứ 10 trong ngày được, lượt thứ 11 bị chặn |
| E20 | Webhook và đánh dấu đã trả cùng đến cho Add-on 0 lượt AI | Chỉ một `UserAddOn` |
| E21 | Mua Add-on khi chu kỳ còn ≤ 15 phút | 409 khi tạo giao dịch; danh sách gói báo `IsPurchasable = false` |
| E22 | Admin đánh dấu đã trả Add-on khi chu kỳ đã hết | `SubscriptionId = null`, hiệu lực 1 tháng; hồ sơ cộng vào mức Miễn phí; lượt đọc cộng thêm không áp |
| E23 | Creator | Quyền lợi không đổi (không cộng Add-on) |
| E24 | Add-on cũ chỉ có lượt AI | Hành vi như cũ: chỉ có `CreditLot`, không có `UserAddOn` |
| E25 | `WeeklyNewLibraryStoriesOverride` lớn hơn hạn mức gốc + cộng thêm | Lấy giá trị lớn hơn |

## 8. Test cần viết

Backend (`tests/StoryPlatform.UnitTests`):
- `Features/Payments/PaymentServiceTests.cs`: R1–R8 cho tạo và sửa (E1–E7); chốt cột trên giao dịch theo loại gói; E21; danh sách gói có `AddOnBenefits`, `AddOnExpiresAt` và trạng thái khóa.
- `Features/Payments/SubscriptionServiceTests.cs`: áp Add-on tạo `UserAddOn` (E11, E24), chống áp hai lần (E20), nâng gói (E14), gia hạn sớm (E15), kích hoạt sớm (E16), không còn chu kỳ (E22).
- `Features/PlanBenefits/PlanBenefitServiceTests.cs`: E8–E10, E12, E17, E18, E23, E25.
- Test hồ sơ trẻ / ô đọc (thư mục ChildProfiles đang có): E13.
- Test trợ lý viết (StoryAssistance hoặc OutlineExpansion): E19.
- Migration: chạy được trên DB trống và DB có dữ liệu. Giao dịch cũ có `BenefitsSnapshotted = false`.

Frontend (`src/tests/unit/staff/`, `src/tests/unit/account/` nếu có):
- Form Add-on hiện 4 ô, khóa Lưu khi tất cả bằng 0, gửi `addOnBenefits` đúng.
- Form gói chu kỳ không gửi `addOnBenefits`.
- Chip Add-on trên bảng.
- Danh sách quyền lợi và câu xác nhận mua Add-on trên trang phụ huynh liệt kê đủ phần cộng thêm cùng ngày hết hạn.
- Các test hiện có (`adminPlanBenefits.test.ts`, `adminPlansLibraryLimit.test.tsx`, `financeFacts.test.tsx`) vẫn pass mà không phải sửa kỳ vọng. Nếu hỏng thì dừng và báo.

## 9. File dự kiến sửa

Backend
- `src/Core/StoryPlatform.Domain/Entities/SubscriptionPlan.cs`, `PaymentTransaction.cs`, **mới** `UserAddOn.cs`
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/SubscriptionPlanConfiguration.cs`, `PaymentTransactionConfiguration.cs` (nếu có), **mới** `UserAddOnConfiguration.cs`, DbContext (DbSet), migration mới
- `src/Core/StoryPlatform.Application/Features/Payments/DTOs/PaymentDtos.cs`
- `src/Core/StoryPlatform.Application/Features/Payments/Services/PaymentService.cs`
- `src/Core/StoryPlatform.Application/Features/Payments/Services/SubscriptionService.cs`
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/DTOs/PlanBenefitsDto.cs`
- `src/Core/StoryPlatform.Application/Features/PlanBenefits/Services/PlanBenefitService.cs`
- Các file test liệt kê ở mục 8

Frontend
- `src/app/features/staff/CreatePlanDialog.tsx`, `src/app/features/staff/plan-settings/CreatePlanBenefitsSection.tsx` (hoặc component mới cho phần cộng thêm), `src/app/features/staff/AdminSystem.tsx`
- `src/app/features/account/PaymentSection.tsx`
- `src/app/types/backendContracts.ts`, `src/app/types/planSettings.ts`
- Test frontend tương ứng

## 10. Tài liệu cần cập nhật (Claude viết)

- `AI_Storytelling_Backend/docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`: trường DTO mới, quy tắc R1–R8, vòng đời Add-on, quy tắc 15 phút.
- Nếu có tài liệu nghiệp vụ về Luồng 2 / Luồng 5 nhắc đến Add-on chỉ có lượt AI thì cập nhật theo.

## 11. Ràng buộc

- Không đổi route hay tên trường hiện có. Chỉ thêm trường mới, nullable hoặc có default.
- Giao dịch và chu kỳ cũ phải chạy y như trước.
- Toàn bộ thay đổi khi áp Add-on nằm trong transaction và khóa tài khoản có sẵn của `ApplyPaidTransactionAsync`.
- Code do Codex viết theo CLAUDE.md gốc. Claude review và tự chạy `dotnet build`, `dotnet test`, `npm run build`, `npm test`.

## 12. Các lựa chọn Claude tự quyết (người dùng kiểm khi đọc)

1. Mức trần ở R2–R5.
2. Tên gói không trùng với mọi gói, kể cả gói ngừng bán.
3. Gửi trường không thuộc loại gói thì từ chối (400), không lặng lẽ bỏ qua.
4. Khóa mua Add-on khi chu kỳ còn ≤ 15 phút.
5. Khi kích hoạt sớm chu kỳ vì hết lượt đọc, lượt đọc cộng thêm không mang sang; hồ sơ và trợ lý cộng thêm vẫn giữ đến hạn.
6. Không có Add-on cho đọc to.
