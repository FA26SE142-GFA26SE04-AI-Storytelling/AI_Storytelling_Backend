# Cấu hình "Thời gian & thói quen" cho hồ sơ bé — Design

Ngày: 23/11/2026 · Trạng thái: đã chốt với người dùng qua brainstorming · Triển khai 2 đợt (đợt 1 đã làm xong; đợt 2 thiết kế chi tiết ở cuối)

## Bối cảnh

- Cấu hình hồ sơ bé hiện có: thông tin hồ sơ (`ChildProfile`), hồ sơ học tập (`LearningProfile`), chính sách an toàn (`SafetyPolicy`, gồm cả công tắc tương tác). Chưa có cấu hình nào về **lúc nào** bé được dùng app, **bao lâu** thì nghỉ, **giờ ngủ**, **thời gian màn hình** hay **thói quen đọc**.
- Tài liệu nghiệp vụ v14 (WF-L1A, SCR-L1A-02) chưa có phần này. Đây là tính năng mới, sau khi làm xong cần bổ sung vào tài liệu.
- Hạ tầng có thể dùng lại:
  - **Phiên bé:** `ChildSession` có idle-timeout 20 phút. Middleware JWT (`ServiceExtensions`, `OnTokenValidated`) ghi `LastActivityAt` tối đa 1 lần mỗi phút.
  - **Cổng vào phiên:** `ChildAccessCredentialService.EnsureChildCanEnterAsync` là cổng chung của mọi lối vào phiên bé (Easy Login, ProfileSwitcher, "Cho bé đọc truyện này").
  - **Tín hiệu trong lúc đọc:** `ChildReadingService.GetSignalAsync` (`GET /child/reading/sessions/{id}/signal`) được app gọi mỗi ≤ 10 giây, đã dùng để buộc thoát phiên (`ForceExited`).
  - **Đồng hồ:** `TimeProvider` (dùng trong `ReadingSlotService`) và `VietnamTime` (UTC+7).
  - **Chuỗi ngày đọc:** `Achievement.StreakDays` cùng huy hiệu 3 và 7 ngày đã có (dùng ở đợt 2).
  - **Thông báo:** chỉ có thông báo trong app gửi cho người dùng (`Notification.RecipientUserId`). Không có push xuống máy của bé.

## Mục tiêu

Phụ huynh có **một phần cấu hình riêng "Thời gian & thói quen"** cho từng bé, chia 3 tab:

| Tab | Nội dung | Đợt |
|---|---|---|
| Giờ sinh hoạt | Khung giờ được dùng app (ngày thường / cuối tuần, tối đa 2 khung), giờ đi ngủ | 1 |
| Nghỉ ngơi & màn hình | Nghỉ mắt bắt buộc, loại nhắc khi nghỉ (mắt / uống nước / vận động), giới hạn phút nhìn màn hình mỗi ngày | 1 |
| Thói quen đọc | Giờ đọc hằng ngày và nhắc nhở, mục tiêu số ngày đọc mỗi tuần, chuỗi ngày đọc liên tiếp | 2 |

Backend kiểm tra các luật này để bé không lách được bằng cách tắt app hay đổi giờ trên máy.

## Quyết định đã chốt

