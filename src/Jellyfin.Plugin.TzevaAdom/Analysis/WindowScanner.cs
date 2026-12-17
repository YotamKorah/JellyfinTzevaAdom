using System;
using Jellyfin.Plugin.TzevaAdom.Detection;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>Receives the class scores of one window.</summary>
/// <param name="start">Window start, in seconds from the beginning of the audio.</param>
/// <param name="scores">Scores of every class. Only valid during the call.</param>
public delegate void WindowHandler(double start, ReadOnlySpan<float> scores);

/// <summary>
/// Slides the detector window over a stream of mono samples with a fixed hop and classifies each window.
/// Samples can arrive in chunks of any size; the result is the same as for one large chunk.
/// </summary>
public sealed class WindowScanner
{
    /// <summary>Samples between window starts (0.48 s at 16 kHz).</summary>
    public const int HopSamples = 7680;

    private readonly ISoundEventDetector _detector;
    private readonly WindowHandler _onWindow;
    private readonly float[] _scores;
    private float[] _buffer;
    private int _filled;
    private long _consumed; // samples dropped from the front of the buffer

    public WindowScanner(ISoundEventDetector detector, WindowHandler onWindow)
    {
        _detector = detector;
        _onWindow = onWindow;
        _scores = new float[LiteRtYamnetDetector.ClassCount];
        _buffer = new float[detector.WindowSampleCount * 4];
    }

    /// <summary>Adds samples and classifies every window that is now complete.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        var window = _detector.WindowSampleCount;
        if (_filled + samples.Length > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _filled + samples.Length));
        }

        samples.CopyTo(_buffer.AsSpan(_filled));
        _filled += samples.Length;

        var offset = 0;
        while (offset + window <= _filled)
        {
            _detector.Classify(_buffer.AsSpan(offset, window), _scores);
            _onWindow((_consumed + offset) / (double)_detector.SampleRate, _scores);
            offset += HopSamples;
        }

        // A window is longer than a hop, so offset < _filled here: the next window starts inside the buffer.
        Array.Copy(_buffer, offset, _buffer, 0, _filled - offset);
        _filled -= offset;
        _consumed += offset;
    }
}
