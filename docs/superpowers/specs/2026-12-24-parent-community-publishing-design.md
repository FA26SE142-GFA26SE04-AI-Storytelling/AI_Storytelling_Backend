# Phụ huynh đăng truyện lên thư viện cộng đồng và nhận thu nhập — Thiết kế

> **Đã bị thay thế** (2026-12-26): tính năng này đã bỏ, xem `2026-12-26-remove-parent-community-sharing-design.md`. Giữ lại làm lịch sử.

Ngày: 2026-12-24
Phạm vi: Backend (`AI_Storytelling_Backend`) và Frontend (`AI_Storytelling_Frontend/src`)
Trạng thái: **đã duyệt** (2026-12-24)

## 1. Lý do

Hiện chỉ Content Creator đăng được truyện lên thư viện cộng đồng và nhận tiền. Phụ huynh (`UserRole.User`) cũng viết truyện nhưng truyện chỉ nằm trong gia đình. Người dùng muốn phụ huynh đăng được và có thu nhập như creator.

Yêu cầu do người dùng nêu:
1. Phụ huynh publish lên thư viện cộng đồng giống content creator.
2. Phụ huynh kiếm được thu nhập từ truyện đó.
3. **Truyện phải qua moderator và được duyệt thì mới lên thư viện cộng đồng.**

Các quy tắc khác trong tài liệu là đề xuất thiết kế; những điểm đáng chú ý được liệt kê ở mục 13.

### Hiện trạng đã đối chiếu với code

- Thư viện (`StoryService.LoadPublishedCreatorStoriesAsync`, `ChildStoryBrowseService`), báo cáo vi phạm, đánh giá và thu nhập (`CreatorStatisticsService.GetCreatorStoriesAsync`) chỉ nhận `StoryScope.Creator`.
- `PATCH /Story/{id}/publish` đặt `IsPublished = true` cho truyện `StoryScope.Parent` mà không qua moderator. Truyện đó không vào thư viện vì thư viện lọc theo scope. Thiết kế này không được làm mất rào đó.
- `ListDueAsync` chỉ lấy tài khoản `ContentCreator`, nên phụ huynh có số dư vẫn không được chi.
- Lượt đọc của trẻ thuộc chính tài khoản tác giả đã bị loại khỏi lượt hợp lệ.
- Hạn mức gửi duyệt hằng tháng chỉ cấp cho creator.
- Khi xóa tài khoản phụ huynh, truyện công khai và thông tin nhận tiền chưa được xử lý, vì trước đây phụ huynh không có hai thứ này.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Phụ huynh tạo được "bản chia sẻ" từ truyện của mình, sửa, tạo tranh và giọng đọc, rồi gửi moderator duyệt.
- Chỉ bản được moderator duyệt mới hiện trong thư viện.
- Lượt đọc hợp lệ của bản đó được chia quỹ, cộng số dư và được admin chi trả.
- Thông tin riêng của bé và tên thật của phụ huynh không bị công khai.

**Không làm (đợt này)**
- Không thêm câu đố, từ vựng hoặc hoạt động nghe vào bản chia sẻ. Bản chia sẻ chỉ có chữ, tranh và giọng đọc.
- Không có cấp Đối tác, bán gói lượt gửi duyệt, hoặc AI gợi ý sửa lỗi cho phụ huynh.
  - Cập nhật 2026-12-26: phần "không bán gói lượt gửi duyệt" đã được thay bằng `2026-12-26-parent-submit-addon-design.md`.
- Không chép tranh và giọng đọc của truyện gốc, vì chúng có thể chứa tên hoặc hình của bé.
- Không tự đồng bộ bản chia sẻ khi truyện gốc thay đổi.
- Không đổi công thức chia quỹ, luật lượt đọc hợp lệ, hoặc mức phạt vi phạm.
- Không đổi Mobile. Không sửa endpoint `PATCH /Story/{id}/publish` cũ.

**Phản mục tiêu** (làm thế này là sai dù chạy được)
- Đổi `Scope` của truyện gốc sang `Creator`, hoặc cho thư viện đọc truyện `StoryScope.Parent`.
- Cấp `creator.studio` cho vai trò `User`.
- Có đường đặt `IsPublished = true` cho bản chia sẻ ngoài quyết định duyệt trong `PublicStoryReviewService`.
- Tự duyệt khi AI đánh giá an toàn, hoặc khi hàng đợi quá hạn.
- Chỉ chặn ở giao diện mà không chặn ở backend.

