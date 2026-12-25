using System.Reflection;
using Moq;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Api.Controllers;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.AccessControl;
using StoryPlatform.Application.Features.AuditLogs.Interfaces;
using StoryPlatform.Application.Features.Moderation.DTOs;
using StoryPlatform.Application.Features.Moderation.Services;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Moderation;

public sealed class StoryIdeaReuseServiceTests
{
    private const int ModeratorId = 11;
    private const int OtherModeratorId = 12;
    private const int AdminId = 1;
    private const int CreatorId = 20;

    private readonly InMemoryUow _uow = new();
    private readonly Mock<IAuditLogWriter> _audit = new();
    private readonly StoryIdeaReuseService _sut;

    public StoryIdeaReuseServiceTests()
    {
        _uow.Add(new UserAccount { Id = ModeratorId, Username = "mod1", FullName = "Nguyễn Lan", Role = UserRole.Moderator, Status = AccountStatus.Active });
        _uow.Add(new UserAccount { Id = OtherModeratorId, Username = "mod2", FullName = "Trần Minh", Role = UserRole.Moderator, Status = AccountStatus.Active });
        _uow.Add(new UserAccount { Id = AdminId, Username = "admin1", FullName = "Admin", Role = UserRole.Administrator, Status = AccountStatus.Active });
        _uow.Add(new UserAccount { Id = CreatorId, Username = "creator1", FullName = "Tác giả A", Role = UserRole.ContentCreator, Status = AccountStatus.Active });
        _sut = new StoryIdeaReuseService(_uow, _audit.Object);
    }

    private Story SeedLockedStory(
        int storyId,
        int authorId = CreatorId,
        StorySource source = StorySource.Ai,
        StoryModerationOutcome outcome = StoryModerationOutcome.RemoveAndLock,
        string? violatedPartsJson = "[\"cover\"]",
        bool withSavedInput = true)
    {
        var story = new Story
        {
            Id = storyId,
            Title = $"Truyện #{storyId}",
            Scope = StoryScope.Creator,
            Source = source,
            AuthorUserId = authorId,
            Status = StoryStatus.Rejected,
            IsPublished = false,
            ArchivedAt = DateTime.UtcNow.AddDays(-2),
            ArchivedReason = ArchivedReason.Inappropriate,
            ModerationOutcome = outcome,
            ViolatedPartsJson = violatedPartsJson,
            ModerationTargetVersionId = storyId * 10
        };
        _uow.Add(story);
        _uow.Add(new StoryVersion
        {
            Id = storyId * 10,
            StoryId = storyId,
            VersionNo = 2,
            IsCurrent = true,
            Title = story.Title ?? "Title"
        });
        _uow.Add(new ModerationItem
        {
            Id = storyId * 100,
            StoryId = storyId,
            StoryVersionId = storyId * 10,
            TargetVersionId = storyId * 10,
            ItemType = ModerationItemType.ContentReport,
            Status = ModerationItemStatus.Archived,
            DecidedByUserId = OtherModeratorId,
            DecidedAt = DateTime.UtcNow.AddDays(-2),
            DecisionOutcome = "RemoveAndLock",
            ViolatedPartsJson = violatedPartsJson,
            DecisionReason = "Vi phạm ảnh bìa"
        });
        if (withSavedInput)
        {
            _uow.Add(new StoryGenerationRequest
            {
                Id = storyId * 1000,
                StoryId = storyId,
                SubmittedByUserId = authorId,
                Status = GenerationInputStatus.InputAccepted,
                AcceptedInputJson = "{\"topic\":\"Chú thỏ thông minh\",\"genre\":\"fable\",\"characterMode\":\"specified\",\"characters\":[\"Thỏ\"],\"settingMode\":\"specified\",\"setting\":\"Khu rừng\",\"lesson\":\"Kiên trì\",\"vocabularyLevel\":\"level_2\",\"language\":\"vi\",\"targetLength\":300}"
            });
        }
        return story;
    }

