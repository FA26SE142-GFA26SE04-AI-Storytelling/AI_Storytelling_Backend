# Hướng dẫn chi tiết thực thi API Luồng 2 (Guided AI Story Generation Pipeline)

Tài liệu này cung cấp các bước thực thi API chuẩn từ đầu đến cuối cho **Luồng 2 (Quy trình sinh truyện AI có định hướng)** theo mã nguồn và cơ sở dữ liệu hiện tại của hệ thống `StoryPlatform`.

---

## 1. Thông tin chung & Thiết lập môi trường

* **Base URL:** `http://localhost:5259`
* **Swagger UI:** `http://localhost:5259/`
* **Tài khoản Demo (Parent):**
  * Email / Username: `parent1@example.com`
  * Mật khẩu: `Demo@123`
* **Header bắt buộc cho mọi API nghiệp vụ:**
  ```http
  Authorization: Bearer <access_token>
  Content-Type: application/json
  ```

---

## 2. Quy trình 5 Phase tổng quát

```text
[Phase 1: Input & Safety]
       ↓ (Tạo Story Draft + InputAccepted)
[Phase 2: Sinh & Duyệt Dàn ý (Outline)]  ← Story 11 hiện đang ở đây
       ↓ (Approve Outline)
[Phase 3: AI Sinh Nội dung tuần tự (Story + Vocab + Quiz + tương tác lúc nghe)]
       ↓ (AI hoàn tất → Chuyển sang ContentReview)
[Phase 4: Phụ huynh/Giáo viên Kiểm duyệt & Chỉnh sửa (Review & Edit)]
       ↓ (Validation đạt chuẩn → Approve Story)
[Phase 5: Sinh Media (Minh họa & Giọng đọc TTS)]
       ↓ (Hoàn tất → Story chuyển sang Ready)
```

---

## 3. Chi tiết từng bước thực thi API

---

### BƯỚC 0: Đăng nhập lấy Access Token

* **Endpoint:** `POST /api/v1/auth/login`
* **Request Body:**
  ```json
  {
    "identifier": "parent1@example.com",
    "password": "Demo@123"
  }
  ```
* **Thao tác trên Swagger UI:**
  1. Gọi API `POST /api/v1/auth/login`, sao chép chuỗi `data.accessToken` trong phản hồi.
  2. Bấm nút **Authorize** (biểu tượng ổ khóa màu xanh lá cây ở góc trên bên phải Swagger).
  3. Dán chuỗi token vào ô Value (hoặc nhập `Bearer <access_token>`) rồi bấm **Authorize** -> **Close**.

---

### PHASE 1: Thu thập ngữ cảnh & Khởi tạo truyện

#### 1.1. Lấy ngữ cảnh hồ sơ trẻ (Context)
* **Endpoint:** `GET /api/v1/ai-story-input/children/{childProfileId}/context`
* **Ví dụ:** `GET /api/v1/ai-story-input/children/1/context`
* **Mục đích:** Lấy thông tin độ tuổi (`ageBand`), cấp độ đọc (`readingLevel`), vốn từ vựng (`vocabularyLevel`), sở thích (`interests`) và giới hạn độ dài từ (`maximumLength`) để chuẩn bị tham số tạo truyện.

#### 1.2. Gửi yêu cầu tạo truyện (Khởi tạo Story)
* **Endpoint:** `POST /api/v1/ai-story-input/requests`
* **Request Body mẫu:**
  ```json
  {
    "childProfileId": 1,
    "existingStoryId": null,
    "idempotencyKey": "create-story-an-20260918-001",
    "topic": "Một chuyến phiêu lưu trong khu rừng nấm rực rỡ",
    "genre": "Adventure",
    "characterMode": "specified",
    "characters": [
      "Bé An",
      "Chú Sóc Nâu"
    ],
    "settingMode": "specified",
    "setting": "Khu rừng rợp bóng cây sau cơn mưa rào",
    "lesson": "Biết lắng nghe và giúp đỡ bạn bè khi gặp thử thách",
    "vocabularyLevel": "level_2",
    "language": "vi",
    "targetLength": 650
  }
  ```
* **Kết quả nhận được (`202 Accepted`):**
  * `storyId`: Mã ID của câu chuyện vừa được tạo (ví dụ: `11`).
  * `requestId`: Mã ID của yêu cầu input (ví dụ: `6`).
  * Trạng thái câu chuyện: `storyStatus: "draft"`. Hệ thống tự động tạo job chạy ngầm để sinh dàn ý ban đầu.

---

### PHASE 2: Sinh & Duyệt Dàn ý (Outline Review)

*(Story 11 hiện đã hoàn thành tạo dàn ý và đang ở trạng thái `outline_review`)*

