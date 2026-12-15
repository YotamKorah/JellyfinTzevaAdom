using System;

namespace Jellyfin.Plugin.TzevaAdom.Detection;

/// <summary>
/// Classifies fixed-size windows of mono audio into per-class confidence scores.
/// Nothing outside the implementation knows which model or runtime is used.
/// </summary>
public interface ISoundEventDetector : IDisposable
{
    /// <summary>Gets a short identifier of the detector, stored with results.</summary>
    string Name { get; }

    /// <summary>Gets the number of samples in one window.</summary>
    int WindowSampleCount { get; }

    /// <summary>Gets the expected sample rate in Hz.</summary>
    int SampleRate { get; }

    /// <summary>Classifies one window.</summary>
    /// <param name="window">Exactly <see cref="WindowSampleCount"/> samples in [-1, 1].</param>
    /// <param name="scores">Receives one score per class.</param>
    void Classify(ReadOnlySpan<float> window, Span<float> scores);
}