## 3. Phương án

| Phương án | Đánh đổi | Kết quả |
|---|---|---|
| **A. Bản chia sẻ riêng**: tạo `Story` mới với `Scope = Creator`, `ChildProfileId = null`, tác giả là phụ huynh | Dùng lại hàng đợi duyệt, báo cáo, thư viện và thu nhập. Truyện gốc và bản công khai độc lập. | **Chọn** |
| B. Công khai thẳng truyện gốc | Phải sửa mọi nơi lọc scope; truyện gốc gắn với bé nên dễ lộ thông tin. | Không chọn |
| C. Phụ huynh mở tài khoản creator riêng | Ít code, nhưng phải dùng hai tài khoản và không mang truyện đã viết sang được. | Không chọn |

## 4. Quy tắc duyệt (bắt buộc)

1. Bản chia sẻ luôn được tạo với `IsPublished = false`, `Status = Draft`.
2. Gửi duyệt tạo một `ModerationItem` loại `PublicStoryReview` trong cùng hàng đợi với creator, mức ưu tiên thường.
3. Chỉ quyết định **duyệt** của người có `review.public_story` đặt `IsPublished = true`. Admin vẫn chỉ duyệt thay theo điều kiện `AdminFallback` hiện có.
4. Khi đang chờ, bị trả về, bị từ chối hoặc đã rút, truyện không xuất hiện ở thư viện, tìm kiếm, gợi ý cho bé, hoặc khi mở trực tiếp bằng id.
5. Sửa một bản đã đăng phải tạo phiên bản mới theo luồng `CreateRevisionAsync` và **duyệt lại**. Phiên bản mới không bao giờ tự thay bản đã duyệt.
6. Kiểm tra an toàn bằng AI là điều kiện trước khi gửi, không thay cho moderator.

## 5. Tạo bản chia sẻ

### 5.1 Truyện gốc hợp lệ

- `Scope = Parent`, `AuthorUserId` là người gọi, chưa xóa, chưa vào thùng rác, `ArchivedAt == null`, `Status != Rejected`.
- Nếu có `ChildProfileId`, hồ sơ bé phải thuộc người gọi.
- Truyện AI phải ở `Ready`. Truyện tự viết (`ParentStoryContext.IsEditorStory`) chỉ cần có phiên bản hiện hành, vì luồng đó không đặt `Ready`.
- Phiên bản hiện hành có nội dung không rỗng và không vượt `MaximumContentCharacters`.

Truyện của người khác trả 404, không để lộ là truyện có thật.

### 5.2 Dữ liệu được chép

- Chép: tiêu đề, nội dung, ngôn ngữ, `AgeBand`, `TargetAge`, `ReadingLevel`, thể loại.
- Không chép: hồ sơ bé, ảnh bìa, media, câu đố, từ vựng, hoạt động nghe, gói gia đình, `WritingPurpose`, prompt, `Description`. Phụ huynh nhập mô tả mới.
- Đặt: `Scope = Creator`, `Source = Manual`, `OutputMode = ReadingMediaOnly`, `ExperienceMode = "reading"`, `SourceStoryId` = id truyện gốc. Khai báo nguồn và quyền sử dụng lưu ở `AuthoringMetadata`.

### 5.3 Giới hạn

- Mỗi truyện gốc có tối đa một bản chia sẻ chưa bị xóa hẳn. Có rồi thì trả 409 `COMMUNITY_SHARE_EXISTS`; giao diện tìm bản đó qua `GET /parent/community-stories?sourceStoryId=` vì khung lỗi hiện tại không mang dữ liệu.
- Nếu bản chia sẻ của truyện gốc từng bị gỡ và khóa, không tạo lại được: 409 `COMMUNITY_SHARE_LOCKED`.
- Tạo và sửa chữ của bản chia sẻ không tốn lượt. Bắt đầu tạo tranh và giọng đọc trừ **1 lượt AI của phụ huynh** cho mỗi truyện, theo `HoldStoryCreditOnceAsync` hiện có; media lỗi thì trả lại lượt. Giao diện báo trước chi phí này.
- Các kiểm tra chạy trong transaction, giữ khóa theo tài khoản rồi theo truyện gốc. Cùng `operationId` thì trả lại kết quả cũ.