| # | Câu hỏi | Chốt |
|---|---|---|
| 1 | Hết khung / giờ ngủ / hết phút khi bé đang đọc | Báo trước 5 phút. Đến mốc thì không mở được truyện mới; truyện đang đọc được gia hạn tối đa 10 phút rồi kết thúc phiên, giữ tiến độ. |
| 2 | Số khung mỗi loại ngày | Tối đa 2. |
| 3 | Nghỉ mắt | Bắt buộc: đọc liên tục X phút (15–60) thì khóa Y phút (1–15), hết giờ tự mở. Màn nghỉ hiện một lời nhắc (mắt / uống nước / vận động) trong các loại phụ huynh đã chọn. |
| 4 | Thời gian nhìn màn hình | Có giới hạn phút mỗi ngày, tách ngày thường / cuối tuần. Đếm toàn bộ lúc bé dùng app (mọi request của phiên bé), không chỉ lúc đọc truyện. |
| 5 | Giờ đi ngủ | Mốc riêng cho ngày thường / cuối tuần (không thay giờ kết thúc khung). Từ giờ ngủ đến sáng hôm sau bị chặn. |
| 6 | Nhắc nhở (đợt 2) | Hướng (a): backend trả lịch nhắc, app của bé tự đặt thông báo cục bộ. Không push, không job nền. |
| 7 | Mục tiêu thói quen (đợt 2) | Theo số ngày có đọc trong tuần (1–7). |
| 8 | Mặc định | Tắt. Phụ huynh tự bật; form điền sẵn gợi ý theo độ tuổi. Hồ sơ cũ và seed không đổi hành vi. |
| 9 | Cách làm | Một bảng cấu hình riêng, controller riêng, kiểm tra ở backend. |

## Thiết kế đợt 1

### 1. Dữ liệu

**`ReadingSchedule`** (bảng `reading_schedules`, quan hệ 1–1 với `child_profiles`, unique `ChildProfileId`). Kế thừa `BaseEntity`. Chưa có dòng thì coi như tắt.

| Nhóm | Cột | Kiểu / mặc định | Ràng buộc |
|---|---|---|---|
| Chung | `ChildProfileId` | int, FK Restrict | unique |
| | `Enabled` | bool, `false` | |
| Giờ ngủ | `BedtimeWeekday`, `BedtimeWeekend` | `TimeOnly?` | 18:00–23:30 |
| Nghỉ mắt | `BreakEnabled` | bool | |
| | `BreakAfterMinutes` | int, 20 | 15–60 |
| | `BreakDurationMinutes` | int, 5 | 1–15 |
| | `BreakRemindEyes`, `BreakRemindWater`, `BreakRemindMove` | bool, `true` | bật nghỉ mắt thì phải chọn ≥ 1 loại |
| Màn hình | `ScreenLimitEnabled` | bool | |
| | `ScreenLimitWeekdayMinutes` | int, 60 | 10–240 |
| | `ScreenLimitWeekendMinutes` | int, 120 | 10–240 |
| Trạng thái lúc chạy (backend ghi) | `ContinuousReadingSince`, `LastReadingSeenAt`, `BreakUntil` | `DateTime?` UTC | xóa mỗi lần phụ huynh lưu |
| | `UsageDate` | `DateOnly?` | ngày Việt Nam đang đếm |
| | `UsageSeconds` | int, 0 | số giây dùng app trong `UsageDate`; **không** xóa khi lưu |

**`ReadingScheduleWindow`** (bảng `reading_schedule_windows`, FK `ReadingScheduleId` Cascade): `DayType` (enum `ScheduleDayType` { `Weekday` = 1, `Weekend` = 2 }, lưu string), `Slot` (1–2), `StartTime`, `EndTime` (`TimeOnly`, giờ Việt Nam). Unique (`ReadingScheduleId`, `DayType`, `Slot`).

- Thời gian màn hình lưu ngay trên dòng `reading_schedules`, không thêm bảng riêng. Lý do: middleware chỉ cần cập nhật dòng đã có, không phải insert, nên không có rủi ro trùng khóa khi hai request đến cùng lúc. Hệ quả: chỉ đếm khi phụ huynh đã lưu cấu hình ít nhất một lần (kể cả khi đang tắt). Bật giới hạn giữa ngày thì phần đã dùng trước lúc có dòng cấu hình không được tính.
- Không cần seed. Migration: `AddReadingSchedules`.
- Xóa hồ sơ bé là xóa mềm, `ChildProfileEraser` không đụng tới các bảng cấu hình, nên không cần sửa eraser.

### 2. Luật — `ReadingSchedulePolicy` (class thuần, không truy cập DB)