#### 2.1. Kiểm tra dàn ý hiện tại (Poll Progress)
* **Endpoint:** `GET /api/v1/stories/{storyId}/outline`
* **Ví dụ:** `GET /api/v1/stories/11/outline`
* **Response mẫu khi thành công:**
  ```json
  {
    "success": true,
    "message": "Thao tác thành công.",
    "data": {
      "storyId": 11,
      "storyStatus": "outline_review",
      "currentVersion": {
        "id": 11,
        "versionNo": 1,
        "editType": "Initial",
        "title": "An và Chuyến Phiêu Lưu Khu Rừng Nấm Lấp Lánh",
        "opening": "An là một cô bé tò mò, thích khám phá mọi thứ xung quanh. Một buổi sáng đẹp trời...",
        "development": "An và Chú Sóc Nâu cùng nhau bước vào Khu Rừng Nấm Lấp Lánh...",
        "ending": "An và Chú Sóc Nâu vui vẻ trở về nhà, tay trong tay. Chuyến phiêu lưu đã dạy cho An...",
        "isCurrent": true,
        "createdAt": "2026-09-18T09:27:27.293343Z"
      },
      "activeOperation": null,
      "activeJobStatus": null,
      "lastErrorCode": null,
      "lastErrorSource": null
    },
    "errors": null
  }
  ```

#### 2.2. Chỉnh sửa dàn ý thủ công (Tùy chọn)
Nếu muốn tự sửa nội dung dàn ý theo ý muốn:
* **Endpoint:** `PUT /api/v1/stories/{storyId}/outline/versions/{versionNo}`
* **Ví dụ:** `PUT /api/v1/stories/11/outline/versions/1`
* **Request Body:**
  ```json
  {
    "title": "An và Chú Sóc Nâu Khám Phá Rừng Nấm",
    "opening": "Bé An và Chú Sóc Nâu bắt đầu chuyến đi vào khu rừng nấm kỳ diệu sau cơn mưa.",
    "development": "Hai bạn vượt qua các con đường nấm phát sáng, học cách lắng nghe nhau để không bị lạc lối.",
    "ending": "Cả hai cùng tìm thấy hạt dẻ vàng và trở về an toàn."
  }
  ```
* *Lưu ý: Thao tác chỉnh sửa sẽ tự động tạo một phiên bản mới (`versionNo: 2`).*
* **Sửa lại dàn ý đã duyệt:** dàn ý đã duyệt thường không sửa được nữa. Ngoại lệ: bước sinh nội dung gần nhất của dàn ý đó lỗi với `lastErrorSource: "user"` (phần dàn ý bạn tự sửa không phù hợp với trẻ), truyện chưa có nội dung và không còn job nào đang chạy. Khi đó gọi API này để tạo phiên bản mới chưa duyệt, rồi duyệt lại ở mục 2.5. Vẫn dùng lượt đang giữ. Gửi lại nội dung y nguyên trả `409` `OUTLINE_NOT_CHANGED`.

#### 2.3. Yêu cầu AI tạo lại dàn ý (Regenerate - Tùy chọn)
* **Endpoint:** `POST /api/v1/stories/{storyId}/outline/versions/{versionNo}/regenerate`
* **Ví dụ:** `POST /api/v1/stories/11/outline/versions/1/regenerate`
* **Request Body:**
  ```json
  {
    "operationKey": "regen-outline-11-v2"
  }
  ```
  *(Lưu ý: `operationKey` là chuỗi định danh duy nhất, độ dài 8-100 ký tự).*
* **Cơ chế hoạt động (Bất đồng bộ - Asynchronous):**
  1. Khi vừa bấm gửi POST, API trả về ngay **HTTP 202 Accepted** với thông tin tiến trình nền được khởi tạo:
     - `activeOperation`: `"regenerate_outline"`
     - `activeJobStatus`: `"pending"` hoặc `"processing"`
     - `currentVersion`: Tại thời điểm này vẫn hiển thị Version 1 (vì worker mới bắt đầu chạy, chưa xong).
  2. Worker ngầm gọi Gemini để sinh biến thể dàn ý mới (thời gian khoảng 15 - 20 giây).
  3. Sau 15 - 20 giây, gọi lại **`GET /api/v1/stories/{storyId}/outline`**, bạn sẽ nhận được **Version 2** mới (`editType: "AiRegenerated"`) với nội dung dàn ý đã được AI tạo mới hoàn toàn.
  4. Bạn cũng có thể xem toàn bộ lịch sử các phiên bản qua **`GET /api/v1/stories/{storyId}/outline/versions`**.

#### 2.4. Thử lại nếu dàn ý ban đầu gặp lỗi (Retry Initial)
* **Endpoint:** `POST /api/v1/stories/{storyId}/outline/retry`
* **Ví dụ:** `POST /api/v1/stories/11/outline/retry`
* **Request Body:**
  ```json
  {
    "operationKey": "retry-outline-11-v3"
  }
  ```
