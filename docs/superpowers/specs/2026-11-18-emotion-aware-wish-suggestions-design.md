# Dùng cảm xúc của bé để xếp hạng gợi ý truyện theo điều ước — Design

Ngày: 18/11/2026 · Trạng thái: đã chốt với người dùng qua brainstorming

## Bối cảnh

- Khi bé gửi điều ước, `StoryWishSuggestionService.ComputeAsync` chấm điểm truyện có sẵn theo bảng điểm của "Kế hoạch 3C" (WF-L2D UC-L2D-03): thẻ nhân vật +3, nơi chốn +2, thử thách +1, bài học +1, chưa đọc +1, khó hơn trình độ ≥ 2 bậc −2. Truyện phải khớp nhân vật hoặc nơi chốn và đạt `MinScore = 4`; lấy tối đa 3 truyện, lưu cố định (không chạy lại).
- Sau khi đọc xong, bé chọn mức thích (`reading_sessions.Feeling`, 4 mức) và 1–2 cảm xúc (`story_reflections.Emotions`, 7 cảm xúc) — thêm ở commit `803b1e1`.
- Hiện cảm xúc chưa ảnh hưởng gì tới gợi ý; mức thích chỉ dùng làm câu nhắc cho phụ huynh.

## Mục tiêu

Trong các truyện **đã đủ điều kiện** gợi ý cho điều ước, ưu tiên truyện hay gây ra cảm xúc bé thích và đẩy xuống truyện hay gây ra cảm xúc bé né. Không làm mất truyện nào khớp điều ước.

## Quyết định đã chốt

| # | Câu hỏi | Chốt |
|---|---|---|
| 1 | Áp dụng ở đâu | Chỉ gợi ý theo điều ước (`StoryWishSuggestionService.ComputeAsync`). |
| 2 | Hồ sơ cảm xúc của truyện lấy từ đâu | Tổng hợp từ cảm nhận của mọi bé đã đọc truyện đó (`story_reflections`). Không AI, không thêm việc cho người duyệt. |
| 3 | Biết bé thích/né cảm xúc nào | Kết hợp cảm xúc với mức thích của chính bé. |
| 4 | Điểm cảm xúc tác động thế nào | Chỉ xếp lại thứ tự; ngưỡng `MinScore` vẫn xét bằng điểm cũ. |

## Thiết kế

### 1. Hồ sơ cảm xúc của truyện

- Nguồn: các dòng `story_reflections` chưa xóa có `StoryId` = truyện, có ít nhất 1 cảm xúc hợp lệ (đọc bằng `StoryEmotionLabels.TryParse`; trùng trong cùng một dòng chỉ tính 1).
- **Mỗi bé chỉ tính một lượt** cho mỗi truyện: lấy dòng có cảm xúc mới nhất (`Id` lớn nhất) của bé đó. Bé đọc lại nhiều lần không tự tạo hay lấn át hồ sơ của truyện. (Bổ sung 18/11/2026 sau khi review.)
- Truyện có **< 3 bé** như vậy → **không có hồ sơ** (không cộng/trừ).
- Cảm xúc E là "truyện hay gây ra" khi số bé có E × 100 ≥ **40** × tổng số bé.
- Chỉ dùng số đếm; không hiển thị cho ai, không lộ bé nào chọn gì.

### 2. Sở thích cảm xúc của bé

- Nguồn: các lần đọc **đã xong** (`Completed`, chưa xóa) của bé có `Feeling` và có dòng `story_reflections` chưa xóa với ít nhất 1 cảm xúc hợp lệ.
- Lấy **10** lần như vậy gần nhất (theo `CompletedAt`, rồi `Id`, mới nhất trước).
- Với mỗi cảm xúc E: điểm ròng = số lần E ở lần đọc `VeryLike`/`Like` − số lần E ở lần đọc `Dislike`. `Neutral` không tính (nhưng vẫn chiếm chỗ trong 10 lần).
- Ròng > 0 → bé **thích** E; ròng < 0 → bé **né** E; = 0 → trung lập.

### 3. Điểm cảm xúc và xếp hạng

- Điểm cảm xúc của truyện:
  - **−2** nếu hồ sơ truyện có ít nhất một cảm xúc bé né (né thắng);
  - ngược lại **+1** nếu có ít nhất một cảm xúc bé thích;
  - ngược lại 0 (gồm cả truyện không có hồ sơ, bé chưa có lịch sử).
