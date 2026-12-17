using System.Text.Json;
using System.Linq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Interfaces;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.StoryReview.Services;

public sealed class ProposalService : IProposalService
{
    private readonly IProposalCache _cache;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IGenericRepository<StoryVersion> _versionRepo;
    private readonly IGenericRepository<StoryVocabulary> _vocabRepo;
    private readonly IGenericRepository<QuizItem> _quizRepo;
    private readonly IStoryReviewService? _reviewService;

    public ProposalService(
        IProposalCache cache,
        IUnitOfWork unitOfWork, IStoryReviewService? reviewService = null)
    {
        _cache = cache;
        _unitOfWork = unitOfWork;
        _reviewService = reviewService;
        _versionRepo = unitOfWork.Repository<StoryVersion>();
        _vocabRepo = unitOfWork.Repository<StoryVocabulary>();
        _quizRepo = unitOfWork.Repository<QuizItem>();
    }

    public async Task<AIProposalDto?> GetProposalAsync(int userId, int storyId, string proposalId, CancellationToken cancellationToken = default)
    {
        var proposal = await _cache.GetAsync(proposalId);
        EnsureProposalAccess(proposal, userId, storyId);
        return proposal;
    }

    public async Task<ApplyDiscardResponseDto> ApplyProposalAsync(int userId, int storyId, string proposalId, CancellationToken cancellationToken = default)
    {
        var targetStory = await _unitOfWork.Repository<Story>().GetByIdAsync(storyId, cancellationToken);
        if (targetStory?.Scope == StoryScope.Creator)
        {
            await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, targetStory, userId, cancellationToken);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(targetStory);
            if (targetStory.Status != StoryStatus.ContentReview) throw new ConflictException("INVALID_STORY_STATUS");
        }
        else if (!await ChildOwnership.IsOwnerAsync(_unitOfWork, targetStory?.ChildProfileId, userId, cancellationToken))
            throw new ForbiddenException("Bạn không có quyền sửa truyện này.");
        var proposal = await _cache.GetAsync(proposalId);
        EnsureProposalAccess(proposal, userId, storyId);
        if (targetStory?.Scope == StoryScope.Creator && !await _versionRepo.ExistsAsync(
            x => x.Id == proposal!.StoryVersionId && x.StoryId == storyId && x.IsCurrent, cancellationToken))
            throw new ConflictException("STALE_PROPOSAL_VERSION");

        if (proposal!.Status != "pending")
        {
            throw new BadRequestException("Đề xuất này đã được xử lý rồi. Bạn tải lại trang để xem kết quả mới nhất.");
        }

        // Cached proposals created before camelCase serialization still need to apply.
        if (proposal.SuggestedContent is JsonElement suggested)
            proposal = proposal with { SuggestedContent = NormalizePropertyNames(suggested) };