    [Fact]
    public async Task ListRemovalRecordsAsync_FiltersLockedCreatorStories_BySavedInputAndIdeaReuseAllowed()
    {
        var s1 = SeedLockedStory(10, withSavedInput: true);
        s1.IdeaReuseAllowed = true;
        SeedLockedStory(11, withSavedInput: true);
        SeedLockedStory(12, source: StorySource.Manual, withSavedInput: false);
        // Non-locked self-rejected draft must NOT appear
        _uow.Add(new Story
        {
            Id = 13,
            Title = "Self rejected",
            Scope = StoryScope.Creator,
            Source = StorySource.Ai,
            AuthorUserId = CreatorId,
            Status = StoryStatus.Rejected
        });

        var all = await _sut.ListRemovalRecordsAsync(ModeratorId, 1, 20);
        Assert.Equal(3, all.TotalCount);
        Assert.DoesNotContain(all.Items, x => x.StoryId == 13);
        Assert.Equal(1, all.Items.First(x => x.StoryId == 10).TargetVersionNo); // chưa từng công khai

        var onlySaved = await _sut.ListRemovalRecordsAsync(ModeratorId, 1, 20, hasSavedInput: true);
        Assert.Equal([11, 10], onlySaved.Items.Select(x => x.StoryId).OrderByDescending(x => x).ToArray());

        var onlyAllowed = await _sut.ListRemovalRecordsAsync(ModeratorId, 1, 20, ideaReuseAllowed: true);
        Assert.Equal(10, Assert.Single(onlyAllowed.Items).StoryId);
    }

