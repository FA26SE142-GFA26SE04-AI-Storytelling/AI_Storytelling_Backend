using StoryPlatform.Domain.Enums;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.Application.Features.ListeningInteractions.Services;

/// <summary>Independent interaction sets, served only to children of the exact target age.</summary>
public static class ListeningAgeSets
{
    public static IReadOnlyList<int> Built => ListeningAgeCatalog.BuiltAges;

    public static bool HasOwnSet(int? age) => age is int value && Built.Contains(value);

    public static IReadOnlyList<int> TargetAgesFor(AgeBand band) =>
        AgesIn(band).Where(Built.Contains).ToArray();

    public static IReadOnlyList<int> RequiredAgesFor(AgeBand band, int? listeningTargetAge) =>
        listeningTargetAge is int age && TargetAgesFor(band).Contains(age)
            ? [age] : TargetAgesFor(band);

    /// <summary>Hồ sơ chưa có tuổi cụ thể: không khớp tuổi đích nào nên bé chưa nhận tương tác.</summary>
    public const int NoAge = 0;

    /// <summary>Chỉ dùng tuổi thật trong hồ sơ của bé; không đoán từ nhóm tuổi.</summary>
    public static int AgeFor(int? childAge) => childAge ?? NoAge;

    private static int[] AgesIn(AgeBand band) => band == AgeBand.Age_6_8 ? [6, 7, 8] : [9, 10];
}
