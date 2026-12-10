using ModelDuel.Core.Models;

namespace ModelDuel.Tests;

public class ModelInfoTests
{
    [Fact]
    public void CalculateCost_ReturnsExpectedUsdTotal()
    {
        var model = new ModelInfo(
            Id: "gpt-4o-mini",
            DisplayName: "GPT-4o mini",
            InputCostPerMillionTokens: 0.15m,
            OutputCostPerMillionTokens: 0.60m);

        var cost = model.CalculateCost(inputTokens: 1_000, outputTokens: 500);

        Assert.Equal(0.00045m, cost);
    }

    [Fact]
    public void CalculateCost_NegativeTokens_ThrowsArgumentOutOfRangeException()
    {
        var model = new ModelInfo("test", "Test", 1m, 1m);

        Assert.Throws<ArgumentOutOfRangeException>(() => model.CalculateCost(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.CalculateCost(10, -1));
    }
}
