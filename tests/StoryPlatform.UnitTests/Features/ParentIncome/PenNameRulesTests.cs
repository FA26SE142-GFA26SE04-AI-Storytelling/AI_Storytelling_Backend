using System.Text;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ParentIncome;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ParentIncome;

public class PenNameRulesTests
{
    private static readonly string[] ChildNicknames = ["khoai", "Bảo An"];

    [Theory]
    [InlineData("Mẹ Sóc")]
    [InlineData("Ba Khoaii 88")]
    [InlineData("Nhà O'Lala")]
    [InlineData("Cô Ba - Kể chuyện")]
    public void AllowsOrdinaryNames(string penName) =>
        PenNameRules.EnsureAllowed(PenNameRules.Normalize(penName), ChildNicknames);

    [Fact]
    public void Normalize_CollapsesSpaces_AndComposesUnicode() =>
        Assert.Equal("Mẹ Sóc", PenNameRules.Normalize("  Mẹ \t Sóc ".Normalize(NormalizationForm.FormD)));

    [Theory]
    [InlineData("Mẹ Sóc 0901234567")]
    [InlineData("Mẹ bé Khoai")]
    [InlineData("Đội TaleTale")]
    [InlineData("ADMIN Sóc")]
    [InlineData("Ban kiểm duyệt")]
    [InlineData("Quản trị viên")]
    [InlineData("QUẢN TRỊ")]
    [InlineData("phụ huynh")]
    public void BlocksPrivateOrMisleadingNames_WithoutRepeatingThem(string penName)
    {
        var error = Assert.Throws<BadRequestException>(() => PenNameRules.EnsureAllowed(PenNameRules.Normalize(penName), ChildNicknames));

        Assert.Equal(PenNameRules.NotAllowedCode, error.ErrorCode);
        Assert.Equal("Bút danh này không dùng được. Hãy chọn tên khác, không có thông tin liên hệ, tên của bé hoặc tên dễ nhầm với TaleTale.",
            error.Message);
        Assert.DoesNotContain("khoai", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BlocksEmail_WithTheSameCode() =>
        Assert.Equal(PenNameRules.NotAllowedCode,
            Assert.Throws<BadRequestException>(() => PenNameRules.EnsureAllowed("me@soc.vn", [])).ErrorCode);

    [Theory]
    [InlineData("Bé An", "Mẹ của An")]
    [InlineData("bé  Bi", "Ba Bi")]
    [InlineData("Cu Tí", "Mẹ Tí")]
    public void BlocksChildName_WithoutThePetPrefix(string nickname, string penName)
    {
        var error = Assert.Throws<BadRequestException>(() => PenNameRules.EnsureAllowed(penName, [nickname]));
        Assert.DoesNotContain(penName, error.Message);
    }

    [Theory]
    [InlineData("Bé An", "Mẹ Bình")]
    [InlineData("Bé", "Mẹ Sóc")]
    [InlineData("Béo", "Mẹ O")]
    public void PetPrefix_DoesNotBlockOtherNames(string nickname, string penName) => PenNameRules.EnsureAllowed(penName, [nickname]);

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Mẹ <b>")]
    [InlineData("Mẹ Sóc 🐿")]
    [InlineData("---")]
    [InlineData("12345678901234567890123456789012345678901")]
    public void RejectsWrongLengthOrCharacters(string penName) =>
        Assert.Equal("Bút danh từ 2 đến 40 ký tự, chỉ gồm chữ, số, khoảng trắng, dấu chấm, gạch nối và nháy đơn.",
            Assert.Throws<BadRequestException>(() => PenNameRules.EnsureAllowed(PenNameRules.Normalize(penName), [])).Message);
}
