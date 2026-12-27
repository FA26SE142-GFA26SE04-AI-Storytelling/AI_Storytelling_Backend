# Gỡ vì vi phạm chỉ mất lượt của tháng bị gỡ — Thiết kế

Ngày: 2026-12-27
Phạm vi: Backend (`AI_Storytelling_Backend`)
Trạng thái: đã duyệt và đã triển khai ngày 27/12/2026 trên nhánh `fix/violation-removal-month-scope` (Claude code, vì Codex hết hạn mức)
Spec liên quan: `2026-12-11-creator-violation-earnings-design.md` (spec này sửa bước 2 của mục 4.2 trong đó), và `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-27-creator-statistics-clarity-design.md` (làm độc lập).

## 1. Lý do

Luật đã chốt: truyện bị gỡ và khóa vì vi phạm mất toàn bộ lượt hợp lệ của **tháng bị gỡ**. Lượt của các tháng trước được giữ.

`CreatorStatisticsService.WasPublishedAt` lại xét "bị gỡ trong kỳ" theo **toàn bộ khoảng đang truy vấn** (`budgetStart` đến `toExclusive`). Khoảng dài hơn một tháng thì truyện mất cả lượt của các tháng trước.

Đã tái hiện bằng test tạm: tháng 11 đã chốt 900 đ, truyện có 1 lượt trong tháng 11 và bị gỡ đầu tháng 12.

| Khoảng xem | `MyValidReads` | `EstimatedEarningsVnd` | `ForfeitedValidReads` | Tổng `Stories[].EstimatedEarningsVnd` |
|---|---|---|---|---|
| 01/11–30/11 | 1 | 900 | 0 | 900 |
| 01/11–28/12 | **0** | 900 | **1** | **0** |

Nơi bị ảnh hưởng (mọi nơi gọi `GetValidReadsAsync`):

| Nơi | Hậu quả |
|---|---|
| Tab Lượt đọc và Thu nhập, khoảng "3 tháng" hoặc tùy chọn nhiều tháng | Thiếu lượt, báo "Bị trừ do vi phạm" cho lượt không bị phạt |
| Số "chưa chốt" ở tab Nhận tiền (khoảng tính bắt đầu từ đầu tháng trước) | Ước tính thấp hơn đúng |
| Tiêu chí đối tác `valid_reads` (cửa sổ mặc định 90 ngày) | Creator có thể trượt tiêu chí oan |
| **Admin bấm "Chốt ngay"** (`CloseNowAsync`) khi tháng trước chưa chốt | **Trả thiếu tiền thật**: một kỳ gồm cả tháng trước và tháng này, truyện bị gỡ trong tháng này mất cả lượt tháng trước |

Chốt tự động (`CloseDuePeriodAsync`) chỉ chốt trong một tháng nên không trả thiếu vì lỗi này.

Đã chạy thử trên bản sao tạm cho `GetRevenueAsync`, `GetReadingAsync`, `GetPeriodEarningsAsync` (hàm mà "Chốt ngay" dùng để tính tiền) và tiêu chí `valid_reads`: cả bốn đều thiếu lượt của tháng trước. Chưa chạy trọn luồng `CloseNowAsync` và chưa đối chiếu dữ liệu thật.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Một lượt đọc hợp lệ hay không chỉ phụ thuộc vào lượt đó và truyện, không phụ thuộc vào khoảng đang xem.
- Số của khoảng nhiều tháng bằng tổng số của từng tháng trong khoảng (với truyện bị gỡ vì vi phạm).

**Không làm**
- Không đổi mức phạt: vẫn mất cả tháng bị gỡ, kể cả lượt trước lúc gỡ.
- Không thu hồi và không tính lại kỳ đã chốt.
- Không đổi tiêu chí `no_violation_removals`, `Share`, `Proportion`, giới hạn lượt theo trẻ/ngày/gia đình.
- Không đổi API, DTO, schema, migration, frontend, mobile.

**Phản mục tiêu**
- Cắt khoảng thành từng tháng rồi gọi `GetValidReadsAsync` nhiều lần: tốn truy vấn, và nơi gọi nào quên cắt thì lỗi còn nguyên.
- Lấy ranh giới tháng theo UTC. Tháng luôn tính theo giờ Việt Nam.
- Sửa riêng cho `GetRevenueAsync` và để các nơi khác giữ luật cũ.

## 3. Phương án đã chọn

Với truyện bị gỡ vì vi phạm, mốc cắt là **đầu tháng bị gỡ theo giờ Việt Nam**:

