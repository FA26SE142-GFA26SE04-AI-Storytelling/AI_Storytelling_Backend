# Duyệt phụ huynh trước khi nhận thu nhập — Thiết kế

> **Đã bị thay thế** (2026-12-26): tính năng này đã bỏ, xem `2026-12-26-remove-parent-community-sharing-design.md`. Giữ lại làm lịch sử.

Ngày: 2026-12-26
Phạm vi: Backend (`AI_Storytelling_Backend`), Frontend (`AI_Storytelling_Frontend/src`), tài liệu. Không đụng Mobile.
Trạng thái: **người dùng đã duyệt ngày 2026-12-26**, giữ cả bốn đề xuất ở mục 2. Chưa code.
Nối tiếp: `2026-12-24-parent-community-publishing-design.md` (thay mục 9 "Thu nhập" của spec đó ở phần **ai** được tính tiền)

## 1. Lý do

- Phụ huynh và Creator chia chung một quỹ, cùng số tiền mỗi lượt đọc hợp lệ. Creator phải nộp đơn và chờ Admin duyệt; phụ huynh thì không.
- Hiện nay truyện chia sẻ được moderator duyệt là lượt đọc được tính tiền ngay. Vì quỹ có hạn, phần của Creator giảm theo.
- Người dùng muốn hai bên công bằng, nhưng vẫn cho phụ huynh chia sẻ truyện và có cơ hội nhận thu nhập.

### Mục tiêu

1. Ai cũng chia sẻ được truyện như hiện nay. Muốn được chia tiền thì tài khoản phải được Admin duyệt.
2. Lượt đọc truyện của phụ huynh chưa được duyệt không vào phép chia quỹ, nên không làm giảm phần của tác giả khác.
3. Phụ huynh đang có truyện trong thư viện có 30 ngày để đăng ký, không mất thu nhập đột ngột.
4. Phụ huynh được duyệt có bút danh thay cho chữ "Phụ huynh".
5. Admin tạm dừng và mở lại được quyền nhận tiền.

### Không làm

- Không đổi công thức chia quỹ, tỷ lệ quỹ, luật lượt đọc hợp lệ, mức chi tối thiểu, quy trình chi trả và mức phạt vi phạm.
- Không đổi giá gói, số lượt AI hoặc lượt gửi duyệt. Việc đó thuộc bảng giá mới, làm riêng.
- Không đổi đơn đăng ký, quyền hoặc cấp Đối tác của Creator.
- Không trả bù lượt đọc ngoài khoảng thời gian được tính tiền.
- Không cho phụ huynh tự đổi bút danh sau khi được duyệt, chưa gửi email kết quả (chỉ thông báo trong ứng dụng).

### Phản mục tiêu

- **Trả tiền để được duyệt.** Mua gói hay mua lượt không ảnh hưởng tới quyết định của Admin, và màn hình không được gợi ý điều đó.
- **Được duyệt nhận tiền thì bỏ qua kiểm duyệt nội dung.** Mọi truyện vẫn phải qua kiểm tra an toàn và moderator.
- **Thay đổi hôm nay làm đổi số tiền của kỳ đã chốt.**
- Chỉ ẩn tiền ở giao diện mà lượt đọc vẫn nằm trong mẫu số khi chia quỹ.
- Bút danh làm lộ tên bé, email hoặc số điện thoại.

## 2. Bốn quyết định đã chốt

Người dùng chọn cột "Đề xuất" cho cả bốn điểm. Cột cuối giữ lại để tham khảo.

