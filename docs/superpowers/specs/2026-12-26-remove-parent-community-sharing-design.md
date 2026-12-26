# Bỏ tính năng phụ huynh chia sẻ truyện lên cộng đồng — Thiết kế

Ngày: 2026-12-26
Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend`). Mobile chưa có code.
Trạng thái: **đã duyệt** (2026-12-26)
Thay thế: `2026-12-24-parent-community-publishing-design.md`, `2026-12-26-parent-submit-addon-design.md`, `2026-12-26-parent-income-enrollment-design.md`
Bổ sung khi triển khai: mục 14, thay mục 11.1 (PR 399 và PR 270 đã được merge trước)

## 1. Lý do

Người dùng yêu cầu bỏ tính năng chia sẻ truyện lên cộng đồng và mọi phần liên quan. Người dùng chưa nêu lý do nghiệp vụ.

Người dùng đã chọn ngày 2026-12-26: **gỡ hết truyện phụ huynh đã chia sẻ, xóa code, giữ số dư để admin chi.**

Tính năng đã chạy trên production, nên việc này gồm cả xóa code lẫn xử lý dữ liệu đã phát sinh. Chưa ai đọc dữ liệu production để biết có bao nhiêu truyện, số dư hoặc lượt đã mua.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Phụ huynh không còn nút, màn hình, API hay quyền nào để đưa truyện lên thư viện.
- Sau khi triển khai, không còn truyện nào của phụ huynh trong thư viện, tìm kiếm hay gợi ý cho bé.
- Phụ huynh có số dư vẫn nhập được tài khoản ngân hàng và admin vẫn chi được, kể cả số dư nhỏ.
- Không bán thêm lượt gửi duyệt cho phụ huynh.

**Không làm**
- Không bỏ thư viện cộng đồng, luồng đăng truyện, thu nhập hay chi trả của Content Creator.
- Không đụng truyện gốc trong gia đình. Bản chia sẻ là một `Story` riêng.
- Không xóa cứng bản chia sẻ, lịch sử duyệt, sổ số dư hay giao dịch.
- Không tự hoàn tiền lượt đã mua (xem mục 7).
- Không đổi sự kiện, đánh giá truyện, báo cáo vi phạm.

**Phản mục tiêu**
- Phụ huynh có tiền nhưng không còn chỗ nhập tài khoản nhận tiền.
- Mất thu nhập từ lượt đọc hợp lệ trước lúc gỡ mà kỳ chưa chốt.
- Creator bị mất quyền hoặc đổi hành vi.
- Sửa hoặc xóa migration đã chạy.

## 3. Phương án

| Phương án | Đánh đổi | Kết quả |
|---|---|---|
| **A. Xóa code, gỡ truyện, giữ phần nhận tiền tối thiểu** | Sạch code. Phải giữ một phần nhỏ để trả nốt tiền. | **Người dùng chọn** |
| B. Chặn chia sẻ mới, giữ truyện đã duyệt | Phải giữ thu nhập, thống kê và gỡ truyện cho phụ huynh lâu dài. | Không chọn |
| C. Tắt quyền và ẩn màn | Nhanh, bật lại được, nhưng code vẫn còn. | Không chọn |

Dùng `git revert` các PR cũ không phù hợp: chúng lẫn với thay đổi khác về thống kê, gói và xóa tài khoản, và sẽ xóa cả migration đã chạy.

## 4. Gỡ truyện đang có (migration dữ liệu)

Migration EF mới `RemoveParentCommunitySharing`, chỉ sửa dữ liệu bằng SQL, chạy lại không gây hại.

**Bản chia sẻ** là `Story` có `Scope = 'Creator'` và tác giả có `Role = 'User'`. Trong code hiện tại, chỉ `ParentCommunityStoryService` tạo loại này: các đường tạo truyện Creator khác yêu cầu tài khoản `ContentCreator`.

1. **Yêu cầu duyệt đang mở** (`PublicStoryReview`, `PublicStoryRemoval`) của bản chia sẻ, cùng cách đóng với `ParentCommunityAccountCleanup.CloseOpenItemsAsync`:
   - `Pending` → `Withdrawn`, đặt `WithdrawnAt`.
   - `Claimed` → `Closed`, đặt `DecidedAt`.
   - Cả hai: `ClosedReason = 'parent_community_removed'`, `RowVersion + 1`.
   - Phiên bản đang `Pending` của yêu cầu duyệt: `ReviewStatus = 'None'`, `ReviewSubmittedAt = NULL`.
2. **Truyện đang công khai**: `IsPublished = FALSE`, `UnpublishedAt = NOW()`. Mọi bản chia sẻ: `ChildVisibleAt = NULL`.
   - Bắt buộc có `UnpublishedAt`: `CreatorStatisticsService` dùng mốc này để vẫn tính lượt đọc hoàn thành trước lúc gỡ.
   - Giữ nguyên `Scope`, `AuthorUserId`, `PublishedAt`. Không đặt `ArchivedAt`, vì đó là dấu gỡ do kiểm duyệt.
   - Không ghi đè `UnpublishedAt` của truyện đã rời thư viện từ trước.
3. **Gói bán lượt gửi duyệt**: mọi gói `PlanType = 'AddOn'`, `Audience = 'User'`, `SubmitCredits > 0` → `IsActive = FALSE`. Điều kiện theo dữ liệu, không theo tên, vì admin có thể đã đổi tên. Không xóa, vì giao dịch cũ còn tham chiếu.
   - Gói gộp thêm quyền lợi khác cũng bị ngừng bán. Admin tạo gói mới nếu cần.

`Down()` để trống, có ghi chú: không tự đăng lại truyện đã gỡ.

Báo cáo vi phạm (`ContentReport`) đang mở được giữ để moderator xử lý như bình thường.

## 5. Phần nhận tiền được giữ lại

Hiện `GET /creator-payouts/me` và `PUT /creator-payouts/me/account` mở cho phụ huynh qua `parent.community.publish`. Bỏ quyền này mà không thay thế thì phụ huynh không nhập được tài khoản ngân hàng, và admin không chi được.

**Quyền**
- Thêm `Permissions.Parent.PayoutViewOwn = "parent.payout.view_own"`, nhóm Phụ huynh, mặc định cho `User`. `PermissionCatalogSeeder` tự cấp quyền mới cho vai trò cũ và tự đánh dấu xóa quyền không còn trong catalog.
- Hai API trên dùng `HasAnyPermission(Creator.PayoutViewOwn, Parent.PayoutViewOwn)`. Vì vậy giữ `HasAnyPermissionAttribute`.

**Quy tắc chi cho tài khoản `User`**
- Không áp mức chi tối thiểu: số dư lớn hơn 0 là chi được. Phụ huynh không kiếm thêm được nữa, nên giữ mức này sẽ khiến số dư nhỏ kẹt mãi.
- Áp ở cả `ListDueAsync` và `MarkPaidAsync` qua **một** hàm dùng chung. `GetOverviewAsync` trả `MinimumPayoutVnd = 0` cho phụ huynh.
- Giữ nguyên: phải có tài khoản nhận tiền, thời gian tạm giữ khi đổi tài khoản, tài khoản phải Active, số tiền chi đúng bằng số dư.
- Creator không đổi.

**Kỳ chưa chốt**
- Lượt đọc hợp lệ trước lúc gỡ vẫn được cộng ở lần chốt kế tiếp. Vì vậy giữ việc nhận tác giả `User` trong `GetPeriodEarningsAsync`, chốt kỳ, nhắc thiếu tài khoản và thống kê admin. Bỏ các chỗ này sẽ làm tổng của admin lệch với số đã chia.
- Số liệu tác giả phụ huynh và nhãn "Phụ huynh" ở màn admin **được giữ** vì các kỳ cũ vẫn có dữ liệu.

**Màn phụ huynh**
- Trong "Thông tin cá nhân", thêm thẻ "Số dư thu nhập", dùng lại `CreatorPayoutsTab audience="parent"`.
- Chỉ hiện khi API thành công và phụ huynh có số dư khác 0, có lịch sử nhận tiền hoặc có kỳ đã chốt. Người khác không thấy gì, kể cả khung lỗi hay khung đang tải.
- Câu giải thích: "Tính năng chia sẻ truyện lên cộng đồng đã ngừng. Bạn vẫn nhận được số dư còn lại."
- `PayoutSummary` với phụ huynh không gọi `creator-statistics/revenue` (sẽ trả 403) và không nói về mức chi tối thiểu.

```
Số dư thu nhập
Tính năng chia sẻ truyện lên cộng đồng đã ngừng. Bạn vẫn nhận được số dư còn lại.
 Số dư hiện tại   35.000 đ              [Thiếu thông tin nhận tiền]
 Thông tin nhận tiền                    [Nhập thông tin]
 > Lịch sử nhận tiền và các kỳ đã chốt
