using StoryPlatform.Contracts.AI.OutlineExpansion;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class OutlineExpansionValidationTests
{
    private static OutlineInput Valid() => new(null, null, [
        new("starting_point", "Mở đầu", [new("person", "Nhân vật", "Thỏ Bông")]),
        new("events", "Diễn biến", [new("event", "Sự kiện", "Mất quả bóng"), new("empty", "Trống", "  ")])
    ]);

    [Fact]
    public void Drops_empty_lines()
    {
        var result = OutlineExpansionValidation.Outline(Valid());
        Assert.Equal(2, result.Sections.Length);
        Assert.Single(result.Sections[1].Lines);
    }

    [Theory]
    [InlineData("bad_group")]
    [InlineData("Events")]
    public void Rejects_unknown_group(string group) => Assert.Equal("OUTLINE_INVALID",
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(
            new(null, null, [new(group, "x", [new("a", "l", "v")])]))).Message);

    [Fact]
    public void Rejects_duplicate_group_key_and_bad_limits()
    {
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(new(null, null, [
            new("events", "a", [new("k", "l", "v")]), new("events", "b", [new("other", "l", "v")])])));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(new(null, null, [
            new("events", "a", [new("k", "l", "v"), new("k", "l", "v")])])));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(new(null, null, [
            new("events", "a", [new("Bad-Key", "l", "v")])])));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Outline(new(null, null, [
            new("events", "a", [new("k", "l", new string('x', 501))])])));
    }

    private static OutlineExpansionAiResult Result(string text, params string[] covered) =>
        new("SectionDraft", text, covered, [], [], "p", "m", "outline-expansion-v1");
    private static OutlineSection Section => new("events", "Diễn biến", [
        new("event", "Sự kiện", "Mất bóng"), new("emo", "Cảm xúc", "Buồn")]);

    [Fact]
    public void Accepts_covering_text() => OutlineExpansionValidation.Result(
        Result("Thỏ mất bóng nên buồn.", "event", "emo"), Section, 1500);

    [Theory]
    [InlineData("")]
    [InlineData("Xin chào {{name}}")]
    [InlineData("Liên hệ a@b.com")]
    [InlineData("As an AI language model, I")]
    public void Rejects_bad_text(string text) => Assert.Equal("AI_OUTPUT_INVALID",
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(
            Result(text, "event", "emo"), Section, 1500)).Message);

    [Fact]
    public void Rejects_missing_foreign_keys_and_overlong_text()
    {
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result("ok", "event"), Section, 1500));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result("ok", "event", "emo", "extra"), Section, 1500));
        Assert.Throws<ArgumentException>(() => OutlineExpansionValidation.Result(Result(new string('x', 11), "event", "emo"), Section, 10));
    }
}