| # | Điểm | Đề xuất | Lý do | Nếu chọn khác |
|---|---|---|---|---|
| Q1 | Phụ huynh đang có truyện đã đăng | 30 ngày chuyển tiếp, vẫn phải đăng ký | Mọi người qua cùng một bước xét | Duyệt sẵn: migration tạo khoảng không có ngày hết và bỏ thông báo chuyển tiếp |
| Q2 | Hết 30 ngày mà đơn còn chờ | Ngừng tính tiền cho tới khi được duyệt | Dễ hiểu, không có ngoại lệ | Giữ tới khi Admin xử lý: đơn nộp trước hạn thì chưa đóng khoảng chuyển tiếp |
| Q3 | Số dư khi bị tạm dừng | Vẫn chi trả số dư đã chốt | Tạm dừng chỉ chặn tiền mới. Nghi gian lận thì Admin khóa tài khoản, luật hiện có đã giữ số dư lại | Giữ cả số dư: thêm điều kiện ở `ListDueAsync` và `MarkPaidAsync` |
| Q4 | Điều khoản nhận thu nhập | Dùng bản nháp ở mục 5.3 | Chưa có văn bản chính thức | Người dùng gửi nội dung khác |

## 3. Phương án

| Phương án | Được | Mất |
|---|---|---|
| **A. Đơn đăng ký + các khoảng thời gian được tính tiền (đề xuất)** | Kỳ đã chốt tính lại vẫn ra cùng số lượt; tạm dừng, mở lại, chuyển tiếp dùng chung một luật | Thêm hai bảng |
| B. Một cờ `IncomeApproved` trên tài khoản | Ít việc nhất | Thống kê tính lại lượt đọc từ dữ liệu gốc, nên đổi cờ làm sai số của kỳ cũ |
| C. Dùng chung bảng `creator_applications` | Không thêm bảng đơn | Bảng đó gắn với `ContentCreator` và việc kích hoạt tài khoản; dễ duyệt nhầm phụ huynh thành Creator |

Chọn A. Lý do chính là `CalculateCreatorEarningsAsync` luôn đếm lại lượt đọc của cả kỳ đã chốt, nên quyền nhận tiền phải tra được **theo thời điểm đọc**.

## 4. Quy tắc tính tiền

1. Một **khoảng được tính tiền** gồm `StartsAt` và `EndsAt` (có thể trống). Lượt đọc nằm trong khoảng khi `StartsAt <= CompletedAt` và (`EndsAt` trống hoặc `CompletedAt < EndsAt`).
2. Trong `GetValidReadsAsync`, lượt đọc truyện của tác giả vai trò `User` chỉ hợp lệ khi nằm trong ít nhất một khoảng của tác giả đó. Tác giả `ContentCreator` không cần khoảng nào. Phụ huynh đã xóa tài khoản vẫn theo luật này.
3. Điều kiện này được kiểm **trước** các giới hạn mỗi trẻ mỗi ngày và mỗi gia đình mỗi tháng. Nếu kiểm sau, lượt không được tính tiền sẽ chiếm chỗ của lượt đọc truyện Creator.
4. Vì mọi nơi dùng chung `GetValidReadsAsync`, luật này áp dụng cùng lúc cho chốt kỳ, thu nhập ước tính, thống kê Admin và lượt bị loại do vi phạm.
5. Khoảng chỉ được mở từ thời điểm hiện tại và chỉ được đóng tại thời điểm hiện tại. Không có API sửa khoảng trong quá khứ. Ngoại lệ duy nhất là migration chuyển tiếp (mục 9), và nó chỉ ghi lại quyền mà phụ huynh đang có.
6. Số dư, lịch sử thu nhập và lịch sử chi trả đã có không thay đổi.
7. "Lượt xem" và "đọc hoàn thành" vẫn đếm đủ. Chỉ "lượt đọc hợp lệ" bằng 0 khi chưa được duyệt.

Ví dụ, quỹ 1.000.000 đ, Creator có 800 lượt, phụ huynh có 200 lượt, đều thỏa luật còn lại:

| Trạng thái phụ huynh | Tổng lượt chia | Creator | Phụ huynh |
|---|---:|---:|---:|
| Chưa duyệt | 800 | 1.000.000 đ | 0 đ |
| Đã duyệt trước mọi lượt đọc | 1.000 | 800.000 đ | 200.000 đ |
| Được duyệt giữa kỳ, 100 lượt đọc sau đó | 900 | 888.888 đ | 111.111 đ |

## 5. Đăng ký

### 5.1 Trạng thái

