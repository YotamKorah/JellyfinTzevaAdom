using System.Collections.Generic;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>A detected sound event.</summary>
public class SirenEvent
{
    /// <summary>Gets or sets the start, in seconds from the beginning of the media.</summary>
    public double Start { get; set; }

    /// <summary>Gets or sets the end, in seconds.</summary>
    public double End { get; set; }

    public double PeakConfidence { get; set; }

    public string Category { get; set; } = "siren";

    /// <summary>Gets or sets the YAMNet class indices that triggered the event.</summary>
    public List<int> Classes { get; set; } = new();
}