**Múi giờ:** cố định Việt Nam (`VietnamTime`). Thứ 7 và Chủ nhật là cuối tuần, xét theo ngày Việt Nam của thời điểm kiểm tra.

**Khung giờ:** mỗi khung có `Start < End`, không vắt qua nửa đêm. Hai khung cùng loại ngày không được chồng nhau; chạm nhau (`End1 == Start2`) thì hợp lệ và được gộp làm một khi đánh giá. Không có khung nào thì không giới hạn theo khung. **Quyết định 24/11/2026 (sau review tổng):** quy tắc này áp dụng riêng cho từng loại ngày. Loại ngày không có khung nào (ví dụ chỉ đặt khung ngày thường, để trống cuối tuần) thì cả ngày đó không bị chặn theo khung; giờ ngủ, giới hạn màn hình và nghỉ mắt vẫn áp dụng bình thường.

**Giai đoạn giờ ngủ:** với ngày D có giờ ngủ B, giai đoạn ngủ là từ `D + B` đến giờ thức của D+1. Giờ thức là đầu khung sớm nhất của D+1 nếu loại ngày đó có khung, ngược lại là 06:00. Khi kiểm tra xét cả giai đoạn ngủ của hôm nay và hôm trước.

**Thời gian màn hình:**
- **Cách đếm:** mỗi lần middleware ghi hoạt động của phiên bé (tối đa 1 lần mỗi phút), cộng khoảng cách tới lần ghi trước của phiên đó vào `UsageSeconds`, nếu khoảng cách ≤ 2 phút. Khoảng cách dài hơn coi như bé đã rời app nên không cộng. Sang ngày mới (theo giờ Việt Nam) thì đặt `UsageDate` = hôm nay và `UsageSeconds` = 0.
- **Yêu cầu với frontend:** khi bé ở ngoài truyện, app gọi `/me` mỗi ≤ 60 giây (vừa để hiện đếm ngược, vừa để giữ việc đếm). Trong truyện, app đã gọi `signal` mỗi ≤ 10 giây.

**`Evaluate(schedule, windows, nowUtc, readingStartedAtUtc?)`** trả về một `ReadingTimeStatus`. Các trạng thái xét theo thứ tự ưu tiên:

| # | `State` | Khi nào |
|---|---|---|
| 0 | `Allowed` | Tính năng tắt hoặc chưa có cấu hình. |
| 1 | `Break` | `BreakEnabled` và `now < BreakUntil`. Kèm `BreakActivity`. |
| 2 | `Grace` (lý do `Bedtime`) / `Bedtime` | Đang trong giai đoạn ngủ. Nếu phiên đọc bắt đầu trước giờ ngủ và `now < giờ ngủ + 10 phút` thì `Grace`, ngược lại `Bedtime` (kèm `NextAllowedAt` = giờ thức). |
| 3 | `Grace` (lý do `ScreenLimit`) / `ScreenLimitReached` | Bật giới hạn và số giây đã dùng ≥ giới hạn hôm nay. Nếu đang có phiên đọc mở và số giây đã dùng < giới hạn + 600 thì `Grace`, ngược lại `ScreenLimitReached`. |
| 4 | `Grace` (lý do `Window`) / `Outside` | Có khung và lúc này nằm ngoài khung. `Grace` khi có phiên đọc, khung gần nhất (hôm nay hoặc hôm trước) đã kết thúc lúc E, phiên bắt đầu trước E và `now < E + 10 phút`. Ngược lại `Outside`, kèm `NextAllowedAt` là đầu khung kế tiếp. Tính theo E vì phiên đọc dở từ hôm trước khi mở lại vẫn giữ `StartedAt` cũ. |
| 5 | `EndingSoon` / `Allowed` | Còn lại. `EndsAt` là mốc sớm nhất trong ba mốc: cuối khung hiện tại, giờ ngủ hôm nay, lúc hết phút màn hình. `EndReason` cho biết mốc đó là gì. `EndingSoon` khi `EndsAt − now ≤ 5 phút`. |