## 6. Thông tin riêng tư

- API trả `personalInfoWarnings`: vị trí xuất hiện của biệt danh các bé thuộc tài khoản và họ tên phụ huynh trong tiêu đề, mô tả, nội dung. So khớp nguyên từ, không phân biệt hoa thường.
- Email hoặc số điện thoại trong tiêu đề, mô tả hay nội dung: **chặn** gửi duyệt, 409 `PERSONAL_INFO_BLOCKED`. Tách mẫu regex hiện có trong `RuleBasedInputGuardrail` ra dùng chung, không viết bản thứ hai.
- Trùng tên: **cảnh báo**, không chặn cứng, vì tên như "An" cũng là từ thông thường. Phụ huynh phải xác nhận đã xem, nếu không trả 409 `PERSONAL_INFO_ACKNOWLEDGEMENT_REQUIRED`.
- Mỗi lần gửi duyệt phải có `consentToPublish = true`. Thiếu thì trả 400. Audit log ghi việc đồng ý và số cảnh báo, không ghi tên bé.
- Trong thư viện, API công khai trả `AuthorName = "Phụ huynh"` khi tác giả có vai trò `User`. Moderator và admin vẫn thấy tên thật.

## 7. Quyền và kiểm tra vai trò

### 7.1 Permission

- Thêm `Permissions.Parent.CommunityPublish = "parent.community.publish"`, gán mặc định cho `User`. `PermissionCatalogSeeder` đã tự cấp permission mới cho vai trò cũ, không cần SQL riêng.
- Thêm attribute `HasAnyPermission(params string[])` cùng policy tương ứng. Vẫn chặn token của trẻ như `HasPermission`.

### 7.2 Endpoint creator mở thêm cho phụ huynh

Dùng `HasAnyPermission(Creator.Studio, Parent.CommunityPublish)` cho đúng nhóm sau. Đường dẫn và DTO không đổi:

- Đọc bản nháp, lịch sử, phiên bản; lưu và khôi phục phiên bản; `manual/confirm-content`; `content/check`.
- Tải lên và tạo tranh/giọng (`CreatorMediaUploadsController`).
- `publication`, `findings` và phản hồi mục lỗi, `revisions`, `removal-requests`, `content-reports`, rút yêu cầu duyệt.
- Thùng rác của truyện.
- `creator-statistics/reading` và `creator-statistics/revenue`.
- `creator-payouts/me` và `me/account`: dùng `HasAnyPermission(Creator.PayoutViewOwn, Parent.CommunityPublish)`.

**Không mở**: `POST /creator/stories/manual`, danh sách truyện của creator, nhập tệp, học liệu, sáng tác bằng AI, AI gợi ý sửa, `PublicStorySubmission/submit`, thống kê nội dung.

### 7.3 Kiểm tra trong service

Tạo một helper dùng chung trong `Application/Common`, tên `CommunityAuthorAccess`: tài khoản là `ContentCreator` hoặc `User`, `Active`, chưa xóa, không bị khóa tạm. Mọi nơi vẫn kiểm `story.AuthorUserId == userId` và `Scope == Creator`.

Thay kiểm tra "phải là ContentCreator" bằng helper ở: `MediaStoryAccess.AuthorizeCreatorAsync`, `CreatorPublicationService` (hai chỗ), `GrayZoneContentCheckService`, `PublicStorySubmissionService.RequireCreatorAsync`, `CreatorStoryTrashService`, `CreatorPayoutService` (xem mục 9).

Giữ nguyên kiểm tra `ContentCreator` ở: `AIStoryInputService`, `GenerationStoryAccess`, `StoryReviewService`, `ModerationFindingSuggestionService`, `CreatorTierService`, `Events/*`, `CreatorAccountService`, `StoryRatingService.Reports`. `ManualAuthoringService.CreateDraftAsync` ở scope Creator phải tự từ chối tài khoản không phải `ContentCreator`, không chỉ dựa vào permission.

## 8. API mới và hạn mức gửi duyệt

