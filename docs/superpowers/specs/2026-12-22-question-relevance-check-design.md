# Sửa kiểm tra "câu hỏi có liên quan tới truyện"

Trạng thái: đã duyệt ngày 22/12/2026.

## Lý do

`LearningArtifactGrounding.HasRelevantTerm` chỉ xét từ có từ 4 ký tự trở lên và không bỏ dấu ngoặc kép. Tiếng Việt viết rời từng tiếng, đa số tiếng ngắn, nên nhiều câu hỏi hợp lệ bị loại:

- `Từ "lấp lánh" có nghĩa là gì?`: còn `"lấp`, `lánh"`, `nghĩa`, không từ nào khớp truyện.
- `Vì sao Thỏ không ở nhà?`: chỉ còn `không`; tên nhân vật `Thỏ` bị bỏ qua.

Một câu bị loại làm hỏng cả lô câu hỏi; lô được thử tối đa 3 lần, mỗi lần tốn token. Trên prod ngày 21/12/2026, một job tạo từ vựng và câu hỏi thất bại với mã `QUIZ_QUESTION_RELEVANCE_INVALID`.

## Mục tiêu

- Câu hỏi nhắc tới nhân vật, hành động hoặc đồ vật trong truyện được chấp nhận, kể cả từ ngắn và từ nằm trong ngoặc kép.
- Câu không có từ nội dung nào trong truyện vẫn bị loại.
- Log của `LearningItemGenerator` cho biết mã lỗi, để lần sau tra được nguyên nhân.

## Không làm

- Không đổi API, DTO, database, mã lỗi, số lần thử lại hay prompt.
- Không bỏ các kiểm tra khác: câu trích nguyên văn, an toàn nội dung, đủ loại câu hỏi, người duyệt.
- Không ghi nội dung câu hỏi hoặc truyện vào log.

## Quy tắc

`HasRelevantTerm(value, source)`:

1. Chuẩn hoá cả hai bằng `Key` (Unicode dựng sẵn, chữ thường, dấu câu và ngoặc thành khoảng trắng), rồi tách từng tiếng.
2. Bỏ khỏi `value` các cụm hỏi về cả truyện ("bài học", "nhân vật chính", "ý nghĩa"...), vì câu như "Bài học là gì?" hợp lệ dù cụm đó không có trong truyện. Bỏ tiếp các tiếng chức năng (từ để hỏi, từ nối, từ xưng hô với bé, động từ chung như "làm") và các tiếng chỉ gồm chữ số.
   Nhóm này gồm cả từ mời bé phỏng đoán hoặc nêu ý kiến ("đoán", "nghĩ", "xem", "thấy", "thích"...) và cụm hướng dẫn thao tác ("sắp xếp", "thứ tự", "sự việc"...), xem mục Bổ sung.
3. Không còn tiếng nào: trả `true`, vì không đủ căn cứ để nói là lạc đề (giữ cách xử lý cũ với câu quá ngắn).
4. Còn lại: trả `true` khi ít nhất một tiếng trùng **nguyên tiếng** với truyện. Không so chuỗi con.

Đây là bộ lọc thô. Tiếng đồng âm vẫn có thể lọt; câu trích nguyên văn và người duyệt là các lớp chặn tiếp theo.

Quy tắc áp dụng cho mọi nơi đang gọi hàm: AI API và Core khi kiểm câu hỏi, và các luật tương tác khi nghe (câu hỏi, câu đúng/sai, tên cảnh, tình huống lập kế hoạch).

## Bổ sung ngày 22/12/2026: câu hỏi mở của tương tác khi nghe

Sau khi deploy PR #359, truyện AI thử trên prod dừng ở bước học liệu: tương tác đoán tranh (6 tuổi) bị loại hai lần với mã `NOT_GROUNDED` ở phần câu hỏi. Quy tắc cũ chấp nhận "Con đoán xem chuyện gì xảy ra?" nhờ chữ "chuyện" có trong truyện; quy tắc mới bỏ qua "chuyện" rồi đòi "đoán" hoặc "xem" phải có trong truyện. Log không lưu câu hỏi nên chưa đối chiếu được với đúng câu bị loại.

- **Đoán tranh (mọi tuổi):** không kiểm từ trùng ở câu hỏi. Câu hỏi vốn mở; căn cứ là câu trích nguyên văn, vẫn được kiểm riêng (`QUOTE_NOT_FOUND`). Các kiểm tra an toàn nội dung, từ chấm điểm và số lựa chọn giữ nguyên.
- **Câu dừng hỏi cảm xúc, ý kiến, phỏng đoán:** câu có xưng hô với bé ("con", "bé", "em") không cần trùng từ với truyện, ví dụ "Bé có vui không?"; căn cứ là câu trích nguyên văn. Câu hỏi chi tiết (`Literal`) và câu không hỏi bé ("Hành tinh nào xa nhất?") vẫn bị kiểm như cũ.
- **Mọi nơi khác:** coi từ phỏng đoán, nêu ý kiến và cụm hướng dẫn thao tác như từ chức năng. Câu mở có nêu chủ đề lạ ("Con thích hành tinh nào nhất?") vẫn bị loại.

## File

- `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionRules.cs`: bỏ kiểm từ trùng cho câu hỏi đoán tranh.
- `src/Shared/StoryPlatform.Contracts/AI/Models/LearningArtifactGrounding.cs`: quy tắc mới.
- `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/LearningItemGenerator.cs`: thêm `StatusCode`, `ErrorCode`, `ValidationCode` vào log cảnh báo.
- Test: `tests/StoryPlatform.UnitTests/LearningArtifactGroundingTests.cs` và file test hiện có của `LearningItemGenerator`.

## Test

- Chấp nhận: từ trong ngoặc thẳng, ngoặc cong, ngoặc đơn; tên nhân vật ngắn; dấu tiếng Việt dạng tổ hợp; câu chỉ gồm từ chức năng; câu hỏi về cả truyện.
- Loại: câu lạc đề có từ ngắn; câu lạc đề có chứa từ để hỏi xuất hiện trong truyện; từ chỉ trùng một phần của tiếng khác; câu lạc đề chỉ trùng chữ số.
- Câu mở không nêu chủ đề được chấp nhận; câu mở có chủ đề lạ bị loại.
- Câu dừng hỏi ý kiến bé được chấp nhận; câu hỏi chi tiết cùng nội dung vẫn bị loại.
- Đoán tranh có câu hỏi mở được chấp nhận; câu trích bịa vẫn bị loại.
- Lô câu hỏi có câu hỏi nghĩa của từ đặt trong ngoặc kép được chấp nhận qua `LearningArtifactGrounding.Quiz`.
- Log có mã lỗi, không có nội dung.

## Triển khai

AI API và Core dùng chung code này nên phải deploy cả hai. Nếu chỉ deploy Core, AI API vẫn loại nhầm như cũ.