```

**Xóa tài khoản**
- Giữ: `unpaidBalanceVnd`, `forfeitBalance`, `expectedForfeitVnd`, lỗi `FORFEIT_BALANCE_CHANGED`, xóa thông tin ngân hàng, khóa chốt kỳ rồi khóa tài khoản.
- Bỏ: `publishedStoryCount`, bước gỡ truyện, đóng yêu cầu duyệt, khóa từng truyện và báo real-time.
- Chuyển phần còn lại từ `ParentCommunityAccountCleanup` sang `Features/CreatorPayouts`, tên `PayoutAccountCleanup`.

## 6. Code cần xóa hoặc sửa

### Backend

**Xóa**
- `ParentCommunityStoriesController`, `Features/ParentCommunity/*` (sau khi chuyển phần ở mục 5) và đăng ký DI.
- `Permissions.Parent.CommunityPublish` ở catalog, quyền mặc định và điều kiện truy cập.
- `SubmitForParentAsync`, `ParentPublishConsent`, `EnsurePersonalInfoHandledAsync` và các nhánh `consent` trong `PublicStorySubmissionService`.
- `GetParentSubmitQuotaAsync`, `EnsureParentSubmitGrantedAsync`, `ParentSubmitQuotaDto` và nhánh phụ huynh trong `ChargeSubmissionAsync`.
- Nhánh trừ lượt AI của phụ huynh cho truyện `Scope = Creator` trong `HoldStoryCreditOnceAsync` và `HoldStoryCreditForRetryAsync`. Giữ đường **trả** lượt để tác vụ media đang chạy vẫn hoàn được.
- `PersonalInfoScanner.FindNames` và phần chỉ phục vụ nó. **Giữ** `ContainsContactInfo` vì `RuleBasedInputGuardrail` đang dùng.
- `SharingLockReasonAsync`, `SharingDisabledReason`, `IsParentSubmitAddOn` trong `PaymentService`.

**Sửa**
- Đổi `HasAnyPermission(Creator.Studio, Parent.CommunityPublish)` về `HasPermission(Creator.Studio)` ở: `CreatorAuthoringController`, `CreatorMediaUploadsController`, `CreatorModerationCheckController`, `CreatorPublicationController`, `CreatorStatisticsController`, `CreatorStoryTrashController`, `PublicStorySubmissionController`.
- `CommunityAuthorAccess.IsActiveAuthor` chỉ nhận `ContentCreator`. Các nơi gọi tự chặn phụ huynh.
- `CreatorStoryTrashService.EnsureCreatorAccessAsync` luôn kiểm `Creator.Studio`.
- `PublicStoryReviewService`: từ chối **duyệt** (409) khi tác giả không phải `ContentCreator`. Rào này chặn yêu cầu lọt qua lúc triển khai, khi phiên bản cũ và mới chạy cùng nhau.
- `PaymentService`: không cho tạo, sửa hoặc bật gói `AddOn` của `User` có `SubmitCredits > 0`. Giữ phần cộng lượt của giao dịch cũ, vì tiền có thể về sau khi ngừng bán.
- `PlanSettings`: bỏ `ParentMonthlySubmitCredits` khỏi DTO, validation và API. **Giữ** thuộc tính entity và cột: xóa cột ngay sẽ làm lỗi phiên bản cũ còn chạy lúc triển khai. Dọn cột ở thay đổi sau.
- `Database/Seed/37_subscription_plans.sql`: gói lượt gửi duyệt của phụ huynh thành `IsActive = false`.

**Giữ có chủ ý**
- `StoryService.CommunityParentAuthorName`: thống kê cũ không được lộ tên thật.
- Quy tắc không tự đánh giá truyện của mình.
- Mọi migration cũ.

### Frontend

**Xóa**
- `features/community-share/*`, `services/parentCommunityService.ts`, `types/parentCommunity.ts` và `community-share.css`. Class nào thẻ số dư cần thì chuyển sang CSS của trang tài khoản.
- Mục `community-share` ở `nav.ts`, `ParentShell.tsx`, `parentStyles.ts`, `workspaceLocation.ts`; `ShareStoryButton` ở `CreatedStories.tsx`.
- Các CSS thống kê ở `parentStyles.ts` chỉ được bỏ khi đã xác nhận không màn phụ huynh nào khác dùng.

**Sửa**
- `lib/notifications.ts` (khu phụ huynh): thông báo thu nhập và chi trả mở `account`; thông báo duyệt, báo cáo và hạn sửa của bản chia sẻ mở `created`.
- Bỏ câu về chia sẻ ở `ProfileTab.tsx`, `ParentPlans.tsx`, `DeleteAccountSection.tsx` và `AddOnCard.tsx`.
- Bỏ loại "lượt gửi duyệt" khỏi thẻ gói mua thêm của phụ huynh (`addOnKind`, `AddOnCard.tsx`, `ParentPlans.tsx`) và khỏi form tạo/sửa gói `AddOn` của `User`. Các hàm dùng chung với gói bổ sung của Creator (`addOnParts`, `addOnConfirm`, `addOnValidity`, `addOnPrice.ts`) giữ nguyên.
- Bỏ ô "Lượt gửi duyệt mỗi tháng của phụ huynh" (`PlanFreeSections.tsx`, `planSettingGroups.tsx`, `planSettingsDraft.ts`, `types/planSettings.ts`).
- Bỏ prop dành cho phụ huynh ở `CreatorContentCheck`, `CreatorFindingsPanel`, `CreatorIncomeTab`, `CreatorReadingTab`. Giữ prop `audience` của `CreatorPayoutsTab`.
- Thêm thẻ số dư ở `AccountWorkspace.tsx` khi `audience === 'parent'`.
- Sinh lại `src/docs/core-api-coverage.json` bằng công cụ của repo.

Đường dẫn cũ `/app/community-share` phải về trang mặc định, không lỗi.

## 7. Lượt gửi duyệt đã mua

Phụ huynh có thể đã trả tiền cho lượt chưa dùng. Hệ thống không tự hoàn tiền; admin xử lý thủ công theo danh sách:

```sql
SELECT l."UserId", l."PaymentId", l."Total", l."Remaining", l."ExpiresAt"
FROM credit_lots l
JOIN user_accounts u ON u."Id" = l."UserId"
WHERE u."Role" = 'User' AND l."CreditType" = 'Submit' AND l."Source" = 'AddOn'
  AND l."Remaining" > 0 AND NOT l."IsDeleted"
  AND (l."ExpiresAt" IS NULL OR l."ExpiresAt" > NOW());
```

Người triển khai phải đối chiếu tên bảng và cột với cấu hình EF trước khi đưa câu này vào tài liệu vận hành. Chạy lại sau khoảng một ngày để bắt giao dịch thanh toán về muộn.

## 8. Trường hợp biên

- **Bé đang đọc dở truyện bị gỡ**: xử lý như creator gỡ truyện. Lượt chưa hoàn thành trước lúc gỡ không được tính tiền.
- **Phụ huynh chưa nhập tài khoản ngân hàng**: vẫn nằm trong danh sách chi với nhãn thiếu tài khoản; mỗi lần chốt kỳ có nhắc.
- **Số dư 0 nhưng kỳ cuối chưa chốt**: thẻ số dư xuất hiện sau khi chốt; thông báo cộng tiền dẫn tới trang tài khoản.
- **Admin hủy một lần chi**: số dư trở lại và thẻ hiện lại.
- **Moderator đang mở một yêu cầu lúc triển khai**: thao tác quyết định trả xung đột vì yêu cầu đã đóng.
- **Bản chia sẻ bị gỡ do vi phạm trong kỳ**: vẫn áp luật mất lượt của kỳ đó.
- **Không có dữ liệu chia sẻ**: migration chạy qua, không đổi gì.

## 9. Test

### Backend
1. Migration trên PostgreSQL: truyện đang đăng rời thư viện và có `UnpublishedAt`; mốc cũ không bị ghi đè; `Pending` → `Withdrawn`, `Claimed` → `Closed`; gói ngừng bán; truyện creator, truyện gia đình và gói khác không đổi; chạy SQL hai lần cho cùng kết quả.
2. Lượt đọc trước lúc gỡ vẫn được chia ở kỳ kế tiếp; lượt sau lúc gỡ thì không.
3. Phụ huynh: API chia sẻ trả 404; các API creator ở mục 6 trả 403; `creator-payouts/me` và `me/account` vẫn dùng được; token của bé bị chặn.
4. Chi trả: phụ huynh có số dư dưới mức tối thiểu có trong danh sách chi và chi được; creator dưới mức tối thiểu vẫn bị từ chối.
5. Duyệt truyện của tác giả `User` trả 409 và truyện không công khai.
6. Không tạo, sửa hay bật được gói `AddOn` của phụ huynh có lượt gửi duyệt; giao dịch cũ về muộn vẫn được ghi nhận.
7. Xóa tài khoản: còn số dư phải xác nhận; thông tin ngân hàng bị xóa.
8. Tác vụ media lỗi vẫn trả lại lượt AI đã giữ.
9. Bộ lọc email và số điện thoại vẫn chặn ở luồng tạo truyện AI.

### Frontend
Không còn mục menu và nút chia sẻ; đường dẫn cũ về trang mặc định; thẻ số dư hiện đúng điều kiện và ẩn khi API lỗi; thông báo cũ mở đúng trang; gói phụ huynh và form admin không còn lượt gửi duyệt; các màn Creator không đổi.

### Test cũ
- Xóa test chỉ kiểm tính năng bị bỏ: `ParentCommunityAccess/Moderation/StoriesApiTests`, `ParentCommunityStoryPostgresTests`, `TokenQuotaServiceParentShareTests`, phần `FindNames`, `features/community-share/*`, `shareButton`, `parentCommunityService`.
- Trước khi xóa, chuyển các ca còn đúng (tính thu nhập, chi trả, xóa tài khoản, trả lượt) sang test của phần được giữ. `ParentCommunityEarningsApiTests` và `ParentCommunitySeed` được sửa, không xóa.
- Đổi kỳ vọng ở test khóa quy tắc bị bỏ: `PermissionAuthorizationTests`, `endpoint-authorization.snapshot.json`, `Wave3StoryTrashTests`, `CommunityAuthorAccessTests`, `CreatorStatisticsApiTests`, `CreatorPublicationApiFlowTests`, `CreatorMediaUploadApiTests`, `PaymentServiceTests`, `SubscriptionPostgresTests`, `StartupSeedPostgresTests`.
- Test creator khác hỏng thì dừng và báo, không sửa kỳ vọng.

Lệnh: `dotnet build`, `dotnet test`; trong `src` của Frontend: `npm test`, `npm run build`.

## 10. Tài liệu

- Xóa `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md` và `docs/api/parent-community-publishing-api-test-guide.html`.
- Cập nhật `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md`, tài liệu API chi trả và chú thích trong `.dbml`.
- Giữ spec và plan cũ làm lịch sử, thêm dòng "đã bị thay thế" ở đầu hai spec nêu trên.

## 11. Triển khai

1. **Không merge** Backend PR 399 và nhánh Frontend `feat/parent-income-enrollment`. Chúng mở rộng tính năng này và đổi luật tính tiền. Nếu đã merge trước thì phải sửa lại spec này.
2. Backend đang có thay đổi chưa commit ở `PersonalInfoScanner.cs`, test của nó, tài liệu chia sẻ và spec cảnh báo tên. Người dùng quyết định bỏ hay lưu; người triển khai không tự xóa. Làm trên nhánh hoặc worktree mới từ `origin/main`.
3. Trước khi triển khai, lưu danh sách id truyện sắp gỡ, số dư của phụ huynh và danh sách ở mục 7.
4. Triển khai Frontend trước, Backend sau, để giao diện cũ không gọi API đã xóa. Thẻ số dư chạy được với cả quyền cũ và mới.
5. Sau khi triển khai, câu này phải trả 0. Nếu khác 0, chạy lại phần SQL gỡ truyện:

```sql
SELECT COUNT(*) FROM stories s
JOIN user_accounts u ON u."Id" = s."AuthorUserId"
WHERE s."Scope" = 'Creator' AND u."Role" = 'User' AND s."IsPublished";
```

6. Khi mọi phiên bản cũ đã dừng hẳn, câu này cũng phải trả 0. Trong lúc hai phiên bản chạy cùng nhau, admin còn mở lại được khoảng nhận thu nhập bằng API cũ. Nếu khác 0, chạy lại toàn bộ `TakeDownSql` của migration (chạy lại không đổi thêm gì), rồi chạy lại cả hai câu kiểm:

```sql
SELECT COUNT(*) FROM parent_income_windows
WHERE "EndsAt" IS NULL OR ("EndsAt" > NOW() AND "EndsAt" > "StartsAt");
```

## 12. Ràng buộc

- Codex sửa source code theo plan đã duyệt. Claude viết tài liệu, review và chạy kiểm chứng. Nếu Codex hết hạn mức, Claude chỉ code khi người dùng cho phép riêng cho việc này.
- Không commit, push, tạo PR hay thao tác lên production khi người dùng chưa yêu cầu.
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.

## 13. Quyết định do Claude đề xuất, cần người dùng xem

1. Bỏ mức chi tối thiểu cho phụ huynh.
2. Giữ thẻ "Số dư thu nhập" trong Thông tin cá nhân.
3. Lượt đã mua chưa dùng: admin hoàn tiền thủ công.
4. Giữ số liệu phụ huynh trong thống kê admin vì các kỳ cũ cần.
5. Chưa xóa cột `ParentMonthlySubmitCredits`.
6. Không gửi thông báo riêng về việc gỡ truyện.

## 14. Bổ sung khi triển khai

Backend PR 399 và Frontend PR 270 (đăng ký nhận thu nhập của phụ huynh) đã vào `main` trước khi làm. Người dùng yêu cầu bỏ mọi phần liên quan nên phần này cũng bỏ. Claude quyết định các điểm sau:

1. **Xóa**: `Features/ParentIncome`, `ParentIncomeController`, tab "Phụ huynh nhận thu nhập" và việc cần làm tương ứng ở khu Admin, thẻ đăng ký ở khu phụ huynh.
2. **Giữ**: bảng, entity, enum và migration của `parent_income_*`, luật "khoảng được tính tiền" trong `CreatorStatisticsService`. Bỏ luật này sẽ làm các kỳ có lượt đọc trước lúc gỡ bị tính lại sai.
3. **Giữ** cột `CommunityPenName` và tên hiển thị `CommunityPenName ?? "Phụ huynh"`; không bao giờ hiện tên thật.
4. Migration `RemoveParentCommunitySharing` làm thêm: đóng các khoảng nhận thu nhập đang mở (mốc đóng không sớm hơn mốc mở, vì bảng có ràng buộc `EndsAt >= StartsAt`) và xóa mềm đơn đang chờ duyệt, vì không còn màn nào xử lý chúng.
5. Giữ năm loại thông báo `ParentIncome*` để đọc thông báo cũ; bấm vào mở Thông tin cá nhân. Câu "Hãy đăng ký…" đổi thành câu báo tính năng đã ngừng.
6. Xóa tài khoản cũng xóa bút danh, nội dung đơn và đóng khoảng nhận thu nhập. Bỏ số dư ghi audit `PayoutBalanceForfeited`.
7. Thẻ "Số dư thu nhập" hiện theo vai trò `User`, không theo `audience`: khu Creator và nhân viên cũng mở `AccountWorkspace page="profile"` mà không truyền `audience`.
8. Hai seed demo `107_parent_income_applications.sql`, `108_parent_income_windows.sql` giữ nguyên: một đơn đã bị từ chối và một khoảng đã hết, không sinh tiền.
