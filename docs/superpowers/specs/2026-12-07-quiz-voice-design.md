# Giọng đọc cho câu đố sau truyện (Quiz) — thiết kế

Ngày: 2026-12-07 · Trạng thái: đã duyệt thiết kế, chờ duyệt spec

## 1. Vấn đề

Bài câu đố sau truyện (`QuizItem`) hiện không có âm thanh. Bé 6–8 tuổi chưa đọc thạo không nghe được câu hỏi, các đáp án, hay lời phản hồi, và không thấy chữ sáng lên theo giọng đọc như ở phần đọc truyện và tương tác nghe.

Mục tiêu: bé nghe được câu hỏi, từng đáp án và lời phản hồi; chữ đang đọc được tô sáng theo giọng đọc.

## 2. Hiện trạng đã kiểm

- `QuizQuestionDto` chỉ có `Question`, `Type`, `Choices` (chuỗi). `QuizAnswerResultDto.Feedback` là một trong hai câu cố định (`ChildQuizPolicy.CorrectFeedback`, `NotMatchedFeedback`), không sinh theo từng đáp án.
- `media_assets` chỉ gắn được vào truyện, cảnh, hoặc tương tác nghe (`ListeningInteractionId`). Chưa có cột cho `QuizItem`.
- Audio tương tác nghe đã có đường ống hoàn chỉnh: TTS Google Cloud, cổng chất lượng audio, mốc thời gian từng chữ, worker tạo bù câu hướng dẫn (`BackfillListeningInstructionAudioAsync`, gọi từ `MediaGenerationWorker`).
- `QuizRules.ParseChoices` trả lựa chọn của MultipleChoice, mặc định "Đúng"/"Sai" cho TrueFalse, rỗng cho ShortAnswer.

## 3. Quyết định đã chốt

1. Tạo giọng ở server bằng TTS (không dùng Web Speech API của trình duyệt).
2. Giọng quiz **không bắt buộc** để truyện được Ready. Tạo bù ở nền, thiếu giọng thì quiz vẫn làm được.
3. Đọc cả lời phản hồi sau khi bé trả lời (hai câu cố định).
4. Gói truyện riêng của phụ huynh (`ParentStoryPackage`) **chưa hỗ trợ** giọng quiz ở lần này (manifest đã chốt danh sách media, cùng cách xử lý với câu hướng dẫn hiện có).
5. Giao diện (nút nghe, highlight) nằm ở repo frontend, ngoài phạm vi.

## 4. Thiết kế

### 4.1 Dữ liệu

- `media_assets`: thêm cột nullable `QuizItemId` (khóa ngoại tới `quiz_items`) và index. Migration chỉ thêm cột, không xóa hay sửa dữ liệu cũ.
- `MediaType`: thêm `QuizAudio = 6`.
- Dùng lại `AudioPartKey` với các khóa: `question`, `choice:{n}` (n tính từ 0, theo thứ tự `ParseChoices`), `correct`, `notMatched`.
- `ListeningInteractionId` và `ListeningInteractionOptionId` để trống với audio quiz.

### 4.2 Sinh audio

- `QuizAudioParts.For(QuizItem)` trả danh sách phần cần đọc: `question`, mỗi `choice:{n}`, `correct`, `notMatched`. ShortAnswer không có `choice`.
- Worker nền `BackfillQuizAudioAsync` (bổ sung vào `IMediaGenerationServices` với cài đặt mặc định `false`, gọi từ `MediaGenerationWorker` cùng chỗ với tạo bù câu hướng dẫn):
  - Mỗi lần xử lý một phần, giữ khóa theo truyện khi nhận việc.
  - Dùng `_ttsProvider` và `_audioQualityGate` hiện có; tải lên `_mediaStorage`.
  - Có giới hạn số lần thử; lỗi tạm (`TransientMediaGenerationException`) thì trả lượt thử và chờ vòng sau; audio đang tạo dở quá 10 phút thì coi như hỏng để tạo lại.
  - Lưu mốc từng chữ (`WordTimings`) cho mọi phần quiz nếu nhà cung cấp có.
- Truy vấn chọn việc là `public static IQueryable<QuizItem>` để test dịch được sang SQL (cùng cách với `InstructionBackfillCandidates`).
- Chỉ xét `QuizItem` có `ParentStoryPackageId == null`, chưa xóa, thuộc phiên bản truyện đang dùng (`StoryVersion.IsCurrent`).
- Quiz đã sửa: audio chỉ hợp lệ khi `asset.CreatedAt >= quizItem.UpdatedAt` (hoặc `UpdatedAt` null). Audio cũ hơn thì bị bỏ qua khi trả API và được tạo lại; không cần sửa các chỗ chỉnh sửa quiz.

### 4.3 API (chỉ thêm trường nullable)

- `QuizQuestionDto`: `QuestionAudioUrl`, `QuestionWordTimings`, `ChoiceAudios` (danh sách `{ Index, AudioUrl, WordTimings }` theo thứ tự `Choices`).
- `QuizAnswerResultDto`: `FeedbackAudioUrl`, `FeedbackWordTimings` (chọn `correct` hoặc `notMatched` theo `IsCorrect`).
- `null` nghĩa là chưa có giọng; frontend ẩn nút nghe. Định dạng mốc từng chữ giống `WordTimingsJson` của truyện.
- `ChildQuizService.GetQuizAsync` và `SubmitAnswerAsync` nạp audio hợp lệ từ `media_assets` bằng một truy vấn theo danh sách `QuizItemId`.

### 4.4 An toàn nội dung

- Audio chỉ đọc chữ quiz đã được duyệt cộng hai câu phản hồi do hệ thống viết sẵn. Không sinh nội dung mới cho bé; không qua AI.
- Không đổi luồng duyệt hay điều kiện công khai của truyện.

## 5. Kiểm thử

- `QuizAudioParts`: MultipleChoice nhiều đáp án, TrueFalse mặc định "Đúng/Sai", ShortAnswer không có `choice`, bỏ đáp án rỗng.
- Truy vấn chọn việc: bỏ qua gói phụ huynh, item đã xóa, phiên bản không hiện hành, phần đã Ready, phần hết lượt thử.
- Quy tắc audio lỗi thời (asset cũ hơn `UpdatedAt`).
- Ánh xạ DTO có và không có audio; chọn đúng phản hồi theo `IsCorrect`.
- Chạy toàn bộ test lộ trình/quiz liên quan và build.

## 6. Ngoài phạm vi

- Frontend (nút nghe, highlight theo mốc chữ).
- Giọng quiz cho gói truyện riêng của phụ huynh.
- Phản hồi theo từng lựa chọn (hiện chỉ có hai câu cố định).
- Giọng cho `Hint`/`Explanation` của `QuizItem` (child API chưa trả hai trường này).

## 7. Rủi ro

- Chi phí TTS tăng theo số câu quiz; hạn mức nhà cung cấp có thể chậm việc tạo bù truyện cũ (worker tự thử lại, không ảnh hưởng người dùng).
- Cột mới trong bảng `media_assets` lớn: dùng cột nullable + index riêng để migration nhẹ.
