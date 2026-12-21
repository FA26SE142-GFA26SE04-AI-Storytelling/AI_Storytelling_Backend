using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Common;

public class UserFacingMessagesTests
{
    [Fact]
    public void Translate_KnownCode_ReturnsVietnamese() =>
        Assert.Equal("Bạn cần lưu truyện trước khi thực hiện thao tác này.", UserFacingMessages.Translate("SAVED_VERSION_REQUIRED"));

    [Theory]
    [InlineData("FINDINGS_REQUIRED", "Cần chỉ ra ít nhất một vị trí cần sửa.")]
    [InlineData("FINDING_QUOTE_NOT_FOUND", "Không tìm thấy đoạn trích trong nội dung cảnh đã chọn.")]
    [InlineData("FINDING_VERDICTS_INCOMPLETE", "Cần kết luận Đạt hoặc Chưa đạt cho tất cả mục lỗi của lần trước.")]
    [InlineData("FINDING_RESPONSE_TEXT_REQUIRED", "Cần nhập lời giải trình.")]
    [InlineData("AI_FIX_PART_NOT_SUPPORTED", "Loại phần này chưa hỗ trợ AI gợi ý sửa. Bạn hãy sửa tay nhé.")]
    [InlineData("AI_FIX_ATTEMPTS_EXHAUSTED", "Đã dùng hết lượt gợi ý của AI cho mục này. Bạn hãy sửa tay nhé.")]
    [InlineData("AI_FIX_QUOTE_NOT_FOUND", "Không xác định được đoạn bị đánh dấu trong nội dung hiện tại. Bạn hãy sửa tay nhé.")]
    [InlineData("AI_FIX_UNAVAILABLE", "AI chưa phản hồi được lúc này. Bạn thử lại sau hoặc sửa tay nhé.")]
    [InlineData("AI_FIX_MEDIA_NOT_READY", "Hãy chuẩn bị và duyệt media cho bản sửa trước khi tạo lại ảnh.")]
    [InlineData("AI_FIX_REVISION_REQUIRED", "Hãy tạo bản chỉnh sửa mới (chưa gửi duyệt) trước khi nhờ AI gợi ý.")]
    [InlineData("AI_FIX_TARGET_CHANGED", "Phần này đã bị chỉnh sửa, hãy sửa tay")]
    [InlineData("AI_FIX_SAFETY_REJECTED", "AI chưa tạo được gợi ý phù hợp, hãy sửa tay")]
    [InlineData("FINDING_SAFETY_REASON_REQUIRED", "Mục lỗi mức An toàn cần chọn ít nhất một lý do.")]
    [InlineData("FINDING_SAFETY_REASON_INVALID", "Lý do an toàn không hợp lệ cho mục lỗi này.")]
    [InlineData("FINDING_NOT_EDITABLE", "Không thể sửa phản hồi cho mục lỗi này nữa.")]
    [InlineData("FINDINGS_UNANSWERED", "Cần phản hồi tất cả mục lỗi trước khi gửi duyệt lại.")]
    public void Translate_ModerationFindingCodes_ReturnSpecificVietnamese(string code, string expected) =>
        Assert.Equal(expected, UserFacingMessages.Translate(code));

    [Fact]
    public void BadRequestException_WithErrorCode_CarriesCode()
    {
        Assert.Equal("FINDING_VERDICTS_INCOMPLETE", new BadRequestException("FINDING_VERDICTS_INCOMPLETE", "FINDING_VERDICTS_INCOMPLETE").ErrorCode);
        Assert.Null(new BadRequestException("Tối đa 5 phần.").ErrorCode);
    }

    [Fact]
    public void Translate_VietnameseMessage_IsKept() =>
        Assert.Equal("Tên đăng nhập hoặc mật khẩu không chính xác.", UserFacingMessages.Translate("Tên đăng nhập hoặc mật khẩu không chính xác."));

    [Fact]
    public void Translate_CodeWithVietnameseDetail_ReturnsDetail() =>
        Assert.Equal("Ý tưởng có chủ đề chưa phù hợp.", UserFacingMessages.Translate("INPUT_TOPIC_BLOCKED: Ý tưởng có chủ đề chưa phù hợp."));

    [Theory]
    [InlineData("CHILD_AGE_REQUIRED", "Bé chưa có tuổi cụ thể. Vào Hồ sơ bé để chọn tuổi trước khi tạo truyện tương tác.")]
    [InlineData("STORY_STATUS_INVALID:Draft", "Trạng thái hiện tại của truyện không cho phép thao tác này.")]
    [InlineData("SOMETHING_UNKNOWN_CHANGED", "Dữ liệu vừa được cập nhật ở nơi khác. Bạn tải lại trang rồi thử lại nhé.")]
    [InlineData("WIDGET_NOT_FOUND", "Không tìm thấy dữ liệu yêu cầu. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập.")]
    [InlineData("Some English sentence here.", UserFacingMessages.Generic)]
    public void Translate_CodesAndEnglish_NeverLeakRawText(string input, string expected) =>
        Assert.Equal(expected, UserFacingMessages.Translate(input));

