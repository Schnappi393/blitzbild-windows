using Blitzbild.Vision;

namespace Blitzbild.Core.Tests;

public sealed class PercentileRankerTests
{
    [Fact]
    public void SingleEntryReceivesMidpointScore50()
    {
        var scores = PercentileRanker.ComputeScores(new Dictionary<string, CompositionMetrics>
        {
            ["only.jpg"] = new(0.8, 0.4, null)
        });

        Assert.Equal(50, scores["only.jpg"]);
    }

    [Fact]
    public void ComputesExactWeightedPercentilesWithAesthetics()
    {
        var scores = PercentileRanker.ComputeScores(new Dictionary<string, CompositionMetrics>
        {
            ["low.jpg"] = new(0.1, 0.1, 2.0),
            ["mid.jpg"] = new(0.5, 0.5, 5.0),
            ["high.jpg"] = new(0.9, 0.9, 9.0)
        });

        Assert.Equal(0, scores["low.jpg"]);
        Assert.Equal(50, scores["mid.jpg"]);
        Assert.Equal(100, scores["high.jpg"]);

        // Mixed: low geometry (0.0), high aesthetic (1.0) -> 0.55 * 0 + 0.45 * 1 = 45
        var mixed = PercentileRanker.ComputeScores(new Dictionary<string, CompositionMetrics>
        {
            ["mixed.jpg"] = new(0.1, 0.1, 9.0),
            ["other.jpg"] = new(0.9, 0.9, 2.0)
        });

        Assert.Equal(45, mixed["mixed.jpg"]);
        Assert.Equal(55, mixed["other.jpg"]);
    }
}
