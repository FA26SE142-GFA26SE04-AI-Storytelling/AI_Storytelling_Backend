using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>
/// Loại tương tác đã bỏ, để bước kiểm tra đủ bộ không đòi và bước tạo bù không tạo lại loại đó. Người tạo bỏ ở hai nơi:
/// - bước media, khi tranh hoặc âm thanh của nó không tạo được: ghi ở job media của bản truyện, không khôi phục;
/// - bước duyệt: ghi ở StoryAuthoringOperation, mỗi bản truyện một dòng, kèm id các tương tác bị ẩn để khôi phục đúng nội dung cũ.
/// Bước tạo học liệu cũng ghi vào dòng của bước duyệt khi AI viết không đạt một loại, để người duyệt thấy và khôi phục được.
/// </summary>
public static class ListeningSkips
{
    private const string Property = "skippedListening";
    private const string ReviewKind = "listening-skips";
    private static readonly JsonSerializerOptions ReviewJson =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Một loại đang bỏ ở bước duyệt. InteractionIds rỗng = lúc bỏ loại này chưa có nội dung. BySystem = AI viết không đạt nên hệ thống tự bỏ.</summary>
    public sealed record ReviewSkip(int Age, ListeningInteractionType Type, IReadOnlyList<int> InteractionIds, bool BySystem = false);

    /// <summary>Mọi loại đã bỏ của bản truyện, ở cả bước duyệt lẫn bước media.</summary>
    public static async Task<IReadOnlySet<(int Age, ListeningInteractionType Type)>> LoadAsync(IUnitOfWork uow, int versionId, CancellationToken ct)
    {
        var skipped = (await uow.Repository<StoryGenerationJob>().FindAsync(x => x.StoryVersionId == versionId && !x.IsDeleted &&
            x.Operation == GenerationJobOperation.GenerateMediaPackage && x.ParentStoryPackageId == null, cancellationToken: ct))
            .SelectMany(Read).ToHashSet();
        skipped.UnionWith((await LoadReviewAsync(uow, versionId, ct)).Select(x => (x.Age, x.Type)));
        return skipped;
    }

    public static async Task<IReadOnlyList<ReviewSkip>> LoadReviewAsync(IUnitOfWork uow, int versionId, CancellationToken ct) =>
        await FindReviewAsync(uow, versionId, ct) is { } receipt
            ? JsonSerializer.Deserialize<ReviewSkip[]>(receipt.OperationResponseJson, ReviewJson) ?? []
            : [];

    public static async Task<bool> IsReviewSkippedAsync(IUnitOfWork uow, int versionId, int age, ListeningInteractionType type, CancellationToken ct) =>
        (await LoadReviewAsync(uow, versionId, ct)).Any(x => x.Age == age && x.Type == type);

    /// <summary>Ẩn mọi tương tác của loại này và ghi lại lựa chọn. Người gọi đã khóa truyện và kiểm quyền; người gọi lo SaveChanges cuối.</summary>
    public static async Task SkipAsync(IUnitOfWork uow, ListeningInteractionGenerator listening, int storyId, int versionId, int userId,
        int age, ListeningInteractionType type, CancellationToken ct, bool bySystem = false)
    {
        var rows = (await listening.LoadSavedAsync(versionId, ct, targetAge: age)).Where(x => x.Type == type).OrderBy(x => x.Id).ToArray();
        var skips = await LoadReviewAsync(uow, versionId, ct);
        if (rows.Length == 0 && skips.Any(x => x.Age == age && x.Type == type)) return;
        // Xóa mềm dòng và lựa chọn, tắt media gắn với chúng; không thêm dòng mới.
        await listening.ReplaceAsync(versionId, type, [], ct, targetAge: age);
        await SaveReviewAsync(uow, storyId, versionId, userId,
            [.. skips.Where(x => x.Age != age || x.Type != type), new(age, type, rows.Select(x => x.Id).ToArray(), bySystem)], ct);
    }

    /// <summary>Hiện lại đúng các tương tác đã ẩn. Loại lúc bỏ chưa có nội dung thì quay về trạng thái còn thiếu.</summary>
    public static async Task RestoreAsync(IUnitOfWork uow, int storyId, int versionId, int userId,
        int age, ListeningInteractionType type, CancellationToken ct)
    {
        var skips = await LoadReviewAsync(uow, versionId, ct);
        if (skips.FirstOrDefault(x => x.Age == age && x.Type == type) is not { } skip) return;
        // Đã có dòng đang dùng (một job tạo xong sau khi bỏ) thì giữ dòng đó, không để hai bộ cùng hiện.
        if (!await uow.Repository<ListeningInteraction>().ExistsAsync(x => x.StoryVersionId == versionId && x.ParentStoryPackageId == null &&
                x.TargetAge == age && x.Type == type && !x.IsDeleted, ct))
        {
            var (rows, options) = await LoadHiddenAsync(uow, [skip], ct);
            foreach (var row in rows)
            {
                row.IsDeleted = false;
                uow.Repository<ListeningInteraction>().Update(row);
            }
            foreach (var option in options)
            {
                option.IsDeleted = false;
                uow.Repository<ListeningInteractionOption>().Update(option);
            }
        }
        await SaveReviewAsync(uow, storyId, versionId, userId, skips.Where(x => x != skip).ToArray(), ct);
    }

