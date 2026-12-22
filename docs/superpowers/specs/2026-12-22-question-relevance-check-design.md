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
3. Không còn tiếng nào: trả `true`, vì không đủ căn cứ để nói là lạc đề (giữ cách xử lý cũ với câu quá ngắn).
4. Còn lại: trả `true` khi ít nhất một tiếng trùng **nguyên tiếng** với truyện. Không so chuỗi con.

Đây là bộ lọc thô. Tiếng đồng âm vẫn có thể lọt; câu trích nguyên văn và người duyệt là các lớp chặn tiếp theo.

Quy tắc áp dụng cho mọi nơi đang gọi hàm: AI API và Core khi kiểm câu hỏi, và các luật tương tác khi nghe (câu hỏi, câu đúng/sai, tên cảnh, tình huống lập kế hoạch).

## File

- `src/Shared/StoryPlatform.Contracts/AI/Models/LearningArtifactGrounding.cs`: quy tắc mới.
- `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/LearningItemGenerator.cs`: thêm `StatusCode`, `ErrorCode`, `ValidationCode` vào log cảnh báo.
- Test: `tests/StoryPlatform.UnitTests/LearningArtifactGroundingTests.cs` và file test hiện có của `LearningItemGenerator`.

## Test

- Chấp nhận: từ trong ngoặc thẳng, ngoặc cong, ngoặc đơn; tên nhân vật ngắn; dấu tiếng Việt dạng tổ hợp; câu chỉ gồm từ chức năng; câu hỏi về cả truyện.
- Loại: câu lạc đề có từ ngắn; câu lạc đề có chứa từ để hỏi xuất hiện trong truyện; từ chỉ trùng một phần của tiếng khác; câu lạc đề chỉ trùng chữ số.
- Lô câu hỏi có câu hỏi nghĩa của từ đặt trong ngoặc kép được chấp nhận qua `LearningArtifactGrounding.Quiz`.
- Log có mã lỗi, không có nội dung.

## Triển khai

AI API và Core dùng chung code này nên phải deploy cả hai. Nếu chỉ deploy Core, AI API vẫn loại nhầm như cũ.
