using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Domain.Entities;
using Xunit;
using Store = StoryPlatform.UnitTests.OutlineServiceTests.FakeUnitOfWork;

namespace StoryPlatform.UnitTests.Features.StoryReview;

/// <summary>Report 5 gap cases for LearningArtifactService: guards of the shared story/version resolver and empty AI results.</summary>
public sealed partial class LearningArtifactServiceBranchTests
{
    public enum ArtifactOp { Vocabulary, Quiz }

    private Task<int> Call(Store store, ArtifactOp op, int storyId = 1, int? versionId = null) => op == ArtifactOp.Vocabulary
        ? Service(store).GenerateVocabularyAsync(1, storyId, versionId)
        : Service(store).GenerateQuizAsync(1, storyId, versionId);

    [Theory]
    [InlineData(ArtifactOp.Vocabulary)]
    [InlineData(ArtifactOp.Quiz)]
    public async Task Gap_UnknownStory_ThrowsNotFound(ArtifactOp op)
    {
        var error = await Assert.ThrowsAsync<NotFoundException>(() => Call(Seed(), op, storyId: 999));

        Assert.Equal("Không tìm thấy truyện. Có thể dữ liệu đã bị xoá hoặc bạn không có quyền truy cập.", error.Message);
        _ai.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ArtifactOp.Vocabulary)]
    [InlineData(ArtifactOp.Quiz)]
    public async Task Gap_VersionOfAnotherStory_ThrowsBadRequest(ArtifactOp op)
    {
        var store = Seed();
        store.Seed(new StoryVersion { Id = 9, StoryId = 5, VersionNo = 1, IsCurrent = true, Content = "Khác" });

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Call(store, op, versionId: 9));

        Assert.Equal("Phiên bản này không thuộc truyện đang mở.", error.Message);
    }

    [Theory]
    [InlineData(ArtifactOp.Vocabulary)]
    [InlineData(ArtifactOp.Quiz)]
    public async Task Gap_NoCurrentVersion_ThrowsNotFound(ArtifactOp op)
    {
        var store = Seed();
        foreach (var version in store.Items<StoryVersion>()) version.IsCurrent = false;

        var error = await Assert.ThrowsAsync<NotFoundException>(() => Call(store, op));

        Assert.Equal("StoryVersion hiện tại không tồn tại.", error.Message);
    }

    [Theory]
    [InlineData(ArtifactOp.Vocabulary, "")]
    [InlineData(ArtifactOp.Quiz, "   ")]
    public async Task Gap_BlankVersionContent_ThrowsBadRequest(ArtifactOp op, string content)
    {
        var store = Seed();
        store.Items<StoryVersion>().Single(item => item.IsCurrent).Content = content;

        var error = await Assert.ThrowsAsync<BadRequestException>(() => Call(store, op));

        Assert.Equal("Phiên bản truyện chưa có nội dung để tạo học liệu.", error.Message);
        _ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Gap_GenerateArtifacts_AiReturnsNoVocabulary_ThrowsInvalidOperation()
    {
        ReturnVocabulary();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service(Seed()).GenerateArtifactsAsync(1, 1));

        Assert.Equal("Không thể trích xuất từ vựng phù hợp từ câu chuyện.", error.Message);
    }

    [Fact]
    public async Task Gap_GenerateArtifacts_AiReturnsNoQuiz_ThrowsInvalidOperation()
    {
        ReturnQuiz();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service(Seed()).GenerateArtifactsAsync(1, 1,
            new GenerateArtifactsRequestDto { IncludeVocabulary = false }));

        Assert.Equal("Không thể tạo câu hỏi trắc nghiệm từ câu chuyện.", error.Message);
    }
}