Controller `ParentCommunityStoriesController`, route `api/v1/parent/community-stories`, quyền `parent.community.publish`:

| API | Việc |
|---|---|
| `POST /` | Tạo bản chia sẻ. Body: `sourceStoryId`, `operationId`, `description`, `sourceDeclaration`, `rightsDeclaration`. Trả 201. |
| `GET /?sourceStoryId&pageIndex&pageSize` | Bản chia sẻ của mình, lọc được theo truyện gốc: id, id truyện gốc, tiêu đề, bìa, trạng thái duyệt, đã đăng hay chưa, lý do trả về gần nhất. |
| `GET /{storyId}/personal-info` | Danh sách cảnh báo ở mục 6 cho phiên bản hiện hành. |
| `PUT /{storyId}/description` | Sửa phần giới thiệu khi truyện chưa công khai và không có yêu cầu đang mở. |
| `POST /{storyId}/submit` | Body: `storyVersionId`, `contentCategoryIds`, `consentToPublish`, `acknowledgePersonalInfo`. Gọi `IPublicStorySubmissionService.SubmitForParentAsync`: kiểm mục 6 trong khóa truyện rồi theo đúng luồng gửi duyệt hiện có. |
| `GET /quota` | Số lượt gửi duyệt còn lại và ngày làm mới. |

Kiểm tra riêng tư phải áp dụng đúng cho phiên bản được gửi. Luồng gửi duyệt đã yêu cầu phiên bản hiện hành, và phiên bản đã lưu thì không đổi nội dung. Mô tả nằm trên `Story`, nên service phải đọc và kiểm nó trong cùng khóa truyện với lần gửi.

**Hạn mức**
- Thêm `PlanSettings.ParentMonthlySubmitCredits`, mặc định **2**, admin chỉnh được trong màn cấu hình gói. Cần migration thêm cột với giá trị mặc định 2.
- `EnsureCreatorMonthlyGrantedAsync` cấp cho `User` đang hoạt động một lô `CreditType.Submit`. Không cấp lô AI và không xét cấp Đối tác. `HoldStoryCreditOnceAsync` với tác giả `User` phải dùng lượt AI của phụ huynh (gọi `EnsureTrialGrantedAsync`) và câu báo hết lượt dành cho phụ huynh, dù truyện có `Scope = Creator`. Luồng thử lại (`HoldStoryCreditForRetryAsync`) cũng vậy.
- Gửi lại sau khi bị yêu cầu sửa không trừ thêm; rút khi còn chờ thì hoàn lượt. Dùng nguyên luật hiện có.
- Tổng lượt AI của phụ huynh (`MyQuotaDto`) không được thay đổi do lô gửi duyệt mới.

## 9. Thu nhập và chi trả

> Từ 26/12/2026, phụ huynh cần Admin duyệt mới được tính thu nhập. Phần này được thay một phần bởi `2026-12-26-parent-income-enrollment-design.md`.

- Bản chia sẻ có `Scope = Creator` nên tự vào `GetPeriodEarningsAsync`. Dùng chung quỹ, chung luật lượt hợp lệ, chung mức phạt gỡ và khóa.
- `ListDueAsync`, lời nhắc thiếu tài khoản nhận tiền, `MarkPaidAsync` và `RequireCreatorAsync` trong `CreatorPayoutService` chấp nhận cả `User`. Mức chi tối thiểu, thời gian tạm giữ khi đổi tài khoản và cách che số tài khoản giữ nguyên.
- `CreatorPayoutDueDto` thêm `AccountRole` (`ContentCreator` / `User`) để admin phân biệt.
- `GetAdminActivityAsync` thêm các tài khoản `User` có ít nhất một truyện `Scope = Creator`, và dòng thống kê có `AccountRole`. Thiếu bước này, tổng tiền trên màn admin sẽ thấp hơn số thực chia. `TotalCreators`, `ActiveCreators`, `PartnerCreators` vẫn chỉ đếm creator; thêm `ParentAuthors`.
- Tên bảng và cột `CreatorUserId` giữ nguyên, hiểu là "tác giả nhận tiền". Không đổi tên schema.
- Tài khoản phụ huynh bị khóa: số dư vẫn giữ và không nằm trong danh sách chi, giống creator.

