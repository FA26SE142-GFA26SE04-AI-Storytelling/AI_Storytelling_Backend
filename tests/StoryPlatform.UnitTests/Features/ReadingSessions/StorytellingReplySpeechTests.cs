using System.Buffers.Binary;
using StoryPlatform.Application.Features.MediaStorage.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using Xunit;

namespace StoryPlatform.UnitTests.Features.ReadingSessions;

/// <summary>Lời đáp tại chỗ: các câu được đọc cùng lúc rồi ghép thành một file.</summary>
public sealed class StorytellingReplySpeechTests
{
    private static GeneratedMedia Wav(params byte[] samples) => Wav(24000, samples);

    private static GeneratedMedia Wav(int rate, byte[] samples)
    {
        var wav = new byte[44 + samples.Length];
        "RIFF"u8.CopyTo(wav);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        wav[16] = 16; wav[20] = 1; wav[22] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), rate);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), samples.Length);
        samples.CopyTo(wav.AsSpan(44));
        return new GeneratedMedia(wav, "audio/wav");
    }

    [Theory]
    [InlineData("Thỏ Trắng gõ cửa nhà bạn. Sóc Nhỏ chạy ra đón.", 2)]
    [InlineData("Bạn ấy reo lên: \"Đuôi cháu sáng rồi!\" Cú Mèo Đêm mỉm cười.", 2)]
    [InlineData("Thỏ Trắng cao 1.5 gang tay, rất nhỏ nhắn.", 1)]
    [InlineData("Vâng. Thỏ Trắng gõ cửa nhà bạn.", 1)]
    [InlineData("Câu thứ nhất khá là dài. Câu thứ hai khá là dài. Câu thứ ba khá là dài. Câu thứ tư khá là dài.", 4)]
    [InlineData("Câu thứ nhất khá là dài. Câu thứ hai khá là dài. Câu thứ ba khá là dài. Câu thứ tư khá là dài. Câu thứ năm khá là dài.", 4)]
    public void Sentences_KeepEveryWord(string text, int count)
    {
        var parts = StorytellingReplySpeech.Sentences(text);

        Assert.Equal(count, parts.Count);
        Assert.Equal(text, string.Join(' ', parts));
    }

    [Fact]
    public async Task SentencesAreSpokenAtTheSameTime_AndJoinedInOrder()
    {
        var first = new TaskCompletionSource<GeneratedMedia>();
        var second = new TaskCompletionSource<GeneratedMedia>();
        var asked = new List<string>();
        var speaking = StorytellingReplySpeech.SynthesizeAsync("Thỏ Trắng gõ cửa nhà bạn. Sóc Nhỏ chạy ra đón.", (text, _) =>
        {
            asked.Add(text);
            return asked.Count == 1 ? first.Task : second.Task;
        }, CancellationToken.None);

        Assert.Equal(["Thỏ Trắng gõ cửa nhà bạn.", "Sóc Nhỏ chạy ra đón."], asked);
        second.SetResult(Wav(3, 4));
        first.SetResult(Wav(1, 2));
        var joined = await speaking;

        Assert.Equal([1, 2, 3, 4], joined.Content[44..]);
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(joined.Content.AsSpan(40)));
        Assert.Equal(joined.Content.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(joined.Content.AsSpan(4)));
    }

    [Fact]
    public async Task PartsThatCannotBeJoined_AreSpokenAgainAsOne()
    {
        const string text = "Thỏ Trắng gõ cửa nhà bạn. Sóc Nhỏ chạy ra đón.";
        var whole = Wav(9, 9);

        var spoken = await StorytellingReplySpeech.SynthesizeAsync(text, (part, _) => Task.FromResult(
            part == text ? whole : part.StartsWith("Thỏ") ? Wav(24000, [1, 2]) : Wav(16000, [3, 4])), CancellationToken.None);

        Assert.Same(whole, spoken);
    }
}