| Trạng thái | Khi nào | Phụ huynh làm được gì |
|---|---|---|
| `None` | Chưa nộp đơn | Đăng ký nếu đủ điều kiện |
| `Pending` | Đơn đang chờ | Xem đơn |
| `Rejected` | Đơn gần nhất bị từ chối | Xem lý do, nộp đơn mới |
| `Approved` | Đã duyệt, có khoảng đang mở | Nhận thu nhập |
| `Suspended` | Đã duyệt nhưng Admin tạm dừng | Xem lý do; không nộp đơn mới |

Trạng thái suy ra từ đơn gần nhất và khoảng loại `Approved`, không lưu riêng. Khoảng chuyển tiếp trả riêng ở `transitionEndsAt`, vì nó tồn tại song song với `None`, `Pending` hoặc `Rejected`.

### 5.2 Điều kiện nộp đơn

- Vai trò `User`, `Active`, chưa xóa, có quyền `parent.community.publish`.
- Có ít nhất một bản chia sẻ đang công khai (cùng định nghĩa `IsCurrentlyPublished`).
- Không có đơn đang chờ, chưa được duyệt, không bị tạm dừng.

### 5.3 Nội dung đơn

| Trường | Luật |
|---|---|
| Bút danh | 2–40 ký tự sau khi cắt khoảng trắng; chỉ gồm chữ, số, khoảng trắng, dấu chấm, gạch nối và nháy đơn |
| Giới thiệu | 20–1.000 ký tự, giống đơn Creator |
| Cam kết bản quyền | Bắt buộc chọn |
| Đồng ý điều khoản | Bắt buộc chọn; lưu mã phiên bản điều khoản và thời điểm đồng ý |

Bút danh bị từ chối khi:
- có email hoặc số điện thoại (dùng `PersonalInfoScanner`);
- chứa biệt danh của một bé thuộc tài khoản (dùng `PersonalInfoScanner.FindNames`), kể cả phần tên sau tiếng gọi "bé", "cu", "con", "cháu", "em": bé tên "Bé An" thì "Mẹ của An" cũng bị từ chối;
- chứa "TaleTale", "admin", "quản trị", "kiểm duyệt" hoặc bằng "Phụ huynh", không phân biệt hoa thường;
- trùng bút danh đã được duyệt của tài khoản khác, không phân biệt hoa thường.

Được dùng tên thật của chính mình, nhưng màn hình nhắc rằng bút danh hiện công khai.

Điều khoản nháp (`2026-12`):
1. Tôi có quyền chia sẻ truyện, tranh và giọng đọc trong các truyện của mình.
2. Tiền được chia từ quỹ tác giả theo lượt đọc hợp lệ. TaleTale không cam kết mức thu nhập.
3. Lượt đọc trước khi được duyệt không được trả bù.
4. TaleTale có thể tạm dừng quyền nhận thu nhập khi phát hiện vi phạm hoặc lượt đọc gian lận, và phải cho biết lý do.
5. Mua gói hoặc mua thêm lượt không giúp đơn được duyệt.

## 6. Admin xử lý

- **Duyệt:** đơn thành `Approved`; ghi bút danh vào tài khoản; mở khoảng `Approved` từ hiện tại; đóng khoảng chuyển tiếp còn mở (đặt `EndsAt` = hiện tại). Hai khoảng nối liền nên không mất lượt nào.
- **Từ chối:** bắt buộc lý do 1–500 ký tự. Khoảng chuyển tiếp giữ nguyên tới hạn của nó.
- **Tạm dừng:** bắt buộc lý do 1–500 ký tự; đóng mọi khoảng đang mở tại thời điểm hiện tại. Truyện vẫn ở thư viện, bút danh giữ nguyên.
- **Mở lại:** mở khoảng mới từ hiện tại, không trả bù thời gian tạm dừng.
- Không tự duyệt, kể cả khi đơn chờ lâu.

Mỗi hành động ghi audit log (không ghi nội dung giới thiệu), và gửi phụ huynh một thông báo. Đơn mới hiện trong việc cần làm của Admin qua `RealtimeTopics.AdminTodo`.

