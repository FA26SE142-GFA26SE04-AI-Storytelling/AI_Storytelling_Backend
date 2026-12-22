using StoryPlatform.Api.Extensions;
using Xunit;

namespace StoryPlatform.UnitTests.Extensions;

public class DatabaseSeedOrderTests
{
    [Fact]
    public void OrderSeedFiles_SortsByNumber_NotByText()
    {
        var ordered = DatabaseSeedExtensions.OrderSeedFiles(["10_a.sql", "100_b.sql", "39_c.sql", "101_d.sql", "02_e.sql"]);

        Assert.Equal(["02_e.sql", "10_a.sql", "39_c.sql", "100_b.sql", "101_d.sql"], ordered);
    }

    [Theory]
    [InlineData("abc.sql")]
    [InlineData("1_x.sql")]
    [InlineData("10_X.sql")]
    [InlineData("10_a\".sql")]
    public void OrderSeedFiles_RejectsNamesOutsideTheContract(string fileName)
    {
        var error = Assert.Throws<InvalidOperationException>(() => DatabaseSeedExtensions.OrderSeedFiles(["01_ok.sql", fileName]));

        Assert.Contains(fileName, error.Message);
    }

    [Fact]
    public void OrderSeedFiles_PutsParentTablesFirst_ForTheRealSeedDirectory()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "StoryPlatform.slnx"))) root = root.Parent;
        var names = DatabaseSeedExtensions
            .OrderSeedFiles(Directory.GetFiles(Path.Combine(root!.FullName, "Database", "Seed"), "*.sql"))
            .Select(path => Path.GetFileName(path)!)
            .ToList();
        var numbers = names.Select(name => int.Parse(name.Split('_')[0])).ToList();

        Assert.Equal(numbers.Order(), numbers);
        Assert.True(names.FindIndex(name => name.EndsWith("_payment_transactions.sql"))
            < names.FindIndex(name => name.EndsWith("_user_add_ons.sql")));
    }
}
