using Microsoft.Extensions.Logging;
using SkiaSharp;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Google giới hạn số LẦN GỌI vẽ chứ không giới hạn số hình trong một ảnh. Các ảnh cùng truyện được xin vẽ gần như cùng lúc
/// sẽ vẽ chung một tấm lưới vuông (2x2 hoặc 3x3) rồi cắt trả về từng ảnh. Mỗi ảnh vẫn được kiểm tra riêng.
/// Tấm bị sai lưới hoặc bị từ chối thì vẽ từng ảnh như bình thường. Các ảnh phải vẽ lại cũng gom chung với nhau.
/// Nhóm lẻ (tới 3 ảnh) và ảnh vẽ riêng thử model nhanh trước vì hạn mức của nó tách khỏi model chính; model nhanh bận hoặc lỗi
/// thì dùng model chính.
/// </summary>
internal sealed class ImageSheetProvider(IImageGenerationProvider inner, TimeSpan quiet,
    IImageGenerationProvider? fast = null, ILogger? logger = null, TimeProvider? clock = null) : IImageGenerationProvider
{
    private const int MaxPanels = 9;
    private const int MaxAlone = 5;
    // Model nhanh chỉ nhận khoảng 3 lượt liền nhau rồi từ chối.
    private const int MaxFast = 3;
    private static readonly TimeSpan MaxGathering = TimeSpan.FromSeconds(3);
    // Mỗi ảnh chỉ có một khoảng thời gian chờ nhà cung cấp; phải chừa phần cho vẽ riêng khi tấm không dùng được.
    private static readonly TimeSpan SheetBudget = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan AloneWait = TimeSpan.FromSeconds(20);
    // Google từ chối trong khoảng một giây; lâu hơn nghĩa là đang vẽ.
    private static readonly TimeSpan FastAnswer = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _alone = new(MaxAlone, MaxAlone);
    private readonly object _sync = new();
    private readonly Dictionary<(int VersionId, bool Listening, bool Redraw), Gathering> _gatherings = [];

    private sealed class Waiting(SceneSpecification specification)
    {
        public SceneSpecification Specification { get; } = specification;
        /// <summary>Null là phải vẽ riêng.</summary>
        public TaskCompletionSource<GeneratedMedia?> Panel { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Gathering
    {
        public List<Waiting> Members { get; } = [];
        public int Alive { get; set; }
        public long LastArrival { get; set; }
        public CancellationTokenSource Abandoned { get; } = new();
    }

    public async Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (specification.DrawAlone) return await DrawAloneAsync(specification, cancellationToken);

        var key = (specification.StoryVersionId, specification.IsListeningImage, !string.IsNullOrWhiteSpace(specification.PromptFeedback));
        var waiting = new Waiting(specification);
        Gathering? gathering;
        lock (_sync)
        {
            var first = !_gatherings.TryGetValue(key, out gathering);
            if (first) _gatherings[key] = gathering = new Gathering();
            gathering!.Members.Add(waiting);
            gathering.Alive++;
            gathering.LastArrival = _clock.GetTimestamp();
            // Chạy trong ngữ cảnh của ảnh đầu tiên để chi phí vẫn ghi đúng truyện.
            if (first) _ = DrawTogetherAsync(key, gathering);
        }
        GeneratedMedia? panel;
        try { panel = await waiting.Panel.Task.WaitAsync(cancellationToken); }
        finally
        {
            lock (_sync)
                if (--gathering.Alive == 0) gathering.Abandoned.Cancel();
        }
        return panel ?? await DrawAloneAsync(specification, cancellationToken);
    }

    private async Task<GeneratedMedia> DrawAloneAsync(SceneSpecification specification, CancellationToken ct)
    {
        // Nhiều ảnh cùng chờ hơn trước, nên giữ số lượt vẽ riêng cùng lúc như cũ; chờ lâu thì trả về hàng đợi, không mất lượt.
        if (!await _alone.WaitAsync(AloneWait, ct))
            throw new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: TimeSpan.FromSeconds(2));
        try { return await DrawFastestAsync(specification, ct); }
        finally { _alone.Release(); }
    }

    private async Task<GeneratedMedia> DrawFastestAsync(SceneSpecification specification, CancellationToken ct)
    {
        if (fast is null) return await inner.GenerateAsync(specification, ct);
        TimeSpan? fastReopens = null;
        try { return MustMatch(await fast.GenerateAsync(specification, ct)); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { fastReopens = (ex as TransientMediaGenerationException)?.RetryAfter; }
        try { return await inner.GenerateAsync(specification, ct); }
        catch (TransientMediaGenerationException ex) when (fastReopens < ex.RetryAfter)
        {
            throw new TransientMediaGenerationException(ex.ErrorCode, ex, fastReopens);
        }
    }

    // Model nhanh và tấm chung kém chắc chắn hơn, nên ảnh từ đó phải qua thêm bước khớp nội dung.
    private static GeneratedMedia MustMatch(GeneratedMedia media) => media with
    {
        Metadata = new Dictionary<string, string>(media.Metadata ?? new Dictionary<string, string>()) { [GeneratedImageMetadata.MatchCheck] = "true" }
    };

    private async Task DrawTogetherAsync((int, bool Listening, bool Redraw) key, Gathering gathering)
    {
        var ct = gathering.Abandoned.Token;
        Waiting[] members;
        // Ảnh bị trả lại về hàng đợi rải rác hơn ảnh vẽ lần đầu.
        try { await WaitForStragglersAsync(gathering, key.Redraw ? quiet * 2 : quiet, ct); }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_sync)
            {
                _gatherings.Remove(key);
                members = [.. gathering.Members.OrderBy(x => x.Specification.SceneIndex)];
            }
        }
        await Task.WhenAll(members.Chunk(MaxPanels).Select(x => DrawGroupAsync(x, ct)));
    }

    private async Task DrawGroupAsync(Waiting[] members, CancellationToken ct)
    {
        if (fast is null || members.Length is 1 or > MaxFast)
        {
            await DrawSheetAsync(members, ct);
            return;
        }
        var tries = members.Select(async member =>
        {
            try
            {
                member.Panel.TrySetResult(MustMatch(await fast.GenerateAsync(member.Specification, ct)));
                return true;
            }
            catch (Exception) { return false; }
        }).ToArray();
        await Task.WhenAny(Task.WhenAll(tries), Task.Delay(FastAnswer, _clock, CancellationToken.None));
        var refused = members.Where((_, i) => tries[i].IsCompleted && !tries[i].Result).ToArray();
        var sheet = refused.Length > 0 ? DrawSheetAsync(refused, ct) : Task.CompletedTask;
        await Task.WhenAll(tries);
        // Lượt hỏng muộn, sau khi tấm đã bắt đầu, thì vẽ riêng.
        for (var i = 0; i < members.Length; i++)
            if (!tries[i].Result && !refused.Contains(members[i])) members[i].Panel.TrySetResult(null);
        await sheet;
    }

    private async Task WaitForStragglersAsync(Gathering gathering, TimeSpan quiet, CancellationToken ct)
    {
        var started = _clock.GetTimestamp();
        while (true)
        {
            TimeSpan left;
            lock (_sync) left = quiet - _clock.GetElapsedTime(gathering.LastArrival);
            var most = MaxGathering - _clock.GetElapsedTime(started);
            if (left <= TimeSpan.Zero || most <= TimeSpan.Zero) return;
            var delay = left < most ? left : most;
            await Task.Delay(delay < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : delay, _clock, ct);
        }
    }

    private async Task DrawSheetAsync(Waiting[] members, CancellationToken ct)
    {
        // Chỉ dùng lưới vuông: ô vẫn là 16:9 và model vẽ đúng số ô; xin lưới 2x3 thì model hay tự đổi thành 3x3.
        var panels = members.Length switch { 1 => 1, <= 4 => 4, _ => 9 };
        try
        {
            var pictures = panels == 1 ? null : await TryDrawSheetAsync(members, panels, ct);
            for (var i = 0; i < members.Length; i++) members[i].Panel.TrySetResult(pictures?[i]);
        }
        catch (Exception ex)
        {
            foreach (var member in members) member.Panel.TrySetException(ex);
        }
    }

    private async Task<GeneratedMedia[]?> TryDrawSheetAsync(Waiting[] members, int panels, CancellationToken ct)
    {
        // Ô thừa vẽ lại một cảnh đã có rồi bỏ đi: để trống thì model hay tự vẽ thêm nội dung lạ.
        var specifications = Enumerable.Range(0, panels).Select(i => members[i % members.Length].Specification).ToArray();
        var sheet = specifications[0] with { Panels = specifications };
        var side = panels == 9 ? 3 : 2;
        var started = _clock.GetTimestamp();
        for (var drawn = 0; ;)
        {
            try
            {
                var media = await inner.GenerateAsync(sheet, ct);
                var pictures = ImageSheetSlicer.Split(media.Content, side);
                var elapsed = _clock.GetElapsedTime(started);
                logger?.LogInformation("Image sheet drawn Version={VersionId} Panels={Panels} Pictures={Pictures} Usable={Usable} DurationMs={DurationMs}",
                    sheet.StoryVersionId, panels, members.Length, pictures is not null, elapsed.TotalMilliseconds);
                if (pictures is not null)
                    return pictures.Take(members.Length)
                        .Select(x => MustMatch(new GeneratedMedia(x, MagicByteValidators.JpegMime, media.Metadata))).ToArray();
                if (++drawn == 2 || elapsed > SheetBudget) return null;
            }
            catch (TransientMediaGenerationException ex) when (!ct.IsCancellationRequested && ex.ErrorCode is
                "GEMINI_IMAGE_HTTP_429" or "MEDIA_PROVIDER_COOLDOWN" or "MEDIA_CIRCUIT_OPEN")
            {
                var wait = ex.RetryAfter ?? TimeSpan.FromSeconds(5);
                if (_clock.GetElapsedTime(started) + wait > SheetBudget) throw;
                await Task.Delay(wait + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250)), _clock, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger?.LogWarning("Image sheet given up Version={VersionId} Panels={Panels} Error={Error}", sheet.StoryVersionId, panels,
                    (ex as PermanentMediaGenerationException)?.ErrorCode ?? (ex as TransientMediaGenerationException)?.ErrorCode ?? ex.GetType().Name);
                return null;
            }
        }
    }
}

