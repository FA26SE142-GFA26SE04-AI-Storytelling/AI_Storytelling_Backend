using StoryPlatform.Application.Features.Payments;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;

namespace StoryPlatform.UnitTests.Features.Payments;

public class PlanRulesTests
{
    private static readonly PlanRules.QuantityDiscount[] Ai = [new(3, 5), new(5, 8), new(10, 10)];
    private static readonly PlanRules.QuantityDiscount[] Reads = [new(3, 5), new(5, 10)];

    [Theory]
    [InlineData(1, 0, 45_000)]
    [InlineData(2, 0, 90_000)]
    [InlineData(3, 5, 128_000)]
    [InlineData(4, 5, 171_000)]
    [InlineData(5, 8, 207_000)]
    [InlineData(9, 8, 372_000)]
    [InlineData(10, 10, 405_000)]
    [InlineData(20, 10, 810_000)]
    public void AiPack_DiscountAndTotal(int quantity, int percent, long total)
    {
        Assert.Equal(percent, PlanRules.DiscountPercentFor(Ai, quantity));
        Assert.Equal(total, PlanRules.TotalPrice(45_000, quantity, percent));
    }

    [Theory]
    [InlineData(1, 0, 19_000)]
    [InlineData(3, 5, 54_000)]
    [InlineData(5, 10, 85_000)]
    [InlineData(10, 10, 171_000)]
    public void ReadPack_DiscountAndTotal(int quantity, int percent, long total)
    {
        Assert.Equal(percent, PlanRules.DiscountPercentFor(Reads, quantity));
        Assert.Equal(total, PlanRules.TotalPrice(19_000, quantity, percent));
    }

    private static readonly PlanRules.QuantityDiscount[] Submits = [new(5, 5), new(15, 10), new(25, 14)];

    [Theory]
    [InlineData(1, 0, 4_000)]
    [InlineData(4, 0, 16_000)]
    [InlineData(5, 5, 19_000)]
    [InlineData(7, 5, 26_000)]
    [InlineData(15, 10, 54_000)]
    [InlineData(25, 14, 86_000)]
    public void SubmitCredit_DiscountAndTotal(int quantity, int percent, long total)
    {
        Assert.Equal(percent, PlanRules.DiscountPercentFor(Submits, quantity));
        Assert.Equal(total, PlanRules.TotalPrice(4_000, quantity, percent));
    }

    [Fact]
    public void SubmitCredit_BuyingMoreNeverCostsLess()
    {
        var totals = Enumerable.Range(1, 25)
            .Select(quantity => PlanRules.TotalPrice(4_000, quantity, PlanRules.DiscountPercentFor(Submits, quantity)))
            .ToList();

        Assert.Equal(totals.Order(), totals);
    }

    [Theory]
    [InlineData(PlanType.AddOn, PlanAudience.User, 5, 90)]
    [InlineData(PlanType.AddOn, PlanAudience.User, 0, null)]
    [InlineData(PlanType.AddOn, PlanAudience.Creator, 5, null)]
    [InlineData(PlanType.Reading, PlanAudience.User, 5, null)]
    public void SubmitCreditsValidDays_OnlyForParentAddOns(PlanType type, PlanAudience audience, int credits, int? expected) =>
        Assert.Equal(expected, PlanRules.SubmitCreditsValidDays(new SubscriptionPlan { PlanType = type, Audience = audience }, credits));

    [Fact]
    public void TotalPrice_NoDiscount_IsNotRounded_AndDoesNotOverflow()
    {
        Assert.Equal(39_500, PlanRules.TotalPrice(39_500, 1, 0));
        Assert.Equal(10_000_000_000, PlanRules.TotalPrice(100_000_000, 100, 0));
    }

    [Fact]
    public void Discounts_RoundTrip()
    {
        Assert.Equal("""[{"minQuantity":3,"discountPercent":5}]""", PlanRules.WriteDiscounts([new(3, 5)]));
        // PostgreSQL trả jsonb có thêm khoảng trắng.
        Assert.Equal([new PlanRules.QuantityDiscount(3, 5)], PlanRules.ReadDiscounts("""[{"minQuantity": 3, "discountPercent": 5}]"""));
        Assert.Null(PlanRules.WriteDiscounts([]));
        Assert.Empty(PlanRules.ReadDiscounts(null));
    }
}