Khóa, theo đúng thứ tự `ParentCommunityAccountCleanup.LockAsync` đang dùng để không khóa chéo:
- Duyệt, tạm dừng, mở lại: khóa chốt kỳ (`PeriodCloseLockId`), rồi khóa tài khoản, rồi `DiscardTrackedChanges` và đọc lại.
- Nộp đơn, từ chối: chỉ khóa tài khoản rồi đọc lại.

Hai Admin xử lý cùng lúc thì người sau nhận 409. Mọi lần duyệt đều giữ khóa chốt kỳ, nên hai đơn cùng bút danh không thể được duyệt song song.

## 7. Dữ liệu

**`parent_income_applications`** (`ParentIncomeApplication : BaseEntity`)

| Cột | Ghi chú |
|---|---|
| `ApplicantUserId` | FK `Restrict` |
| `PenName` | tối đa 40 |
| `Introduction` | tối đa 1.000 |
| `TermsVersion`, `TermsAcceptedAt` | |
| `Status` | `Pending`, `Approved`, `Rejected`, lưu dạng chuỗi |
| `ReviewedByUserId`, `ReviewedAt`, `RejectionReason` | giống đơn Creator |

Có unique index: mỗi tài khoản tối đa một đơn `Pending`, theo mẫu `UX_creator_applications_pending_per_applicant`.

**`parent_income_windows`** (`ParentIncomeWindow : BaseEntity`)

| Cột | Ghi chú |
|---|---|
| `UserId` | FK `Restrict`, có index |
| `Kind` | `Transition` hoặc `Approved`, lưu dạng chuỗi |
| `StartsAt`, `EndsAt` | UTC; check `EndsAt IS NULL OR EndsAt >= StartsAt` |
| `EndReason` | lý do tạm dừng, tối đa 500 |
| `OpenedByUserId`, `ClosedByUserId` | trống khi do migration |

Có unique index: mỗi tài khoản tối đa một khoảng có `EndsAt` trống.

**`UserAccount.CommunityPenName`**: có thể trống, tối đa 40, unique index trên `lower("CommunityPenName")` khi khác null.

`NotificationType` thêm: `ParentIncomeEnrollmentRequired = 59`, `ParentIncomeApproved = 60`, `ParentIncomeRejected = 61`, `ParentIncomeSuspended = 62`, `ParentIncomeResumed = 63`. Trước khi code phải kiểm tra lại số trống trên `main`.

Cập nhật `Database/ai_storytelling_platform.dbml`.

## 8. API

Phụ huynh, quyền `parent.community.publish`; token của trẻ bị chặn như các API phụ huynh khác:

| API | Việc |
|---|---|
| `GET /api/v1/parent/income-enrollment` | `status`, `canApply`, `blockedReason`, `penName`, `transitionEndsAt`, `earningSince`, `suspendedReason`, `termsVersion`, `showPayouts`, đơn gần nhất. `showPayouts` đúng khi tài khoản từng có khoảng được tính tiền, có số dư khác 0 hoặc đã nhập tài khoản ngân hàng. Không trả tên Admin |
| `POST /api/v1/parent/income-enrollment` | `penName`, `introduction`, `rightsConfirmed`, `termsVersion`, `termsAccepted`. Trả 201 |

Admin, dùng lại quyền `creator.application.review` và đổi nhãn thành "Duyệt đơn nhà sáng tạo và đơn nhận thu nhập của phụ huynh":

| API | Việc |
|---|---|
| `GET /api/v1/admin/parent-income-applications?status&pageIndex&pageSize` | Danh sách; đơn chờ cũ nhất lên trước |
| `GET /api/v1/admin/parent-income-applications/{id}` | Đơn, truyện đang đăng, số truyện từng bị gỡ vì vi phạm, trạng thái nhận tiền hiện tại |
| `POST .../{id}/approve`, `POST .../{id}/reject` | Xử lý đơn |
| `POST /api/v1/admin/parent-income-accounts/{userId}/suspend`, `.../resume` | Tạm dừng (có `reason`), mở lại |

Lỗi:

