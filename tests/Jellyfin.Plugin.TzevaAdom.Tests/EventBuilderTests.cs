using Jellyfin.Plugin.TzevaAdom.Analysis;
using Xunit;

namespace Jellyfin.Plugin.TzevaAdom.Tests;

public class EventBuilderTests
{
    private const double Hop = 0.48;

    private static List<SirenEvent> Run(double threshold, params double[] scores)
    {
        var b = new EventBuilder(threshold);
        for (var i = 0; i < scores.Length; i++)
        {
            b.Add(i * Hop, scores[i], 390);
        }

        return b.Build();
    }

    [Fact]
    public void NoScoresAboveThreshold_NoEvents() => Assert.Empty(Run(0.5, 0.1, 0.2, 0.4, 0.1));

    [Fact]
    public void SingleWindow_IsShorterThanOneSecond_Dropped() => Assert.Empty(Run(0.5, 0.0, 0.9, 0.0, 0.0));

    [Fact]
    public void TwoWindows_FormOneEvent()
    {
        var e = Assert.Single(Run(0.5, 0.0, 0.9, 0.8, 0.0));
        Assert.Equal(Hop, e.Start, 3);
        Assert.Equal((2 * Hop) + 0.975, e.End, 3);
        Assert.Equal(0.9, e.PeakConfidence, 3);
    }

    [Fact]
    public void Hysteresis_KeepsEventOpenAboveLowerThreshold()
    {
        // 0.35 is below the 0.5 start threshold but above the 0.3 hold threshold.
        var e = Assert.Single(Run(0.5, 0.9, 0.35, 0.35, 0.9, 0.0));
        Assert.Equal(0, e.Start, 3);
        Assert.Equal((3 * Hop) + 0.975, e.End, 3);
    }

    [Fact]
    public void Hysteresis_DoesNotStartBelowThreshold() => Assert.Empty(Run(0.5, 0.4, 0.4, 0.4, 0.4));

    [Fact]
    public void EventsCloserThanTenSeconds_AreMerged()
    {
        var scores = new double[40];
        scores[0] = scores[1] = 0.9;   // 0 .. 1.455
        scores[20] = scores[21] = 0.9; // 9.6 .. 11.055 (gap ~8 s)
        var e = Assert.Single(Run(0.5, scores));
        Assert.Equal(0, e.Start, 3);
        Assert.Equal((21 * Hop) + 0.975, e.End, 3);
    }

    [Fact]
    public void EventsFurtherApart_StaySeparate()
    {
        var scores = new double[60];
        scores[0] = scores[1] = 0.9;
        scores[40] = scores[41] = 0.9; // gap ~17.7 s
        Assert.Equal(2, Run(0.5, scores).Count);
    }

    [Fact]
    public void OpenEventAtEnd_IsClosed()
    {
        var e = Assert.Single(Run(0.5, 0.0, 0.9, 0.9, 0.9));
        Assert.Equal((3 * Hop) + 0.975, e.End, 3);
    }

    [Fact]
    public void Classes_AreCollected()
    {
        var b = new EventBuilder(0.5);
        b.Add(0, 0.9, 390);
        b.Add(Hop, 0.9, 317);
        b.Add(2 * Hop, 0.9, 390);
        Assert.Equal(new[] { 390, 317 }, Assert.Single(b.Build()).Classes);
    }
}
