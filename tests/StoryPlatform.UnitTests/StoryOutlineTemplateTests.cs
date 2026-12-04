using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ParentAuthoring;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class StoryOutlineTemplateTests
{
    private readonly StoryOutlineTemplateService service = new();

    [Fact]
    public void Catalog_contains_three_templates_per_purpose_with_complete_examples()
    {
        var all = service.Get().Items;
        Assert.Equal(12, all.Length);
        foreach (var purpose in new[] { "free", "family_memory", "understanding", "message" })
            Assert.Equal(3, service.Get(purpose: purpose).Items.Length);
        foreach (var template in all)
        {
            Assert.InRange(template.Fields.Length, 5, 8);
            Assert.All(template.Fields, f =>
            {
                Assert.Equal(500, f.MaxLength);
                Assert.InRange(f.Suggestions.Length, 3, 5);
                Assert.True(template.ExampleValues.ContainsKey(f.Key));
            });
            Assert.Equal(4, template.Fields.Count(f => f.IsRequired));
            var result = service.Render(template.Id, 8,
                new RenderStoryOutlineRequest(template.ExampleValues.ToDictionary(kv => kv.Key, kv => kv.Value)));
            Assert.Contains("Mở đầu", result.Text);
            Assert.Contains("Diễn biến", result.Text);
            Assert.Contains("Kết thúc", result.Text);
            Assert.DoesNotContain("{{", result.Text);
        }
    }

    [Fact]
    public void Older_age_adds_deeper_prompts_without_making_them_required()
    {
        foreach (var template in service.Get(age: 10).Items)
        {
            Assert.InRange(template.Fields.Length, 8, 12);
            Assert.Contains(template.Fields, f => f.Key is "reason" or "choice" or "change");
            var required = template.Fields.Where(f => f.IsRequired)
                .ToDictionary(f => f.Key, f => f.Example);
            var rendered = service.Render(template.Id, 10, new RenderStoryOutlineRequest(required));
            Assert.Contains(required["event"], rendered.Text);
            Assert.Contains(required["ending"], rendered.Text);
        }
    }

    [Fact]
    public void Render_requires_core_fields_and_skips_optional_sentences()
    {
        var fields = service.GetById("adventure").Fields;
        var values = fields.Where(f => f.IsRequired).ToDictionary(f => f.Key, f => f.Example);
        var result = service.Render("adventure", 8, new RenderStoryOutlineRequest(values));
        Assert.Contains("Mở đầu", result.Text);
        Assert.Contains("Diễn biến", result.Text);
        Assert.Contains("Kết thúc", result.Text);
        Assert.DoesNotContain("Cảm xúc", result.Text);

        values.Remove("person");
        Assert.Equal("OUTLINE_VALUES_INVALID", Assert.Throws<BadRequestException>(() =>
            service.Render("adventure", 8, new RenderStoryOutlineRequest(values))).Message);
        values["person"] = new string('a', 501);
        Assert.Equal("OUTLINE_VALUES_INVALID", Assert.Throws<BadRequestException>(() =>
            service.Render("adventure", 8, new RenderStoryOutlineRequest(values))).Message);
    }

    [Fact]
    public void Render_keeps_user_text_literal_and_rejects_unknown_fields()
    {
        var values = service.GetById("adventure").Fields.Where(f => f.IsRequired)
            .ToDictionary(f => f.Key, f => f.Example);
        values["person"] = "$1 {{unknown}} <b>Bông</b>";
        Assert.Contains(values["person"], service.Render("adventure", 8, new RenderStoryOutlineRequest(values)).Text);
        values["extra"] = "x";
        Assert.Equal("OUTLINE_VALUES_INVALID", Assert.Throws<BadRequestException>(() =>
            service.Render("adventure", 8, new RenderStoryOutlineRequest(values))).Message);
    }
}
