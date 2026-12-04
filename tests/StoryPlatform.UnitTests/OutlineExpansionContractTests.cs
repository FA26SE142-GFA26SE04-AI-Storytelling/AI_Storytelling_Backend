using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Application.Features.CreatorAssistance.DTOs;
using System.Text.Json;
using Xunit;

namespace StoryPlatform.UnitTests;

public sealed class OutlineExpansionContractTests
{
    [Fact]
    public void Entity_maps_to_expected_table_and_unique_index()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=metadata-only;Database=x;Username=x;Password=x").Options);
        var entity = db.Model.FindEntityType(typeof(ParentOutlineExpansion))!;
        Assert.Equal("parent_outline_expansions", entity.GetTableName());
        Assert.Contains(entity.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(property => property.Name).SequenceEqual(["StoryId", "OwnerUserId", "CreateOperationId"]));
        Assert.Equal("jsonb", entity.FindProperty(nameof(ParentOutlineExpansion.OutlineJson))!.GetColumnType());
    }

    [Fact]
    public void Controller_exposes_five_routes_with_ai_limit()
    {
        var type = typeof(ParentOutlineExpansionController);
        Assert.Equal("api/v1/parent/stories/{storyId:int}/outline-expansions",
            type.GetCustomAttributes<RouteAttribute>(false).Single().Template);
        var methods = type.GetMethods().Where(method => method.GetCustomAttributes<HttpMethodAttribute>().Any()).ToArray();
        Assert.Equal(5, methods.Length);
        Assert.All(methods.Where(method => method.Name != "Get"), method =>
            Assert.NotNull(method.GetCustomAttribute<EnableRateLimitingAttribute>()));
    }

    [Fact]
    public void Provenance_kind_remains_optional_for_existing_references()
    {
        var old = JsonSerializer.Deserialize<AssistanceProvenanceReference>(
            """{"taskId":1,"stepId":2,"usage":"TrialUsed","snapshotHash":"h","resultHash":null,"provider":null,"model":null,"promptVersion":null}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(old);
        Assert.Null(old.Kind);
        var outline = old with { Usage = "SectionDraftUsed", StepId = 0, Kind = "OutlineExpansion" };
        Assert.Contains("OutlineExpansion", JsonSerializer.Serialize(outline));
    }
}
