using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.TzevaAdom.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.TzevaAdom;

/// <summary>The JellyfinTzevaAdom plugin.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        DataRoot = System.IO.Path.Combine(applicationPaths.DataPath, "tzevaadom");
    }

    public static Plugin? Instance { get; private set; }

    /// <summary>Gets the plugin's data folder: &lt;DataPath&gt;/tzevaadom.</summary>
    public string DataRoot { get; }

    /// <inheritdoc />
    public override string Name => "TzevaAdom";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("5c1b7f0e-3a7d-4e57-9a8c-2f6d0b1e7a11");

    /// <inheritdoc />
    public override string Description => "Detects sirens in media ahead of time and alerts viewers.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace),
        };
    }
}