* **Khi bị từ chối (áp dụng cho cả 2.3 và 2.4):**
  * `409` `OUTLINE_INPUT_CHANGE_REQUIRED`: lần tạo dàn ý gần nhất bị chặn vì nội dung không phù hợp với trẻ (`MODERATION_HARD_BLOCK`). Thử lại với yêu cầu cũ sẽ lại bị chặn, nên phụ huynh phải sửa chủ đề, nhân vật hoặc bối cảnh và tạo yêu cầu mới. Lỗi kỹ thuật hoặc vùng xám (`OUTLINE_GRAY_ZONE_UNRESOLVED`) vẫn thử lại được.
  * `409` `AI_TOKEN_BUDGET_EXHAUSTED`: lượt đang giữ của truyện đã dùng hết ngân sách token. Dùng thêm 1 lượt ở mục 2.6 rồi thử lại.

#### 2.5. Duyệt Dàn ý để chuyển sang sinh nội dung (BẮT BUỘC)
Khi đã hài lòng với dàn ý hiện tại:
* **Endpoint:** `POST /api/v1/stories/{storyId}/outline/versions/{versionNo}/approve`
* **Ví dụ:** `POST /api/v1/stories/11/outline/versions/1/approve`
* **Request Body:**
  ```json
  {
    "approvalKey": "approve-outline-11-v1"
  }
  ```
  *(Lưu ý: `approvalKey` là chuỗi định danh duy nhất, độ dài từ 8 đến 100 ký tự).*
* **Kết quả:** Trả về HTTP `202 Accepted`, hệ thống tự động khởi tạo tiến trình nền của **Phase 3**.

#### 2.6. Lượt AI và ngân sách token của lượt (mục 2d)

Mỗi truyện AI giữ **1 lượt** khi gửi yêu cầu ở Phase 1. Lượt bị trừ chính thức khi AI sinh xong nội dung đạt kiểm tra. Từ 2026-12-14, mỗi lượt kèm một **ngân sách token**, để các lần thử lại liên tục không làm nền tảng chịu chi phí AI vô hạn.

**Ngân sách token**

* Khi giữ lượt, hệ thống chụp lại `AiTokenBudgetPerCredit` của Admin (mặc định `250000` token) vào lượt đó. Admin đổi cấu hình sau đó không ảnh hưởng lượt đã giữ.
* Mọi lời gọi LLM dạng văn bản cho truyện đều tính vào ngân sách, kể cả lần gọi lỗi: sinh và sinh lại dàn ý, sinh nội dung, từ vựng, quiz, tương tác lúc nghe, và kiểm duyệt vùng xám. Sinh ảnh và giọng đọc không tính. Khi một bước dàn ý hoặc nội dung lỗi không do người dùng, token của cả bước đó không tính vào ngân sách (vẫn tính vào chi phí).
* Truyện viết tay (`Source = Manual`) và lượt giữ trước ngày áp dụng (`TokenBudget = null`, gọi là "lượt cũ") không có ngân sách và giữ cách xử lý cũ.

**Khi nào trả, khi nào trừ lượt**

| Tình huống | Lượt có ngân sách | Lượt cũ |
| :--- | :--- | :--- |
| AI sinh xong nội dung đạt kiểm tra | Trừ | Trừ |
| Job dàn ý hoặc nội dung lỗi, nguồn `system` hoặc `unknown` | **Giữ lượt** để thử lại miễn phí | Trả |
| Job nội dung hoặc sinh lại dàn ý lỗi, nguồn `user` | **Giữ lượt**, token vẫn tính vào ngân sách | Trả |
| Dàn ý ban đầu bị `MODERATION_HARD_BLOCK`, nguồn `user` | Trừ ngay; không cho thử lại, phải tạo yêu cầu mới | Trả |
| Phụ huynh từ chối dàn ý | Chốt lượt | Trả |
| Creator hoặc phụ huynh đưa truyện vào thùng rác | Chốt lượt | Trả |
| Lượt giữ quá lâu, hệ thống dọn | Chốt lượt | Trả |

**Quy tắc chốt lượt** (từ 2026-12-15, thay ngưỡng 30% token): trả lượt khi AI chưa chạy bước dàn ý/nội dung nào, hoặc bước gần nhất lỗi mà không do người dùng. Còn lại thì trừ. Ví dụ: đã có dàn ý rồi từ chối thì trừ; dàn ý lỗi hệ thống rồi bỏ truyện thì trả.