        switch (proposal.ArtifactType)
        {
            case "story" when proposal.OperationType == "partial_edit":
                if (targetStory?.Scope == StoryScope.Creator)
                    await ApplyStoryProposalAsync(userId, proposal, cancellationToken);
                else
                    await CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, proposal.StoryVersionId, async () =>
                    {
                        await EnsureEditableAsync(proposal, cancellationToken);
                        await ApplyStoryProposalAsync(userId, proposal, cancellationToken);
                        return true;
                    }, cancellationToken);
                break;
            case "vocabulary":
                await CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, proposal.StoryVersionId, async () =>
                {
                    await EnsureEditableAsync(proposal, cancellationToken);
                    await ApplyVocabularyProposalAsync(proposal, cancellationToken);
                    return true;
                }, cancellationToken);
                break;
            case "quiz":
                await CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, proposal.StoryVersionId, async () =>
                {
                    await EnsureEditableAsync(proposal, cancellationToken);
                    await ApplyQuizProposalAsync(proposal, cancellationToken);
                    return true;
                }, cancellationToken);
                break;
            case var listening when listening.StartsWith("listening:", StringComparison.Ordinal):
                if (_reviewService is null) throw new ConflictException("CREATOR_REVIEW_SERVICE_REQUIRED");
                await _reviewService.ApplyListeningProposalAsync(userId, proposal, cancellationToken);
                break;
            default:
                throw new BadRequestException("Loại đề xuất này chưa được hỗ trợ.");
        }

        await _cache.UpdateStatusAsync(proposalId, "applied");

        return new ApplyDiscardResponseDto
        {
            Success = true,
            Message = "Đã áp dụng đề xuất."
        };
    }

    public async Task<ApplyDiscardResponseDto> DiscardProposalAsync(int userId, int storyId, string proposalId, CancellationToken cancellationToken = default)
    {
        var proposal = await _cache.GetAsync(proposalId);
        EnsureProposalAccess(proposal, userId, storyId);
        if (proposal!.Status != "pending")
        {
            throw new BadRequestException("Đề xuất này đã được xử lý rồi. Bạn tải lại trang để xem kết quả mới nhất.");
        }

        await _cache.UpdateStatusAsync(proposalId, "discarded");

        return new ApplyDiscardResponseDto
        {
            Success = true,
            Message = "Đã bỏ đề xuất."
        };
    }

    /// <summary>Gọi khi đã giữ khoá truyện: chỉ sửa bản hiện hành của truyện đang chờ duyệt nội dung.</summary>
    private async Task EnsureEditableAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        if (!await _unitOfWork.Repository<Story>().ExistsAsync(
                x => x.Id == proposal.StoryId && x.Status == StoryStatus.ContentReview, cancellationToken))
            throw new ConflictException("INVALID_STORY_STATUS");
        if (!await _versionRepo.ExistsAsync(
                x => x.Id == proposal.StoryVersionId && x.StoryId == proposal.StoryId && x.IsCurrent, cancellationToken))
            throw new ConflictException("STALE_PROPOSAL_VERSION");
    }

    private async Task ApplyStoryProposalAsync(int userId, AIProposalDto proposal, CancellationToken cancellationToken)
    {
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == proposal.StoryVersionId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        if (proposal.SuggestedContent is JsonElement element && element.TryGetProperty("content", out var contentProp))
        {
            var replacement = contentProp.GetString() ?? string.Empty;
            string nextContent;
            if (proposal.OriginalContent is JsonElement original &&
                original.TryGetProperty("start", out var startProperty) &&
                original.TryGetProperty("endExclusive", out var endProperty))
            {
                var currentContent = version.Content ?? string.Empty;
                var start = startProperty.GetInt32();
                var endExclusive = endProperty.GetInt32();
                if (start < 0 || endExclusive <= start || endExclusive > currentContent.Length)
                {
                    throw new BadRequestException("Truyện vừa thay đổi nên đoạn được chọn trong đề xuất không còn khớp. Bạn hãy tạo đề xuất mới.");
                }
                nextContent = string.Concat(currentContent.AsSpan(0, start), replacement, currentContent.AsSpan(endExclusive));
            }
            else
            {
                nextContent = replacement;
            }
            var story = await _unitOfWork.Repository<Story>().GetByIdAsync(proposal.StoryId, cancellationToken);
            if (story?.Scope == StoryScope.Creator)
            {
                if (_reviewService is null) throw new ConflictException("CREATOR_REVIEW_SERVICE_REQUIRED");
                await _reviewService.UpdateStoryAsync(userId, story.Id, new UpdateStoryRequestDto
                { VersionId = version.Id, Title = version.Title, Content = nextContent, Lesson = version.Lesson ?? string.Empty }, cancellationToken);
                return;
            }
            // Học liệu giữ lại, câu trích dời theo chỗ sửa; mục dính tới đoạn vừa sửa sẽ bị đánh dấu cần xem lại.
            await new ContentShift(version.Content ?? string.Empty, nextContent).RebindInPlaceAsync(_unitOfWork, version.Id, cancellationToken);
            version.Content = nextContent;
            version.EditorUserId = userId;
            version.EditType = VersionEditType.AiRefined;
            var readability = ReadabilityCalculator.Calculate(nextContent, story?.Language ?? "vi");
            version.ReadabilityFkgl = readability.Fkgl;
            version.ReadabilityFre = readability.Fre;
            _versionRepo.Update(version);
            if (story is not null && version.IsCurrent)
            {
                // Giữ header truyện khớp với phiên bản hiện tại, giống luồng tự sửa bản thảo.
                story.Content = nextContent;
                _unitOfWork.Repository<Story>().Update(story);
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task ApplyVocabularyProposalAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        // Delete all existing vocabulary
        var existing = await _vocabRepo.FindAsync(v => v.StoryVersionId == proposal.StoryVersionId, cancellationToken: cancellationToken);
        foreach (var item in existing)
        {
            _vocabRepo.Delete(item);
        }

        // Add new vocabulary from proposal
        if (proposal.SuggestedContent is JsonElement element && element.TryGetProperty("items", out var itemsElement))
        {
            foreach (var item in itemsElement.EnumerateArray())
            {
                var term = item.GetProperty("term").GetString();
                var definition = item.GetProperty("definition").GetString();
                if (!string.IsNullOrEmpty(term) && !string.IsNullOrEmpty(definition))
                {
                    await _vocabRepo.AddAsync(new StoryVocabulary
                    {
                        StoryVersionId = proposal.StoryVersionId,
                        Term = term,
                        Definition = definition
                    }, cancellationToken);
                }
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task ApplyQuizProposalAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        // Delete all existing quiz items
        var existing = await _quizRepo.FindAsync(q => q.StoryVersionId == proposal.StoryVersionId, cancellationToken: cancellationToken);
        foreach (var item in existing)
        {
            _quizRepo.Delete(item);
        }

        // Add new quiz items from proposal
        if (proposal.SuggestedContent is JsonElement element && element.TryGetProperty("items", out var itemsElement))
        {
            foreach (var item in itemsElement.EnumerateArray())
            {
                var type = item.GetProperty("type").GetString();
                var question = item.GetProperty("question").GetString();
                var correctAnswer = item.TryGetProperty("correctAnswer", out var ca) ? ca.GetString() : null;
                var choices = item.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array
                    ? ch.EnumerateArray().Select(c => c.GetString()).Where(s => s != null).ToList()
                    : null;

                if (!string.IsNullOrEmpty(type) && !string.IsNullOrEmpty(question))
                {
                    // AI trả loại dạng snake_case (multiple_choice); bỏ dấu gạch dưới rồi đọc không phân biệt hoa thường.
                    var quizType = Enum.TryParse<QuizType>(type.Replace("_", string.Empty).Replace("-", string.Empty), true, out var parsedType)
                        ? parsedType
                        : throw new BadRequestException($"Dạng câu hỏi \"{type}\" chưa được hỗ trợ.");
                    // Đúng/Sai được lưu là "true"/"false" (xem ContentGenerationService và kiểm tra IsValidQuizItem); AI trả "Đúng"/"Sai".
                    if (quizType == QuizType.TrueFalse)
                    {
                        if (string.Equals(correctAnswer, "true", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(correctAnswer, "đúng", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(correctAnswer, "dung", StringComparison.OrdinalIgnoreCase))
                        {
                            correctAnswer = "true";
                        }
                        else if (string.Equals(correctAnswer, "false", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(correctAnswer, "sai", StringComparison.OrdinalIgnoreCase))
                        {
                            correctAnswer = "false";
                        }
                    }

                    await _quizRepo.AddAsync(new QuizItem
                    {
                        StoryVersionId = proposal.StoryVersionId,
                        Type = quizType,
                        Question = question,
                        CorrectAnswer = correctAnswer,
                        Choices = choices != null ? JsonSerializer.Serialize(choices) : null
                    }, cancellationToken);
                }
            }
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }



    private static JsonElement NormalizePropertyNames(JsonElement content)
    {
        using var stream = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
            WriteCamelCase(writer, content);
        using var document = JsonDocument.Parse(stream.ToArray());
        return document.RootElement.Clone();
    }

    private static void WriteCamelCase(Utf8JsonWriter writer, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in element.EnumerateObject())
            {
                writer.WritePropertyName(JsonNamingPolicy.CamelCase.ConvertName(property.Name));
                WriteCamelCase(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in element.EnumerateArray()) WriteCamelCase(writer, item);
            writer.WriteEndArray();
        }
        else element.WriteTo(writer);
    }

    private static void EnsureProposalAccess(AIProposalDto? proposal, int userId, int storyId)
    {
        if (proposal is null || proposal.StoryId != storyId || proposal.RequestedByUserId != userId)
        {
            throw new NotFoundException("Proposal");
        }
    }
}
