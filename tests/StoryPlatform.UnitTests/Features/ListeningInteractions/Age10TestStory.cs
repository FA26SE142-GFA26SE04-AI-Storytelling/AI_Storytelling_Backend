using System.Text.Json;
using StoryPlatform.Application.Features.ListeningInteractions.Models;
using StoryPlatform.Application.Features.ListeningInteractions.Services;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Contracts.AI.Models;
using StoryPlatform.Contracts.AI.Responses;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.UnitTests.Features.ListeningInteractions;

internal static class Age10TestStory
{
    public const string Content = "Sáng sớm, Lan đến bến trước Minh. Sau Lan, Minh mang giỏ tre tới bến. Cuối cùng, Lan và Minh đếm ba tấm ván. Lan mặc áo đỏ. Minh mặc áo xanh. Lan và Minh đều đội mũ, đều thích giúp bạn.\n\nLan cần đưa giỏ qua suối. Minh chỉ có ba tấm ván và một cuộn dây. Lan gọi người lớn giúp. Minh đứng chờ trên bờ. Lan và Minh muốn giữ giỏ khô.\n\nLan lấy dây trong giỏ. Minh mang ván tới bờ. Lan nhờ bác thợ kiểm tra dây. Minh nhờ bác thợ kiểm tra ván. Lan và Minh nghe lời bác thợ.\n\nLan đặt tấm ván xuống nước. Minh kéo dây giữ ván. Nhờ dây giữ, tấm ván đứng yên. Lan đặt giỏ lên ván vững. Lan và Minh thấy giỏ vẫn khô.\n\nLan kéo giỏ về bờ. Minh đỡ giỏ bằng hai tay. Lan và Minh cùng mang giỏ tới nhà. Lan cảm ơn bác thợ. Minh cất dây gọn gàng.\n\nLan và Minh vui vì biết chờ người lớn và cùng nhau giải quyết khó khăn.";
    public static readonly IReadOnlyList<StoryPlatform.Application.Features.MediaGeneration.Models.StoryTextBlock> Blocks = new StoryBlockParser().Parse(Content);
    public static readonly RelationCharacterDto[] Subjects = [new("Lan", "Bạn Lan mặc áo đỏ."), new("Minh", "Bạn Minh mặc áo xanh.")];
    private const string Praise = "Con suy nghĩ rất cẩn thận!";
    private const string Retry = "Con xem lại chi tiết truyện nhé.";

    public static ParallelTracksLayoutDto Layout() => new(
        [new(1, [new(1, "Lan mặc áo đỏ.", null), new(2, "", 1), new(3, "Lan nhờ bác thợ kiểm tra dây.", null), new(4, "", 2), new(5, "Lan cảm ơn bác thợ.", null)]),
         new(2, [new(1, "Minh mặc áo xanh.", null), new(2, "", 3), new(3, "Minh nhờ bác thợ kiểm tra ván.", null), new(4, "", 4), new(5, "Minh cất dây gọn gàng.", null)])],
        5, "Vì Lan kéo giỏ nên Minh đỡ được giỏ, hai bạn cùng mang về nhà.", [new(1, 2)]);