**Nguồn lỗi:** tiến độ dàn ý và nội dung trả `lastErrorSource` cạnh `lastErrorCode`: `system` (lỗi hệ thống, nhà cung cấp AI, hoặc AI tự viết ra nội dung bị chặn), `user` (phần người dùng nhập cũng bị chặn cùng loại), `unknown` (không xác định được, đối xử như `system`), `null` khi không có lỗi. Ở bước nội dung, `user` chỉ xảy ra khi dàn ý đã được sửa tay: hệ thống chỉ kiểm tra những phần khác với bản AI viết gần nhất; dàn ý do AI viết mà nội dung bị chặn thì là `unknown`. Lần gọi AI để xác định nguồn lỗi được ghi chi phí nhưng không tính vào ngân sách. Ở bước nội dung, khi AI đã sửa hết số lần mà bản cuối vẫn không an toàn, `lastErrorCode` là mã an toàn (`MODERATION_HARD_BLOCK`, `CONTENT_SAFETY_SCORE_NOT_MET` hoặc `CONTENT_SAFETY_BLOCKED`) và nguồn lỗi được xác định như trên; `CONTENT_QUALITY_NOT_MET` chỉ còn dùng khi bản cuối an toàn nhưng chưa đạt tiêu chí khác.

**Tạm khoá thử lại:** 5 bước liên tiếp lỗi không do người dùng thì thử lại, sinh lại và duyệt dàn ý trả `409` `AI_RETRY_COOLDOWN` trong 60 phút kể từ lần lỗi cuối. Lượt vẫn được giữ.

Truyện đã có nội dung không còn ngân sách token, nên thử lại học liệu và sửa độ dễ đọc bằng tay được tối đa 5 lần trong 60 phút mỗi truyện; lần thứ 6 cũng trả `409` `AI_RETRY_COOLDOWN`. Gửi lại cùng khoá không tính thêm.

**Làm tiếp truyện đã bị trừ lượt** (đã đưa vào thùng rác hoặc để quá 7 ngày, chưa có nội dung): khi thử lại, sinh lại hoặc duyệt dàn ý, hệ thống kiểm tra tạm khoá và ngân sách cũ, rồi đưa lượt đã trừ về trạng thái đang giữ. Không trừ thêm lượt. Hết ngân sách thì dùng thêm 1 lượt như bình thường.

**Trả lượt khi gói đã hết hạn:** nếu lượt được trả vì lỗi không do người dùng (bước AI gần nhất lỗi `system` hoặc `unknown`, kiểm tra đầu vào lỗi kỹ thuật hết lần thử, kiểm duyệt viên chặn) mà lô gốc đã hết hạn, hệ thống cấp 1 lượt mới (nguồn `RefundGrace`) dùng được thêm 7 ngày. Không gia hạn lần thứ hai và không áp dụng cho lượt của sự kiện. Các trường hợp trả khác cộng về lô gốc như cũ.

**Xem ngân sách:** `GET /api/v1/stories/{storyId}/ai-budget`

```json
{
  "hasBudget": true,
  "budgetTokens": 250000,
  "usedTokens": 62500,
  "usedPercent": 25,
  "exhausted": false,
  "outOfCredits": false,
  "refundOnAbandon": false,
  "refundUsableUntil": null,
  "retryAvailableAt": null
}
```

* `usedPercent` làm tròn xuống, tối đa 100. `exhausted` là `true` khi `usedTokens >= budgetTokens`.
* `outOfCredits` là `true` khi `exhausted` và tài khoản không còn lượt nào để dùng thêm cho truyện này. Khi đó giao diện mời mua thêm lượt thay cho dùng thêm 1 lượt.
* `refundOnAbandon` cho biết nếu bỏ truyện lúc này (từ chối dàn ý, đưa vào thùng rác) thì có được trả lượt không, theo quy tắc chốt ở trên. Chỉ là `true` khi lượt trả về còn dùng được.
* `refundUsableUntil` là hạn dùng (UTC) của lượt sau khi trả, `null` khi lượt không hết hạn hoặc không được trả.
* `retryAvailableAt` là giờ UTC được thử lại khi đang bị tạm khoá, `null` khi không bị khoá. Có thể khác `null` cả khi `hasBudget: false` (thử lại học liệu quá 5 lần).
* Truyện không có lượt có ngân sách đang dùng trả `hasBudget: false`, các số bằng 0. Truyện đã bị trừ lượt vì bỏ dở nhưng còn làm tiếp được thì vẫn trả ngân sách của lượt đó, với `refundOnAbandon: false`.

**Dùng thêm 1 lượt:** `POST /api/v1/stories/{storyId}/ai-budget/top-up` (không có body)

* Chỉ dùng được khi ngân sách đã hết. Hệ thống giữ lượt mới (ngân sách mới) trước, rồi mới trừ hẳn lượt cũ, tất cả trong một transaction. Trả `200` với ngân sách mới (`usedTokens: 0`).
* Ngân sách chưa hết: trả `200` với trạng thái hiện tại, không đổi gì.
* `409` `AI_TOKEN_BUDGET_NOT_APPLICABLE`: truyện không có lượt có ngân sách đang giữ.
* `409` `AI_GENERATION_IN_PROGRESS`: còn job AI của truyện đang chờ hoặc đang chạy.
* `409` (không có mã) khi hết lượt: lượt cũ vẫn giữ nguyên.

