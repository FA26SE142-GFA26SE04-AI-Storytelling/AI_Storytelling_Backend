# EP-07 — Cài đặt kể chuyện của phụ huynh, sở thích lâu dài của bé và chế độ Bedtime (ST-027)

Ngày: 2026-12-08 · Nguồn: "Phát triển Hệ thống Phản hồi Thông Minh" v1.3 mục 5.3 (EP-07), mục 8 (`PATCH .../storytelling/preferences`), ST-BR-12/15/16/25, ST-027. Người dùng duyệt thiết kế và migration ngày 2026-12-08.

## 1. Mục đích
- Phụ huynh quyết định bé có được hội thoại với người kể không, bé nói bằng cách nào (micro), và bật chế độ Bedtime (ít tương tác).
- Bé chọn tốc độ kể hay tắt hội thoại thì được nhớ cho các lần sau; phụ huynh xem và đặt lại được.
- Không suy diễn năng lực của bé từ việc kể chậm hay nghe lại (ST-BR-16): chỉ lưu đúng lựa chọn, không ghi điểm, không thống kê.

## 2. Phạm vi
Có: 3 cài đặt phụ huynh, 2 sở thích của bé, endpoint lưu sở thích cho phiên của bé, thực thi phía server, màn An toàn, màn đọc.
Không: "tắt nhạc" (chưa có âm nền, EP-04); Bedtime tự bật theo lịch đọc; HandsFree (spike riêng).

## 3. Lưu trữ (đã duyệt: 2 cột JSON, không thêm cột on/off rời)
- `SafetyPolicy.StorytellingSettings` (jsonb, null) — phụ huynh đặt: `{ conversationEnabled: true, voiceInputMode: "WindowAndPushToTalk", bedtimeMode: false }`.
- `ChildProfile.StorytellingPreferences` (jsonb, null) — bé chọn: `{ playbackRate: null, conversationMuted: false }`.
- Null hoặc JSON hỏng/giá trị lạ → mặc định; tốc độ ép vào 0,8–1,2 (bội số 0,05). Ghi lại bằng `null` khi bằng mặc định. Thêm on/off sau này chỉ thêm trường C#, không migration.
- Migration `AddStorytellingPreferences`: 2 lệnh `ADD COLUMN ... jsonb NULL`. Chỉ tạo file, không áp DB.

## 4. Hành vi
| Cài đặt | Hiệu lực |
|---|---|
| `conversationEnabled = false` | Nội dung đọc trả `StorytellingConversationEnabled = false` và không có lời mời; `interact`/`interact-voice` trả 403. |
| `voiceInputMode` | `Off`: không dùng micro cho hội thoại. `WindowOnly`: chỉ lượt trả lời lời mời (initiator STORYTELLER). `PushToTalk`: chỉ lượt bé tự hỏi (CHILD). `WindowAndPushToTalk` (mặc định): cả hai. Server kiểm ở `interact-voice` (403 `VoiceOffMessage`). Chỉ có tác dụng khi giọng nói đã bật và còn đồng ý. |
| `bedtimeMode = true` | Không gửi lời mời chủ động (bỏ `StorytellingCue`), lượt STORYTELLER trả 409 `STORYTELLING_CUE_UNAVAILABLE`; app coi như "Chỉ nghe" (không dừng hỏi học tập, không tự mở micro); tốc độ mặc định `min(sở thích ?? 0,9; 1,0)`. Bé vẫn bấm được "Hỏi người kể". |
| `playbackRate` (bé) | Tốc độ khởi đầu mọi truyện. Bé đổi tốc độ (lệnh kể chậm/nhanh) → app lưu. |
| `conversationMuted` (bé) | Bé bấm "Tắt hội thoại" → nhớ cho lần sau; bấm "Bật hội thoại" → bỏ nhớ. Không phải quyền, server không chặn theo cờ này. |

## 5. API
- `PATCH /api/v1/child/reading/sessions/{sessionId}/storytelling/preferences` (token bé, phiên đang hoạt động của chính bé): `{ playbackRate?: number, conversationMuted?: boolean }` → `{ playbackRate, conversationMuted }`. Tốc độ ngoài 0,8–1,2 → 400. Không đổi quyền phụ huynh.
- `ReadingContentDto` thêm: `StorytellingVoiceInputMode`, `StorytellingBedtimeMode`, `StorytellingPlaybackRate` (hiệu lực), `StorytellingConversationMuted`.
- `SafetyPolicyDto` thêm: `StorytellingConversationEnabled`, `StorytellingVoiceInputMode`, `StorytellingBedtimeMode`, `ChildStorytellingPlaybackRate`, `ChildStorytellingConversationMuted`.
- `SetSafetyPolicyRequestDto` thêm (null = giữ nguyên): `StorytellingConversationEnabled?`, `StorytellingVoiceInputMode?`, `StorytellingBedtimeMode?`, `ResetChildStorytellingPreferences` (bool).

## 6. Giao diện
- Màn An toàn, mục "Kể chuyện" (component riêng): công tắc hội thoại, chọn cách bé nói (khoá khi giọng nói tắt), công tắc Bedtime, dòng "Bé đang chọn: tốc độ …, hội thoại …" và nút "Đặt lại" (qua `confirmDialog`, lưu cùng nút Lưu).
- Màn đọc: tốc độ, tắt hội thoại lấy từ nội dung; đổi thì gọi PATCH (lỗi lưu không chặn nghe truyện); Bedtime ẩn nút "Chỉ nghe" và coi như đang bật; nút "Hỏi người kể" và cửa sổ nghe theo `voiceInputMode`.

## 7. Kiểm thử
Unit backend: chuẩn hoá JSON (null/hỏng/ngoài khoảng); SafetyPolicy lưu/đọc/đặt lại; nội dung đọc (tắt hội thoại, Bedtime bỏ lời mời, tốc độ hiệu lực); interact 403 khi tắt; interact-voice theo từng `voiceInputMode`; Bedtime chặn lượt STORYTELLER; PATCH (sai phiên, ngoài khoảng, lưu đúng). Frontend: vitest cho mục Kể chuyện và màn đọc; tsc, eslint. Toàn bộ suite cả hai repo.
