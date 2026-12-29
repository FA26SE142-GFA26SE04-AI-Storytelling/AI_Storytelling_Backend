using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Services;
using StoryPlatform.Application.Features.ParentAuthoring;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using Xunit;

namespace StoryPlatform.UnitTests;

/// <summary>Chạy với UnitOfWork thật: kho giả không kiểm tra ConcurrencyToken nên không thấy lỗi 409 khi mở lại.</summary>
public sealed class ParentStoryReopenPersistenceTests
{
    [Theory]
    [InlineData(GenerationJobStatus.Pending)]
    [InlineData(GenerationJobStatus.Processing)]
    public async Task Reopen_cancels_active_package_job(GenerationJobStatus active)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        // SQLite không có khóa của PostgreSQL; test chỉ có một kết nối nên khóa rỗng là đủ.
        connection.CreateFunction("pg_advisory_xact_lock", (long _) => 0);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var db = new Db(options);
        await db.Database.EnsureCreatedAsync();
        await SeedAsync(db, active);
        var uow = new UnitOfWork(db);
        var service = new ParentStoryPackageService(uow, new ChildProfileAccessGuard(uow));

        var result = await service.ReopenAsync(1, 1,
            new() { OperationId = "reopen", RevisionToken = "story-token", BaseVersionId = 10 }, default);

        Assert.False(result.IsFinalized);
        db.ChangeTracker.Clear();
        var jobs = await db.StoryGenerationJobs.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal([GenerationJobStatus.Cancelled, GenerationJobStatus.Completed], jobs.Select(x => x.Status));
        // Mã phiên phải đổi để worker đang giữ mã cũ không ghi đè được job đã hủy; job đã xong giữ nguyên.
        Assert.NotEqual("active-token", jobs[0].ConcurrencyToken);
        Assert.Equal("done-token", jobs[1].ConcurrencyToken);
        Assert.Equal("Stale", (await db.Set<ParentStoryPackage>().AsNoTracking().SingleAsync()).Status);
        Assert.NotEqual("story-token", (await db.Stories.AsNoTracking().SingleAsync()).AuthoringRevisionToken);
    }

    private static async Task SeedAsync(ApplicationDbContext db, GenerationJobStatus active)
    {
        db.Users.Add(new() { Id = 1, Role = UserRole.User, Status = AccountStatus.Active });
        db.Stories.Add(new() { Id = 1, AuthorUserId = 1, Scope = StoryScope.Parent, Source = StorySource.Manual, CreateOperationId = "create", AuthoringRevisionToken = "story-token" });
        db.StoryVersions.Add(new() { Id = 10, StoryId = 1, IsCurrent = true, Title = "Tom", Content = "Tom has a dog." });
        db.Set<ParentStoryPackage>().Add(new() { Id = 20, StoryId = 1, StoryVersionId = 10, ChildProfileId = 3, CreatedByUserId = 1,
            Revision = 1, Status = "Generating", ConcurrencyToken = "package-token" });
        db.StoryGenerationJobs.AddRange(
            new() { Id = 30, StoryId = 1, StoryVersionId = 10, ParentStoryPackageId = 20, RequestedByUserId = 1,
                Operation = GenerationJobOperation.GenerateMediaPackage, Status = active, ConcurrencyToken = "active-token" },
            new() { Id = 31, StoryId = 1, StoryVersionId = 10, ParentStoryPackageId = 20, RequestedByUserId = 1,
                Operation = GenerationJobOperation.BuildParentPackage, Status = GenerationJobStatus.Completed, ConcurrencyToken = "done-token" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private sealed class Db(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder b)
        {
            Type[] types = [typeof(UserAccount), typeof(Story), typeof(StoryVersion), typeof(StoryGenerationJob), typeof(ParentStoryPackage),
                typeof(ParentStoryOperation), typeof(StoryAuthoringOperation), typeof(StoryGenerationRequest), typeof(StoryAssistanceTask),
                typeof(ParentOutlineExpansion)];
            foreach (var type in types)
                foreach (var p in type.GetProperties().Where(p => typeof(BaseEntity).IsAssignableFrom(p.PropertyType) ||
                    p.PropertyType.IsGenericType && p.PropertyType.GetGenericArguments().Any(t => typeof(BaseEntity).IsAssignableFrom(t))))
                    b.Entity(type).Ignore(p.Name);
            foreach (var type in b.Model.GetEntityTypes().Select(x => x.ClrType).ToArray())
                if (!types.Contains(type)) b.Ignore(type);
            foreach (var type in types) b.Entity(type).HasKey("Id");
            b.Entity<StoryGenerationJob>().Property(x => x.ConcurrencyToken).IsConcurrencyToken();
            b.Entity<ParentStoryPackage>().Property(x => x.ConcurrencyToken).IsConcurrencyToken();
            b.Entity<Story>().Property(x => x.AuthoringRevisionToken).IsConcurrencyToken();
            new StoryPlatform.Infrastructure.Persistence.Configurations.StoryVersionConfiguration().Configure(b.Entity<StoryVersion>());
        }
    }
}