    [Fact]
    public async Task ReviewSavedInputAsync_CoverOnlyViolation_AllowsReuseWhenBothChecksPass_AndKeepsStoryLocked()
    {
        var story = SeedLockedStory(10, violatedPartsJson: "[\"cover\",\"illustration\",\"audio\"]");

        var result = await _sut.ReviewSavedInputAsync(ModeratorId, story.Id, new ReviewSavedInputRequestDto
        {
            NoCopyrightInfringement = true,
            NoBlockedSensitiveContent = true,
            AllowReuse = true,
            Reason = "Ý tưởng gốc sạch, chỉ vi phạm ảnh bìa."
        });

        Assert.True(result.IsAllowed);
        Assert.Equal(ModeratorId, result.ReviewerUserId);
        Assert.Equal("Nguyễn Lan", result.ReviewerName);
        Assert.True(story.IdeaReuseAllowed);
        Assert.Equal(result.ReviewId, story.LatestIdeaReuseReviewId);
        // Source story MUST stay RemoveAndLock
        Assert.Equal(StoryStatus.Rejected, story.Status);
        Assert.False(story.IsPublished);
        Assert.NotNull(story.ArchivedAt);
        Assert.Equal(StoryModerationOutcome.RemoveAndLock, story.ModerationOutcome);

        var detail = await _sut.GetSavedInputReviewAsync(ModeratorId, story.Id);
        Assert.True(detail.StoryLocked);
        Assert.True(detail.HasSavedInput);
        Assert.Equal("Chú thỏ thông minh", detail.SavedInput!.Topic);
        Assert.Single(detail.History);
        _audit.Verify(a => a.LogAsync(ModeratorId, "StoryIdeaReuseReviewed", nameof(StoryIdeaReuseReview),
            result.ReviewId, It.IsAny<object?>(), It.IsAny<object?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReviewSavedInputAsync_LegacyRemovedStory_CanToggleAllowReuseOnAndOff_WhileStayingLocked()
    {
        var story = SeedLockedStory(20, outcome: StoryModerationOutcome.None, violatedPartsJson: null);

        var allow = await _sut.ReviewSavedInputAsync(ModeratorId, story.Id, new ReviewSavedInputRequestDto
        {
            NoCopyrightInfringement = true,
            NoBlockedSensitiveContent = true,
            AllowReuse = true,
            Reason = "Rà soát lại hồ sơ cũ: ý tưởng an toàn."
        });
        Assert.True(allow.IsAllowed);
        Assert.True(story.IdeaReuseAllowed);

        var revoke = await _sut.ReviewSavedInputAsync(OtherModeratorId, story.Id, new ReviewSavedInputRequestDto
        {
            NoCopyrightInfringement = false,
            NoBlockedSensitiveContent = true,
            AllowReuse = false,
            Reason = "Phát hiện trùng cốt truyện bản quyền."
        });
        Assert.False(revoke.IsAllowed);
        Assert.False(story.IdeaReuseAllowed);
        Assert.Equal(revoke.ReviewId, story.LatestIdeaReuseReviewId);
        Assert.NotNull(story.ArchivedAt);
        Assert.Equal(StoryStatus.Rejected, story.Status);

        var detail = await _sut.GetSavedInputReviewAsync(ModeratorId, story.Id);
        Assert.Equal(2, detail.History.Count);
        Assert.False(detail.CurrentReview!.IsAllowed);
    }

    [Fact]
    public async Task ReviewSavedInputAsync_InputViolatedOrUncheckedOrMissingInput_IsRejected()
    {
        var inputViolated = SeedLockedStory(30, violatedPartsJson: "[\"input\",\"content\"]");
        var exInput = await Assert.ThrowsAsync<ConflictException>(() => _sut.ReviewSavedInputAsync(ModeratorId, inputViolated.Id,
            new ReviewSavedInputRequestDto
            {
                NoCopyrightInfringement = true,
                NoBlockedSensitiveContent = true,
                AllowReuse = true,
                Reason = "Thử bật"
            }));
        Assert.Equal("IDEA_REUSE_INPUT_VIOLATED", exInput.ErrorCode);

        var coverOnly = SeedLockedStory(31, violatedPartsJson: "[\"cover\"]");
        var exCheck = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ReviewSavedInputAsync(ModeratorId, coverOnly.Id,
            new ReviewSavedInputRequestDto
            {
                NoCopyrightInfringement = true,
                NoBlockedSensitiveContent = false,
                AllowReuse = true,
                Reason = "Chưa tick đủ"
            }));
        Assert.Equal("IDEA_REUSE_CHECK_REQUIRED", exCheck.Message);

        var noInput = SeedLockedStory(32, source: StorySource.Manual, withSavedInput: false);
        var exMissing = await Assert.ThrowsAsync<ConflictException>(() => _sut.ReviewSavedInputAsync(ModeratorId, noInput.Id,
            new ReviewSavedInputRequestDto
            {
                NoCopyrightInfringement = true,
                NoBlockedSensitiveContent = true,
                AllowReuse = true,
                Reason = "Không có input"
            }));
        Assert.Equal("SAVED_INPUT_MISSING", exMissing.ErrorCode);
    }

    [Fact]
    public async Task SavedInputReview_StoryNotRemovedAndLocked_SaysSoWithItsOwnCode()
    {
        _uow.Add(new Story
        {
            Id = 40, Title = "Truyện đang công khai", Scope = StoryScope.Creator, Source = StorySource.Ai,
            AuthorUserId = CreatorId, Status = StoryStatus.Ready, IsPublished = true,
            ModerationOutcome = StoryModerationOutcome.Approved
        });

        var read = await Assert.ThrowsAsync<BadRequestException>(() => _sut.GetSavedInputReviewAsync(ModeratorId, 40));
        var write = await Assert.ThrowsAsync<BadRequestException>(() => _sut.ReviewSavedInputAsync(ModeratorId, 40,
            new ReviewSavedInputRequestDto { Reason = "Thử đánh giá sớm" }));

        // Giao diện dựa vào mã này để hiện hướng dẫn thay cho lỗi đỏ.
        Assert.Equal("IDEA_REUSE_STORY_NOT_LOCKED", read.ErrorCode);
        Assert.Equal("IDEA_REUSE_STORY_NOT_LOCKED", write.ErrorCode);
        Assert.Contains("chưa bị gỡ và khóa", UserFacingMessages.Translate(read.Message));
    }

    [Fact]
    public async Task ReviewSavedInputAsync_EnforcesNotOwnContent_AndModeratorOnlyPermission()
    {
        var ownStory = SeedLockedStory(40, authorId: ModeratorId);
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ReviewSavedInputAsync(ModeratorId, ownStory.Id,
            new ReviewSavedInputRequestDto
            {
                NoCopyrightInfringement = true,
                NoBlockedSensitiveContent = true,
                AllowReuse = true,
                Reason = "Tự duyệt"
            }));

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListRemovalRecordsAsync(CreatorId));
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListRemovalRecordsAsync(AdminId));