**Quyền:** phụ huynh sở hữu hồ sơ trẻ của truyện, hoặc Creator tác giả. Phụ huynh khác nhận `403`, Creator khác nhận `404`, token của trẻ nhận `403`. Truyện Creator bị khoá hoặc đã vào thùng rác thì không dùng thêm lượt được.

**Cấu hình Admin:** `GET/PUT /api/v1/Payment/admin/settings`, gồm các trường:

* `aiTokenBudgetPerCredit` (10000–5000000): ngân sách token mỗi lượt.
* `aiInputPricePerMillionTokensVnd` và `aiOutputPricePerMillionTokensVnd` (0–10000000, database lưu 2 chữ số thập phân): đơn giá VND cho 1 triệu token vào / ra, dùng để tính chi phí AI. Mặc định là `0`, nghĩa là chưa nhập giá. Seed dùng giá demo `7500` / `62500`, quy đổi từ giá gemini-2.5-flash $0.30 / $2.50 theo tỷ giá 25.000. Sai khoảng giá trả `400` "Đơn giá token AI phải từ 0 đến 10.000.000 đồng cho mỗi 1 triệu token."
* `aiImageOutputPricePerMillionTokensVnd`, `aiSpeechOutputPricePerMillionTokensVnd` (VND cho 1 triệu token ảnh / giọng đọc tạo ra) và `aiSpeechToTextPricePerMinuteVnd` (VND cho 1 phút nghe lại giọng đọc để căn chữ): cùng giới hạn 0–10000000, mặc định `0` là chưa nhập giá. Seed dùng giá demo `1500000` / `225000` / `400`. Sai khoảng trả `400` "Đơn giá ảnh, giọng đọc và nghe lại phải từ 0 đến 10.000.000 đồng."

Bỏ trống trường khi PUT thì giữ giá trị hiện tại. Trường cũ `aiCreditRefundMaxUsedPercent` đã bỏ; client còn gửi thì bị bỏ qua. Mỗi lần gọi AI được ghi chi phí theo đơn giá lúc gọi: `chi phí = token vào × giá vào / 1.000.000 + token ra × giá ra / 1.000.000`, làm tròn 4 chữ số. Đổi giá sau đó không đổi chi phí đã ghi. Khi cả hai giá bằng 0, lần gọi được ghi là "chưa có giá" (`CostVnd = null`), không tính là 0 đồng.

**Chi phí làm ảnh và giọng đọc:** khi làm media, Core gọi thẳng Google (vẽ và kiểm tra ảnh, giọng đọc, căn chữ, chuẩn bị media, soạn hỏi đáp cùng bé). Mỗi phản hồi có số dùng thành một dòng của bảng `ai_media_usages`, kể cả lần thử lại và ảnh bị loại. Bảng này chỉ phục vụ thống kê: **không trừ vào ngân sách token và không ảnh hưởng việc trừ/trả lượt**. Phần văn bản tính theo hai giá token; ảnh, giọng đọc và nghe lại tính theo ba giá riêng. Thiếu một giá cần dùng thì cả dòng có `CostVnd = null`. Không lưu prompt, chữ, ảnh hay âm thanh. Dòng ghi trước khi nhập giá không được tính lại, nên Admin cần nhập đủ 5 giá ngay sau khi deploy.

**Thống kê chi phí AI (Admin):** `GET /api/v1/AdminStatistics/ai-cost?from=YYYY-MM-DD&to=YYYY-MM-DD`, quyền `BusinessReportView` (Administrator). Tham số giống các tab thống kê khác: `groupBy` (`day`/`week`/`month`), `compare`, và `scopes` (`Parent`, `Creator`, lặp lại được; bỏ trống là cả hai). Dùng tab này để chọn lại ngân sách và xem lỗi đến từ đâu:

* `summary`:
  * Token và chi phí: `totalTokens`, `failedTokenShare` (tỷ lệ token của lần gọi lỗi, HTTP ngoài 200–299), `totalCostVnd`, `uncostedTokenShare` (tỷ lệ token chưa có giá), `costToRevenueRate` (chi phí / doanh thu đã thanh toán trong kỳ, doanh thu không lọc theo phạm vi; trường `revenueVnd` ở cấp ngoài là doanh thu đó, bằng 0 thì tỷ lệ không có ý nghĩa).
  * Truyện hoàn thành: `completedStories`, `costPerCompletedStoryVnd` (chỉ tính truyện mà mọi lần gọi đều có giá), `medianTokensPerStory`, `p90TokensPerStory` (nearest-rank, cộng token của mọi lượt có ngân sách của truyện, kể cả lượt cũ đã dùng thêm).
  * Lượt: `budgetExhausted`, `toppedUp`, `abandonedCharged`, `abandonedRefunded`.
  * `totalCostVnd` và `costToRevenueRate` gồm cả ảnh và giọng đọc. Mọi số token, `uncostedTokenShare` và `costPerCompletedStoryVnd` chỉ tính phần văn bản (AI API).