- lượt hoàn thành trước `VietnamTime.StartOfMonthUtc(ArchivedAt)`: được tính;
- lượt từ mốc đó trở đi: không được tính.

`WasPublishedAt` không cần biết khoảng truy vấn nữa, nên bỏ hai tham số `from` và `toExclusive`.

## 4. Quy tắc

### 4.1 `WasPublishedAt(Story story, DateTime readAt, bool ignoreViolationRemoval = false)`

Giữ nguyên thứ tự của spec 2026-12-11 mục 4.2, chỉ đổi bước 2:

1. `PublishedAt == null`, hoặc `readAt < PublishedAt`, hoặc `Status == Rejected` và `ArchivedAt == null` → không tính.
2. `ArchivedAt != null`:
   - gỡ vì vi phạm (`ArchivedReason != SupervisorPreference`, gồm cả `null` như hiện tại) và `ignoreViolationRemoval == false` → tính khi `readAt < VietnamTime.StartOfMonthUtc(ArchivedAt)`;
   - còn lại → tính khi `readAt < ArchivedAt`.
3. `IsPublished` → tính.
4. `UnpublishedAt != null` → tính khi `readAt < UnpublishedAt`.
5. Còn lại → không tính.

### 4.2 Nơi gọi

Trong `GetValidReadsAsync`, chỉ đổi lời gọi `WasPublishedAt`. Biến `budgetStart` và `toExclusive` vẫn cần cho truy vấn phiên đọc và hạn mức tháng của gia đình.

Phần bị trừ (`Forfeited*`) giữ nguyên công thức "giả sử không bị phạt trừ đi thực tế". Nó tự đúng theo luật mới.

## 5. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Gỡ tháng 12, xem 01/11–31/12 | Lượt tháng 11 được tính. Lượt tháng 12 mất và vào `Forfeited*` |
| Gỡ 20/11, xem 01/11–10/11 (khoảng kết thúc trước lúc gỡ, cùng tháng) | Lượt mất và vào `Forfeited*`. **Đổi so với hiện tại** (đang được tính). Đây là đúng luật, và nhờ vậy số không đổi khi đổi khoảng xem |
| Kỳ 01/11–09/11 đã chốt, truyện bị gỡ 20/11 | Tiền đã cộng giữ nguyên. Lượt xem lại bằng 0, `Forfeited*` > 0: hành vi đã chấp nhận ở spec 2026-12-11 mục 5 |
| Truyện bị gỡ trong cùng tháng, sau ngày cuối của kỳ và trước lúc chốt kỳ giữa tháng | Không được trả, vì cùng tháng bị gỡ. Hiện đang được trả |
| "Chốt ngay" cho 01/11–09/12, truyện bị gỡ 05/12 | Lượt tháng 11 được trả, lượt tháng 12 không |
| Gỡ lúc 00:30 ngày 01/12 giờ Việt Nam (17:30 UTC ngày 30/11) | Tháng bị gỡ là tháng 12. Lượt tháng 11 được giữ |
| `ignoreViolationRemoval == true` | Vẫn dùng `readAt < ArchivedAt` |
| Phụ huynh tự gỡ (`SupervisorPreference`) | Không đổi |
| Truyện chờ sửa rồi bị gỡ và khóa | Theo bước 2, như hiện tại |
| Lượt của truyện bị phạt và hạn mức gia đình | Lượt bị phạt không chiếm hạn mức, như hiện tại. Lượt của tháng trước được tính lại nên chiếm hạn mức của chính tháng đó |

## 6. File cần sửa

- `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs`
  - `WasPublishedAt`: theo mục 4.1, bỏ tham số `from`, `toExclusive`.
  - `GetValidReadsAsync`: sửa lời gọi.
  - Sửa `<summary>` của hai hàm: đổi "vi phạm trong kỳ mất hết lượt của kỳ" thành "mất hết lượt của tháng bị gỡ (giờ Việt Nam)".
- `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`: thêm test mục 7.

Không sửa file nào khác.

**Lưu ý:** ngày 27/12/2026, `CreatorStatisticsServiceTests.cs` đang có thay đổi chưa commit của việc "chốt tỉ lệ quỹ theo gói" (`2026-12-27-monthly-plan-fund-rate-snapshot-design.md`). Chỉ bắt đầu khi việc đó đã commit xong, để hai bên không ghi đè nhau.

## 7. Test cần viết

