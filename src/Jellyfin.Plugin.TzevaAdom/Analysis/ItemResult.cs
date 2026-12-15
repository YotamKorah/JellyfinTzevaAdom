using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>The result of analysing one item.</summary>
public class ItemResult
{
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets the file fingerprint: path, size and modification time.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Gets or sets the fingerprint of the detector and settings that produced the result.</summary>
    public string DetectorFingerprint { get; set; } = string.Empty;

    public int? AudioStreamIndex { get; set; }

    public DateTime AnalyzedAt { get; set; }

    /// <summary>Gets or sets "ok" or "failed".</summary>
    public string Status { get; set; } = "ok";

    public string? Error { get; set; }

    public List<SirenEvent> Events { get; set; } = new();
}