* `storyCost`: chi phí trọn vẹn của truyện hoàn thành trong kỳ. Truyện đủ số liệu là truyện có ít nhất một lần tạo ảnh và một lần tạo giọng đọc được ghi, và mọi lần gọi đều có giá; các truyện khác không vào trung bình.
  * `costedStories`: số truyện đủ số liệu. Bằng 0 thì các số trung bình đều là 0 và không có ý nghĩa.
  * `fullCostPerStoryVnd` = `textCostPerStoryVnd` + `imageCostPerStoryVnd` (tạo và kiểm tra ảnh) + `speechCostPerStoryVnd` (giọng đọc và căn chữ) + `otherMediaCostPerStoryVnd` (chuẩn bị media, soạn hỏi đáp); các số được làm tròn riêng nên có thể lệch vài đồng.
  * `maxCostPerStoryVnd`: truyện tốn nhất. `uncostedMediaCalls`: số lần gọi làm media trong kỳ chưa có giá.
* `series`: mỗi mốc có `tokens`, `failedTokens`, `costVnd` (gồm cả media).
* Các bảng chia nhóm:
  * `byOperationTokens` và `byOperationCost`: theo việc `outline`, `content`, `vocabulary`, `quiz`, `listening`, `grayZone`, `other`; chỉ trả nhóm khác 0. Riêng `byOperationCost` có thêm `image`, `imageReview`, `speech`, `wordTiming`, `mediaPlanning`, `storytelling`.
  * `byOutcome`: `success`, `failed`.
  * `byScope`: chi phí theo `Parent`, `Creator`.
  * `budgetUsage`: luôn đủ 5 dòng `lt10`, `10to30`, `30to50`, `50to100`, `exhausted`, đếm số lượt đã chốt trong kỳ theo phần trăm ngân sách đã dùng (không tính token của bước lỗi không do người dùng).
  * `failuresBySource`: luôn đủ 3 dòng `system`, `user`, `unknown`, đếm số bước dàn ý và nội dung lỗi trong kỳ.
* `currentBudget`: cấu hình hiện tại (`tokenBudgetPerCredit`, `inputPricePerMillionVnd`, `outputPricePerMillionVnd`, `imageOutputPricePerMillionVnd`, `speechOutputPricePerMillionVnd`, `speechToTextPricePerMinuteVnd`), để so với số liệu thực tế.

Hai tập dữ liệu lọc theo kỳ khác nhau. Lần gọi AI lọc theo thời điểm ghi. Lượt lọc theo thời điểm chốt (bị trừ hoặc được trả); mỗi lượt ghi cách chốt: `Completed`, `ToppedUp`, `AbandonedCharged` hoặc `Refunded`. Lượt cũ không có ngân sách thì không tính vào các số về lượt.

**Thống kê lỗi AI (Admin):** `GET /api/v1/AdminStatistics/ai-errors?from=YYYY-MM-DD&to=YYYY-MM-DD`, quyền `BusinessReportView` (Administrator). Dùng để biết người dùng hay gặp lỗi AI nào. Tham số chung: `groupBy`, `compare`, `scopes`. Tham số riêng, lặp lại được, bỏ trống là tất cả:

* `steps`: `Idea`, `Outline`, `Content`, `Learning`, `Media`, `Assistance`, `SafetyCheck`.
* `sources`: `System`, `User`, `Unknown`.

Kết quả:

* `summary`: `totalErrors`, `affectedUsers` và `affectedStories` (đếm khác nhau trên cả kỳ, không phải tổng các dòng), `systemErrors`.
* `series`: mỗi mốc có `totalErrors`, `affectedUsers`.
* `bySource`: luôn đủ 3 dòng. `byStep`: luôn đủ 7 dòng.
* `rows`: tối đa 50 dòng, mỗi dòng là một bộ (`step`, `category`, `source`) với `count`, `users`, `stories`, `lastAt` và `codes` (tối đa 5 mã gốc nhiều nhất). Mã không đúng dạng mã cố định được trả là `UNKNOWN` để không lộ nội dung.

Chỉ đếm lỗi còn được lưu: lỗi đã bị ghi đè khi thử lại không còn để đếm. Không tính việc người dùng tự huỷ và phiên bản đã bị thay thế. Job cha không được tính khi job con đã lỗi. Số `failuresBySource` của `ai-cost` chỉ gồm dàn ý và nội dung nên khác `bySource` ở đây.