/// <summary>Cắt một tấm lưới vuông thành từng ảnh 16:9. Trả null khi không thấy đúng số đường chia đã yêu cầu.</summary>
internal static class ImageSheetSlicer
{
    private const int White = 240;
    private const int JpegQuality = 92;

    public static IReadOnlyList<byte[]>? Split(byte[] sheet, int side)
    {
        using var bitmap = Decode(sheet);
        if (bitmap is null || bitmap.Width < side * 200 || bitmap.Height < side * 100) return null;
        var white = WhiteMap(bitmap);
        var full = new SKRectI(0, 0, bitmap.Width, bitmap.Height);
        if (Cells(WhiteLines(white, bitmap.Width, full, vertical: true), side) is not { } columns ||
            Cells(WhiteLines(white, bitmap.Width, full, vertical: false), side) is not { } rows) return null;

        var pictures = new List<byte[]>(side * side);
        foreach (var (top, bottom) in rows)
            foreach (var (left, right) in columns)
            {
                var cell = new SKRectI(left, top, right, bottom);
                if ((double)cell.Width / cell.Height is < 1.55 or > 2.05 || IsDivided(white, bitmap.Width, cell)) return null;
                pictures.Add(Encode(bitmap, Widescreen(cell)));
            }
        return pictures;
    }

