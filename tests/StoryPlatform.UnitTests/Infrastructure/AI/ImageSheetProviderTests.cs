using System.Collections.Concurrent;
using SkiaSharp;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Infrastructure.AI;
using Xunit;

namespace StoryPlatform.UnitTests.Infrastructure.AI;

public sealed class ImageSheetProviderTests
{
    private static readonly SKColor[] Colors =
        [SKColors.Red, SKColors.Green, SKColors.Blue, SKColors.Orange, SKColors.Purple, SKColors.Teal, SKColors.Brown, SKColors.Navy, SKColors.Gray];

    private static byte[] Sheet(int columns, int rows, int border = 0, int gutter = 18, Action<SKCanvas, SKRect>? paint = null)
    {
        const int width = 2752, height = 1536;
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var w = (width - 2f * border - gutter * (columns - 1)) / columns;
        var h = (height - 2f * border - gutter * (rows - 1)) / rows;
        for (var i = 0; i < columns * rows; i++)
        {
            var cell = SKRect.Create(border + i % columns * (w + gutter), border + i / columns * (h + gutter), w, h);
            using var brush = new SKPaint { Color = Colors[i % Colors.Length] };
            canvas.DrawRect(cell, brush);
            paint?.Invoke(canvas, cell);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static int ClosestColor(byte[] picture)
    {
        using var bitmap = SKBitmap.Decode(picture);
        var pixel = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        return Enumerable.Range(0, Colors.Length).MinBy(i => Math.Abs(Colors[i].Red - pixel.Red) +
            Math.Abs(Colors[i].Green - pixel.Green) + Math.Abs(Colors[i].Blue - pixel.Blue));
    }

    private static SceneSpecification Spec(int scene, bool listening = false, int version = 1, string? feedback = null) => new(
        version, scene, scene, $"Cảnh {scene}", null, new ProviderMediaContext(2, new ProviderStoryFacts("Truyện", null, null, "Tóm tắt"),
            ProviderVisualDesign.CreateDefault()), [$"cảnh {scene}"], [], feedback, $"Đoạn {scene}", $"Hình {scene}", IsListeningImage: listening);

    private sealed class Artist : IImageGenerationProvider
    {
        public ConcurrentQueue<SceneSpecification> Calls { get; } = [];
        public Queue<Func<SceneSpecification, GeneratedMedia>> Sheets { get; } = [];
        public TaskCompletionSource? Hold { get; init; }
        public Exception? Failure { get; init; }
        public int Running, MostRunning;
        public CancellationToken LastToken { get; private set; }

        public async Task<GeneratedMedia> GenerateAsync(SceneSpecification specification, CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            Calls.Enqueue(specification);
            var running = Interlocked.Increment(ref Running);
            MostRunning = Math.Max(MostRunning, running);
            try
            {
                if (Hold is not null) await Hold.Task.WaitAsync(cancellationToken);
                if (Failure is not null) throw Failure;
                if (specification.Panels is null) return new GeneratedMedia([1], "image/png", new Dictionary<string, string> { ["model"] = "single" });
                Func<SceneSpecification, GeneratedMedia>? next;
                lock (Sheets) Sheets.TryDequeue(out next);
                if (next is not null) return next(specification);
                var side = (int)Math.Sqrt(specification.Panels.Count);
                return new GeneratedMedia(Sheet(side, side), "image/png", new Dictionary<string, string> { ["model"] = "sheet" });
            }
            finally { Interlocked.Decrement(ref Running); }
        }

        public SceneSpecification[] SheetCalls => Calls.Where(x => x.Panels is not null).ToArray();
        public SceneSpecification[] SingleCalls => Calls.Where(x => x.Panels is null).ToArray();
    }

    private static ImageSheetProvider Create(Artist artist, Artist? fast = null) => new(artist, TimeSpan.FromMilliseconds(150), fast);

    private static Task<GeneratedMedia[]> DrawAsync(ImageSheetProvider provider, IEnumerable<SceneSpecification> specs) =>
        Task.WhenAll(specs.Select(x => provider.GenerateAsync(x)));

    [Fact]
    public async Task Four_scenes_asked_together_are_one_call_and_each_gets_its_own_panel()
    {
        var artist = new Artist();
        var pictures = await DrawAsync(Create(artist), [Spec(2), Spec(0), Spec(3), Spec(1)]);

        Assert.Single(artist.Calls);
        // Panels follow the story order whatever the order of the requests.
        Assert.Equal([2, 0, 3, 1], pictures.Select(x => ClosestColor(x.Content)));
        Assert.All(pictures, x =>
        {
            Assert.Equal("image/jpeg", x.MimeType);
            Assert.Equal("true", x.GetMetadata(GeneratedImageMetadata.MatchCheck));
            Assert.Equal("sheet", x.GetMetadata("model"));
        });
    }

    [Theory]
    [InlineData(4, false, new[] { 4 }, 0)]
    [InlineData(5, false, new[] { 9 }, 0)]
    [InlineData(9, false, new[] { 9 }, 0)]
    [InlineData(10, false, new[] { 9 }, 1)]
    [InlineData(8, true, new[] { 9 }, 0)]
    [InlineData(3, true, new[] { 4 }, 0)]
    [InlineData(1, true, new int[0], 1)]
    public async Task Pictures_of_one_kind_share_a_single_sheet_of_up_to_nine(int count, bool listening, int[] sheets, int singles)
    {
        var artist = new Artist();
        var pictures = await DrawAsync(Create(artist), Enumerable.Range(0, count).Select(i => Spec(i, listening)));

        Assert.Equal(count, pictures.Length);
        Assert.Equal(sheets, artist.SheetCalls.Select(x => x.Panels!.Count));
        Assert.Equal(singles, artist.SingleCalls.Length);
    }

    [Fact]
    public async Task Stories_and_picture_kinds_never_share_a_sheet()
    {
        var artist = new Artist();
        await DrawAsync(Create(artist), Enumerable.Range(0, 4).SelectMany(i => new[] { Spec(i), Spec(i, listening: true), Spec(i, version: 2) }));

        Assert.Equal(3, artist.SheetCalls.Length);
        Assert.All(artist.SheetCalls, x => Assert.All(x.Panels!, p =>
            Assert.Equal((x.StoryVersionId, x.IsListeningImage), (p.StoryVersionId, p.IsListeningImage))));
    }

    [Fact]
    public async Task Picture_marked_to_be_drawn_alone_never_waits_for_others()
    {
        var artist = new Artist();
        var redraw = new ImageSheetProvider(artist, TimeSpan.FromMinutes(1)).GenerateAsync(Spec(0, feedback: "Thiếu chiếc chuông") with { DrawAlone = true });
        await redraw.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(artist.SingleCalls);
    }

    [Fact]
    public async Task Redraws_share_a_sheet_but_not_with_first_drawings()
    {
        var artist = new Artist();
        await DrawAsync(Create(artist), Enumerable.Range(0, 4).SelectMany(i => new[] { Spec(i), Spec(i + 4, feedback: $"Lỗi {i}") }));
        Assert.Equal((2, 0), (artist.SheetCalls.Length, artist.SingleCalls.Length));
        Assert.All(artist.SheetCalls, x => Assert.Single(x.Panels!.Select(p => p.PromptFeedback is null).Distinct()));
    }

    [Fact]
    public async Task Small_groups_go_to_the_fast_model_beside_the_sheet()
    {
        Artist artist = new(), fast = new();
        var pictures = await DrawAsync(Create(artist, fast), Enumerable.Range(0, 12).Select(i => Spec(i)));
        Assert.Equal((1, 0, 3), (artist.SheetCalls.Length, artist.SingleCalls.Length, fast.SingleCalls.Length));
        Assert.All(pictures, x => Assert.Equal("true", x.GetMetadata(GeneratedImageMetadata.MatchCheck)));
    }

    [Fact]
    public async Task Leftovers_the_fast_model_refuses_share_a_sheet_instead_of_one_call_each()
    {
        var artist = new Artist();
        var fast = new Artist { Failure = new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429") };
        await DrawAsync(Create(artist, fast), Enumerable.Range(0, 3).Select(i => Spec(i)));
        Assert.Equal((1, 0, 3), (artist.SheetCalls.Length, artist.SingleCalls.Length, fast.SingleCalls.Length));
    }

    [Fact]
    public async Task Wrong_grid_is_drawn_once_more_then_each_picture_alone()
    {
        var artist = new Artist();
        for (var i = 0; i < 2; i++) artist.Sheets.Enqueue(_ => new GeneratedMedia(Sheet(3, 3), "image/png"));
        var pictures = await DrawAsync(Create(artist), Enumerable.Range(0, 4).Select(i => Spec(i)));

        Assert.Equal((2, 4), (artist.SheetCalls.Length, artist.SingleCalls.Length));
        Assert.All(pictures, x => Assert.Null(x.GetMetadata(GeneratedImageMetadata.MatchCheck)));
    }

    [Fact]
    public async Task Refused_sheet_falls_back_to_single_pictures()
    {
        var artist = new Artist();
        artist.Sheets.Enqueue(_ => throw new PermanentMediaGenerationException("GEMINI_IMAGE_REFUSED"));
        await DrawAsync(Create(artist), Enumerable.Range(0, 4).Select(i => Spec(i)));
        Assert.Equal((1, 4), (artist.SheetCalls.Length, artist.SingleCalls.Length));
    }

    [Fact]
    public async Task Short_quota_wait_is_waited_out_as_one_sheet()
    {
        var artist = new Artist();
        artist.Sheets.Enqueue(_ => throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromMilliseconds(50)));
        await DrawAsync(Create(artist), Enumerable.Range(0, 4).Select(i => Spec(i)));
        Assert.Equal((2, 0), (artist.SheetCalls.Length, artist.SingleCalls.Length));
    }

    [Fact]
    public async Task Long_quota_wait_goes_back_to_every_task_without_more_calls()
    {
        var artist = new Artist();
        artist.Sheets.Enqueue(_ => throw new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromMinutes(5)));
        var provider = Create(artist);
        var tasks = Enumerable.Range(0, 4).Select(i => provider.GenerateAsync(Spec(i))).ToArray();
        foreach (var task in tasks)
        {
            var error = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => task);
            Assert.Equal(("GEMINI_IMAGE_HTTP_429", TimeSpan.FromMinutes(5)), (error.ErrorCode, error.RetryAfter!.Value));
        }
        Assert.Single(artist.Calls);
    }

