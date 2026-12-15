using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.TzevaAdom.Detection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>Analyses items when they are added to the library, and deletes results of removed items.</summary>
public sealed class LibraryWatcher : BackgroundService
{
    private readonly ILibraryManager _libraryManager;
    private readonly AnalysisService _analysis;
    private readonly DetectorManager _detector;
    private readonly ResultStore _store;
    private readonly ILogger<LibraryWatcher> _logger;
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>();

    public LibraryWatcher(ILibraryManager libraryManager, AnalysisService analysis, DetectorManager detector, ResultStore store, ILogger<LibraryWatcher> logger)
    {
        _libraryManager = libraryManager;
        _analysis = analysis;
        _detector = detector;
        _store = store;
        _logger = logger;
    }

    /// <summary>Gets the number of items waiting.</summary>
    public int Queued => _queue.Reader.Count;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        _libraryManager.ItemRemoved += OnItemRemoved;
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemRemoved -= OnItemRemoved;
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                if (!_detector.IsInstalled || _libraryManager.GetItemById(id) is not Video video || !_analysis.IsEligible(video) || !_analysis.NeedsAnalysis(video))
                {
                    continue;
                }

                await _analysis.AnalyzeAsync(video, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TzevaAdom failed to analyse new item {Id}", id);
            }
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Video)
        {
            _queue.Writer.TryWrite(e.Item.Id);
        }
    }

    private void OnItemRemoved(object? sender, ItemChangeEventArgs e) => _store.Delete(e.Item.Id);
}