**Gia hạn khi nhiều mốc chặn chồng nhau** (bổ sung 23/11/2026 sau review): các mục 2–4 được xét cùng lúc, không dừng ở mục đầu tiên. Chỉ trả `Grace` khi **mọi** điều kiện chặn đang có hiệu lực đều còn trong thời gian gia hạn của chính nó. Khi đó `GraceEndsAt`, `EndsAt` và `EndReason` lấy theo điều kiện có hạn gia hạn sớm nhất. Nếu có ít nhất một điều kiện đã hết gia hạn thì trả trạng thái chặn có ưu tiên cao nhất trong các điều kiện đang có hiệu lực. Nhờ vậy tổng thời gian gia hạn không bao giờ quá 10 phút kể từ mốc chặn đầu tiên. Ví dụ: khung kết thúc 20:25 và giờ ngủ 20:30 thì bé chỉ được đọc tới 20:35, không phải 20:40. Với `Grace` do hết phút màn hình, `EndsAt` là lúc vừa dùng hết phút.

Mọi trạng thái đều kèm `BedtimeAt` (giờ ngủ đang áp dụng hoặc sắp tới hôm nay), `ScreenMinutesUsed` và `ScreenMinutesLimit` (null khi không bật giới hạn).

**Loại nhắc khi nghỉ:** chọn trong các loại phụ huynh đã bật, xoay vòng theo số phút của `BreakUntil`, nên trong cùng một lượt nghỉ luôn cho cùng một loại.

| Loại | Câu nhắc |
|---|---|
| `Eyes` | "Nhìn ra xa một chút cho mắt nghỉ nhé!" |
| `Water` | "Bé uống một ngụm nước nhé!" |
| `Move` | "Bé đứng dậy vươn vai, nhảy nhẹ vài cái nhé!" |

**Đếm đọc liên tục (nghỉ mắt):** chỉ cập nhật trong `signal`.
- Ngưỡng coi như "đã nghỉ" = `max(BreakDurationMinutes, 2)` phút.
- Nếu chưa có mốc bắt đầu, hoặc khoảng cách từ lần thấy trước ≥ ngưỡng, thì bắt đầu đếm lại từ `now`.
- Khi đã đọc liên tục đủ `BreakAfterMinutes` thì đặt `BreakUntil = now + BreakDurationMinutes`.
- Hết giờ nghỉ thì xóa `BreakUntil` và bắt đầu đếm lại.
- `LastReadingSeenAt` được ghi tối đa 1 lần mỗi phút.

**Validation khi lưu** (trả câu lỗi đầu tiên):

| Điều kiện | Câu lỗi |
|---|---|
| `BreakAfterMinutes` ngoài 15–60 | "Nghỉ sau mỗi 15–60 phút đọc." |
| `BreakDurationMinutes` ngoài 1–15 | "Thời gian nghỉ từ 1 đến 15 phút." |
| Bật nghỉ mắt mà không chọn loại nhắc nào | "Hãy chọn ít nhất một lời nhắc khi nghỉ (mắt, uống nước, vận động)." |
| Giới hạn màn hình ngoài 10–240 phút | "Giới hạn màn hình từ 10 đến 240 phút mỗi ngày." |
| Giờ ngủ ngoài 18:00–23:30 | "Giờ đi ngủ phải từ 18:00 đến 23:30." |
| Loại ngày không hợp lệ | "Loại ngày không hợp lệ." |
| Khung có giờ bắt đầu không trước giờ kết thúc | "Giờ bắt đầu phải trước giờ kết thúc." |
| Hơn 2 khung cho một loại ngày | "Mỗi loại ngày tối đa 2 khung giờ." |
| Khung chồng nhau | "Hai khung giờ ngày thường đang chồng nhau." / "Hai khung giờ cuối tuần đang chồng nhau." |
| Giờ không đúng dạng `HH:mm` | "Giờ không hợp lệ, hãy dùng dạng HH:mm." |