| Mã | Khi nào | Câu báo hoặc mã lỗi |
|---|---|---|
| 400 | Sai độ dài, thiếu cam kết, điều khoản cũ | Câu nêu đúng trường sai |
| 400 | Bút danh có thông tin liên hệ, tên bé hoặc từ dành riêng | `PEN_NAME_NOT_ALLOWED`; câu báo không nhắc lại tên bé |
| 409 | Bút danh đã có người dùng (kiểm khi nộp và khi duyệt) | `PEN_NAME_TAKEN` |
| 409 | Chưa có truyện đang đăng | `INCOME_PUBLISHED_STORY_REQUIRED` |
| 409 | Đã có đơn chờ, đã duyệt, đang tạm dừng | `INCOME_APPLICATION_NOT_ALLOWED` |
| 409 | Đơn đã xử lý, tạm dừng khi không còn khoảng mở, mở lại khi chưa bị tạm dừng | Câu nêu trạng thái hiện tại |

API hiện có thay đổi:
- `AuthorName` của bản chia sẻ là bút danh nếu có, nếu không vẫn là "Phụ huynh". Không bao giờ trả tên thật.
- `/CreatorStatistics/*` và `/creator-payouts/*` không đổi DTO. Phụ huynh chưa được duyệt vẫn mở được số dư và lịch sử cũ.

## 9. Chuyển tiếp

Migration, chạy lặp lại không tạo trùng:
1. Tìm tài khoản `User` chưa xóa có ít nhất một truyện `Scope = Creator` với `PublishedAt` khác null.
2. Mỗi tài khoản tạo một khoảng `Transition`: `StartsAt` = `PublishedAt` sớm nhất, `EndsAt` = 00:00 giờ Việt Nam của ngày thứ 31 kể từ ngày chạy, tức được đủ 30 ngày.
3. Tạo cho mỗi tài khoản một thông báo `ParentIncomeEnrollmentRequired` kèm ngày hết hạn.

Khoảng bắt đầu từ lần đăng đầu tiên nên số lượt của các kỳ đã chốt được giữ nguyên.

Tài khoản có bản chia sẻ được đăng lần đầu **sau** migration không có khoảng chuyển tiếp.

Triển khai Backend trước, Frontend ngay sau đó, vì phụ huynh cần màn hình để nộp đơn trong 30 ngày. Migration trên production chỉ chạy khi người dùng yêu cầu.

## 10. Xóa tài khoản

Trong `ParentCommunityAccountCleanup.CleanUpAsync`: đóng khoảng còn mở (kể cả khoảng chuyển tiếp chưa hết hạn), xóa mềm đơn đang chờ, đặt `CommunityPenName = null`, xóa trắng bút danh và giới thiệu trong mọi đơn. Các khoảng được giữ để tính lại kỳ cũ cho đúng.

## 11. Giao diện

**Phụ huynh, tab Thu nhập** (`ShareIncomeTab.tsx`): thêm một thẻ ở đầu.

```
Chưa đăng ký           Nhận thu nhập từ truyện của bạn
                       Truyện vẫn ở thư viện dù bạn không đăng ký.
                       [Đăng ký nhận thu nhập]
Chưa có truyện đăng    Bạn cần ít nhất 1 truyện đã đăng.      (không có nút)
Chờ duyệt              Đơn nộp ngày 02/01. Lượt đọc chưa được tính tiền.
Bị từ chối             Lý do: ...                             [Sửa và gửi lại]
Đã duyệt               Bút danh: Mẹ Sóc. Tính tiền từ 05/01/2027.
Tạm dừng               Lý do: ... Số dư đã có vẫn được chi trả.
Chuyển tiếp            Bạn vẫn được tính tiền đến hết 25/01/2027.
                       Hãy đăng ký trước ngày này.            [Đăng ký]
```