- Điều kiện vào danh sách giữ nguyên, xét bằng **điểm cũ** (khớp nhân vật/nơi chốn, `score ≥ MinScore`, đủ điều kiện với bé).
- Xếp hạng theo **điểm cũ + điểm cảm xúc** (giảm dần), rồi `CreatedAt` giảm dần, rồi `Id` giảm dần; lấy 3 truyện đầu.
- `StoryWishSuggestion.Score` lưu **điểm cuối** (cũ + cảm xúc). Cột này không lộ ra DTO nào.
- Không có dữ liệu cảm xúc → kết quả giống hệt hiện nay.

### 4. Cấu trúc

- **Mới** `Features/StoryWishes/StoryEmotionAffinity.cs` — tính toán thuần (không DB):
  - `StoryTags(IEnumerable<IReadOnlyCollection<string>> reflectionEmotions) : IReadOnlySet<StoryEmotion>`
  - `ChildPreference(IEnumerable<(StoryFeeling Feeling, IReadOnlyCollection<string> Emotions)> newestFirst) : EmotionPreference`
  - `Points(IReadOnlySet<StoryEmotion> storyTags, EmotionPreference preference) : int`
  - `record EmotionPreference(IReadOnlySet<StoryEmotion> Liked, IReadOnlySet<StoryEmotion> Avoided)` với `None`.
- **Sửa** `StoryWishSuggestionPolicy`: `MinStoryReflections = 3`, `EmotionTagSharePercent = 40`, `RecentReadsForEmotion = 10`, `LikedEmotionPoints = 1`, `AvoidedEmotionPoints = -2`.
- **Sửa** `StoryWishSuggestionService.ComputeAsync`: tải dòng cảm nhận của các truyện ứng viên và lịch sử của bé (đọc dữ liệu trong bộ nhớ sau khi lọc theo id, không dựa vào việc dịch `text[]` của EF), tính điểm cảm xúc, xếp hạng lại.
- **Không đổi**: bảng/migration, API, DTO, FE, `ForChildAsync`, `ForParentAsync`, các gợi ý đã lưu trước đây.

### 5. Xử lý lỗi / biên

- Mã cảm xúc lạ trong DB → bỏ qua (`TryParse`).
- Dòng cảm nhận đã xóa (kể cả do xóa tài khoản) → không tính.
- Lần đọc không có `Feeling` hoặc chưa xong → không tính vào sở thích của bé.
- Không ghi DB nào khác ngoài các dòng `StoryWishSuggestion` như hiện nay; vẫn không gọi `SaveChangesAsync` (caller lưu).

### 6. Test

- `StoryEmotionAffinityTests` (thuần): truyện 2 dòng → không có hồ sơ; đúng ngưỡng 2/5 = 40% → gắn; 1/3 ≈ 33% → không gắn; cảm xúc trùng trong một dòng tính 1; dòng rỗng / chỉ mã lạ không tính vào tổng; sở thích: thích, né, trung lập, `Neutral` không cộng/trừ nhưng chiếm chỗ, chỉ lấy 10 lần mới nhất, lần không có cảm xúc hợp lệ không chiếm chỗ; điểm: né thắng thích, không sở thích → 0.
- `StoryWishSuggestionServiceTests`: truyện bé né bị đẩy xuống nhưng vẫn còn trong danh sách; truyện bé thích vượt truyện cùng điểm cũ mới hơn; truyện bé né nhường chỗ cho ứng viên thứ 4; cảm xúc không đưa truyện dưới `MinScore` vào danh sách; truyện chưa đủ 3 bé, cảm nhận đã xóa, lần đọc không có mức thích → không ảnh hưởng; một bé đọc lại nhiều lần chỉ tính một lượt (lần mới nhất), không tự tạo hay lấn át hồ sơ; không có dữ liệu cảm xúc → các test hiện có giữ nguyên kết quả.

## Ngoài phạm vi

- Thư viện của bé, lộ trình, mục "Gợi ý cho con".
- Câu giải thích cho phụ huynh/bé vì sao truyện được gợi ý.
- Tính lại các gợi ý đã lưu.
- Cập nhật tài liệu nghiệp vụ "Kế hoạch 3C" — code sẽ khác tài liệu ở bước xếp hạng; cần ghi vào tài liệu "99 - Thay đổi code so với tài liệu" (người dùng tự làm).