Các giá trị nghỉ mắt và màn hình luôn được kiểm, kể cả khi đang tắt, vì form luôn gửi giá trị đã điền sẵn.

### 3. API cho phụ huynh — `ReadingScheduleController`

Route theo quy ước `api/v1/[controller]` (giống `SafetyPolicy`). Role `User`, chỉ chủ hồ sơ được gọi (`IChildProfileAccessGuard.EnsureOwnerAsync`, sai chủ thì 403 "Bạn không có quyền với hồ sơ trẻ này.").

- **`GET /api/v1/ReadingSchedule/{childProfileId}`** trả `ReadingScheduleDto`:
  - `enabled`, `bedtimeWeekday`, `bedtimeWeekend` (`"HH:mm"` hoặc null).
  - `breakEnabled`, `breakAfterMinutes`, `breakDurationMinutes`, `breakRemindEyes`, `breakRemindWater`, `breakRemindMove`.
  - `screenLimitEnabled`, `screenLimitWeekdayMinutes`, `screenLimitWeekendMinutes`.
  - `windows[]` (`dayType`, `slot`, `startTime`, `endTime`).
  - `isSuggested`.

  Nếu chưa có dòng nào thì trả `enabled = false`, `isSuggested = true` kèm gợi ý theo tuổi (không ghi DB):

  | AgeBand | Giờ ngủ | Nghỉ mắt | Màn hình (ngày thường / cuối tuần) | Khung ngày thường | Khung cuối tuần |
  |---|---|---|---|---|---|
  | `Age_6_8` | 20:30 / 20:30 | bật, sau 20 phút, nghỉ 5 phút, cả 3 loại nhắc | bật, 45 / 90 | 18:00–20:00 | 08:00–11:00, 15:00–20:00 |
  | `Age_9_10` | 21:00 / 21:00 | bật, sau 30 phút, nghỉ 5 phút, cả 3 loại nhắc | bật, 60 / 120 | 18:00–20:30 | 08:00–11:30, 15:00–20:30 |

- **`PUT /api/v1/ReadingSchedule/{childProfileId}`** nhận `SetReadingScheduleRequestDto` (cùng các trường, trừ `isSuggested`):
  - Upsert dòng cấu hình và thay toàn bộ danh sách khung. Slot được gán lại theo giờ bắt đầu.
  - Xóa trạng thái nghỉ mắt đang chạy. **Giữ** `UsageDate` / `UsageSeconds`.
  - Ghi audit `SET_READING_SCHEDULE` qua `IAuditLogWriter`.
  - Thành công: "Lưu cấu hình thời gian đọc thành công."

### 4. Điểm kiểm tra phía bé

`ForbiddenException` nhận thêm tham số tùy chọn `errorCode`. Tham số mặc định null nên các chỗ gọi cũ không đổi. Mã lỗi đi vào `errors` của `ApiResponse`.

| State | Mã lỗi | Câu cho bé | Câu cho phụ huynh |
|---|---|---|---|
| `Break` | `READING_TIME_BREAK` | "Bé nghỉ mắt một chút nhé, còn N phút." | (cùng câu) |
| `Bedtime` | `READING_TIME_BEDTIME` | "Đến giờ đi ngủ rồi, chúc bé ngủ ngon!" | "Đã qua giờ đi ngủ của bé (20:30)." |
| `ScreenLimitReached` | `READING_TIME_SCREEN_LIMIT` | "Hôm nay bé dùng đủ thời gian rồi, mai mình đọc tiếp nhé!" | "Bé đã dùng hết 45 phút hôm nay." |
| `Outside` | `READING_TIME_OUTSIDE` | "Giờ đọc hôm nay hết rồi, hẹn bé lần sau nhé!" | "Ngoài khung giờ đọc của bé (khung kế tiếp: Thứ 7 08:00)." |

Các chỗ áp dụng:

| Chỗ | Hành vi |
|---|---|
| `EnsureChildCanEnterAsync`: Easy Login (câu cho bé), ProfileSwitcher và "Cho bé đọc truyện này" (câu cho phụ huynh) | 403 với mã lỗi và câu tương ứng ở bảng trên |
| `POST /child/reading/sessions` (mở truyện) | 403 như trên (câu cho bé) |
| `GET .../sessions/{id}/signal` | Gọi `TrackReading` rồi `Evaluate` (có xét gia hạn). `Outside`, `Bedtime`, `ScreenLimitReached`: phiên chuyển `ForceExited` (giữ tiến độ), trả `shouldExit = true`, `returnTo = "JourneyMap"` kèm câu cho bé. `Break`: **không** ngắt, app phủ màn nghỉ. `EndingSoon` / `Grace`: chỉ báo. |
| Middleware JWT của phiên bé | Mỗi lần ghi `LastActivityAt`, gọi `IScreenTimeRecorder` để cộng thời gian màn hình (lưu chung `SaveChanges`) |

- `ForceExitSignalDto` và `ChildSessionProfileDto` (`/me`) có thêm khối `readingTime`: `state`, `endReason`, `endsAt`, `graceEndsAt`, `breakUntil`, `breakActivity`, `nextAllowedAt`, `bedtimeAt`, `screenMinutesUsed`, `screenMinutesLimit`, `message`. Các trường cũ giữ nguyên.
- Phiên bị phụ huynh ngắt (`ForceExitRequestedAt`) giữ câu báo cũ. Phiên đã `ForceExited` vì hết giờ ở lần `signal` trước thì trả câu của trạng thái hiện tại, hoặc "Hết giờ đọc rồi, hẹn bé lần sau nhé!" nếu lúc này đã được dùng lại.
- Các endpoint khác của phiên đọc (progress, quiz, bookmark, …) không bị chặn thêm.

### 5. Test đợt 1

- **Unit `ReadingSchedulePolicy`:**
  - Biên khung giờ, ngày thường / cuối tuần qua nửa đêm, gia hạn kể cả qua nửa đêm, khung chạm nhau.
  - Giai đoạn ngủ: trước giờ ngủ, sau giờ ngủ, sau nửa đêm, giờ thức theo khung hoặc 06:00, gia hạn giờ ngủ.
  - Màn hình: cộng giây, sang ngày mới, khoảng cách > 2 phút, `EndingSoon` do sắp hết phút, `ScreenLimitReached`, gia hạn đến giới hạn + 10 phút.
  - Thứ tự ưu tiên; xoay vòng loại nhắc; mọi nhánh validation; câu báo.
- **Unit service:** gợi ý theo tuổi; lưu, thay khung và giữ thời gian đã dùng; giờ sai định dạng; sai chủ; cổng chặn với đủ 4 mã lỗi; `TrackReadingAsync`; `RecordActivityAsync`.
- **Unit tích hợp cổng:** Easy Login và mở truyện bị chặn; `signal` thoát với `Outside` / `Bedtime` / `ScreenLimitReached` nhưng không thoát với `Break`; `/me` có `readingTime`.
- **Integration:**
  - GET/PUT với sai chủ, Moderator, không có token.
  - PUT hai lần thay được khung.
  - Easy Login bị chặn ngoài khung và khi hết phút màn hình (seed `UsageSeconds`).
  - `/me` của bé trả `readingTime`, để kiểm việc nối DI và middleware.
  - Chặn sau giờ ngủ chỉ kiểm bằng unit test, vì đồng hồ integration cố định lúc 12:00 trong khi giờ ngủ phải từ 18:00.
  - Đồng hồ ứng dụng được cố định bằng `TimeProvider` giả.
- **Trang hướng dẫn:** `docs/api/reading-time-api-test-guide.html`, dựng từ template theo mục 13 của CLAUDE.md.

## Thiết kế đợt 2 — Thói quen đọc

Đã duyệt với người dùng ngày 24/11/2026. Mở rộng cùng bảng `reading_schedules`, cùng controller và cùng DI của đợt 1.

### Quyết định đã chốt