- Khi vừa chờ duyệt vừa còn chuyển tiếp thì hiện ngày hết hạn, không hiện "chưa được tính tiền".
- Phần "Nhận tiền" hiện khi `showPayouts` đúng, hoặc khi không tải được trạng thái đăng ký, để lỗi mạng không che mất số dư. Không hỏi thông tin ngân hàng của người chưa cần.
- Tab Lượt đọc: khi chưa được duyệt, giải thích vì sao "lượt đọc hợp lệ" bằng 0.
- Đơn là một hộp thoại: bút danh (có dòng xem trước "Tác giả: Mẹ Sóc"), giới thiệu, hai ô xác nhận, điều khoản mở ra đọc được.
- Thẻ "Thêm lượt gửi duyệt truyện" thêm câu: "Mua thêm lượt không giúp truyện hoặc đơn nhận thu nhập được duyệt."

**Admin, trang Nhà sáng tạo nội dung:**
- Tab "Đơn đăng ký" có hai lựa chọn: *Nhà sáng tạo* và *Phụ huynh nhận thu nhập*, mỗi bên có số đơn chờ.
- Hộp thoại đơn phụ huynh có nút Duyệt, Từ chối; đơn đã duyệt có Tạm dừng hoặc Mở lại.
- Số việc cần làm trên menu cộng thêm đơn phụ huynh đang chờ.

**Thông báo:** năm loại mới mở `community-share` với `tab=income`.

Thư viện không cần đổi: `libraryFilters.ts` đã gom tác giả theo `authorUserId` và lấy tên từ `authorName`.

## 12. File dự kiến

### Backend
- CREATE: `Domain/Entities/ParentIncomeApplication.cs`, `ParentIncomeWindow.cs` và enum; hai file cấu hình EF; `Application/Features/ParentIncome/*` (service, interface, DTO, luật bút danh); `ParentIncomeController.cs`; migration.
- MODIFY: `CreatorStatisticsService.cs` (`GetValidReadsAsync`), `StoryService.cs` (tên tác giả), `UserAccount.cs` và cấu hình EF, `NotificationType.cs`, `ParentCommunityAccountCleanup.cs`, `PermissionCatalog.cs` (nhãn), `DependencyInjection.cs`, `ai_storytelling_platform.dbml`.

### Frontend
- CREATE: `features/community-share/IncomeEnrollmentCard.tsx`, `IncomeEnrollmentDialog.tsx`; `features/staff/ParentIncomeApplicationsTab.tsx`, `ParentIncomeApplicationDialog.tsx`; `services/parentIncomeService.ts`; `types/parentIncome.ts`.
- MODIFY: `ShareIncomeTab.tsx`, `ShareReadingTab.tsx`, `AdminCreators.tsx`, `adminTodo.ts`, `lib/notifications.ts`, `lib/auditLabels.ts`, `AddOnCard.tsx`.

## 13. Test bắt buộc

### Backend
1. **Mẫu số:** phụ huynh chưa duyệt có lượt đọc thì Creator vẫn nhận trọn quỹ, `TotalValidReads` không đếm lượt đó.
2. **Ba dòng của bảng ở mục 4** ra đúng số tiền.
3. **Biên thời gian:** lượt đọc đúng `StartsAt` được tính, đúng `EndsAt` không được tính.
4. **Giới hạn:** trẻ đọc truyện của phụ huynh chưa duyệt không làm mất chỗ của lượt đọc truyện Creator, ở cả giới hạn ngày và tháng.
5. **Kỳ đã chốt:** duyệt, tạm dừng hoặc mở lại sau khi chốt không đổi số lượt và số tiền của kỳ đó ở API thu nhập và API Admin.
6. Tạm dừng rồi mở lại: lượt đọc ở giữa không được tính.
7. Duyệt khi còn chuyển tiếp: không mất, không đếm trùng lượt nào.
8. Điều kiện nộp đơn và mọi dòng ở bảng lỗi; hai lần nộp cùng lúc chỉ tạo một đơn; hai Admin xử lý cùng lúc chỉ một người thành công (PostgreSQL).
9. Bút danh: từng luật ở mục 5.3; `AuthorName` trả bút danh hoặc "Phụ huynh", không bao giờ là tên thật.
10. Quyền: token trẻ, Creator và Moderator bị chặn; phụ huynh không xem được đơn của người khác.
11. Được duyệt nhận tiền không làm truyện nào thành công khai; truyện mới vẫn phải qua moderator.
12. Migration trên PostgreSQL: đúng tài khoản, đúng hai mốc thời gian, chạy lại không tạo trùng, kỳ cũ ra cùng số.
13. Xóa tài khoản theo mục 10.