---

### PHASE 3: Theo dõi AI sinh nội dung tuần tự

Sau khi dàn ý được duyệt, hệ thống nền tự động xử lý tuần tự 4 tác vụ:
1. Sinh nội dung toàn bài truyện (`GenerateContent`).
2. Trích xuất và giải nghĩa từ vựng (`GenerateVocabulary`).
3. Tạo bộ câu hỏi trắc nghiệm kiểm tra hiểu biết (`GenerateQuiz`).
4. Sinh tương tác lúc nghe theo kế hoạch sau Quiz.

* **Endpoint:** `GET /api/v1/stories/{storyId}/generation/progress`
* **Ví dụ:** `GET /api/v1/stories/11/generation/progress`
* **Cách theo dõi:**
  * Gọi API định kỳ mỗi **3 – 5 giây**.
  * Khi phản hồi có `isComplete: true` và `storyStatus: "content_review"`, truyện đã sẵn sàng cho bước kiểm duyệt chi tiết ở Phase 4.

---

### PHASE 4: Kiểm duyệt & Chỉnh sửa chi tiết (Human Review)

#### 4.1. Lấy tổng quan gói kiểm duyệt (Review Summary)
* **Endpoint:** `GET /api/v1/stories/{storyId}/review`
* **Ví dụ:** `GET /api/v1/stories/11/review`
* Cung cấp toàn cảnh về story, các artifact con, cờ quyền chỉnh sửa (`canEdit`) và trạng thái duyệt (`canApprove`).

#### 4.2. Xem & Sửa nội dung truyện (Story Content)
* **Xem:** `GET /api/v1/stories/{storyId}/review/story`
* **Sửa:** `PUT /api/v1/stories/{storyId}/review/story`
* **Body mẫu:**
  ```json
  {
    "versionId": 11,
    "title": "An và Chuyến Phiêu Lưu Khu Rừng Nấm Lấp Lánh",
    "content": "Một buổi sáng trong trẻo sau cơn mưa rào, Bé An tung tăng đến bìa rừng...",
    "lesson": "Biết lắng nghe và sẵn lòng giúp đỡ bạn bè khi gặp thử thách."
  }
  ```

#### 4.3. Xem & Sửa danh sách từ vựng (Vocabulary)
* **Xem:** `GET /api/v1/stories/{storyId}/review/vocabulary`
* **Sửa:** `PUT /api/v1/stories/{storyId}/review/vocabulary`
* **Body mẫu:**
  ```json
  {
    "versionId": 11,
    "items": [
      { "id": null, "term": "kỳ diệu", "definition": "Lạ lùng và đẹp đẽ như trong truyện cổ tích." },
      { "id": null, "term": "thử thách", "definition": "Việc khó khăn cần vượt qua để trưởng thành." },
      { "id": null, "term": "lắng nghe", "definition": "Tập trung nghe để thấu hiểu người khác." },
      { "id": null, "term": "giúp đỡ", "definition": "Làm việc tốt để hỗ trợ bạn bè khi cần." },
      { "id": null, "term": "lấp lánh", "definition": "Phát ra ánh sáng lung linh, đẹp mắt." }
    ]
  }
  ```
  *(Quy chuẩn để duyệt: Tối thiểu 5 từ vựng, mỗi từ phải xuất hiện trong nội dung câu chuyện).*

#### 4.4. Xem & Sửa bộ câu hỏi trắc nghiệm (Quiz)
* **Xem:** `GET /api/v1/stories/{storyId}/review/quiz`
* **Sửa:** `PUT /api/v1/stories/{storyId}/review/quiz`
* **Body mẫu:**
  ```json
  {
    "versionId": 11,
    "items": [
      {
        "id": null,
        "type": "MultipleChoice",
        "question": "Bé An đã gặp ai ở bìa rừng nấm?",
        "correctAnswer": "Chú Sóc Nâu",
        "choices": ["Chú Sóc Nâu", "Bác Gấu Đen", "Bạn Thỏ Trắng"]
      },
      {
        "id": null,
        "type": "TrueFalse",
        "question": "Bé An đã giúp Chú Sóc Nâu tìm lại hạt dẻ vàng quý giá.",
        "correctAnswer": "true",
        "choices": null
      },
      {
        "id": null,
        "type": "ShortAnswer",
        "question": "Bài học lớn nhất mà An học được trong chuyến phiêu lưu là gì?",
        "correctAnswer": "Biết lắng nghe và giúp đỡ bạn bè",
        "choices": null
      }
    ]
  }
  ```
  *(Quy chuẩn để duyệt: Tối thiểu 3 câu hỏi và có đủ cả 3 loại: MultipleChoice, TrueFalse, ShortAnswer).*

