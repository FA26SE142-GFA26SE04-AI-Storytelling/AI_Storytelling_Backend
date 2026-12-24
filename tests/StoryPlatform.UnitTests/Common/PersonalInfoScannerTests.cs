using System.Text;
using StoryPlatform.Application.Common;
using Xunit;

namespace StoryPlatform.UnitTests.Common;

public sealed class PersonalInfoScannerTests
{
    [Theory]
    [InlineData("Viết cho a@b.vn nhé", true)]
    [InlineData("Gọi 0912 345 678", true)]
    [InlineData("Gọi +84912345678", true)]
    [InlineData("Năm 2026 có 365 ngày", false)]
    [InlineData(null, false)]
    public void Detects_contact_info(string? text, bool expected) =>
        Assert.Equal(expected, PersonalInfoScanner.ContainsContactInfo("Chú ếch", text));

    [Theory]
    [InlineData("Bống", "Hôm nay bống đi học", 1)]
    [InlineData("Bống", "Bống, lại đây!", 1)]
    [InlineData("Bống", "Bốngs", 0)]
    [InlineData("An", "Ánh trăng và Lan", 0)]
    [InlineData("An", "An chào An.", 2)]
    [InlineData("Bé Mây", "Chào bé  mây", 1)]
    [InlineData(" ", "Không có tên nào", 0)]
    public void Matches_whole_names_ignoring_case(string name, string text, int expected) =>
        Assert.Equal(expected, Find(text, name).Count);

    [Fact]
    public void Returns_position_in_original_text()
    {
        const string text = "Ở làng có bạn Bống nhỏ";
        var match = Assert.Single(Find(text, "bống"));
        Assert.Equal(("content", "Bống"), (match.Field, match.Text));
        Assert.Equal("Bống", text.Substring(match.Start, match.Length));
    }

    [Fact]
    public void Matches_decomposed_accents()
    {
        var text = "Bạn Bống ơi".Normalize(NormalizationForm.FormD);
        var match = Assert.Single(Find(text, "Bống"));
        Assert.Equal("Bống", text.Substring(match.Start, match.Length).Normalize(NormalizationForm.FormC));
    }

    [Fact]
    public void Longer_name_wins_when_names_overlap() =>
        Assert.Equal("Bảo An", Assert.Single(Find("Bạn Bảo An cười", "An", "Bảo An")).Text);

    private static IReadOnlyList<PersonalInfoMatch> Find(string text, params string[] names) =>
        PersonalInfoScanner.FindNames(names, new Dictionary<string, string?> { ["title"] = null, ["content"] = text });
}
