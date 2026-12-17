using Jellyfin.Plugin.TzevaAdom.Analysis;
using Jellyfin.Plugin.TzevaAdom.Detection;
using Xunit;

namespace Jellyfin.Plugin.TzevaAdom.Tests;

public class WindowScannerTests
{
    /// <summary>Puts the window's first sample into class 0, so tests can see which samples a window covered.</summary>
    private sealed class FirstSampleDetector : ISoundEventDetector
    {
        public string Name => "fake";

        public int WindowSampleCount => LiteRtYamnetDetector.WindowSamples;

        public int SampleRate => 16000;

        public void Classify(ReadOnlySpan<float> window, Span<float> scores) => scores[0] = window[0];

        public void Dispose()
        {
        }
    }

    private static List<(double Start, float First)> Scan(float[] samples, int chunk)
    {
        var seen = new List<(double, float)>();
        var scanner = new WindowScanner(new FirstSampleDetector(), (start, scores) => seen.Add((start, scores[0])));
        for (var i = 0; i < samples.Length; i += chunk)
        {
            scanner.Push(samples.AsSpan(i, Math.Min(chunk, samples.Length - i)));
        }

        return seen;
    }

    private static float[] Ramp(int n) => Enumerable.Range(0, n).Select(i => (float)i).ToArray();

    [Fact]
    public void WindowsStartEveryHop()
    {
        var samples = Ramp(16000 * 5);
        var seen = Scan(samples, samples.Length);
        var expected = (samples.Length - LiteRtYamnetDetector.WindowSamples) / WindowScanner.HopSamples + 1;
        Assert.Equal(expected, seen.Count);
        for (var i = 0; i < seen.Count; i++)
        {
            Assert.Equal(i * 0.48, seen[i].Start, 6);
            Assert.Equal(i * WindowScanner.HopSamples, seen[i].First);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(7681)]
    [InlineData(65536 / 4)]
    public void ChunkSize_DoesNotChangeWindows(int chunk)
    {
        var samples = Ramp(16000 * 5);
        Assert.Equal(Scan(samples, samples.Length), Scan(samples, chunk));
    }

    [Fact]
    public void ShorterThanOneWindow_NoWindows() => Assert.Empty(Scan(Ramp(LiteRtYamnetDetector.WindowSamples - 1), 4096));
}