| # | Câu hỏi | Chốt |
|---|---|---|
| 1 | Thế nào là ngày "bé có đọc" | Ngày bé **hoàn thành ≥ 1 truyện** (`reading_sessions.Status = Completed`, tính theo `CompletedAt`, giờ Việt Nam). Khớp cách `ChildRewardService` đang tăng streak. |
| 2 | Giờ đọc hằng ngày | 1 giờ cho ngày thường và 1 giờ cho cuối tuần. Bỏ trống = không nhắc loại ngày đó. |
| 3 | Công tắc | `HabitEnabled` riêng, mặc định tắt, độc lập với `Enabled` (chặn giờ) để phụ huynh dùng nhắc nhở và mục tiêu mà không phải bật chặn. |
| 4 | Kênh nhắc | Hướng (a): `/me` trả lịch nhắc, app bé đặt thông báo cục bộ. Không push, không job nền, không thêm `NotificationType`. |
| 5 | Mục tiêu | Số ngày có đọc mỗi tuần (1–7), tuần tính từ Thứ 2. Chỉ hiển thị tiến độ, không thưởng, không thông báo khi đạt. |

### Dữ liệu

Thêm 4 cột vào `reading_schedules` (migration `AddReadingHabits`, cột nullable hoặc có mặc định nên hồ sơ cũ không đổi):

| Cột | Kiểu / mặc định | Ràng buộc |
|---|---|---|
| `HabitEnabled` | bool, `false` | |
| `ReadingReminderWeekday`, `ReadingReminderWeekend` | `TimeOnly?` | từ 06:00; trước giờ ngủ cùng loại ngày (nếu có đặt); nằm trong một khung cùng loại ngày nếu loại ngày đó có khung |
| `WeeklyGoalDays` | `int?` | 1–7 |

Các ràng buộc luôn được kiểm khi lưu, kể cả khi `HabitEnabled = false`. Câu lỗi:
- "Giờ nhắc đọc phải từ 06:00."
- "Giờ nhắc đọc phải trước giờ đi ngủ."
- "Giờ nhắc đọc phải nằm trong khung giờ được dùng."
- "Mục tiêu từ 1 đến 7 ngày mỗi tuần."

### Luật và tính toán

- **Tiến độ tuần:** số ngày Việt Nam khác nhau, trong tuần hiện tại (từ Thứ 2, `VietnamTime.StartOfWeekUtc`), có ít nhất một phiên `Completed` của bé (`CompletedAt` trong tuần, chưa xóa). `goalMetThisWeek = weeklyGoalDays != null && daysReadThisWeek >= weeklyGoalDays`.
- **Chuỗi ngày đọc:** dùng `Achievement.StreakDays` với quy tắc "còn hiệu lực" hiện có (trả 0 nếu `LastStreakDate` trước hôm qua). Quy tắc đó được tách thành hàm dùng chung `RewardPolicy.LiveStreakDays(...)`; `ChildRewardService` gọi lại hàm này, hành vi không đổi.
- **Lịch nhắc:** với mỗi ngày trong 7 ngày kể từ hôm nay (giờ Việt Nam), nếu loại ngày có giờ nhắc thì sinh một thời điểm UTC. Bỏ thời điểm đã qua, và bỏ lần nhắc của hôm nay nếu hôm nay bé đã hoàn thành ≥ 1 truyện. Chỉ sinh khi `HabitEnabled = true` (không phụ thuộc `Enabled`).
- **Giờ yên lặng:** với mỗi ngày D trong 7 ngày tới, nếu có giờ ngủ thì sinh khoảng từ giờ ngủ D đến giờ thức D+1 (cùng quy tắc giờ thức của đợt 1: đầu khung sớm nhất của D+1, nếu không có thì 06:00). Dùng cho việc app không gửi bất kỳ thông báo nào trong khoảng đó.
- **Câu nhắc:** "Đến giờ đọc truyện rồi, bé vào đọc nhé!" (hằng số trong policy).

### API

