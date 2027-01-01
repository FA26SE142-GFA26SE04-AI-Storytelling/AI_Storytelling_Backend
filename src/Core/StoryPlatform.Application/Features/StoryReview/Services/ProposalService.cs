using System.Text.Json;
using System.Linq;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ContentGeneration.Quality;
using StoryPlatform.Application.Features.ParentAuthoring;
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
        var targetStory = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(s => s.Id == storyId, cancellationToken: cancellationToken);
        var isFamilyAi = targetStory is not null && ParentStoryContext.IsFamilyAiStory(targetStory);
        if (targetStory?.Scope == StoryScope.Creator)
        {
            await GenerationStoryAccess.AuthorizeCreatorAsync(_unitOfWork, targetStory, userId, cancellationToken);
            CreatorPublicationGuard.EnsureActiveAndUnlocked(targetStory);
            if (targetStory.Status != StoryStatus.ContentReview) throw new ConflictException("INVALID_STORY_STATUS");
        }
        else if (isFamilyAi)
        {
            await GenerationStoryAccess.AuthorizeFamilyAsync(_unitOfWork, targetStory!, userId, cancellationToken);
            if (targetStory!.Status != StoryStatus.ContentReview) throw new ConflictException("INVALID_STORY_STATUS");
            if (await ParentStoryPackageService.IsContentFinalizedAsync(_unitOfWork, storyId, cancellationToken))
                throw new ConflictException("FAMILY_AI_CONTENT_FINALIZED");
        }
        else if (!await ChildOwnership.IsOwnerAsync(_unitOfWork, targetStory?.ChildProfileId, userId, cancellationToken))
            throw new ForbiddenException("Bạn không có quyền sửa truyện này.");
        var proposal = await _cache.GetAsync(proposalId);
        EnsureProposalAccess(proposal, userId, storyId);
        if ((targetStory?.Scope == StoryScope.Creator || isFamilyAi) && !await _versionRepo.ExistsAsync(
            x => x.Id == proposal!.StoryVersionId && x.StoryId == storyId && x.IsCurrent, cancellationToken))
            throw new ConflictException("STALE_PROPOSAL_VERSION");

        if (proposal!.Status != "pending")
        {
            throw new BadRequestException("Đề xuất này đã được xử lý rồi. Bạn tải lại trang để xem kết quả mới nhất.");
        }

        if (isFamilyAi && (proposal.ArtifactType != "story" || proposal.OperationType != "partial_edit"))
        {
            throw new ForbiddenException("Truyện AI viết chung chỉ hỗ trợ áp dụng đề xuất sửa nội dung truyện.");
        }

        // Cached proposals created before camelCase serialization still need to apply.
        if (proposal.SuggestedContent is JsonElement suggested)
            proposal = proposal with { SuggestedContent = NormalizePropertyNames(suggested) };

        switch (proposal.ArtifactType)
        {
            case "story" when proposal.OperationType == "partial_edit":
                if (targetStory?.Scope == StoryScope.Creator)
                    await ApplyStoryProposalAsync(userId, proposal, null, cancellationToken);
                else
                {
                    // Gọi AI chấm trước khi giữ khoá truyện. Chấm lỗi thì chưa có gì thay đổi và đề xuất vẫn còn.
                    var checkedEdit = await EvaluateParentEditAsync(proposal, cancellationToken);
                    await CreatorPublicationGuard.WriteAsync(_unitOfWork, storyId, proposal.StoryVersionId, async () =>
                    {
                        await EnsureEditableAsync(proposal, cancellationToken);
                        if (isFamilyAi && await ParentStoryPackageService.IsContentFinalizedAsync(_unitOfWork, storyId, cancellationToken))
                            throw new ConflictException("FAMILY_AI_CONTENT_FINALIZED");
                        await ApplyStoryProposalAsync(userId, proposal, checkedEdit, cancellationToken);
                        return true;
                    }, cancellationToken);
                }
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

    private sealed record CheckedEdit(string? Content, decimal? SafetyScore);

    /// <summary>Nội dung sau khi sửa cần điểm an toàn của chính nó; điểm cũ thuộc về nội dung cũ.</summary>
    private async Task<CheckedEdit> EvaluateParentEditAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        await CreatorPublicationGuard.EnsureWritableAsync(_unitOfWork, proposal.StoryId, proposal.StoryVersionId, cancellationToken, contentMutation: true);
        await EnsureEditableAsync(proposal, cancellationToken);
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == proposal.StoryVersionId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");
        var content = version.Content;
        // Không chấm được thì để trống: bước duyệt coi là chưa đạt và yêu cầu chấm lại.
        var score = _reviewService is not null && NextContent(version, proposal) is { } next
            ? await _reviewService.EvaluateParentSafetyAsync(proposal.StoryId, new UpdateStoryRequestDto
                { VersionId = version.Id, Title = version.Title, Content = next, Lesson = version.Lesson ?? string.Empty, LessonMessage = version.LessonMessage }, cancellationToken)
            : null;
        return new(content, score);
    }

    private static string? NextContent(StoryVersion version, AIProposalDto proposal)
    {
        if (proposal.SuggestedContent is not JsonElement element || !element.TryGetProperty("content", out var contentProp)) return null;
        var replacement = contentProp.GetString() ?? string.Empty;
        if (proposal.OriginalContent is not JsonElement original ||
            !original.TryGetProperty("start", out var startProperty) ||
            !original.TryGetProperty("endExclusive", out var endProperty))
            return replacement;
        var currentContent = version.Content ?? string.Empty;
        var start = startProperty.GetInt32();
        var endExclusive = endProperty.GetInt32();
        if (start < 0 || endExclusive <= start || endExclusive > currentContent.Length)
            throw new BadRequestException("Truyện vừa thay đổi nên đoạn được chọn trong đề xuất không còn khớp. Bạn hãy tạo đề xuất mới.");
        return string.Concat(currentContent.AsSpan(0, start), replacement, currentContent.AsSpan(endExclusive));
    }

    private async Task ApplyStoryProposalAsync(int userId, AIProposalDto proposal, CheckedEdit? checkedEdit, CancellationToken cancellationToken)
    {
        var version = await _versionRepo.FirstOrDefaultAsync(v => v.Id == proposal.StoryVersionId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion");

        if (checkedEdit is not null && checkedEdit.Content != version.Content) throw new ConflictException("STALE_PROPOSAL_VERSION");

        if (NextContent(version, proposal) is { } nextContent)
        {
            var story = await _unitOfWork.Repository<Story>().FirstOrDefaultAsync(s => s.Id == proposal.StoryId, cancellationToken: cancellationToken);
            if (story?.Scope == StoryScope.Creator)
            {
                if (_reviewService is null) throw new ConflictException("CREATOR_REVIEW_SERVICE_REQUIRED");
                await _reviewService.UpdateStoryAsync(userId, story.Id, new UpdateStoryRequestDto
                { VersionId = version.Id, Title = version.Title, Content = nextContent, Lesson = version.Lesson ?? string.Empty }, cancellationToken);
                return;
            }
            if (story is not null && ParentStoryContext.IsFamilyAiStory(story))
            {
                // Truyện AI viết chung giữ lịch sử từng phiên bản và xoay revision token để các lệnh gói cũ không vượt qua bản sửa.
                var versions = await _versionRepo.FindAsync(v => v.StoryId == story.Id, cancellationToken: cancellationToken);
                var nextVersionNo = versions.Select(v => v.VersionNo).DefaultIfEmpty().Max() + 1;
                var familyReadability = ReadabilityCalculator.Calculate(nextContent, story.Language ?? "vi");

                version.IsCurrent = false;
                _versionRepo.Update(version);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                await _versionRepo.AddAsync(new StoryVersion
                {
                    StoryId = story.Id,
                    VersionNo = nextVersionNo,
                    BaseVersionId = version.Id,
                    EditType = VersionEditType.AiRefined,
                    EditorUserId = userId,
                    Title = version.Title,
                    Content = nextContent,
                    Lesson = version.Lesson,
                    LessonMessage = version.LessonMessage,
                    OutlineOpening = version.OutlineOpening,
                    OutlineDevelopment = version.OutlineDevelopment,
                    OutlineEnding = version.OutlineEnding,
                    ReadabilityFkgl = familyReadability.Fkgl,
                    ReadabilityFre = familyReadability.Fre,
                    SafetyScore = checkedEdit?.SafetyScore,
                    IsCurrent = true,
                    OutlineApprovedAt = version.OutlineApprovedAt,
                    OutlineApprovedByUserId = version.OutlineApprovedByUserId
                }, cancellationToken);

                _unitOfWork.Repository<Story>().Update(story);
                story.Content = nextContent;
                story.AuthoringRevisionToken = Guid.NewGuid().ToString("N");
                await _unitOfWork.SaveChangesAsync(cancellationToken);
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
            version.SafetyScore = checkedEdit?.SafetyScore;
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

    private const string EmptyProposal = "Đề xuất không có mục nào dùng được. Bạn tạo đề xuất mới nhé.";
    private static readonly JsonSerializerOptions ItemJson = new(JsonSerializerDefaults.Web);

    private static List<T> ReadItems<T>(AIProposalDto proposal) where T : class
    {
        if (proposal.SuggestedContent is not JsonElement element || !element.TryGetProperty("items", out var items)) return [];
        try { return items.Deserialize<List<T>>(ItemJson)?.Where(x => x is not null).ToList() ?? []; }
        catch (JsonException) { return []; }
    }

    private async Task<string> VersionContentAsync(AIProposalDto proposal, CancellationToken cancellationToken) =>
        (await _versionRepo.FirstOrDefaultAsync(v => v.Id == proposal.StoryVersionId, cancellationToken: cancellationToken)
            ?? throw new NotFoundException("StoryVersion")).Content ?? string.Empty;

    private async Task ApplyVocabularyProposalAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        var content = await VersionContentAsync(proposal, cancellationToken);
        var next = ReadItems<VocabularyItemDto>(proposal)
            .Where(x => !string.IsNullOrWhiteSpace(x.Term) && !string.IsNullOrWhiteSpace(x.Definition))
            .Select(x => LearningArtifactDetails.NewVocabulary(proposal.StoryVersionId, x, content)).ToList();
        // Kiểm tra xong mới xoá bản cũ, để đề xuất hỏng không làm mất học liệu đang dùng.
        if (next.Count == 0) throw new BadRequestException(EmptyProposal);

        foreach (var item in await _vocabRepo.FindAsync(v => v.StoryVersionId == proposal.StoryVersionId, cancellationToken: cancellationToken))
            _vocabRepo.Delete(item);
        foreach (var item in next) await _vocabRepo.AddAsync(item, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task ApplyQuizProposalAsync(AIProposalDto proposal, CancellationToken cancellationToken)
    {
        var content = await VersionContentAsync(proposal, cancellationToken);
        var next = ReadItems<QuizItemDto>(proposal)
            .Where(x => !string.IsNullOrWhiteSpace(x.Type) && !string.IsNullOrWhiteSpace(x.Question))
            .Select(x =>
            {
                // AI trả loại dạng snake_case (multiple_choice); bỏ dấu gạch dưới rồi đọc không phân biệt hoa thường.
                var type = Enum.TryParse<QuizType>(x.Type.Replace("_", string.Empty).Replace("-", string.Empty), true, out var parsed)
                    ? parsed
                    : throw new BadRequestException($"Dạng câu hỏi \"{x.Type}\" chưa được hỗ trợ.");
                // Đúng/Sai được lưu là "true"/"false" (xem ContentGenerationService và kiểm tra IsValidQuizItem); đề xuất cũ có thể ghi "Đúng"/"Sai".
                var answer = type != QuizType.TrueFalse ? x.CorrectAnswer : x.CorrectAnswer?.Trim().ToLowerInvariant() switch
                {
                    "true" or "đúng" or "dung" => "true",
                    "false" or "sai" => "false",
                    _ => x.CorrectAnswer
                };
                return LearningArtifactDetails.NewQuiz(proposal.StoryVersionId, type, x with { CorrectAnswer = answer }, content);
            }).ToList();
        if (next.Count == 0) throw new BadRequestException(EmptyProposal);

        foreach (var item in await _quizRepo.FindAsync(q => q.StoryVersionId == proposal.StoryVersionId, cancellationToken: cancellationToken))
            _quizRepo.Delete(item);
        foreach (var item in next) await _quizRepo.AddAsync(item, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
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