    /// <summary>Các tương tác đang ẩn và lựa chọn của chúng, để khôi phục hoặc chép sang bản truyện mới.</summary>
    public static async Task<(IReadOnlyList<ListeningInteraction> Rows, IReadOnlyList<ListeningInteractionOption> Options)> LoadHiddenAsync(
        IUnitOfWork uow, IReadOnlyList<ReviewSkip> skips, CancellationToken ct)
    {
        var ids = skips.SelectMany(x => x.InteractionIds).ToList();
        if (ids.Count == 0) return ([], []);
        var (rows, _) = await uow.Repository<ListeningInteraction>().GetPagedIncludingDeletedAsync(
            1, ids.Count, x => ids.Contains(x.Id) && x.IsDeleted, q => q.OrderBy(x => x.Id), ct);
        // Lựa chọn chỉ bị xóa mềm cùng tương tác của nó nên lấy hết.
        var (options, _) = await uow.Repository<ListeningInteractionOption>().GetPagedIncludingDeletedAsync(
            1, int.MaxValue, x => ids.Contains(x.ListeningInteractionId) && x.IsDeleted, q => q.OrderBy(x => x.Id), ct);
        return (rows, options);
    }

    /// <summary>Bản truyện mới giữ lựa chọn bỏ của bản cũ; <paramref name="newIds"/> nối tương tác ẩn của bản cũ với bản chép.</summary>
    public static Task CopyReviewAsync(IUnitOfWork uow, IReadOnlyList<ReviewSkip> skips, int storyId, int versionId, int userId,
        IReadOnlyDictionary<int, int> newIds, CancellationToken ct) =>
        skips.Count == 0
            ? Task.CompletedTask
            : SaveReviewAsync(uow, storyId, versionId, userId, skips.Select(x => x with
                { InteractionIds = x.InteractionIds.Where(newIds.ContainsKey).Select(id => newIds[id]).ToArray() }).ToArray(), ct);

    private static Task<StoryAuthoringOperation?> FindReviewAsync(IUnitOfWork uow, int versionId, CancellationToken ct) =>
        uow.Repository<StoryAuthoringOperation>().FirstOrDefaultAsync(
            x => x.StoryVersionId == versionId && x.Kind == ReviewKind && !x.IsDeleted, cancellationToken: ct);

    private static async Task SaveReviewAsync(IUnitOfWork uow, int storyId, int versionId, int userId, IReadOnlyList<ReviewSkip> skips, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(skips, ReviewJson);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var repo = uow.Repository<StoryAuthoringOperation>();
        if (await FindReviewAsync(uow, versionId, ct) is { } receipt)
        {
            receipt.ActorUserId = userId;
            receipt.RequestHash = hash;
            receipt.OperationResponseJson = json;
            repo.Update(receipt);
        }
        else
            await repo.AddAsync(new StoryAuthoringOperation
            {
                StoryId = storyId, StoryVersionId = versionId, ActorUserId = userId, Kind = ReviewKind,
                OperationId = $"{ReviewKind}:{versionId}", RequestHash = hash, OperationResponseJson = json
            }, ct);
        await uow.SaveChangesAsync(ct);
    }

    internal static void Add(StoryGenerationJob media, int age, ListeningInteractionType type)
    {
        var root = Parse(media.GenerationMetadataJson) ?? new JsonObject();
        if (root[Property] is not JsonArray skipped) root[Property] = skipped = new JsonArray();
        skipped.Add($"{age}:{type}");
        media.GenerationMetadataJson = root.ToJsonString();
    }

    private static IEnumerable<(int Age, ListeningInteractionType Type)> Read(StoryGenerationJob media)
    {
        if (Parse(media.GenerationMetadataJson)?[Property] is not JsonArray skipped) yield break;
        foreach (var item in skipped)
            if (item is JsonValue value && value.TryGetValue<string>(out var text) && text.Split(':') is [var age, var type] &&
                int.TryParse(age, out var targetAge) && Enum.TryParse<ListeningInteractionType>(type, out var skippedType))
                yield return (targetAge, skippedType);
    }

    private static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
