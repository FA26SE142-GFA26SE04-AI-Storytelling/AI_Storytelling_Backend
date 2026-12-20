using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.AuthApiTests;

namespace StoryPlatform.IntegrationTests.Api;

/// <summary>Giới hạn sinh lại học liệu đi qua HTTP, DI và EF thật.</summary>
public sealed class LearningRegenerationApiTests : IDisposable
{
    private readonly LearningFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Limit_is_counted_per_story_and_the_next_request_gets_a_readable_409()
    {
        var parent = await _factory.AddUserAsync(UserRole.User);
        var child = await ApiSeed.ChildAsync(_factory, parent.Id);
        var story = await ApiSeed.ParentStoryAsync(_factory, parent.Id, child.Id, StoryStatus.ContentReview);
        await _factory.WithDbAsync(async db =>
        {
            (await db.Stories.SingleAsync(x => x.Id == story.Id)).OutputMode = StoryOutputMode.Learning;
            (await db.PlanSettings.SingleAsync()).LearningRegenerationLimit = 1;
        });
        var client = _factory.ClientFor(parent);
        var path = $"/api/v1/stories/{story.Id}/review/vocabulary";
        async Task<(int Used, int Limit, int Remaining)> CounterAsync()
        {
            var counter = (await ReadJsonAsync(await client.GetAsync(path))).GetProperty("data").GetProperty("regeneration");
            return (counter.GetProperty("used").GetInt32(), counter.GetProperty("limit").GetInt32(), counter.GetProperty("remaining").GetInt32());
        }

        Assert.Equal((0, 1, 1), await CounterAsync());
        var first = await client.PostAsync(path + "/ai/regenerate", null);
        Assert.True(first.StatusCode == HttpStatusCode.Accepted, await first.Content.ReadAsStringAsync());
        Assert.Equal((1, 1, 0), await CounterAsync());
        var second = await client.PostAsync(path + "/ai/regenerate", null);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("hết 1 lần sinh lại từ vựng", (await ReadJsonAsync(second)).GetProperty("message").GetString());
        var row = await _factory.WithDbAsync(db => db.StoryLearningRegenerations.SingleAsync());
        Assert.Equal((story.Id, "vocabulary", (int?)null, LearningRegenerationStatus.Succeeded), (row.StoryId, row.Part, row.TargetAge, row.Status));
    }

    private sealed class LearningFactory : ApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll(d => d.ServiceType == typeof(IAIStoryGenerationClient));
                services.AddSingleton<IAIStoryGenerationClient, VocabularyAiClient>();
            });
        }
    }

    private sealed class VocabularyAiClient : IAIStoryGenerationClient
    {
        public Task<GenerateVocabularyResponse> GenerateVocabularyAsync(GenerateVocabularyRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GenerateVocabularyResponse
            {
                Items = [new("cà rốt", "Củ màu cam thỏ thích ăn"), new("chia", "Đưa một phần cho bạn"), new("vui", "Thấy trong lòng dễ chịu")]
            });

        public Task<GenerateOutlineResponse> GenerateOutlineAsync(GenerateOutlineRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<GenerateStoryResponse> GenerateStoryAsync(GenerateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<RefineStoryResponse> RefineStoryAsync(RefineStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EvaluateStoryResponse> EvaluateStoryAsync(EvaluateStoryRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