Dùng dữ liệu sẵn có của lớp test: `PeriodStart` 01/11/2026, `PeriodEnd` 30/11/2026, `Morning` 15/11, `Completed`, `StoryOf`, `ClosedPeriod`, `RevenueSut`. Truyện bị gỡ luôn đặt `Status = Rejected`, `IsPublished = false`, `ArchivedReason = Inappropriate`.

1. `Revenue_RangeAcrossMonths_KeepsReadsBeforeTheRemovalMonth`: `ClosedPeriod(9, PeriodStart, PeriodEnd, 900)`, 1 lượt tháng 11, gỡ 05/12. Xem 01/11–28/12: `MyValidReads == 1`, `ForfeitedValidReads == 0`, `EstimatedEarningsVnd == 900`, tổng `Stories[].EstimatedEarningsVnd == 900`.
2. `Revenue_RangeAcrossMonths_ForfeitsOnlyTheRemovalMonth`: 1 lượt tháng 11, 1 lượt 02/12, gỡ 05/12. Xem 01/11–31/12: `MyValidReads == 1`, `ForfeitedValidReads == 1`.
3. `Reading_RangeAcrossMonths_KeepsReadsBeforeTheRemovalMonth`: như test 1 với `GetReadingAsync`, `ValidReads == 1`.
4. `PeriodEarnings_RangeAcrossMonths_PaysReadsBeforeTheRemovalMonth`: `GetPeriodEarningsAsync` cho 01/11–09/12, lượt tháng 11 và lượt tháng 12 của truyện bị gỡ 05/12: `TotalValidReads == 1`. Đây là trường hợp "Chốt ngay".
5. `ValidRead_RemovedLaterInTheSameMonth_DoesNotCountInAnEarlierRange`: lượt 05/11, gỡ 20/11, xem 01/11–10/11: `MyValidReads == 0`, `ForfeitedValidReads == 1`.
6. `ValidRead_RemovalMonth_FollowsVietnamTime`: lượt tháng 11, `ArchivedAt` = 30/11 17:30 UTC, xem 01/11–31/12: `MyValidReads == 1`. Đổi `ArchivedAt` thành 30/11 16:30 UTC: `MyValidReads == 0`.
7. `Content_PartnerValidReads_KeepsReadsBeforeTheRemovalMonth`: cửa sổ đối tác chứa cả tháng có lượt và tháng bị gỡ. `Current` của `valid_reads` gồm lượt của tháng trước.

Test 1, 2, 5, 6 dùng `RevenueSut` với đồng hồ sau ngày gỡ (ví dụ 09/12/2026). Test 7 cần `Quota()` và `FixedClock` cùng ngày đó, vì `ContentSut()` cố định ở 30/11.

Trước khi sửa code, cả 7 test phải fail (với test 6 là nửa đầu). Các tình huống này đã được chạy thử trên bản sao tạm: sai với code hiện tại, đúng với cách sửa ở mục 4.

Test cũ giữ nguyên kỳ vọng. Khi áp thử cách sửa này trên bản sao tạm, mọi test unit có tên chứa `Creator` đều pass (964 test). Test cũ hỏng thì dừng và báo.

## 8. Ảnh hưởng khi triển khai

- Số trên màn hình của khoảng nhiều tháng có thể tăng, và "Bị trừ do vi phạm" có thể giảm.
- Creator có thể đạt lại tiêu chí `valid_reads`. Số truyện bị gỡ vẫn được xét riêng, nên người vượt ngưỡng vi phạm không được lên hạng nhờ thay đổi này.
- Kỳ đã chốt không đổi. Nếu trước đây Admin từng "Chốt ngay" một kỳ qua hai tháng, trong khi có truyện bị gỡ ở tháng sau, thì Creator đó có thể đã bị trả thiếu. Spec này không xử lý. Nhóm cần tra dữ liệu và quyết định riêng.
- An toàn trẻ em: không mở lại truyện bị gỡ, không đổi nội dung trẻ thấy.

## 9. Tài liệu cần cập nhật (Claude làm sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, danh sách điều kiện lượt hợp lệ, điều 7: đổi "trong kỳ" thành "tháng bị gỡ, tính theo giờ Việt Nam".
- `2026-12-11-creator-violation-earnings-design.md` mục 4.2 bước 2: thêm ghi chú trỏ tới spec này.

## 10. Lệnh kiểm chứng

```powershell
dotnet build
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~Creator"
dotnet test tests/StoryPlatform.IntegrationTests --filter "FullyQualifiedName~CreatorStatisticsApiTests"
```
