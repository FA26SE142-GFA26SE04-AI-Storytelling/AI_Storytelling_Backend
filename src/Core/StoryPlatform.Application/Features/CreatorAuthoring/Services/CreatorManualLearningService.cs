using System.Text.Json;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring.DTOs;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.Moderation;
using StoryPlatform.Application.Features.StoryReview.DTOs;
using StoryPlatform.Application.Features.StoryReview.Services;
using StoryPlatform.Application.Features.TokenQuota.Interfaces;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Requests;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using QuizItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.QuizItemDto;
using VocabularyItemDto = StoryPlatform.Application.Features.StoryReview.DTOs.VocabularyItemDto;

namespace StoryPlatform.Application.Features.CreatorAuthoring.Services;

/// <summary>
/// Quản lý gói học liệu AI hỗ trợ (Từ vựng, Câu hỏi, Tương tác lúc nghe theo tuổi lẻ) cho truyện thủ công của Creator.
/// </summary>
public sealed class CreatorManualLearningService(
    IUnitOfWork uow,
    IAIStoryGenerationClient aiClient,
    ListeningInteractionGenerator listening,
    IAIStoryInputService input,
    ITokenQuotaService? tokenQuota = null,
    IAccountAiActivityService? aiActivity = null)
{
    public async Task<ManualLearningPackageDto> GetPackageAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version, targetAge) = await LoadAsync(userId, storyId, ct);
        return await BuildPackageAsync(userId, story, version, targetAge, ct);
    }

    public async Task<ManualLearningPackageDto> GenerateVocabularyAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version, targetAge) = await LoadDraftForMutationAsync(userId, storyId, ct);
        var readingLevel = EffectiveReadingLevel(story, targetAge);
        var request = new GenerateVocabularyRequest
        {
            RequestId = $"manual-vocab-{story.Id}-{version.Id}-{Guid.NewGuid():N}",
            Story = ToStoryContent(version),
            AgeBand = story.AgeBand,
            ReadingLevel = readingLevel.ToString(),
            VocabularyLevel = readingLevel.ToString(),
            Language = story.Language
        };

        var held = await AdmitAndHoldAsync(story, ct);
        try
        {
            var response = await aiClient.GenerateVocabularyAsync(request, ct);
            var items = (response.Items ?? [])
                .Where(i => !string.IsNullOrWhiteSpace(i.Term) && !string.IsNullOrWhiteSpace(i.Definition))
                .DistinctBy(i => i.Term.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (items.Count == 0)
                throw new InvalidOperationException("Không thể trích xuất từ vựng phù hợp từ câu chuyện.");

            await ReplaceInVersionLockAsync(story.Id, version, ct, async () =>
            {
                var repo = uow.Repository<StoryVocabulary>();
                var existing = await repo.FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
                foreach (var old in existing) repo.Delete(old);
                foreach (var item in items)
                {
                    await repo.AddAsync(new StoryVocabulary
                    {
                        StoryVersionId = version.Id,
                        Term = item.Term.Trim(),
                        Definition = item.Definition.Trim()
                    }, ct);
                }
            });
        }
        catch
        {
            if (held) await ReleaseAsync(story);
            throw;
        }

        return await GetPackageAsync(userId, storyId, ct);
    }

    public async Task<ManualLearningPackageDto> UpdateVocabularyAsync(
        int userId, int storyId, UpdateManualVocabularyRequestDto request, CancellationToken ct = default)
    {
        var (story, version, _) = await LoadDraftForMutationAsync(userId, storyId, ct);
        if (version.Id != request.VersionId) throw new ConflictException("STALE_STORY_VERSION");

        var items = request.Items ?? [];
        var normalizedTerms = items.Select(x => (x.Term ?? string.Empty).Trim()).ToArray();
        if (items.Any(x => string.IsNullOrWhiteSpace(x.Term) || string.IsNullOrWhiteSpace(x.Definition)) ||
            normalizedTerms.Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalizedTerms.Length)
            throw new BadRequestException("VOCABULARY_ITEM_INVALID");

        var content = version.Content ?? string.Empty;
        if (normalizedTerms.Any(term => !content.Contains(term, StringComparison.OrdinalIgnoreCase)))
            throw new BadRequestException("Mỗi từ vựng phải xuất hiện trong nội dung truyện.");

        await ReplaceInVersionLockAsync(story.Id, version, ct, async () =>
        {
            var repo = uow.Repository<StoryVocabulary>();
            var existing = await repo.FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
            foreach (var old in existing) repo.Delete(old);
            foreach (var item in items)
            {
                var entity = new StoryVocabulary
                {
                    StoryVersionId = version.Id,
                    Term = item.Term.Trim(),
                    Definition = item.Definition.Trim()
                };
                LearningArtifactDetails.Apply(entity, item, content);
                await repo.AddAsync(entity, ct);
            }
        });

        return await GetPackageAsync(userId, storyId, ct);
    }

    public async Task<ManualLearningPackageDto> GenerateQuizAsync(int userId, int storyId, CancellationToken ct = default)
    {
        var (story, version, targetAge) = await LoadDraftForMutationAsync(userId, storyId, ct);
        var vocab = await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
        var request = new GenerateQuizRequest
        {
            RequestId = $"manual-quiz-{story.Id}-{version.Id}-{Guid.NewGuid():N}",
            Story = ToStoryContent(version),
            Vocabulary = vocab.Select(v => new GeneratedVocabularyItemDto(v.Term, v.Definition)).ToList(),
            AgeBand = story.AgeBand,
            ReadingLevel = EffectiveReadingLevel(story, targetAge),
            Language = story.Language
        };

        var held = await AdmitAndHoldAsync(story, ct);
        try
        {
            var response = await aiClient.GenerateQuizAsync(request, ct);
            var items = NormalizeGeneratedQuiz(response.Items ?? [], story.AgeBand, version.Id);
            if (items.Count == 0)
                throw new InvalidOperationException("Không thể tạo câu hỏi đọc hiểu từ câu chuyện.");

            await ReplaceInVersionLockAsync(story.Id, version, ct, async () =>
            {
                var repo = uow.Repository<QuizItem>();
                var existing = await repo.FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
                foreach (var old in existing) repo.Delete(old);
                foreach (var item in items) await repo.AddAsync(item, ct);
            });
        }
        catch
        {
            if (held) await ReleaseAsync(story);
            throw;
        }

        return await GetPackageAsync(userId, storyId, ct);
    }

    public async Task<ManualLearningPackageDto> UpdateQuizAsync(
        int userId, int storyId, UpdateManualQuizRequestDto request, CancellationToken ct = default)
    {
        var (story, version, _) = await LoadDraftForMutationAsync(userId, storyId, ct);
        if (version.Id != request.VersionId) throw new ConflictException("STALE_STORY_VERSION");

        var items = request.Items ?? [];
        var parsed = new List<(QuizType Type, QuizItemDto Item)>(items.Count);
        foreach (var item in items)
        {
            if (!TryParseQuizType(item.Type, out var type) || string.IsNullOrWhiteSpace(item.Question))
                throw new BadRequestException("Mỗi câu hỏi cần có dạng câu hỏi và nội dung hợp lệ.");
            if (type == QuizType.ShortAnswer && story.AgeBand == "6-8")
                throw new BadRequestException("QUIZ_TYPE_NOT_ALLOWED");
            if (!IsValidQuizDto(type, item))
                throw new BadRequestException("Câu hỏi hoặc đáp án chưa hợp lệ.");
            parsed.Add((type, item));
        }

        var content = version.Content ?? string.Empty;
        await ReplaceInVersionLockAsync(story.Id, version, ct, async () =>
        {
            var repo = uow.Repository<QuizItem>();
            var existing = await repo.FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
            foreach (var old in existing) repo.Delete(old);
            foreach (var (type, item) in parsed)
            {
                var normalized = item with { Type = type.ToString() };
                var entity = new QuizItem
                {
                    StoryVersionId = version.Id,
                    Type = type,
                    Question = item.Question.Trim(),
                    CorrectAnswer = item.CorrectAnswer?.Trim(),
                    Choices = item.Choices != null ? JsonSerializer.Serialize(item.Choices) : null
                };
                LearningArtifactDetails.Apply(entity, normalized, content);
                await repo.AddAsync(entity, ct);
            }
        });

        return await GetPackageAsync(userId, storyId, ct);
    }

    public async Task<ManualLearningPackageDto> GenerateListeningAsync(
        int userId, int storyId, ListeningInteractionType type, CancellationToken ct = default)
    {
        var (story, version, targetAge) = await LoadDraftForMutationAsync(userId, storyId, ct);
        var scope = await BuildListeningScopeAsync(userId, story, version, targetAge, ct);
        if (scope.Plan.Items.Count < ListeningInteractionPlanner.SetSize(targetAge))
            throw new ConflictException("LISTENING_PLAN_INFEASIBLE");
        if (scope.Plan.Items.All(x => x.Type != type))
            throw new ConflictException("LISTENING_TYPE_NOT_IN_PLAN");

        var held = await AdmitAndHoldAsync(story, ct);
        try
        {
            ListeningGenerationResult result;
            try
            {
                result = await listening.GenerateAsync(scope, type, $"creator-manual-{storyId}-a{targetAge}", ct);
            }
            catch (InvalidOperationException ex) when (ex.Message.EndsWith("_VALIDATION_FAILED", StringComparison.Ordinal))
            {
                throw new ConflictException(ex.Message);
            }

            await ReplaceInVersionLockAsync(story.Id, version, ct, async () =>
                await listening.ReplaceAsync(version.Id, type, result.Drafts, ct, targetAge: targetAge));
        }
        catch
        {
            if (held) await ReleaseAsync(story);
            throw;
        }

        return await GetPackageAsync(userId, storyId, ct);
    }

    public async Task EnsureReadyForMediaAsync(int userId, Story story, StoryVersion version, CancellationToken ct = default)
    {
        if (story.OutputMode != StoryOutputMode.Learning) return;
        if (story.ListeningTargetAge is not int targetAge || !ListeningAgeSets.HasOwnSet(targetAge))
            throw new ConflictException("MANUAL_AGE_REQUIRED");
        var pkg = await BuildPackageAsync(userId, story, version, targetAge, ct);
        if (!pkg.Vocabulary.Valid) throw new ConflictException("MANUAL_VOCABULARY_REQUIRED");
        if (!pkg.Quiz.Valid) throw new ConflictException("MANUAL_QUIZ_REQUIRED");
        if (pkg.Listening.Required && !pkg.Listening.Complete) throw new ConflictException("MANUAL_LISTENING_REQUIRED");
    }

    private async Task<(Story Story, StoryVersion Version, int TargetAge)> LoadAsync(int userId, int storyId, CancellationToken ct)
    {
        var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId && !x.IsDeleted, cancellationToken: ct)
            ?? throw new NotFoundException("Story", storyId);
        if (story.Scope != StoryScope.Creator || story.Source != StorySource.Manual || story.ChildProfileId is not null)
            throw new NotFoundException("Story", storyId);
        await MediaStoryAccess.AuthorizeCreatorAsync(uow, story, userId, ct);
        if (story.OutputMode != StoryOutputMode.Learning)
            throw new ConflictException("LEARNING_ARTIFACT_NOT_ENABLED");
        if (story.ListeningTargetAge is not int targetAge || !ListeningAgeSets.HasOwnSet(targetAge))
            throw new ConflictException("MANUAL_AGE_REQUIRED");
        var version = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
            x => x.StoryId == storyId && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
        if (version is null || string.IsNullOrWhiteSpace(version.Content))
            throw new ConflictException("MANUAL_CONTENT_REQUIRED");
        return (story, version, targetAge);
    }

    private async Task<(Story Story, StoryVersion Version, int TargetAge)> LoadDraftForMutationAsync(int userId, int storyId, CancellationToken ct)
    {
        var loaded = await LoadAsync(userId, storyId, ct);
        CreatorPublicationGuard.EnsureActiveAndUnlocked(loaded.Story);
        if (loaded.Story.Status != StoryStatus.Draft)
            throw new ConflictException("INVALID_STORY_STATUS");
        await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, loaded.Version.Id, ct, contentMutation: true);
        return loaded;
    }

    private async Task<ManualLearningPackageDto> BuildPackageAsync(
        int userId, Story story, StoryVersion version, int targetAge, CancellationToken ct)
    {
        var readingLevel = EffectiveReadingLevel(story, targetAge);
        var vocabState = await BuildVocabularyStateAsync(version, ct);
        var quizState = await BuildQuizStateAsync(story, version, ct);
        var listeningState = await BuildListeningStateAsync(userId, story, version, targetAge, ct);

        var blockers = new List<string>();
        if (!vocabState.Valid && vocabState.Issue is not null) blockers.Add(vocabState.Issue);
        if (!quizState.Valid && quizState.Issue is not null) blockers.Add(quizState.Issue);
        if (listeningState.Required && !listeningState.Complete)
            blockers.Add(listeningState.ShortfallReason ?? "Cần sinh đủ bộ tương tác khi nghe.");

        return new ManualLearningPackageDto(
            story.Id,
            version.Id,
            StoryOutputModeContract.Format(story.OutputMode),
            targetAge,
            readingLevel,
            vocabState,
            quizState,
            listeningState,
            vocabState.Valid && quizState.Valid && (!listeningState.Required || listeningState.Complete),
            blockers);
    }

    private async Task<ManualVocabularyStateDto> BuildVocabularyStateAsync(StoryVersion version, CancellationToken ct)
    {
        var rows = await uow.Repository<StoryVocabulary>().FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
        var items = rows.OrderBy(x => x.Id).Select(v => new VocabularyItemDto
        {
            Id = v.Id,
            Term = v.Term,
            Definition = v.Definition,
            SourceQuote = v.SourceQuote,
            SourceStart = v.SourceStart,
            SourceEnd = v.SourceEnd,
            Example = v.Example
        }).ToList();

        var content = version.Content ?? string.Empty;
        var terms = items.Select(x => x.Term.Trim()).ToArray();
        string? issue = null;
        if (items.Count < 5)
            issue = $"Cần ít nhất 5 từ vựng (hiện có {items.Count}).";
        else if (items.Any(x => string.IsNullOrWhiteSpace(x.Term) || string.IsNullOrWhiteSpace(x.Definition)))
            issue = "Mỗi từ vựng cần có đủ từ và giải nghĩa.";
        else if (terms.Distinct(StringComparer.OrdinalIgnoreCase).Count() != terms.Length)
            issue = "Các từ vựng không được trùng nhau.";
        else if (terms.Any(term => !content.Contains(term, StringComparison.OrdinalIgnoreCase)))
            issue = "Mỗi từ vựng phải xuất hiện trong nội dung truyện.";

        return new ManualVocabularyStateDto(items, issue is null, issue);
    }

    private async Task<ManualQuizStateDto> BuildQuizStateAsync(Story story, StoryVersion version, CancellationToken ct)
    {
        var rows = await uow.Repository<QuizItem>().FindAsync(x => x.StoryVersionId == version.Id, cancellationToken: ct);
        var items = rows.OrderBy(x => x.Id).Select(q => new QuizItemDto
        {
            Id = q.Id,
            Type = q.Type.ToString(),
            Question = q.Question,
            CorrectAnswer = q.CorrectAnswer,
            SourceQuote = q.SourceQuote,
            SourceStart = q.SourceStart,
            SourceEnd = q.SourceEnd,
            Explanation = q.Explanation,
            Hint = q.Hint,
            LearningGoal = q.LearningGoal,
            OptionFeedback = DeserializeList(q.OptionFeedbackJson),
            Choices = DeserializeList(q.Choices)
        }).ToList();

        string? issue = null;
        if (items.Count < 3)
            issue = $"Cần ít nhất 3 câu hỏi đọc hiểu (hiện có {items.Count}).";
        else if (story.AgeBand == "6-8" && rows.Any(q => q.Type == QuizType.ShortAnswer))
            issue = "Nhóm tuổi 6–8 chỉ hỗ trợ câu hỏi trắc nghiệm và đúng/sai.";
        else if (rows.Any(q => !IsValidQuizEntity(q)))
            issue = "Có câu hỏi chưa đủ lựa chọn hoặc chưa có đáp án đúng.";

        return new ManualQuizStateDto(items, issue is null, issue);
    }

    private async Task<ManualListeningStateDto> BuildListeningStateAsync(
        int userId, Story story, StoryVersion version, int targetAge, CancellationToken ct)
    {
        var band = ListeningInteractionGenerator.ToAgeBand(story.AgeBand);
        if (!ListeningInteractionGenerator.HasPlan(version.Content, band))
            return new ManualListeningStateDto(false, targetAge, [], [], [], null, true);

        var scope = await BuildListeningScopeAsync(userId, story, version, targetAge, ct);
        var inspection = await listening.InspectAsync(scope, ct);
        // Tính cả loại truyện cũ đã lưu mà kế hoạch mới không còn bắt buộc, để bộ đã đủ không thành thiếu.
        var planItems = scope.Plan.ItemsWithSaved(inspection.Items.Select(x => x.Interaction.Type).ToHashSet());
        var plan = planItems.Select(p => new ListeningPlanItemDto
        {
            TargetAge = targetAge,
            Type = p.Type.ToString(),
            Count = p.Count,
            Zones = p.Zones
        }).ToList();
        var items = inspection.Items
            .Where(x => x.Interaction.TargetAge == targetAge)
            .OrderBy(x => x.Interaction.AnchorOffset)
            .Select(item => StoryReviewService.ToListeningItemDto(item))
            .ToList();
        var issues = inspection.Issues.Select(i => new ListeningIssueDto
        {
            Code = i.Code,
            Type = i.Type?.ToString(),
            ItemIndex = i.ItemIndex,
            Field = i.Field
        }).ToList();

        var expectedSize = ListeningInteractionPlanner.SetSize(targetAge);
        var expectedItems = planItems.Sum(p => p.Count);
        var complete = planItems.Count >= expectedSize &&
                       inspection.Valid &&
                       items.Count >= expectedItems;

        return new ManualListeningStateDto(
            true,
            targetAge,
            plan,
            items,
            issues,
            scope.Plan.ShortfallReason,
            complete);
    }

    private async Task<ListeningScope> BuildListeningScopeAsync(
        int userId, Story story, StoryVersion version, int targetAge, CancellationToken ct)
    {
        var context = await input.ResolveCreatorSnapshotAsync(
            userId, story.AgeBand, EffectiveReadingLevel(story, targetAge), story.Language, ct);
        return ListeningInteractionGenerator.CreateScope(version, context, targetAge);
    }

    private async Task ReplaceInVersionLockAsync(int storyId, StoryVersion version, CancellationToken ct, Func<Task> write)
    {
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireTransactionLockAsync(storyId, ct);
            var current = await uow.Repository<StoryVersion>().FirstOrDefaultAsync(
                x => x.Id == version.Id && x.IsCurrent && !x.IsDeleted, cancellationToken: ct);
            if (current is null || current.Content != version.Content)
                throw new ConflictException("STALE_STORY_VERSION");
            await CreatorPublicationGuard.EnsureWritableAsync(uow, storyId, current.Id, ct, contentMutation: true);
            var story = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == storyId, cancellationToken: ct);
            if (story?.Status != StoryStatus.Draft)
                throw new ConflictException("INVALID_STORY_STATUS");
            await write();
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Nhận suất AI của tài khoản rồi giữ tối đa 1 lượt cho truyện trong transaction ngắn. True nếu giữ mới lần này.</summary>
    private async Task<bool> AdmitAndHoldAsync(Story story, CancellationToken ct)
    {
        if (tokenQuota is null && aiActivity is null) return false;
        await uow.BeginTransactionAsync(ct);
        try
        {
            await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, ct);
            await uow.AcquireTransactionLockAsync(story.Id, ct);
            var fresh = await uow.Repository<Story>().FirstOrDefaultAsync(x => x.Id == story.Id && !x.IsDeleted, cancellationToken: ct)
                ?? throw new NotFoundException("Story", story.Id);
            if (aiActivity is not null)
            {
                await aiActivity.AdmitStoryAsync(story.AuthorUserId, fresh, AiActivityMode.FullCreation, ct);
                uow.Repository<Story>().Update(fresh);
            }
            var held = tokenQuota is not null && await tokenQuota.HoldStoryCreditOnceAsync(story.Id, ct);
            await uow.SaveChangesAsync(ct);
            await uow.CommitTransactionAsync(ct);
            return held;
        }
        catch
        {
            await uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task ReleaseAsync(Story story)
    {
        try
        {
            await uow.BeginTransactionAsync(CancellationToken.None);
            try
            {
                await uow.AcquireAccountAiActivityLockAsync(story.AuthorUserId, CancellationToken.None);
                await uow.AcquireTransactionLockAsync(story.Id, CancellationToken.None);
                var current = await uow.Repository<Story>().FirstOrDefaultAsync(
                    x => x.Id == story.Id, cancellationToken: CancellationToken.None);
                // After confirmation the media workflow owns the shared story credit.
                if (current?.Status != StoryStatus.MediaProcessing)
                {
                    if (tokenQuota is not null) await tokenQuota.ReleaseStoryCreditAsync(story.Id, CancellationToken.None);
                    if (aiActivity is not null) await aiActivity.ReconcileStoryAiActivityAsync(story.AuthorUserId, story.Id, CancellationToken.None);
                    await uow.SaveChangesAsync(CancellationToken.None);
                }
                await uow.CommitTransactionAsync(CancellationToken.None);
            }
            catch
            {
                await uow.RollbackTransactionAsync(CancellationToken.None);
                throw;
            }
        }
        catch
        {
            // Không che lỗi sinh gốc; lượt giữ dở sẽ được ReleaseStaleHolds dọn.
        }
    }

    private static int EffectiveReadingLevel(Story story, int targetAge) =>
        story.ReadingLevel ?? Math.Clamp(targetAge - 5, 1, 5);

    private static StoryContentDto ToStoryContent(StoryVersion version) => new()
    {
        Title = version.Title,
        Lesson = version.Lesson ?? string.Empty,
        StorySections = [new StorySectionDto(1, string.Empty, version.Content ?? string.Empty)]
    };

    private static QuizType ParseQuizType(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "multiple_choice" or "multiplechoice" => QuizType.MultipleChoice,
        "true_false" or "truefalse" => QuizType.TrueFalse,
        "short_answer" or "shortanswer" => QuizType.ShortAnswer,
        _ => QuizType.MultipleChoice
    };

    /// <summary>
    /// Đưa câu hỏi AI về đúng định dạng Core kiểm: trắc nghiệm lấy đáp án theo option (hoặc correctOptionIndex),
    /// đúng/sai quy về "true"/"false", nhóm 6–8 bỏ câu trả lời ngắn; câu vẫn không hợp lệ thì bỏ.
    /// </summary>
    private static List<QuizItem> NormalizeGeneratedQuiz(
        IEnumerable<StoryPlatform.Contracts.AI.Models.QuizItemDto> generated, string? ageBand, int versionId)
    {
        var result = new List<QuizItem>();
        foreach (var item in generated)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Question)) continue;
            var type = ParseQuizType(item.Type);
            if (type == QuizType.ShortAnswer && ageBand == "6-8") continue;

            var options = (item.Options ?? [])
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .Select(o => o.Trim())
                .ToList();
            var answer = item.CorrectAnswer?.Trim();
            var indexed = item.CorrectOptionIndex >= 0 && item.CorrectOptionIndex < options.Count
                ? options[item.CorrectOptionIndex]
                : null;

            answer = type switch
            {
                QuizType.MultipleChoice =>
                    options.FirstOrDefault(o => string.Equals(o, answer, StringComparison.OrdinalIgnoreCase)) ?? indexed,
                QuizType.TrueFalse => NormalizeTrueFalse(answer) ?? NormalizeTrueFalse(indexed),
                _ => answer
            };

            var entity = new QuizItem
            {
                StoryVersionId = versionId,
                Type = type,
                Question = item.Question.Trim(),
                CorrectAnswer = answer,
                Choices = options.Count > 0 ? JsonSerializer.Serialize(options) : null
            };
            if (IsValidQuizEntity(entity)) result.Add(entity);
        }
        return result;
    }

    private static string? NormalizeTrueFalse(string? raw) => raw?.Trim().Normalize().ToLowerInvariant() switch
    {
        "true" or "đúng" or "dung" or "yes" or "có" => "true",
        "false" or "sai" or "no" or "không" => "false",
        _ => null
    };

    private static bool TryParseQuizType(string? raw, out QuizType type)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "multiple_choice" or "multiplechoice":
                type = QuizType.MultipleChoice;
                return true;
            case "true_false" or "truefalse":
                type = QuizType.TrueFalse;
                return true;
            case "short_answer" or "shortanswer":
                type = QuizType.ShortAnswer;
                return true;
            default:
                type = default;
                return false;
        }
    }

    private static bool IsValidQuizDto(QuizType type, QuizItemDto item) => type switch
    {
        QuizType.MultipleChoice => item.Choices is { Count: >= 2 } &&
            !string.IsNullOrWhiteSpace(item.CorrectAnswer) &&
            item.Choices.Contains(item.CorrectAnswer, StringComparer.OrdinalIgnoreCase),
        QuizType.TrueFalse => bool.TryParse(item.CorrectAnswer, out _),
        QuizType.ShortAnswer => !string.IsNullOrWhiteSpace(item.CorrectAnswer),
        _ => false
    };

    private static bool IsValidQuizEntity(QuizItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Question)) return false;
        return item.Type switch
        {
            QuizType.MultipleChoice => DeserializeList(item.Choices) is { Count: >= 2 } choices &&
                !string.IsNullOrWhiteSpace(item.CorrectAnswer) &&
                choices.Contains(item.CorrectAnswer, StringComparer.OrdinalIgnoreCase),
            QuizType.TrueFalse => bool.TryParse(item.CorrectAnswer, out _),
            QuizType.ShortAnswer => !string.IsNullOrWhiteSpace(item.CorrectAnswer),
            _ => false
        };
    }

    private static List<string>? DeserializeList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<string>>(json); }
        catch (JsonException) { return null; }
    }
}
