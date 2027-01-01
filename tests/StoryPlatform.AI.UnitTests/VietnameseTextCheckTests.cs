using System.Text;
using System.Text.Json;
using StoryPlatform.AI.Application.ContentGeneration;
using Xunit;

namespace StoryPlatform.AI.UnitTests;

public sealed class VietnameseTextCheckTests
{
    // Chữ hỏng lấy từ các truyện thật đã lưu.
    [Theory]
    [InlineData("hộp búñt màu")]
    [InlineData("Dướì nắng sớm")]
    [InlineData("vốn yáu thích")]
    [InlineData("cất lêán tiếng")]
    [InlineData("vương quốc thần tián")]
    [InlineData("khu vưốn nhỏ")]
    [InlineData("hai ngườui bạn")]
    [InlineData("mọi vệc")]
    [InlineData("sự kiê nhẫn")]
    [InlineData("phñt chốc")]
    [InlineData("ủp mở")]
    [InlineData("mọı ngườı")]
    [InlineData("\u0110\u00ea\u0302m r\u1eb1m")] // "Đêm" có hai dấu mũ chồng nhau
    [InlineData("v\u1edb\u0301i m\u00ecnh")] // "với" có hai dấu sắc
    [InlineData("sự kiêê nhẫn")] // bỏ chữ kéo dài đi vẫn hỏng
    [InlineData("khu vưốnn")]
    public void Broken_words_are_rejected_without_leaking_the_text(string text)
    {
        var error = Assert.Throws<JsonException>(() => VietnameseTextCheck.Ensure("vi", "", JsonSerializer.Serialize(new { a = new[] { new { text } } })));
        Assert.Equal(VietnameseTextCheck.ErrorCode, error.Message);
        Assert.NotNull(VietnameseTextCheck.FirstBrokenWord(text));
    }

    [Theory]
    [InlineData("Nghiêng ngả, khuỷu tay, ngoằn ngoèo, ỡm ờ, ỷ lại, ẵm bồng, huỳnh huỵch, nguệch ngoạc, khuấy, quýt, quỳnh, quệt")]
    [InlineData("Giếng nước, gì thế, giữa, gìn giữ, giục, già, quốc gia, quyển, quở, quãng, quặng, yếu, yểng, ý, uyển chuyển, khuya, thuở")]
    [InlineData("hoà, hòa, thuý, thúy, xoè, xòe, loẹt xoẹt, toòng teng, xoong, quần soóc, boóng")]
    [InlineData("chữ ă, chữ Â, Đắk Lắk, Krông Pắc, café, Zoë, Anh-xtanh, Vùuuu, Ồồồ, hào hứng准备chạy, á á á, 123 🎈 “thế à?”")]
    [InlineData("Áa, Úii, Ồồ, Hừmm, Suỵtt, Vèoo, Mèoo, Ôii, Đii, Áaa, ngoém, ngoạm")]
    [InlineData("Lên, yêu, bút, dưới, khỏi, với, tiên, chuyến, thuyền, rượu, hươu, khướu, tuệ, huơ, ngoẹo, chệch choạc")]
    public void Correct_words_pass_in_both_unicode_forms(string text)
    {
        foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD })
            Assert.Null(VietnameseTextCheck.FirstBrokenWord(text.Normalize(form)));
    }

    [Fact]
    public void Words_the_author_typed_and_other_languages_pass()
    {
        var json = JsonSerializer.Serialize(new { title = "Bạn Bêô đi học" });
        Assert.Throws<JsonException>(() => VietnameseTextCheck.Ensure("vi", "", json));
        VietnameseTextCheck.Ensure("vi-VN", "Nhân vật: BÊÔ", json);
        VietnameseTextCheck.Ensure("en", "", json);
        VietnameseTextCheck.Ensure(null, "", json);
    }
}