### Chống tự tăng lượt và điểm
- Giữ luật loại lượt đọc của trẻ thuộc chính tài khoản tác giả.
- `StoryRatingService` từ chối khi phụ huynh đánh giá truyện của chính mình (403), và `CanRate = false`.

## 10. Xóa tài khoản

Trong transaction của `AccountDeletionService`:
- Đưa mọi bản chia sẻ đang đăng khỏi thư viện (`IsPublished = false`, `ChildVisibleAt = null`, đặt `UnpublishedAt`) và đóng các yêu cầu duyệt đang mở.
- Xóa thông tin ngân hàng trong `CreatorPayoutAccount`. Giữ sổ `CreatorBalanceEntry` để đối soát.
- Bản xem trước khi xóa trả thêm `publishedStoryCount` và `unpaidBalanceVnd`. Còn số dư dương thì phải có `forfeitBalance = true`, nếu không trả 400 với câu giải thích; `expectedForfeitVnd` phải bằng số dư hiện tại, nếu khác trả 409 `FORFEIT_BALANCE_CHANGED`.

Xóa một hồ sơ bé không gỡ bản chia sẻ, vì bản này không liên kết với hồ sơ. Màn xóa hồ sơ bé nhắc phụ huynh kiểm tra truyện đã chia sẻ.

## 11. Giao diện

**Truyện của tôi** (`features/created`): truyện hợp lệ có nút "Chia sẻ lên cộng đồng". Truyện đã có bản chia sẻ hiện nhãn trạng thái và mở thẳng bản đó.

**Màn mới "Chia sẻ cộng đồng"** (`features/community-share`), hai tab: *Truyện đã chia sẻ* và *Thu nhập*.

```
Chia sẻ cộng đồng        Còn 2 lượt gửi duyệt tháng này
[Truyện đã chia sẻ] [Thu nhập]
 Chú ếch và ánh trăng    Chờ duyệt      [Xem] [Rút lại]
 Bà ngoại kể chuyện      Cần sửa (2)    [Sửa]
 Chiếc lá nhỏ            Đã đăng        [Xem] [Xin gỡ]
```

Bốn bước của một bản chia sẻ: **1. Xem lại nội dung và thông tin riêng → 2. Tranh và giọng đọc → 3. Bìa và nhãn → 4. Gửi duyệt**.

- Bước 4 có ô đồng ý công khai và câu: "Truyện chỉ xuất hiện trong thư viện sau khi kiểm duyệt viên duyệt."
- Dùng lại `CreatorManualMedia`, `CreatorContentCheck`, `CreatorFindingsPanel`, `CreatorIncomeTab`, `CreatorPayoutsTab`. Thêm prop để ẩn phần chỉ dành cho creator: cấp Đối tác, mua lượt, gợi ý AI, học liệu.
- Chữ dành cho phụ huynh không gọi họ là "Creator".
- Thông báo kết quả duyệt, thu nhập và chi trả của phụ huynh mở màn mới. Hiện `lib/notifications.ts` dẫn về trang nhân viên hoặc "Truyện của tôi".
- Admin: danh sách chi và bảng thống kê có nhãn "Phụ huynh"; cấu hình gói có ô lượt gửi duyệt của phụ huynh.

Tuân theo `src/AGENTS.md`: thêm màn qua `nav.ts` và `ParentShell`, import động, CSS nạp qua `parentStyles.ts`.

## 12. File dự kiến và test

### Backend
- CREATE: `ParentCommunityStoriesController`, `Features/ParentCommunity/*` (service, interface, DTO), `Common/CommunityAuthorAccess.cs`, `HasAnyPermissionAttribute`, helper regex thông tin cá nhân dùng chung, migration thêm `ParentMonthlySubmitCredits`.
- MODIFY: các service nêu ở mục 6 đến 10; `Permissions`, `PermissionCatalog`, `DefaultRolePermissions`, `PermissionPolicyProvider` và handler; các controller ở mục 7.2; `PlanSettings` cùng DTO, service, cấu hình EF; `StoryService` (tên tác giả); `DependencyInjection`; `Database/ai_storytelling_platform.dbml`.

