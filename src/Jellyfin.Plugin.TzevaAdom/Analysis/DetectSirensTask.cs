using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TzevaAdom.Detection;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>Nightly scheduled task that analyses every eligible item without an up-to-date result.</summary>
public class DetectSirensTask : IScheduledTask
{
    private readonly AnalysisService _analysis;
    private readonly DetectorManager _detector;
    private readonly ResultStore _store;
    private readonly TagService _tags;
    private readonly ILogger<DetectSirensTask> _logger;

    public DetectSirensTask(AnalysisService analysis, DetectorManager detector, ResultStore store, TagService tags, ILogger<DetectSirensTask> logger)
    {
        _analysis = analysis;
        _detector = detector;
        _store = store;
        _tags = tags;
        _logger = logger;
    }

    public string Name => "Detect sirens";

    public string Key => "TzevaAdomDetectSirens";

    public string Description => "Analyses media for sirens so viewers can be warned.";

    public string Category => "TzevaAdom";

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!_detector.IsInstalled)
        {
            _logger.LogWarning("TzevaAdom detector not installed; skipping analysis. Install it from the plugin page.");
            return;
        }

        var items = _analysis.GetEligibleItems();
        for (var i = 0; i < items.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            if (_analysis.NeedsAnalysis(item))
            {
                await _analysis.AnalyzeAsync(item, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Metadata refreshes can drop the tag; put it back.
                await _tags.ApplyAsync(item, _store.Get(item.Id), cancellationToken).ConfigureAwait(false);
            }

            progress.Report(100.0 * (i + 1) / items.Length);
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(3).Ticks };
    }
}
