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
}