        var attr = typeof(ModerationRemovalRecordsController).GetCustomAttribute<HasPermissionAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(Permissions.Moderation.ReportReview, attr!.Permission);
    }

    private sealed class InMemoryUow : IUnitOfWork
    {
        private readonly Dictionary<Type, object> _repos = new();
        public IGenericRepository<T> Repository<T>() where T : class
        {
            if (!_repos.TryGetValue(typeof(T), out var repo))
            {
                repo = new MemRepo<T>();
                _repos[typeof(T)] = repo;
            }
            return (IGenericRepository<T>)repo;
        }
        public void Add<T>(T item) where T : class => ((MemRepo<T>)Repository<T>()).Items.Add(item);
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AcquireTransactionLockAsync(int resourceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CommitTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MemRepo<T> : IGenericRepository<T> where T : class
    {
        public List<T> Items { get; } = [];
        public Task<T?> GetByIdAsync(object id, CancellationToken ct = default) =>
            Task.FromResult(Items.FirstOrDefault(x => x is BaseEntity b && b.Id == Convert.ToInt32(id)));
        public Task<IReadOnlyList<T>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<T>>(Items);
        public Task<IReadOnlyList<T>> FindAsync(System.Linq.Expressions.Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<T>>(Items.Where(predicate.Compile()).ToArray());
        public Task<T?> FirstOrDefaultAsync(System.Linq.Expressions.Expression<Func<T, bool>> predicate, string? includeProperties = null, CancellationToken ct = default) =>
            Task.FromResult(Items.FirstOrDefault(predicate.Compile()));
        public Task<(IReadOnlyList<T> Items, int TotalCount)> GetPagedAsync(int pageIndex, int pageSize, System.Linq.Expressions.Expression<Func<T, bool>>? filter = null, Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null, string? includeProperties = null, CancellationToken ct = default)
        {
            var q = Items.AsQueryable();
            if (filter != null) q = q.Where(filter);
            if (orderBy != null) q = orderBy(q);
            var arr = q.ToArray();
            return Task.FromResult(((IReadOnlyList<T>)arr.Skip((pageIndex - 1) * pageSize).Take(pageSize).ToArray(), arr.Length));
        }
        public Task<T> AddAsync(T entity, CancellationToken ct = default)
        {
            if (entity is BaseEntity b && b.Id == 0) b.Id = Items.OfType<BaseEntity>().Select(x => x.Id).DefaultIfEmpty().Max() + 1;
            Items.Add(entity);
            return Task.FromResult(entity);
        }
        public Task AddRangeAsync(IEnumerable<T> entities, CancellationToken ct = default) { foreach (var e in entities) Items.Add(e); return Task.CompletedTask; }
        public void Update(T entity) { }
        public void Delete(T entity) => Items.Remove(entity);
        public void DeleteRange(IEnumerable<T> entities) { foreach (var e in entities.ToArray()) Items.Remove(e); }
        public Task<int> CountAsync(System.Linq.Expressions.Expression<Func<T, bool>>? predicate = null, CancellationToken ct = default) =>
            Task.FromResult(predicate == null ? Items.Count : Items.Count(predicate.Compile()));
        public Task<bool> ExistsAsync(System.Linq.Expressions.Expression<Func<T, bool>> predicate, CancellationToken ct = default) =>
            Task.FromResult(Items.Any(predicate.Compile()));
        public IQueryable<T> Query() => Items.AsQueryable();
    }
}