### Frontend
- CREATE: `features/community-share/*`, `services/parentCommunityService.ts`, CSS của màn.
- MODIFY: `nav.ts`, `ParentShell.tsx`, `parentStyles.ts`, `CreatedStories.tsx`, `StoryDetailDock.tsx`, các component creator dùng lại, `lib/notifications.ts`, `DeleteAccountSection.tsx`, màn chi trả/thống kê/cấu hình gói của admin, `types/backendContracts.ts`, `types/creatorAdmin.ts`.

### Test backend bắt buộc
1. **Duyệt**: bản mới tạo, đang chờ, bị trả về, bị từ chối, đã rút đều không có trong thư viện, gợi ý cho bé, `GET .../media` công khai. Duyệt xong mới có. Tạo bản sửa thì truyện rời thư viện cho đến khi được duyệt lại.
2. `PATCH /Story/{id}/publish` trên truyện gốc không đưa truyện vào thư viện. Gọi trên bản chia sẻ trả 404.
3. Phụ huynh không gọi được các endpoint ở danh sách "Không mở"; token trẻ bị chặn ở mọi endpoint mới; phụ huynh A không xem hay sửa được bản của B.
4. Tạo bản: đủ điều kiện mục 5.1, dữ liệu được chép và không được chép, hai lỗi 409, gửi lặp `operationId`, hai yêu cầu đồng thời chỉ tạo một bản.
5. Riêng tư: email và số điện thoại bị chặn; tên bé cần xác nhận; thiếu đồng ý bị từ chối; `AuthorName` công khai là "Phụ huynh".
6. Hạn mức: 2 lượt mỗi tháng, hết lượt trả 409, gửi lại không trừ, rút thì hoàn, `MyQuotaDto` không đổi do lô gửi duyệt; tạo media trừ đúng 1 lượt AI, media lỗi thì trả lại.
7. Thu nhập: gia đình khác đọc được tính; con của tác giả không được tính; phụ huynh có trong kỳ chốt, danh sách chi và chi trả được; tổng admin khớp số đã chia.
8. Không tự đánh giá truyện mình. Xóa tài khoản gỡ truyện, xóa thông tin ngân hàng, yêu cầu xác nhận bỏ số dư.
9. Test creator hiện có vẫn pass mà không đổi kỳ vọng. Riêng ma trận quyền được thêm permission mới.
   - Quyết định khi triển khai (2026-12-24): các test cũ khóa đúng quy tắc mà mục 7.2 thay đổi thì được cập nhật, và ghi tên ở đây. `CreatorMediaUploadApiTests.Parent_cannot_upload_…` nay kiểm bằng vai trò Moderator, vì phụ huynh được tải media cho bản chia sẻ của mình. `CreatorPublicationApiFlowTests`: phụ huynh xin gỡ truyện của người khác nhận 404 thay cho 403, vì qua được cổng quyền rồi mới bị chặn theo chủ truyện. `Wave3StoryTrashTests` và `PublicStorySubmissionServiceTests` (test attribute) theo attribute mới. `CreatorAuthoringServiceTests` khai vai trò `ContentCreator` cho tài khoản mẫu, vì trước đây service cho mọi tài khoản tạo bản nháp Creator; câu kiểm "tạo xong vai trò không đổi" theo vai trò mới. `CreatorPayoutApiTests.OnlyCreatorsSeeTheirOwnBalance_…` nay dùng Moderator để kiểm 403, vì phụ huynh xem được số dư của mình. `CreatorStatisticsApiTests.CreatorStatistics_AreContentCreatorOnly` nay cho phụ huynh 200 ở `reading` và `revenue`, vẫn 403 ở `content`.
