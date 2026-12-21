using System.Text;
using System.Text.Json;
using StoryPlatform.AI.Application.ContentGeneration;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class ForeignScriptCheckTests
{
    [Theory]
    [InlineData("Hai bạn nhỏ rất hào hứng准备chạy đua cùng gió")]
    [InlineData("Bạn nhỏ говорит xin chào")]
    [InlineData("Bạn nhỏ 안녕 cả nhà")]
    [InlineData("Bạn nhỏ こんにちは cả nhà")]
    [InlineData("Bạn nhỏ สวัสดี cả nhà")]
    public void Foreign_letters_are_rejected_without_leaking_the_text(string text)
    {
        var error = Assert.Throws<JsonException>(() => ForeignScriptCheck.EnsureVietnamese("vi", "Thả diều", "Tiêu đề", text));
        Assert.Equal("AI_OUTPUT_FOREIGN_SCRIPT", error.Message);
    }

    [Theory]
    [InlineData("Đứa trẻ ước được bay: “Ồ, thích quá!” – café, Zoë, Anh-xtanh 🎈 123…")]
    [InlineData("Nghiêng ngả, khuỷu tay, ngoằn ngoèo, ỡm ờ, ỷ lại, ẵm bồng")]
    public void Vietnamese_text_passes_in_both_unicode_forms(string text)
    {
        ForeignScriptCheck.EnsureVietnamese("vi", "", text.Normalize(NormalizationForm.FormC), null);
        ForeignScriptCheck.EnsureVietnamese("vi-VN", "", text.Normalize(NormalizationForm.FormD));
    }

    [Fact]
    public void Letters_from_the_source_and_other_languages_pass()
    {
        ForeignScriptCheck.EnsureVietnamese("vi", "Nhân vật: 小明", "小明 đi học");
        ForeignScriptCheck.EnsureVietnamese("en", "", "准备");
        Assert.Throws<JsonException>(() => ForeignScriptCheck.EnsureVietnamese("vi", "小明", "小明准备 đi học"));
    }
}