Test cũ được sửa **phần chuẩn bị dữ liệu** (thêm khoảng được tính tiền), giữ nguyên kỳ vọng:
- `CreatorStatisticsServiceTests.ParentShare_EarnsFromOtherFamilies_ButNotFromOwnChild`
- `CreatorsStatsTabTests.SeedParentAuthor` (quyết định khi triển khai, 2026-12-26: hai test `RoleBreakdowns_AlwaysHaveBothRolesAndMatchSummary` và `AuthorRoleFilter_AppliesToRowsSummaryAndSeries` đếm lượt hợp lệ thật của phụ huynh, nên phụ huynh mẫu cần có khoảng được tính tiền)

Quyết định khi triển khai (2026-12-26):
- `EndpointAuthorizationMatrixTests.Matrix_matches_snapshot` so quyền của mọi endpoint với một file ảnh chụp. Tám endpoint mới làm test hỏng đúng như thiết kế, nên file `endpoint-authorization.snapshot.json` được cập nhật bằng cách test hướng dẫn. Diff chỉ được thêm tám endpoint, không đổi quyền của endpoint cũ.
- `SeedDataAlignmentTests` bắt mỗi bảng phải có dữ liệu mẫu, nên thêm `Database/Seed/107_parent_income_applications.sql` và `108_parent_income_windows.sql`: một đơn bị từ chối và một khoảng chuyển tiếp đã hết của `parent_demo7`, không phát sinh tiền.
- Mở lại chỉ dùng cho người đã từng được duyệt. Người bị tạm dừng khi còn chuyển tiếp phải được duyệt qua đơn.
- Bút danh cần ít nhất một chữ hoặc số, để không có bút danh chỉ gồm dấu.
- Không kiểm bút danh ở API chi tiết truyện cộng đồng, vì không có API nào như vậy trả tên tác giả; kiểm ở danh sách thư viện.

Các test phụ huynh trong `CreatorPayoutServiceTests` giả lập phép chia quỹ, còn `AdminOverview_SeparatesParentAuthors_AndTotalsMatchDistributedMoney` đọc số đã chốt, nên cả hai nhóm phải pass mà không cần sửa.

Test khác hỏng thì dừng và báo.

### Frontend
Thẻ theo từng trạng thái ở mục 11; ẩn và hiện phần Nhận tiền; kiểm tra đơn; gửi lại sau từ chối; Admin duyệt, từ chối, tạm dừng, mở lại; số việc cần làm; đích của năm thông báo. `shareIncomeTab.test.tsx` được thêm mock cho API mới, giữ nguyên kỳ vọng. Chạy `npm test` và `npm run build`.

## 14. Tài liệu

- Tạo `docs/PARENT_INCOME_ENROLLMENT_API_GUIDE.md` và `docs/api/parent-income-enrollment-api-test-guide.html` từ template bắt buộc.
- Sửa mục Thu nhập trong `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`.
- Ghi vào spec 2026-12-24 rằng mục 9 được thay một phần bởi spec này.

## 15. Điểm người dùng cần biết

- Phụ huynh đã được duyệt vẫn chia quỹ với Creator. Thiết kế này bắt mọi người qua cùng bước xét, không làm quỹ lớn hơn.
- Admin có thêm việc. Đơn chờ lâu thì phụ huynh mất thu nhập trong thời gian đó.
- Số "tác giả là phụ huynh" ở thống kê Admin vẫn gồm người chưa được duyệt, với thu nhập 0 đ.
- Thiết kế không tự phát hiện một người lập nhiều tài khoản; Admin phải tự xem khi duyệt.

## 16. Ràng buộc

- Chưa code khi spec và plan chưa được duyệt. Codex viết source, Claude review, trừ khi người dùng cho phép khác trong tin nhắn đó.
- Không commit, push hoặc chạy migration lên production nếu chưa được yêu cầu.
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