    [Fact]
    public async Task One_cancelled_task_does_not_stop_the_sheet_but_the_last_one_does()
    {
        var artist = new Artist { Hold = new TaskCompletionSource() };
        var provider = Create(artist);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var one = provider.GenerateAsync(Spec(0), first.Token);
        var two = provider.GenerateAsync(Spec(1), second.Token);
        while (artist.Calls.IsEmpty) await Task.Delay(10);

        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        Assert.False(artist.LastToken.IsCancellationRequested);
        second.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => two);
        Assert.True(artist.LastToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Pictures_drawn_alone_stay_limited_to_a_few_at_a_time()
    {
        var hold = new TaskCompletionSource();
        var artist = new Artist { Hold = hold };
        var provider = Create(artist);
        var all = DrawAsync(provider, Enumerable.Range(0, 12).Select(i => Spec(i, feedback: "Vẽ lại") with { DrawAlone = true }));
        await Task.Delay(100);
        hold.SetResult();
        await all;
        Assert.Equal((12, 5), (artist.SingleCalls.Length, artist.MostRunning));
    }

    [Fact]
    public async Task Picture_drawn_alone_uses_the_fast_model_and_must_match_its_scene()
    {
        Artist artist = new(), fast = new();
        var picture = await Create(artist, fast).GenerateAsync(Spec(0, feedback: "Vẽ lại"));
        Assert.Equal((0, 1), (artist.Calls.Count, fast.SingleCalls.Length));
        Assert.Equal("true", picture.GetMetadata(GeneratedImageMetadata.MatchCheck));
    }

    [Theory]
    [InlineData("GEMINI_IMAGE_HTTP_429")]
    [InlineData("GEMINI_IMAGE_HTTP_404")]
    public async Task Fast_model_trouble_of_any_kind_falls_back_to_the_main_model(string code)
    {
        var artist = new Artist();
        var fast = new Artist { Failure = new TransientMediaGenerationException(code) };
        var picture = await Create(artist, fast).GenerateAsync(Spec(0, feedback: "Vẽ lại"));
        Assert.Equal((1, 1), (artist.SingleCalls.Length, fast.SingleCalls.Length));
        Assert.Null(picture.GetMetadata(GeneratedImageMetadata.MatchCheck));
    }

    [Fact]
    public async Task When_both_models_are_busy_it_waits_for_the_one_that_reopens_first()
    {
        var artist = new Artist { Failure = new TransientMediaGenerationException("GEMINI_IMAGE_HTTP_429", retryAfter: TimeSpan.FromSeconds(20)) };
        var fast = new Artist { Failure = new TransientMediaGenerationException("MEDIA_PROVIDER_COOLDOWN", retryAfter: TimeSpan.FromSeconds(3)) };
        var error = await Assert.ThrowsAsync<TransientMediaGenerationException>(() => Create(artist, fast).GenerateAsync(Spec(0, feedback: "Vẽ lại")));
        Assert.Equal(("GEMINI_IMAGE_HTTP_429", TimeSpan.FromSeconds(3)), (error.ErrorCode, error.RetryAfter!.Value));
    }

    [Fact]
    public async Task Sheets_never_use_the_fast_model()
    {
        Artist artist = new(), fast = new();
        await DrawAsync(Create(artist, fast), Enumerable.Range(0, 4).Select(i => Spec(i)));
        Assert.Equal((1, 0), (artist.SheetCalls.Length, fast.Calls.Count));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 45)]
    [InlineData(3, 0)]
    public void Slicer_returns_wide_panels_without_the_gutters(int side, int border)
    {
        var panels = ImageSheetSlicer.Split(Sheet(side, side, border), side);

        Assert.NotNull(panels);
        Assert.Equal(Enumerable.Range(0, side * side), panels!.Select(ClosestColor));
        Assert.All(panels!, x =>
        {
            using var bitmap = SKBitmap.Decode(x);
            Assert.InRange(bitmap.Width / (double)bitmap.Height, 1.75, 1.80);
            foreach (var corner in new[] { bitmap.GetPixel(0, 0), bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1) })
                Assert.True(Math.Min(corner.Red, Math.Min(corner.Green, corner.Blue)) < 230);
        });
    }

    [Theory]
    [InlineData(3, 3, 2)]
    [InlineData(2, 2, 3)]
    [InlineData(3, 2, 2)]
    [InlineData(4, 4, 2)]
    [InlineData(1, 1, 2)]
    public void Slicer_refuses_a_grid_that_was_not_asked_for(int columns, int rows, int asked) =>
        Assert.Null(ImageSheetSlicer.Split(Sheet(columns, rows), asked));

    [Fact]
    public void Slicer_needs_gutters_it_can_tell_from_the_background()
    {
        var sheet = Sheet(3, 3, paint: (canvas, cell) =>
        {
            using var white = new SKPaint { Color = new SKColor(250, 250, 250) };
            using var figure = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(cell, white);
            canvas.DrawRect(SKRect.Create(cell.MidX - 200, cell.Top, 400, cell.Height), figure);
        });
        // The gutters cannot be told apart from the background here, so drawing alone is the safe answer.
        Assert.Null(ImageSheetSlicer.Split(sheet, 3));

        var cream = Sheet(3, 3, paint: (canvas, cell) =>
        {
            using var paper = new SKPaint { Color = new SKColor(253, 243, 230) };
            using var figure = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(cell, paper);
            canvas.DrawRect(SKRect.Create(cell.MidX - 200, cell.Top + 60, 400, cell.Height - 60), figure);
        });
        Assert.Equal(9, ImageSheetSlicer.Split(cream, 3)!.Count);
    }

    [Fact]
    public void Slicer_refuses_bytes_that_are_not_a_picture() => Assert.Null(ImageSheetSlicer.Split([1, 2, 3], 2));
}
