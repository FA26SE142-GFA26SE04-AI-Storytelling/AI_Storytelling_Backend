using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Models;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using Xunit;
using T = StoryPlatform.Domain.Enums.ListeningInteractionType;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

public sealed class StoryCharacterNamesTests
{
    private static IReadOnlyList<StoryTextBlock> Blocks(params string[] paragraphs) => new StoryBlockParser().Parse(string.Join("\n\n", paragraphs));

    // Rút gọn từ truyện từng bị kẹt: hai nhân vật tên nhiều chữ, nhiều từ viết hoa đầu câu.
    private static readonly string[] Firefly =
    [
        "Khi màn đêm buông xuống, Đom Đóm Bạc tỏa ánh sáng màu bạc. Đôi cánh nhỏ run lên. Gần đó, Cú Mèo Đêm nhìn thấy Đom Đóm Bạc.",
        "Cú Mèo Đêm hỏi, “Cháu có chuyện gì buồn thế?” Đom Đóm Bạc đáp, “Đuôi cháu tắt sáng rồi bác ơi.” Bầu không khí mát lạnh.",
        "Nguồn nước kỳ diệu ở hồ xa. Cú Mèo Đêm nói, “Chúng ta cùng đi nhé.” Đom Đóm Bạc gật đầu. Con đường chìm trong sương.",
        "Gió rít từng hồi. Đom Đóm Bạc kêu lên, “Cháu không thể bay nữa!” Cú Mèo Đêm đáp, “Đừng lo.” Đôi bạn bay tiếp.",
        "Mặt nước trong veo. Đom Đóm Bạc reo lên, “Cháu thấy rồi!” Cú Mèo Đêm gật đầu.",
        "Ánh sáng trở lại. Muôn loài vui mừng cùng Đom Đóm Bạc."
    ];

    private static string[] Friends(params string[] names) => Enumerable.Range(1, 6).Select(i =>
        $"Hôm ấy {string.Join(" và ", names)} cùng đi chơi ở đoạn {i}. " + (names.Length > 1
            ? $"Rồi {names[0]} nói: “Đi nào.” Rồi {names[1]} đáp: “Ừ, đi thôi.”" : $"Rồi {names[0]} nói: “Đi nào.” Sau đó lại nói: “Vui quá.”")).ToArray();

    private static string[] Names(params string[] paragraphs) =>
        StoryCharacterNames.Find(Blocks(paragraphs)).Select(x => x[0]).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void MultiWordNamesCountOnce_AndSentenceOpenersDoNotCount() => Assert.Equal(["Cú Mèo Đêm", "Đom Đóm Bạc"], Names(Firefly));

    [Fact]
    public void ShortFormsBelongToTheSameCharacter() =>
        Assert.Equal(["Cú Mèo Đêm"], Names("Trên cây có Cú Mèo Đêm. Lũ chim chào Cú Mèo."));

    [Fact]
    public void TitlesAndOpenersAreTrimmed() =>
        Assert.Equal(["Gấu", "Mai"], Names("Chợt Mai chạy tới. Bé nhìn Mai rồi chào Bác Gấu."));

    [Fact]
    public void PlacesAreNotCharacters() =>
        Assert.Equal(["Mai"], Names("Ở làng Chài gần hồ Sen có Mai. Dịp Trung Thu, nhà ở Hà Nội vui lắm. Đêm Trung thu rằm tháng Tám, cả nhà quây quần."));

    [Fact]
    public void NamesListedAtTheStartOfASentenceAreKept() => Assert.Equal(["Cáo", "Nai", "Thỏ"], Names("Thỏ, Cáo và Nai đi dạo."));

    [Fact]
    public void Age9_TwoCharacterStory_SkipsOnlyTheMap_AndLeavesOtherZonesWhereTheyWere()
    {
        var plan = ListeningInteractionPlanner.Create(9, Blocks(Firefly));
        Assert.Equal([T.FindWrongDetail, T.StoryEditor, T.CharacterTrial, T.WhatIf], plan.Items.Select(x => x.Type));
        // Năm vùng P1..P5 vẫn được chia cho năm loại; vùng của sơ đồ để trống thay vì dồn các loại khác lại.
        Assert.All(plan.Items, x => Assert.Single(Assert.Single(x.Zones)));
        Assert.Equal(4, plan.Items.Select(x => x.Zones[0][0]).Distinct().Count());
        Assert.Equal("P4", plan.Items.Single(x => x.Type == T.CharacterTrial).Zones[0][0]);
        Assert.Equal("P5", plan.Items.Single(x => x.Type == T.WhatIf).Zones[0][0]);
        Assert.Contains("ít nhất 3 nhân vật", plan.ShortfallReason);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    public void Age9_MapFollowsTheRealCharacterCount(int count, bool expected)
    {
        var plan = ListeningInteractionPlanner.Create(9, Blocks(Friends(new[] { "Mai", "Nam", "Lan", "Minh", "Hoa" }.Take(count).ToArray())));
        Assert.Equal(expected, plan.Items.Any(x => x.Type == T.RelationshipMap));
        Assert.Equal(expected ? 5 : 4, plan.Items.Count);
    }

    [Fact]
    public void Age9_ThirdCharacterArrivingAtTheEnd_SkipsTheMap()
    {
        var story = Friends("Mai", "Nam");
        story[^1] += " Cuối cùng cả nhóm gặp Lan và Mai cười.";
        Assert.DoesNotContain(ListeningInteractionPlanner.Create(9, Blocks(story)).Items, x => x.Type == T.RelationshipMap);
    }

    [Theory]
    [InlineData(6, T.WhoSaidIt)]
    [InlineData(8, T.AlternateReading)]
    [InlineData(10, T.ParallelTracks)]
    public void TypesNeedingTwoCharacters_AreSkippedForOne_AndKeptForTwo(int age, T type)
    {
        var one = ListeningInteractionPlanner.Create(age, Blocks(Friends("Mai")));
        Assert.DoesNotContain(one.Items, x => x.Type == type);
        Assert.NotEmpty(one.Items);
        Assert.NotNull(one.ShortfallReason);
        Assert.Contains(ListeningInteractionPlanner.Create(age, Blocks(Friends("Mai", "Nam"))).Items, x => x.Type == type);
    }

    [Fact]
    public void Age8_UnnamedSpeakerStillCountsAsTheSecondVoice()
    {
        var story = Friends("Mai");
        story[0] += " Mai chào mẹ.";
        Assert.Contains(ListeningInteractionPlanner.Create(8, Blocks(story)).Items, x => x.Type == T.AlternateReading);
    }

    [Fact]
    public void DroppedTypeIsKeptAsOptional_OnlyCountedWhenSaved_AndNotSerialized()
    {
        var plan = ListeningInteractionPlanner.Create(6, Blocks(Friends("Mai")));
        Assert.Equal(T.WhoSaidIt, Assert.Single(plan.Optional).Type);
        Assert.NotNull(plan.Find(T.WhoSaidIt));
        Assert.DoesNotContain(plan.ItemsWithSaved([]), x => x.Type == T.WhoSaidIt);
        Assert.Contains(plan.ItemsWithSaved([T.WhoSaidIt]), x => x.Type == T.WhoSaidIt);
        Assert.DoesNotContain("Optional", System.Text.Json.JsonSerializer.Serialize(plan));
    }
}
