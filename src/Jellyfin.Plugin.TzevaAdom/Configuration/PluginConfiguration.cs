using System;
using System.Collections.Generic;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TzevaAdom.Configuration;

/// <summary>What happens when a siren is about to play.</summary>
public enum AlertAction
{
    /// <summary>Show a warning only.</summary>
    Warn = 0,

    /// <summary>Warn and lower the volume during the siren.</summary>
    LowerVolume = 1,

    /// <summary>Warn and skip past the siren.</summary>
    Skip = 2,
}

/// <summary>A user's alert settings, set by an admin.</summary>
public class UserPreference
{
    public Guid UserId { get; set; }

    public bool Enabled { get; set; } = true;

    public AlertAction Action { get; set; } = AlertAction.Warn;

    /// <summary>Gets or sets how many seconds before the siren the warning appears.</summary>
    public double LeadSeconds { get; set; } = 5;

    /// <summary>Gets or sets the lowered volume, as a percentage of the current loudness.</summary>
    public int VolumePercent { get; set; } = 20;
}

/// <summary>Plugin settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the library ids to analyse. Empty means all movie and TV libraries.</summary>
    public List<Guid> LibraryIds { get; set; } = new();

    /// <summary>Gets or sets the window score threshold for a siren.</summary>
    public double Threshold { get; set; } = 0.35;

    /// <summary>Gets or sets a value indicating whether items with sirens get a tag.</summary>
    public bool TagEnabled { get; set; } = true;

    public string TagText { get; set; } = "⚠ Sirens";

    /// <summary>Gets or sets a value indicating whether native apps get a ⚠ badge on the posters of items with sirens.</summary>
    public bool PosterBadgeEnabled { get; set; } = true;

    /// <summary>Gets or sets the ffmpeg thread count used for audio extraction.</summary>
    public int FfmpegThreads { get; set; } = 1;

    /// <summary>Gets or sets the defaults for users without their own settings.</summary>
    public UserPreference DefaultPreference { get; set; } = new();

    public List<UserPreference> UserPreferences { get; set; } = new();
}
