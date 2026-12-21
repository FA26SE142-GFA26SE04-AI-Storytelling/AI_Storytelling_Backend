# Tạo lại ảnh cảnh theo ghi chú kiểm duyệt (Phần C2) — Thiết kế

Ngày: 2026-12-21. Tiếp nối Phần C (`2026-12-21-moderation-ai-fix-design.md`: AI gợi ý sửa phần chữ). Phần C2 xử lý mục lỗi
loại **`scene_image`** mà Phần C để ngoài phạm vi.

## 1. Mục tiêu

Khi kiểm duyệt viên yêu cầu sửa một **ảnh của cảnh**, người sáng tác bấm **"Tạo lại ảnh theo ghi chú"**: hệ thống sinh lại
đúng ảnh đó và **đưa ghi chú của kiểm duyệt viên vào prompt ảnh**, để ảnh mới thật sự đổi theo chỉ dẫn (luồng sinh lại ảnh
hiện có chỉ chạy lại cùng prompt). Ảnh mới đi qua đúng quy trình thay ảnh hiện có (kiểm tra căn chỉnh và an toàn, người sáng
tác xác nhận lại gói media) và bản sửa vẫn phải được người duyệt chấp thuận trước khi trẻ thấy.

Đã chốt với người dùng (2026-12-21):

- Ghi chú kiểm duyệt **được đưa vào prompt ảnh** (không chỉ là lối tắt sinh lại).
- Phạm vi: **chỉ `scene_image`**; cảnh có nhiều ảnh thì **người sáng tác chọn ảnh cần tạo lại**. Bìa, giọng đọc để sau.
- Lượt: **riêng cho từng mục lỗi** (mặc định 2), **không trừ** vào `ImageRegenerationLimit` của gói.

## 2. Hiện trạng liên quan (đã kiểm code)

- `RegenerateMediaRequest` không có trường ghi chú; sinh lại ảnh chạy lại cùng prompt.
- `SceneSpecification.PromptFeedback` đã được `GeminiImageGenerationProvider` đọc và đã có bộ lọc riêng tư
  (`MediaSpecificationPrivacyHelper`), nhưng hiện chỉ do lịch sử lỗi nội bộ lấp (`BuildSpecificationWithFeedback`).
- Sinh lại chỉ chạy khi truyện ở `MediaReview`/`Ready`, cho bản `IsCurrent`, với một nhịp minh họa
  (`IllustrationBeat`); tạo ảnh ứng viên `MediaAsset` (`ReplacesMediaAssetId`), worker sinh, đánh giá căn chỉnh + an toàn,
  thành ảnh hiện hành, đánh dấu gói media chưa xác nhận.
- `StoryRegenerationLimits.GetUsageAsync` đếm **mọi** ảnh thay thế (`ReplacesMediaAssetId != null`, chưa `Failed`).
- Bản sửa nháp không kế thừa media của bản cũ; phải tự chuẩn bị gói media.

## 3. Dữ liệu

`media_assets` thêm:

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `ModerationFindingId` | int null | ảnh ứng viên được tạo lại cho mục lỗi nào; không khóa ngoại |
| `RegenerationFeedback` | string(1000) null | ghi chú kiểm duyệt đưa vào prompt |

Chỉ mục có lọc trên `ModerationFindingId IS NOT NULL`. Một migration; cập nhật DBML.

Cấu hình `Moderation:AiFix:MaxImageRegenerationsPerFinding` (mặc định 2, kẹp 1..5) trong `AiFixOptions`.

**Lượt đã dùng** của một mục lỗi = số `MediaAsset` có `ModerationFindingId` đó và `Status != Failed` (cùng nguyên tắc
"lỗi kỹ thuật không tính" của giới hạn gói). `StoryRegenerationLimits.GetUsageAsync` phải **loại** các ảnh có
`ModerationFindingId != null` khỏi số đếm của gói.

## 4. API (trong `MediaGenerationController`, tiền tố `api/v1/stories/{storyId}/media`, quyền `Shared.MediaGenerate`)

- `GET  findings/{findingId}/image-options` → `FindingImageOptionsDto`:
  `{ eligible, blockedReason, attemptsUsed, attemptsMax, storyVersionId, packageRevision, confirmed, items:[{ beatId, beatOrder, visualFocus, assetId }] }`.
  `blockedReason` ∈ `AI_FIX_REVISION_REQUIRED`, `AI_FIX_MEDIA_NOT_READY`, `AI_FIX_TARGET_CHANGED`, `AI_FIX_ATTEMPTS_EXHAUSTED`
  (hoặc null khi `eligible`).