- **`GET /api/v1/ReadingSchedule/{childProfileId}`** (phụ huynh): `ReadingScheduleDto` thêm `habitEnabled`, `readingReminderWeekday`, `readingReminderWeekend` (`"HH:mm"` hoặc null), `weeklyGoalDays` và khối `habit` `{ streakDays, daysReadThisWeek, goalMetThisWeek }`. `habit` là null khi chưa lưu lần nào (`isSuggested = true`).
- **Gợi ý theo tuổi** (chỉ điền sẵn form, vẫn tắt): giờ nhắc 19:00 ngày thường và 09:00 cuối tuần; mục tiêu 3 ngày (6–8 tuổi), 4 ngày (9–10 tuổi).
- **`PUT`** nhận thêm 4 trường mới; trường vắng mặt giữ giá trị mặc định (tắt, null). Ghi audit như đợt 1 (snapshot gồm các trường mới).
- **`GET /api/v1/ChildAccessCredential/me`** (bé): `ChildSessionProfileDto` thêm `habit`: `{ enabled, streakDays, daysReadThisWeek, weeklyGoalDays, goalMetThisWeek, reminders: [{ at, message }], quietPeriods: [{ from, to }] }`. Khi chưa có cấu hình hoặc `HabitEnabled = false`: `enabled = false`, `reminders` và `quietPeriods` rỗng, `streakDays` vẫn trả. App gọi `/me` mỗi khi mở app và mỗi ≤ 60 giây (đã yêu cầu ở đợt 1) rồi đặt lại thông báo cục bộ.
- `/me` chỉ đọc, không đổi trạng thái.

### Thành phần mới

`ReadingHabitService` (`IReadingHabitService`): `GetProgressAsync(childProfileId)` và `GetChildHabitAsync(childProfileId)`. Phần tính lịch nhắc và giờ yên lặng là hàm thuần trong `ReadingSchedulePolicy` để test bằng giờ giả; service chỉ đọc DB (`reading_sessions`, `achievements`, `reading_schedules`).

### Test đợt 2

- **Unit policy:** validation (06:00, trước giờ ngủ, trong khung, ngày không có khung, mục tiêu 1–7, biên); sinh 7 ngày nhắc (loại ngày, bỏ thời điểm đã qua, bỏ hôm nay khi đã đọc, Chủ nhật sang Thứ 2); giờ yên lặng (có giờ ngủ, thiếu một loại ngày, giờ thức theo khung hoặc 06:00).
- **Unit service:** tiến độ tuần (nhiều phiên cùng ngày chỉ tính 1, phiên không `Completed`, phiên tuần trước, ranh giới Chủ nhật 23:59 / Thứ 2 00:00 giờ Việt Nam); streak còn hiệu lực hay hết; `goalMet`; GET/PUT các trường mới; `/me` khi tắt.
- **Integration:** PUT rồi GET các trường mới và `habit`; `/me` có `habit` (đồng hồ cố định 12:00); PUT giờ nhắc sai trả 400 với câu đúng.
- **Trang hướng dẫn:** cập nhật `docs/api/reading-time-api-test-guide.html` với các trường mới, `habit` và test case tương ứng.

## Ngoài phạm vi

- Phụ huynh bấm "cho thêm giờ hôm nay" hoặc tạm bỏ lịch một ngày.
- Múi giờ riêng cho từng gia đình.
- Push / thông báo cho phụ huynh khi bé bị chặn.
- Báo cáo thời gian dùng app theo ngày / tuần.
- Đếm chính xác thời gian màn hình khi app không gửi request (ví dụ bé nhìn một màn tĩnh quá 2 phút): chấp nhận sai số, dựa vào việc app gọi `/me` định kỳ.
- Push từ backend, huy hiệu hoặc thông báo khi đạt mục tiêu tuần, báo cáo tuần cho phụ huynh.
- Cập nhật tài liệu nghiệp vụ WF-L1A / SCR-L1A-02 và tài liệu 99 (làm riêng sau khi xong code).