    [Theory]
    [InlineData("The Title field is required.", "Title: không được để trống.")]
    [InlineData("The field Topic must be a string with a maximum length of 200.", "Topic: tối đa 200 ký tự.")]
    [InlineData("The field Lesson must be a string with a minimum length of 2 and a maximum length of 500.", "Lesson: từ 2 đến 500 ký tự.")]
    [InlineData("The field Tags must be a string or array type with a maximum length of '10'.", "Tags: tối đa 10 ký tự hoặc mục.")]
    [InlineData("The field Tags must be a string or array type with a minimum length of '1'.", "Tags: tối thiểu 1 ký tự hoặc mục.")]
    [InlineData("The field ReadingLevel must be between 1 and 5.", "ReadingLevel: phải từ 1 đến 5.")]
    [InlineData("The field ChildProfileId must be between 1 and 2147483647.", "ChildProfileId: phải từ 1 trở lên.")]
    [InlineData("The field AgeBand must match the regular expression '^(6-8|9-10)$'.", "AgeBand: không đúng định dạng.")]
    [InlineData("The Email field is not a valid e-mail address.", "Email: email không hợp lệ.")]
    [InlineData("The JSON value could not be converted to System.Int32. Path: $.childProfileId | LineNumber: 0 | BytePositionInLine: 20.", "childProfileId: sai kiểu dữ liệu.")]
    public void TranslateValidation_DefaultEnglishMessage_NamesTheField(string input, string expected) =>
        Assert.Equal(expected, UserFacingMessages.TranslateValidation(input));

    [Fact]
    public void TranslateValidation_VietnameseMessage_IsKept() =>
        Assert.Equal("Ý tưởng câu chuyện từ 2 đến 200 ký tự.", UserFacingMessages.TranslateValidation("Ý tưởng câu chuyện từ 2 đến 200 ký tự."));

    [Fact]
    public void TranslateValidation_MissingRequestBody_IsFormatMessage() =>
        Assert.Equal("Dữ liệu gửi lên không đúng định dạng. Bạn tải lại trang rồi thử lại nhé.",
            UserFacingMessages.TranslateValidation("The request field is required."));

    [Fact]
    public void NotFound_EnglishEntityName_IsVietnamese() =>
        Assert.Equal("Không tìm thấy truyện. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập.",
            new NotFoundException("Story").Message);

    public static TheoryData<string, string> ListeningTypeNames => new()
    {
        { "CHECKPOINT", "Điểm dừng hỏi bé" }, { "ROLE_PLAY", "Nhập vai" }, { "FILL_BLANK", "Điền từ còn thiếu" },
        { "EVENT_ORDERING", "Sắp xếp thẻ tranh" }, { "PICTURE_PREDICTION", "Đoán tiếp bằng tranh" }, { "READ_ALOUD", "Đọc to" },
        { "CHARACTER_LETTER", "Chữ cái trong tên nhân vật" }, { "WHO_SAID_IT", "Ai đã nói câu này" },
        { "PICTURE_SEARCH", "Tìm chi tiết trong tranh" }, { "TRUE_FALSE", "Phân biệt đúng sai" }, { "FOLLOW_ACTION", "Làm theo lời kể" },
        { "SENTENCE_BUILDER", "Ghép từ thành câu" }, { "ALTERNATE_READING", "Đọc luân phiên" }, { "INFERENCE_QUESTION", "Suy luận từ chi tiết" },
        { "CAUSE_EFFECT", "Nối nguyên nhân và kết quả" }, { "SCENE_TITLE", "Đặt tên cho cảnh" }, { "THOUGHT_BUBBLE", "Bong bóng suy nghĩ" },
        { "CHARACTER_TRIAL", "Phiên tòa nhân vật" }, { "FIND_WRONG_DETAIL", "Tìm chi tiết vô lý" }, { "RELATIONSHIP_MAP", "Sơ đồ quan hệ nhân vật" },
        { "STORY_EDITOR", "Biên tập viên nhí" }, { "WHAT_IF", "Nếu… thì…" }, { "LOGIC_PUZZLE", "Câu đố logic" },
        { "COMPARE_TABLE", "Bảng so sánh giống và khác" }, { "PROBLEM_PLAN", "Lập kế hoạch giải quyết vấn đề" },
        { "CONSEQUENCE_CHAIN", "Khám phá chuỗi hệ quả" }, { "PARALLEL_TRACKS", "Ghép các tuyến truyện" }
    };

    [Theory]
    [MemberData(nameof(ListeningTypeNames))]
    public void Translate_NamesTheListeningType_ForEveryValidationFailure(string code, string name) =>
        Assert.StartsWith($"AI chưa tạo được tương tác “{name}” đạt yêu cầu. Bạn hãy thử tạo lại; nếu vẫn lỗi, hãy ",
            UserFacingMessages.Translate($"{code}_VALIDATION_FAILED"));

    [Fact]
    public void Translate_CoversEveryListeningType() =>
        Assert.All(Enum.GetValues<ListeningInteractionType>(), type =>
            Assert.NotEqual(UserFacingMessages.Generic, UserFacingMessages.Translate(
                StoryPlatform.Application.Features.ListeningInteractions.Services.ListeningInteractionGenerator.Failure(type, new("LENGTH_LIMIT")).Message)));

    [Fact]
    public void Translate_CauseEffectFailure_SuggestsStatingTheCause() =>
        Assert.Equal("AI chưa tạo được tương tác “Nối nguyên nhân và kết quả” đạt yêu cầu. Bạn hãy thử tạo lại; nếu vẫn lỗi, hãy sửa truyện để có vài câu nêu rõ nguyên nhân, ví dụ “Vì hơi nhút nhát, Thỏ đi phía sau.”",
            UserFacingMessages.Translate("CAUSE_EFFECT_VALIDATION_FAILED"));

    [Theory]
    [InlineData("QUIZ_VALIDATION_FAILED")]
    [InlineData("VOCABULARY_VALIDATION_FAILED")]
    public void Translate_QuizAndVocabularyFailures_AreUnchanged(string code) =>
        Assert.Equal(UserFacingMessages.Generic, UserFacingMessages.Translate(code));
}