10. **Quyết định khác khi triển khai (2026-12-24)**
   - Danh sách bản chia sẻ có thêm `removalPending`: đã xin gỡ, kiểm duyệt viên chưa xử lý. Màn phụ huynh hiện "Đã đăng, chờ gỡ" và ẩn nút xin gỡ. Bản đã duyệt nhưng không còn công khai hiện "Đã gỡ khỏi thư viện".
   - Bảng tác giả của admin có dòng phụ huynh, nhưng tổng số, theo cấp và bộ lọc cấp chỉ đếm nhà sáng tạo. Số phụ huynh nằm ở `parentAuthors`.
   - Duyệt một mục sau khi tác giả đã xóa tài khoản trả 403 (luật hàng đợi có sẵn), không phải 409. Truyện vẫn không công khai.
   - Xóa tài khoản khóa truyện trước rồi mới khóa tài khoản, cùng thứ tự với luồng gửi duyệt để tránh deadlock.
   - Thông báo `story_archived_by_moderation` vẫn mở "Truyện của tôi", vì backend chỉ gửi loại này cho truyện gia đình.
   - Thông báo chốt kỳ giữ câu chữ cũ có "nhà sáng tạo" vì test cũ đang khóa câu đó.
   - Truyện gia đình còn cờ `isPublished` cũ vẫn được chia sẻ; cờ đó không đưa truyện vào thư viện.
   - Màn phụ huynh ẩn gợi ý sửa bằng AI và thẻ tạo lại ảnh theo góp ý. Các bước chỉ báo tiến độ, không bấm để nhảy.

### Test frontend
Nút chia sẻ theo trạng thái, xác nhận riêng tư và đồng ý, nhãn trạng thái duyệt, điều hướng thông báo, ẩn phần chỉ dành cho creator, quyền mở màn. Chạy `npm test` và `npm run build`.

11. Quyết định sau khi review PR (2026-12-24):
   - Xóa tài khoản giữ khóa chốt kỳ, khóa các bản chia sẻ rồi khóa tài khoản. Lưu thông tin ngân hàng và hoàn lượt gửi duyệt cũng giữ khóa tài khoản.
   - Chốt kỳ không cộng tiền cho tài khoản đã xóa; phần đó ở lại quỹ, không chia lại.
   - Hồ sơ bé được đọc lại sau khi có khóa: có hồ sơ mới mà chưa đồng ý xóa thì trả 400.
   - Giữ nguyên mục 13: admin tắt quyền chia sẻ thì phụ huynh không mở được trang thu nhập và danh sách chia sẻ.
   - Để lại: khóa tài khoản và khóa truyện dùng chung một dãy mã trên toàn hệ thống nên hai id bằng nhau phải chờ nhau.

### Tài liệu
- `docs/PARENT_COMMUNITY_PUBLISHING_API_GUIDE.md`.
- `docs/api/parent-community-publishing-api-test-guide.html`, dựng từ template bắt buộc.

## 13. Trường hợp biên và điểm cần người dùng biết

- **Quỹ chung**: phụ huynh tham gia làm tăng tổng lượt đọc, nên phần của creator hiện tại có thể giảm.
- **Không dùng lại tranh và giọng cũ**: phụ huynh phải tạo mới và tốn 1 lượt AI cho mỗi truyện chia sẻ.
- **2 lượt gửi duyệt mỗi tháng**: áp dụng cho cả gói miễn phí và trả phí; admin chỉnh được.
- **Tên hiển thị "Phụ huynh"**: chưa có bút danh.
- **Còn số dư khi xóa tài khoản**: phụ huynh phải xác nhận bỏ số dư.
- Truyện gốc bị xóa: bản chia sẻ vẫn tồn tại, liên kết `SourceStoryId` được gỡ theo luật thùng rác hiện có.
- Truyện gốc được sửa sau khi chia sẻ: bản công khai không đổi.
- Admin tắt quyền `parent.community.publish`: phụ huynh không gửi mới được; truyện đã duyệt vẫn đăng và số dư vẫn được chi. Phụ huynh không mở được trang thu nhập cho tới khi quyền được bật lại.

## 14. Thứ tự triển khai

1. Quyền, helper tác giả và tạo bản chia sẻ.
2. Riêng tư, hạn mức, gửi duyệt và các rào chặn thư viện.
3. Chi trả, thống kê admin, đánh giá và xóa tài khoản.
4. Giao diện phụ huynh, sau đó giao diện admin và thông báo.
5. Tài liệu API và trang hướng dẫn test.

Không bật màn cho phụ huynh trước khi xong bước 3, để không có truyện phát sinh tiền mà không chi được.

## 15. Ràng buộc

- Codex sửa source code theo plan đã duyệt; Claude viết tài liệu, review diff và chạy kiểm chứng.
- Không commit, push, tạo branch hay chạy migration lên production nếu người dùng chưa yêu cầu.
- Không đọc hoặc in `appsettings.*.json`, `.env`, connection string.