- `POST findings/{findingId}/image-regeneration` (giới hạn tần suất `RateLimitPolicies.Ai`), body
  `{ beatId, storyVersionId, packageRevision, expectedConfirmed, operationId }` → 202. Các trường kiểm tra "dữ liệu đã cũ"
  giống `RegenerateMediaRequest`. **Ghi chú không do client gửi**: server lấy `finding.Note`.

## 5. Điều kiện và quy tắc

1. Người gọi là người sáng tác của truyện (như mọi API media); truyện không bị khóa/xóa.
2. Mục mục lỗi thuộc truyện, `partType = scene_image`, nằm trong vòng yêu cầu sửa mới nhất (`ListLatestRoundAsync`).
3. **Bản nháp mở**: bản `IsCurrent` khác phiên bản bị yêu cầu sửa, chưa gửi duyệt (như Phần C) → ngược lại
   `AI_FIX_REVISION_REQUIRED`.
4. **Có gói media**: truyện ở `MediaReview`/`Ready` → ngược lại `AI_FIX_MEDIA_NOT_READY`
   ("Hãy chuẩn bị và duyệt media cho bản sửa trước khi tạo lại ảnh.").
5. **Ánh xạ cảnh**: cảnh của mục lỗi (`PartId`, trong phiên bản bị yêu cầu sửa) → cảnh cùng `SceneIndex` trong bản nháp,
   chỉ khi hai bên có **cùng số cảnh** → ngược lại `AI_FIX_TARGET_CHANGED` ("hãy tạo lại ảnh thủ công").
6. `beatId` phải thuộc cảnh đã ánh xạ.
7. Còn lượt (`attemptsUsed < attemptsMax`, đếm lại trong khóa truyện) → ngược lại 409 `AI_FIX_ATTEMPTS_EXHAUSTED`.
8. Mọi kiểm tra còn lại của sinh lại ảnh hiện có giữ nguyên (không có việc đang chạy, không có thay thế treo, gói/phiên
   bản không cũ, nhận lại cùng `operationId`, thông tin bối cảnh bé…), **trừ** kiểm tra `ImageRegenerationLimit` của gói
   (thay bằng kiểm tra lượt của mục lỗi).

## 6. Sinh ảnh

- Ảnh ứng viên lưu `ModerationFindingId` và `RegenerationFeedback = finding.Note`.
- Worker (`GenerateImageAssetAsync`): đặc tả ảnh nhận thêm đoạn "ghi chú kiểm duyệt" ghép vào `PromptFeedback`
  (giữ nguyên phần lịch sử lỗi nội bộ nếu có). Ảnh mới qua bước đánh giá căn chỉnh + an toàn hiện có; ghi chú chịu bộ lọc
  riêng tư hiện có.
- Ảnh mới thành ảnh hiện hành theo luồng hiện có; gói media bị đánh dấu chưa xác nhận nên người sáng tác phải xem và xác
  nhận lại; bản sửa phải được người duyệt chấp thuận. **Không đổi đường đọc nào của trẻ.**

## 7. Frontend

- Mục lỗi `scene_image` của người sáng tác (bảng "Việc cần sửa") có nút **"Tạo lại ảnh theo ghi chú"**: gọi `image-options`,
  hiện ảnh của cảnh (lấy từ gói media sẵn có theo `beatId`) để chọn, kèm "Còn N/M lần"; khi chưa đủ điều kiện hiện đúng
  lý do (`blockedReason`) bằng tiếng Việt; bấm xác nhận → `image-regeneration`; sau đó hướng người dùng tới bước duyệt
  media sẵn có để xem ảnh mới và xác nhận.
- Component mới tách riêng; file hiện có không vượt ~250 dòng; tuân `src/AGENTS.md`.

## 8. Kiểm thử

- Backend unit: điều kiện (không phải mục lỗi ảnh, ngoài vòng mới nhất, không có bản nháp, chưa có gói media, số cảnh
  lệch, beat ngoài cảnh), lượt riêng (hết lượt, lỗi kỹ thuật không tính, không trừ gói và gói không bị đếm ảnh theo mục
  lỗi), ghi chú lấy từ mục lỗi (không từ client), nhận lại cùng `operationId`, worker ghép ghi chú vào `PromptFeedback`.
- Test model/migration; `UserFacingMessagesTests`; snapshot phân quyền endpoint.
- Frontend unit; cập nhật trang hướng dẫn test API.

## 9. Ngoài phạm vi

Bìa, giọng đọc, tạo lại tất cả ảnh của cảnh một lần, ảnh người dùng tải lên, màn quản trị chỉnh lượt, so sánh có tô sáng
(Phần D).
