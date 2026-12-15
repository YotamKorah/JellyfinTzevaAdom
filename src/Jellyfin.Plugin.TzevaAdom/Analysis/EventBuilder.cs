using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>
/// Turns per-window scores into events: threshold with hysteresis, drop short events, merge close ones.
/// </summary>
public sealed class EventBuilder
{
    private readonly double _on;
    private readonly double _off;
    private readonly double _windowSeconds;
    private readonly double _minDuration;
    private readonly double _mergeGap;
    private readonly List<SirenEvent> _raw = new();
    private SirenEvent? _open;

    public EventBuilder(double threshold, double windowSeconds = 0.975, double minDuration = 1.0, double mergeGap = 10.0, double hysteresis = 0.6)
    {
        _on = threshold;
        _off = threshold * hysteresis;
        _windowSeconds = windowSeconds;
        _minDuration = minDuration;
        _mergeGap = mergeGap;
    }

    /// <summary>Adds the next window's score. Windows must be added in time order.</summary>
    /// <param name="start">Window start, in seconds.</param>
    /// <param name="score">Highest score among the category's classes.</param>
    /// <param name="topClass">Class index with that score.</param>
    public void Add(double start, double score, int topClass)
    {
        var end = start + _windowSeconds;
        if (_open is null)
        {
            if (score >= _on)
            {
                _open = new SirenEvent { Start = start, End = end, PeakConfidence = score, Classes = { topClass } };
            }

            return;
        }

        if (score >= _off)
        {
            _open.End = end;
            _open.PeakConfidence = Math.Max(_open.PeakConfidence, score);
            if (!_open.Classes.Contains(topClass))
            {
                _open.Classes.Add(topClass);
            }
        }
        else
        {
            _raw.Add(_open);
            _open = null;
        }
    }

    /// <summary>Closes any open event and returns the final, merged events.</summary>
    public List<SirenEvent> Build()
    {
        if (_open is not null)
        {
            _raw.Add(_open);
            _open = null;
        }

        var result = new List<SirenEvent>();
        foreach (var e in _raw.Where(e => e.End - e.Start >= _minDuration).OrderBy(e => e.Start))
        {
            var last = result.Count > 0 ? result[^1] : null;
            if (last is not null && e.Start - last.End < _mergeGap)
            {
                last.End = Math.Max(last.End, e.End);
                last.PeakConfidence = Math.Max(last.PeakConfidence, e.PeakConfidence);
                last.Classes = last.Classes.Union(e.Classes).ToList();
            }
            else
            {
                result.Add(e);
            }
        }

        _raw.Clear();
        return result;
    }
}