    private static SKBitmap? Decode(byte[] sheet)
    {
        using var data = SKData.CreateCopy(sheet);
        using var codec = SKCodec.Create(data);
        return codec is null ? null : SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    private static bool[] WhiteMap(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan();
        var map = new bool[bitmap.Width * bitmap.Height];
        for (var y = 0; y < bitmap.Height; y++)
        {
            var row = pixels.Slice(y * bitmap.RowBytes, bitmap.Width * 4);
            for (var x = 0; x < bitmap.Width; x++)
                map[y * bitmap.Width + x] = row[x * 4] >= White && row[x * 4 + 1] >= White && row[x * 4 + 2] >= White;
        }
        return map;
    }

    // Đường nào trắng gần như suốt chiều dài (chừa 2% cho nhiễu) mới có thể là đường chia.
    private static bool[] WhiteLines(bool[] white, int stride, SKRectI area, bool vertical)
    {
        var lines = new bool[vertical ? area.Width : area.Height];
        var length = vertical ? area.Height : area.Width;
        for (var line = 0; line < lines.Length; line++)
        {
            var other = 0;
            for (var i = 0; i < length && other * 50 <= length; i++)
                if (!white[vertical ? (area.Top + i) * stride + area.Left + line : (area.Top + line) * stride + area.Left + i]) other++;
            lines[line] = other * 50 <= length;
        }
        return lines;
    }

    private static List<(int Start, int End)> Runs(bool[] lines)
    {
        var runs = new List<(int, int)>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i]) continue;
            var start = i;
            while (i < lines.Length && lines[i]) i++;
            if (i - start >= Math.Max(3, lines.Length / 400)) runs.Add((start, i));
        }
        return runs;
    }

    // Phải có đúng side-1 đường chia ở đúng vị trí; viền trắng ngoài cùng được bỏ đi.
    private static (int Start, int End)[]? Cells(bool[] lines, int side)
    {
        var length = lines.Length;
        var runs = Runs(lines);
        var gutters = runs.Where(x => x.Start > 0 && x.End < length).ToArray();
        if (gutters.Length != side - 1) return null;
        var cells = new (int Start, int End)[side];
        cells[0].Start = runs.Where(x => x.Start == 0).Select(x => x.End).FirstOrDefault();
        cells[^1].End = runs.Where(x => x.End == length).Select(x => x.Start).DefaultIfEmpty(length).First();
        if (cells[0].Start > length / 20 || cells[^1].End < length - length / 20) return null;
        for (var i = 0; i < gutters.Length; i++)
        {
            var (start, end) = gutters[i];
            if (end - start > length / 20 || Math.Abs((start + end) / 2 - length * (i + 1) / side) > length / 25) return null;
            cells[i].End = start;
            cells[i + 1].Start = end;
        }
        return cells;
    }

    // Model đôi khi chia tiếp một ô thành nhiều hình; ô như vậy không dùng được.
    private static bool IsDivided(bool[] white, int stride, SKRectI cell) => new[] { true, false }.Any(vertical =>
    {
        var lines = WhiteLines(white, stride, cell, vertical);
        return Runs(lines).Any(run => run.Start > 0 && run.End < lines.Length && run.End - run.Start <= lines.Length / 20 &&
            new[] { 1 / 3d, 1 / 2d, 2 / 3d }.Any(at => Math.Abs((run.Start + run.End) / 2d / lines.Length - at) < 0.04));
    });

    private static SKRectI Widescreen(SKRectI cell)
    {
        // Bỏ vài điểm ảnh mép để không dính viền mờ của đường chia.
        cell.Inflate(-3, -3);
        var width = Math.Min(cell.Width, cell.Height * 16 / 9);
        var height = Math.Min(cell.Height, width * 9 / 16);
        return SKRectI.Create(cell.Left + (cell.Width - width) / 2, cell.Top + (cell.Height - height) / 2, width, height);
    }

    private static byte[] Encode(SKBitmap sheet, SKRectI area)
    {
        using var panel = new SKBitmap();
        if (!sheet.ExtractSubset(panel, area)) throw new InvalidOperationException("IMAGE_SHEET_CROP_FAILED");
        using var data = panel.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return data.ToArray();
    }
}
