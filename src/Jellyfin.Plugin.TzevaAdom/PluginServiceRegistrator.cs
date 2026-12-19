using System.IO;
using Jellyfin.Plugin.TzevaAdom.Analysis;
using Jellyfin.Plugin.TzevaAdom.Detection;
using Jellyfin.Plugin.TzevaAdom.Web;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TzevaAdom;

/// <summary>Registers the plugin's services.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<DetectorManager>();
        serviceCollection.AddSingleton(sp => new ResultStore(Path.Combine(sp.GetRequiredService<IApplicationPaths>().DataPath, "tzevaadom")));
        serviceCollection.AddSingleton<TagService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<TagService>());
        serviceCollection.AddSingleton<AnalysisService>();
        serviceCollection.AddSingleton<LibraryWatcher>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<LibraryWatcher>());
        serviceCollection.AddTransient<IStartupFilter, ScriptInjectionStartupFilter>();
        serviceCollection.AddSingleton<ImageTagFilter>();
        serviceCollection.AddSingleton<PosterImageFilter>();
        serviceCollection.Configure<MvcOptions>(options =>
        {
            options.Filters.AddService<ImageTagFilter>();
            options.Filters.AddService<PosterImageFilter>();
        });
    }
}
