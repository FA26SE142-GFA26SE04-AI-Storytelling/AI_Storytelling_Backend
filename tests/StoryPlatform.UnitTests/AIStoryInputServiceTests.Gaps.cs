using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AIStoryInput.DTOs;
using StoryPlatform.Application.Features.AIStoryInput.Guardrails;
using StoryPlatform.Application.Features.AIStoryInput.Services;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests;

// Remaining guard cases of AIStoryInputService (Report 5 unit-test sheets AIINPUT-*).
public sealed partial class AIStoryInputServiceTests
{
    public enum ChildContextFault { NoLearningProfile, ReadingLevelZero, NoSafetyPolicy, ConsentMissing, ThresholdNegative, MaxLengthZero, ChildSuspended }

    private const string NotManager = "Bạn không phải người quản lý Child Profile này.";

    private static (Type Type, string Message) ApplyFault(FakeUnitOfWork store, ChildContextFault fault)
    {
        switch (fault)
        {
            case ChildContextFault.NoLearningProfile:
                store.Repository<LearningProfile>().Delete(store.Items<LearningProfile>().Single());
                return (typeof(BadRequestException), "Child Profile chưa có Learning Profile hợp lệ.");
            case ChildContextFault.ReadingLevelZero:
                store.Items<LearningProfile>().Single().ReadingLevel = 0;
                return (typeof(BadRequestException), "Reading Level của Child Profile phải nằm trong thang 1-5.");
            case ChildContextFault.NoSafetyPolicy:
                store.Repository<SafetyPolicy>().Delete(store.Items<SafetyPolicy>().Single());
                return (typeof(BadRequestException), "Child Profile chưa có Safety Policy.");
            case ChildContextFault.ConsentMissing:
                store.Items<SafetyPolicy>().Single().ConsentRecorded = false;
                return (typeof(BadRequestException), "CONSENT_REQUIRED: Child Profile chưa có consent hợp lệ để sử dụng AI.");
            case ChildContextFault.ThresholdNegative:
                store.Items<SafetyPolicy>().Single().SafetyScoreThreshold = -1m;
                return (typeof(BadRequestException), "Safety Score Threshold phải nằm trong khoảng 0 đến 100.");
            case ChildContextFault.MaxLengthZero:
                store.Items<SafetyPolicy>().Single().MaxStoryLength = 0;
                return (typeof(BadRequestException), "Safety Policy chưa có Maximum Story Length hợp lệ.");
            case ChildContextFault.ChildSuspended:
                store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Suspended;
                return (typeof(ConflictException), "Child Profile phải đang Active để tạo truyện.");
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
    }

    private static async Task AssertFault(Func<Task> call, (Type Type, string Message) expected)
    {
        var error = await Assert.ThrowsAnyAsync<AppException>(call);
        Assert.IsType(expected.Type, error);
        Assert.Equal(expected.Message, error.Message);
    }

    private static SubmitAIStoryInputRequestDto CreatorSubmit(CreatorGenerationAudience audience, int targetLength = 500,
        string? language = null, int? existingStoryId = null) => new()
    {
        CreatorAudience = audience, IdempotencyKey = "creator-gap-0001", OutputMode = "reading_media_only",
        Topic = "Tình bạn", Lesson = "Biết giúp đỡ bạn bè", VocabularyLevel = "level_2", Language = language,
        TargetLength = targetLength, ExistingStoryId = existingStoryId
    };

    private static RetryAIStoryInputRequestDto Retry(string topic = "Tình bạn", string characterMode = "ai_suggested",
        IReadOnlyList<string>? characters = null, string settingMode = "ai_suggested", string? setting = null,
        string? language = null, int targetLength = 500, string retryKey = "retry-gap-0001") => new()
    {
        RetryKey = retryKey, Topic = topic, Lesson = "Biết giúp đỡ bạn bè", VocabularyLevel = "level_2",
        CharacterMode = characterMode, Characters = characters ?? [], SettingMode = settingMode, Setting = setting,
        Language = language, TargetLength = targetLength
    };

    private static FakeUnitOfWork CreatorRetryStore(string ageBand = "6-8")
    {
        var store = CreatorStore();
        var draft = CreatorDraft(50);
        draft.AgeBand = ageBand;
        store.Seed(draft);
        store.Seed(new StoryGenerationRequest
        {
            Id = 8, StoryId = 50, Story = draft, SubmittedByUserId = 13, IdempotencyKey = "creator-0008",
            Status = GenerationInputStatus.InputCheckFailed, CanRetry = true, AttemptCount = 1, MaxAttempts = 3, ConcurrencyToken = "token-8"
        });
        return store;
    }

    // ---------- AIINPUT-GET-CONTEXT ----------

    [Theory]
    [InlineData(ChildContextFault.NoLearningProfile)]
    [InlineData(ChildContextFault.NoSafetyPolicy)]
    [InlineData(ChildContextFault.ConsentMissing)]
    public async Task Gap_GetContext_InvalidChildContext_Throws(ChildContextFault fault)
    {
        var store = CreateEligibleUnitOfWork();
        var expected = ApplyFault(store, fault);
        await AssertFault(() => ParentService(store).GetContextAsync(1, 1), expected);
    }

    [Fact]
    public async Task Gap_GetContext_ChildProfileDeleted_ThrowsForbidden()
    {
        var store = CreateEligibleUnitOfWork();
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Deleted;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).GetContextAsync(1, 1));
        Assert.Equal(NotManager, error.Message);
    }

    // ---------- AIINPUT-GET-PROGRESS ----------

    [Fact]
    public async Task Gap_GetProgress_UnknownUser_ThrowsForbidden()
    {
        var store = SeedRequest(GenerationInputStatus.InputAccepted, null);
        await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).GetProgressAsync(999, 40, 7));
    }

    [Fact]
    public async Task Gap_GetProgress_SuspendedAccount_ThrowsForbidden()
    {
        var store = SeedRequest(GenerationInputStatus.InputAccepted, null);
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).GetProgressAsync(1, 40, 7));
        Assert.Equal("Tài khoản không đủ điều kiện tạo truyện cho Child Profile.", error.Message);
    }

    [Fact]
    public async Task Gap_GetProgress_CallerDoesNotOwnTheChild_ThrowsForbidden()
    {
        var store = SeedRequest(GenerationInputStatus.InputAccepted, null);
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).GetProgressAsync(2, 40, 7));
        Assert.Equal(NotManager, error.Message);
    }

    [Fact]
    public async Task Gap_GetProgress_ChildProfileDeleted_ThrowsForbidden()
    {
        var store = SeedRequest(GenerationInputStatus.InputAccepted, null);
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Deleted;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).GetProgressAsync(1, 40, 7));
        Assert.Equal(NotManager, error.Message);
    }

    // ---------- AIINPUT-RETRY ----------

    [Fact]
    public async Task Gap_Retry_InvalidAnnotations_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        await Assert.ThrowsAsync<BadRequestException>(() => ParentService(store).RetryAsync(1, 40, 7, Retry(retryKey: "x")));
    }

    [Fact]
    public async Task Gap_Retry_UnknownRequest_ThrowsNotFound()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        await Assert.ThrowsAsync<NotFoundException>(() => ParentService(store).RetryAsync(1, 40, 999, Retry()));
    }

    [Fact]
    public async Task Gap_Retry_TopicShorterThanTwoAfterTrim_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var error = await Assert.ThrowsAsync<BadRequestException>(() => ParentService(store).RetryAsync(1, 40, 7, Retry(topic: "  a  ")));
        Assert.Equal("Topic và Lesson là bắt buộc và phải nằm trong giới hạn cho phép.", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_SpecifiedCharactersEmpty_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var error = await Assert.ThrowsAsync<BadRequestException>(() => ParentService(store).RetryAsync(1, 40, 7, Retry(characterMode: "specified")));
        Assert.Equal("Character mode 'specified' yêu cầu ít nhất một mô tả nhân vật.", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_ElevenCharacters_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var characters = Enumerable.Range(1, 11).Select(i => $"Bạn {i}").ToArray();
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            ParentService(store).RetryAsync(1, 40, 7, Retry(characterMode: "specified", characters: characters)));
        Assert.Equal("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_SpecifiedSettingBlank_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            ParentService(store).RetryAsync(1, 40, 7, Retry(settingMode: "specified", setting: " ")));
        Assert.Equal("Setting mode 'specified' yêu cầu mô tả bối cảnh.", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_CreatorAccountSuspended_ThrowsForbidden()
    {
        var store = CreatorRetryStore();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        await Assert.ThrowsAsync<ForbiddenException>(() => CreatorService(store).RetryAsync(13, 50, 8, Retry()));
    }

    [Fact]
    public async Task Gap_Retry_CreatorDraftWithInvalidAgeBand_ThrowsAudienceInvalid()
    {
        var store = CreatorRetryStore(ageBand: "5-7");
        var error = await Assert.ThrowsAsync<BadRequestException>(() => CreatorService(store).RetryAsync(13, 50, 8, Retry()));
        Assert.Equal("CREATOR_AUDIENCE_INVALID", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_CreatorPolicyMisconfigured_ThrowsPolicyInvalid()
    {
        var store = CreatorRetryStore();
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorService(store, new CreatorAuthoringOptions { GenerationMaximumLength = 0 }).RetryAsync(13, 50, 8, Retry()));
        Assert.Equal("CREATOR_GENERATION_POLICY_INVALID", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_CreatorUnsupportedLanguage_ThrowsAudienceInvalid()
    {
        var store = CreatorRetryStore();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => CreatorService(store).RetryAsync(13, 50, 8, Retry(language: "fr")));
        Assert.Equal("CREATOR_AUDIENCE_INVALID", error.Message);
    }

    [Theory]
    [InlineData(ChildContextFault.ChildSuspended)]
    [InlineData(ChildContextFault.NoLearningProfile)]
    [InlineData(ChildContextFault.ReadingLevelZero)]
    [InlineData(ChildContextFault.NoSafetyPolicy)]
    [InlineData(ChildContextFault.ConsentMissing)]
    [InlineData(ChildContextFault.ThresholdNegative)]
    [InlineData(ChildContextFault.MaxLengthZero)]
    public async Task Gap_Retry_InvalidChildContext_Throws(ChildContextFault fault)
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var expected = ApplyFault(store, fault);
        await AssertFault(() => ParentService(store).RetryAsync(1, 40, 7, Retry()), expected);
    }

    [Fact]
    public async Task Gap_Retry_LanguageNotConfiguredForChild_ThrowsBadRequest()
    {
        var store = SeedRequest(GenerationInputStatus.InputCheckFailed, null);
        var error = await Assert.ThrowsAsync<BadRequestException>(() => ParentService(store).RetryAsync(1, 40, 7, Retry(language: "en")));
        Assert.Equal("Ngôn ngữ đã chọn chưa được cấu hình cho Child Profile.", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_TargetLengthAboveMaximum_ThrowsBadRequest()
    {
        var (store, failed) = await FailedSubmissionAsync();
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            ParentService(store).RetryAsync(1, failed.StoryId, failed.RequestId, Retry(targetLength: 5000)));
        Assert.StartsWith("Target Length không được vượt Maximum Length", error.Message);
    }

    [Fact]
    public async Task Gap_Retry_AttemptReplacedWhileGuardrailRuns_ThrowsConflict()
    {
        var (store, failed) = await FailedSubmissionAsync();
        var request = store.Items<StoryGenerationRequest>().Single();
        var guardrail = new ScriptedGuardrail(_ => { request.ConcurrencyToken = "replaced-by-another-attempt"; return Allow(); });
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            ParentService(store, guardrail).RetryAsync(1, failed.StoryId, failed.RequestId, ValidRetry()));
        Assert.Equal("Kết quả của attempt cũ đã bị loại bỏ.", error.Message);
    }

    // ---------- AIINPUT-SUBMIT ----------

    /// <summary>Simulates another request with the same idempotency key committing first: this commit fails and the winner row is visible afterwards.</summary>
    [Fact]
    public async Task Gap_Submit_ConcurrentWinnerWithDifferentContent_ThrowsConflict()
    {
        var store = CreateEligibleUnitOfWork();
        store.OnCommit = () =>
        {
            store.OnCommit = null;
            store.Repository<StoryGenerationRequest>().DeleteRange(store.Items<StoryGenerationRequest>().ToArray());
            store.Seed(new StoryGenerationRequest
            {
                Id = 900, StoryId = 900, Story = new Story { Id = 900, Scope = StoryScope.Parent }, SubmittedByUserId = 1,
                IdempotencyKey = "operation-0001", InputFingerprint = "fingerprint-of-other-content", Status = GenerationInputStatus.InputAccepted
            });
            throw new InvalidOperationException("unique violation on (SubmittedByUserId, IdempotencyKey)");
        };

        var error = await Assert.ThrowsAsync<ConflictException>(() => ParentService(store).SubmitAsync(1, ValidRequest()));

        Assert.Equal("Idempotency key đã được sử dụng cho một nội dung khác.", error.Message);
    }

    /// <summary>Simulates another input request for the same creator draft committing first, under a different key.</summary>
    [Fact]
    public async Task Gap_Submit_ConcurrentActiveRequestForSameDraft_ThrowsConflict()
    {
        var store = CreatorStore();
        store.Seed(CreatorDraft(50));
        store.OnCommit = () =>
        {
            store.OnCommit = null;
            store.Repository<StoryGenerationRequest>().DeleteRange(store.Items<StoryGenerationRequest>().ToArray());
            store.Seed(new StoryGenerationRequest
            {
                Id = 901, StoryId = 50, SubmittedByUserId = 13, IdempotencyKey = "creator-other-key",
                InputFingerprint = "other", Status = GenerationInputStatus.PendingInput
            });
            throw new InvalidOperationException("unique violation on the active request of the draft");
        };

        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), existingStoryId: 50)));

        Assert.Equal("Story draft đang có một yêu cầu input hoạt động hoặc đang chờ Generate Outline.", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_SameKeyDifferentContent_ThrowsConflict()
    {
        var store = CreateEligibleUnitOfWork();
        var service = ParentService(store);
        await service.SubmitAsync(1, ValidRequest());
        var error = await Assert.ThrowsAsync<ConflictException>(() => service.SubmitAsync(1, ValidRequest(topic: "Lòng biết ơn")));
        Assert.Equal("Idempotency key đã được sử dụng cho một nội dung khác.", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_NegativeTargetLength_ThrowsBadRequest()
    {
        var store = CreatorStore();
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), targetLength: -1)));
        Assert.Equal("Target Length phải từ 0 đến 10000; 0 dùng độ dài theo nhóm tuổi.", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_ElevenCharacters_ThrowsBadRequest()
    {
        var store = CreateEligibleUnitOfWork();
        var characters = Enumerable.Range(1, 11).Select(i => $"Bạn {i}").ToArray();
        var error = await Assert.ThrowsAsync<BadRequestException>(() =>
            ParentService(store).SubmitAsync(1, With(ValidRequest(), characterMode: "specified", characters: characters)));
        Assert.Equal("Tối đa 10 nhân vật, mỗi nhân vật tối đa 500 ký tự.", error.Message);
        Assert.Empty(store.Items<Story>());
    }

    [Fact]
    public async Task Gap_Submit_CreatorAccountSuspended_ThrowsForbidden()
    {
        var store = CreatorStore();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        await Assert.ThrowsAsync<ForbiddenException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2))));
    }

    [Fact]
    public async Task Gap_Submit_CreatorAudienceAgeBandInvalid_ThrowsAudienceInvalid()
    {
        var store = CreatorStore();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("5-7", 2))));
        Assert.Equal("CREATOR_AUDIENCE_INVALID", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_CreatorPolicyMisconfigured_ThrowsPolicyInvalid()
    {
        var store = CreatorStore();
        var error = await Assert.ThrowsAsync<ConflictException>(() =>
            CreatorService(store, new CreatorAuthoringOptions { GenerationMaximumLength = 0 }).SubmitAsync(13, CreatorSubmit(new("6-8", 2))));
        Assert.Equal("CREATOR_GENERATION_POLICY_INVALID", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_CreatorUnsupportedLanguage_ThrowsAudienceInvalid()
    {
        var store = CreatorStore();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), language: "fr")));
        Assert.Equal("CREATOR_AUDIENCE_INVALID", error.Message);
    }

    [Theory]
    [InlineData(ChildContextFault.ChildSuspended)]
    [InlineData(ChildContextFault.NoLearningProfile)]
    [InlineData(ChildContextFault.ReadingLevelZero)]
    [InlineData(ChildContextFault.NoSafetyPolicy)]
    [InlineData(ChildContextFault.ConsentMissing)]
    [InlineData(ChildContextFault.ThresholdNegative)]
    [InlineData(ChildContextFault.MaxLengthZero)]
    public async Task Gap_Submit_InvalidChildContext_Throws(ChildContextFault fault)
    {
        var store = CreateEligibleUnitOfWork();
        var expected = ApplyFault(store, fault);
        await AssertFault(() => ParentService(store).SubmitAsync(1, ValidRequest()), expected);
        Assert.Empty(store.Items<Story>());
    }

    [Fact]
    public async Task Gap_Submit_UnknownUser_ThrowsForbidden()
    {
        var store = CreateEligibleUnitOfWork();
        await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).SubmitAsync(999, ValidRequest()));
    }

    [Fact]
    public async Task Gap_Submit_SuspendedAccount_ThrowsForbidden()
    {
        var store = CreateEligibleUnitOfWork();
        store.Items<UserAccount>().Single().Status = AccountStatus.Suspended;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).SubmitAsync(1, ValidRequest()));
        Assert.Equal("Tài khoản không đủ điều kiện tạo truyện cho Child Profile.", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_CallerDoesNotOwnTheChild_ThrowsForbidden()
    {
        var store = CreateEligibleUnitOfWork();
        store.Seed(new UserAccount { Id = 2, Role = UserRole.User, Status = AccountStatus.Active });
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).SubmitAsync(2, ValidRequest()));
        Assert.Equal(NotManager, error.Message);
    }

    [Fact]
    public async Task Gap_Submit_ChildProfileDeleted_ThrowsForbidden()
    {
        var store = CreateEligibleUnitOfWork();
        store.Items<ChildProfile>().Single().Status = ChildProfileStatus.Deleted;
        var error = await Assert.ThrowsAsync<ForbiddenException>(() => ParentService(store).SubmitAsync(1, ValidRequest()));
        Assert.Equal(NotManager, error.Message);
    }

    [Fact]
    public async Task Gap_Submit_TargetLengthAboveMaximum_ThrowsBadRequest()
    {
        var store = CreateEligibleUnitOfWork();
        var error = await Assert.ThrowsAsync<BadRequestException>(() => ParentService(store).SubmitAsync(1, ValidRequest(targetLength: 5000)));
        Assert.StartsWith("Target Length không được vượt Maximum Length", error.Message);
    }

    [Fact]
    public async Task Gap_Submit_CreatorDraftUnknown_ThrowsNotFound()
    {
        var store = CreatorStore();
        await Assert.ThrowsAsync<NotFoundException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), existingStoryId: 999)));
    }

    [Fact]
    public async Task Gap_Submit_CreatorDraftOfAnotherAuthor_ThrowsNotFound()
    {
        var store = CreatorStore();
        store.Seed(new UserAccount { Id = 14, Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        var draft = CreatorDraft(51);
        draft.AuthorUserId = 14;
        store.Seed(draft);
        await Assert.ThrowsAsync<NotFoundException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), existingStoryId: 51)));
    }

    [Fact]
    public async Task Gap_Submit_CreatorStoryNotDraft_ThrowsDraftRequired()
    {
        var store = CreatorStore();
        store.Seed(CreatorDraft(52, StoryStatus.OutlineReview));
        var error = await Assert.ThrowsAsync<ConflictException>(() => CreatorService(store).SubmitAsync(13, CreatorSubmit(new("6-8", 2), existingStoryId: 52)));
        Assert.Equal("AI_STORY_DRAFT_REQUIRED", error.Message);
    }

    // ---------- AIINPUT-SUBMIT-CREATOR ----------

    [Fact]
    public async Task Gap_SubmitCreator_InvalidAnnotations_ThrowsBadRequest()
    {
        var store = CreatorStore();
        await Assert.ThrowsAsync<BadRequestException>(() => CreatorService(store).SubmitCreatorAsync(13, CreatorRequest(ageBand: "5-7")));
        Assert.Empty(store.Items<Story>());
    }
}