#### 4.5. Kiểm tra điều kiện phê duyệt (Validation Check)
* **Endpoint:** `GET /api/v1/stories/{storyId}/review/validation`
* **Ví dụ:** `GET /api/v1/stories/11/review/validation`
* **Yêu cầu:** Trường `data.canApprove` phải đạt `true`. Nếu `false`, kiểm tra mảng `issues` để bổ sung phần chưa đạt.

#### 4.6. Phê duyệt chính thức câu chuyện (Approve Story)
* **Endpoint:** `POST /api/v1/stories/{storyId}/review/approve`
* **Ví dụ:** `POST /api/v1/stories/11/review/approve`
* **Kết quả:** Truyện được cập nhật trạng thái `"Approved"`, hệ thống tự động tạo job bàn giao sang Phase 5 để tạo hình ảnh và giọng đọc.

---

### PHASE 5: Theo dõi tiến trình sinh Media (Hình ảnh & Âm thanh)

* **Endpoint:** `GET /api/v1/stories/{storyId}/media/progress`
* **Ví dụ:** `GET /api/v1/stories/11/media/progress`
* **Các chỉ số theo dõi:**
  * `storyStatus`: `"Approved"` → `"MediaProcessing"` → `"Ready"`.
  * `readyIllustrations`: Số lượng hình ảnh minh họa cho các phân cảnh đã tạo xong.
  * `readyAudio`: Số lượng file âm thanh TTS cho từng đoạn đã sinh xong.
  * `isReady`: Chuyển sang `true` khi toàn bộ câu chuyện đã sẵn sàng để phát hành và trải nghiệm trên app di động/web.

---

## 4. Bảng tổng hợp API Luồng 2

| Phase | Nghiệp vụ | Method | Endpoint |
| :--- | :--- | :---: | :--- |
| **Xác thực** | Đăng nhập hệ thống | `POST` | `/api/v1/auth/login` |
| **Phase 1** | Lấy context tạo truyện của trẻ | `GET` | `/api/v1/ai-story-input/children/{childId}/context` |
| **Phase 1** | Gửi yêu cầu khởi tạo truyện | `POST` | `/api/v1/ai-story-input/requests` |
| **Phase 2** | Xem dàn ý hiện tại | `GET` | `/api/v1/stories/{storyId}/outline` |
| **Phase 2** | Chỉnh sửa dàn ý thủ công | `PUT` | `/api/v1/stories/{storyId}/outline/versions/{versionNo}` |
| **Phase 2** | Yêu cầu AI tạo lại dàn ý | `POST` | `/api/v1/stories/{storyId}/outline/versions/{versionNo}/regenerate` |
| **Phase 2** | Thử lại tạo dàn ý ban đầu nếu lỗi | `POST` | `/api/v1/stories/{storyId}/outline/retry` |
| **Phase 2** | Xem ngân sách token của lượt đang giữ | `GET` | `/api/v1/stories/{storyId}/ai-budget` |
| **Phase 2** | Dùng thêm 1 lượt khi hết ngân sách | `POST` | `/api/v1/stories/{storyId}/ai-budget/top-up` |
| **Admin** | Thống kê token và chi phí AI | `GET` | `/api/v1/AdminStatistics/ai-cost` |
| **Admin** | Thống kê lỗi AI người dùng hay gặp | `GET` | `/api/v1/AdminStatistics/ai-errors` |
| **Phase 2** | **Duyệt dàn ý (Chuyển sang Phase 3)** | `POST` | `/api/v1/stories/{storyId}/outline/versions/{versionNo}/approve` |
| **Phase 3** | Theo dõi AI sinh nội dung tuần tự | `GET` | `/api/v1/stories/{storyId}/generation/progress` |
| **Phase 4** | Xem tổng quan gói kiểm duyệt | `GET` | `/api/v1/stories/{storyId}/review` |
| **Phase 4** | Xem / Sửa nội dung truyện | `GET` / `PUT` | `/api/v1/stories/{storyId}/review/story` |
| **Phase 4** | Xem / Sửa từ vựng | `GET` / `PUT` | `/api/v1/stories/{storyId}/review/vocabulary` |
| **Phase 4** | Xem / Sửa trắc nghiệm Quiz | `GET` / `PUT` | `/api/v1/stories/{storyId}/review/quiz` |
| **Phase 4** | Kiểm tra điều kiện duyệt trước khi submit | `GET` | `/api/v1/stories/{storyId}/review/validation` |
| **Phase 4** | **Phê duyệt toàn bộ truyện (Sang Phase 5)** | `POST` | `/api/v1/stories/{storyId}/review/approve` |
| **Phase 5** | Theo dõi sinh ảnh & giọng đọc TTS | `GET` | `/api/v1/stories/{storyId}/media/progress` |