    public static GenerateListeningInteractionResponse Response(ListeningInteractionType type) => type switch
    {
        ListeningInteractionType.LogicPuzzle => new() { LogicPuzzles = [new("P1", "Ai đến bến trước Minh?",
            [new("Lan đến trước Minh", "Sáng sớm, Lan đến bến trước Minh."), new("Minh đến sau Lan", "Sau Lan, Minh mang giỏ tre tới bến."), new("Hai bạn đếm ba tấm ván", "Cuối cùng, Lan và Minh đếm ba tấm ván.")],
            [new("Lan", true), new("Minh", false), new("Bác thợ", false)], [1, 2], "Lan đến trước, sau Lan mới tới Minh nên Lan đến đầu tiên.", Praise, Retry)] },
        ListeningInteractionType.CompareTable => new() { CompareTables = [new("P3", "Lan và Minh có đặc điểm nào?", Subjects,
            [new("Mặc áo đỏ", 1, "Lan mặc áo đỏ.", "Lan mặc áo đỏ."), new("Lấy dây", 1, "Lan lấy dây trong giỏ.", "Lan lấy dây."),
             new("Đội mũ", 2, "Lan và Minh đều đội mũ, đều thích giúp bạn.", "Hai bạn đều đội mũ."), new("Thích giúp bạn", 2, "Lan và Minh đều đội mũ, đều thích giúp bạn.", "Hai bạn đều thích giúp bạn."),
             new("Mặc áo xanh", 3, "Minh mặc áo xanh.", "Minh mặc áo xanh."), new("Mang ván", 3, "Minh mang ván tới bờ.", "Minh mang ván.")], Praise, Retry)] },
        ListeningInteractionType.ProblemPlan => new() { ProblemPlans = [new("P2", "Lan cần đưa giỏ qua suối và giữ giỏ khô. Chỉ có ba tấm ván và một cuộn dây. Con giúp Lan lập kế hoạch nhé.",
            [new("Gọi người lớn", true, "Có người lớn hướng dẫn.", "Cần chờ người lớn tới."), new("Kiểm tra dây", true, "Biết dây chắc chắn.", "Cần người lớn hỗ trợ."),
             new("Kiểm tra ván", true, "Biết ván chắc chắn.", "Cần làm cẩn thận."), new("Đặt giỏ lên ván", true, "Giỏ được giữ khô.", "Cần ván đã được kiểm tra."),
             new("Nhảy xuống suối", false, "Có thể tới gần giỏ.", "Nước sâu có thể nguy hiểm."), new("Ném giỏ xuống nước", false, "Giỏ tới gần bờ bên kia.", "Giỏ sẽ ướt.")],
            [new[] { 1, 2, 3, 4 }, new[] { 1, 3, 2, 4 }], Praise, Retry)] },
        ListeningInteractionType.ConsequenceChain => new() { ConsequenceChains = [new("P4", "Lan đặt tấm ván xuống nước.", "Sau khi Minh kéo dây, chuyện gì nối tiếp?",
            [new("Minh kéo dây", "Minh kéo dây giữ ván.", true, 1, "Vì Lan đặt ván nên Minh kéo dây giữ ván."),
             new("Ván đứng yên", "Nhờ dây giữ, tấm ván đứng yên.", true, 2, "Vì Minh giữ dây nên ván đứng yên."),
             new("Giỏ lên ván vững", "Lan đặt giỏ lên ván vững.", true, 3, "Vì ván đứng yên nên Lan đặt giỏ lên ván vững."),
             new("Minh đội mũ", "", false, null, "Đội mũ là đặc điểm đã kể, không nối tiếp việc đặt ván."),
             new("Lan mặc áo đỏ", "", false, null, "Màu áo không thuộc chuỗi giữ giỏ khô.")], Praise, Retry)] },
        ListeningInteractionType.ParallelTracks => new() { ParallelTracks = [new("P5", "Lan và Minh đã cùng đưa giỏ về nhà thế nào?", Subjects,
            [new("Lan lấy dây", "Lan lấy dây trong giỏ.", "Lan chuẩn bị dây."), new("Lan kéo giỏ", "Lan kéo giỏ về bờ.", "Lan kéo giỏ để Minh đỡ."),
             new("Minh mang ván", "Minh mang ván tới bờ.", "Minh chuẩn bị ván."), new("Minh đỡ giỏ", "Minh đỡ giỏ bằng hai tay.", "Minh đỡ giỏ sau khi Lan kéo."),
             new("Cùng mang giỏ", "Lan và Minh cùng mang giỏ tới nhà.", "Hai hành trình gặp nhau khi cùng mang giỏ."),
             new("Đếm tấm ván", "Cuối cùng, Lan và Minh đếm ba tấm ván.", "Đếm ván là việc đã kể ở đầu truyện.")], Layout(), Praise, Retry)] },
        _ => new()
    };

    public static ListeningInteractionDraft Draft(ListeningInteractionType type)
    {
        var input = ListeningInteractionAiMapper.ToDrafts(Response(type), type).Select(x => x with { TargetAge = 10 }).ToArray();
        return ListeningInteractionMapper.Resolve(input, Content, Blocks).Items.Single();
    }

    public static (ListeningInteraction Interaction, IReadOnlyList<ListeningInteractionOption> Options) Entities(ListeningInteractionType type)
    {
        var result = ListeningInteractionMapper.ToEntities(Draft(type), 903);
        result.Interaction.Id = 100; result.Interaction.StorySceneId = 10;
        for (var i = 0; i < result.Options.Count; i++) { result.Options[i].Id = 1000 + i; result.Options[i].ListeningInteractionId = 100; }
        return result;
    }
}
