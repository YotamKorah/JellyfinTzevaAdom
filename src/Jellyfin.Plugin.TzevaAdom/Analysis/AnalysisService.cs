using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.TzevaAdom.Detection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>Analyses items for sirens. Runs one item at a time.</summary>
public class AnalysisService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly ISessionManager _sessionManager;
    private readonly DetectorManager _detectorManager;
    private readonly ResultStore _store;
    private readonly ILogger<AnalysisService> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public AnalysisService(
        ILibraryManager libraryManager,
        IMediaEncoder mediaEncoder,
        ISessionManager sessionManager,
        DetectorManager detectorManager,
        ResultStore store,
        ILogger<AnalysisService> logger)
    {
        _libraryManager = libraryManager;
        _mediaEncoder = mediaEncoder;
        _sessionManager = sessionManager;
        _detectorManager = detectorManager;
        _store = store;
        _logger = logger;
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance!.Configuration;

    /// <summary>Gets the item being analysed, if any.</summary>
    public string? Current { get; private set; }

    /// <summary>Gets all items the plugin should analyse.</summary>
    public Video[] GetEligibleItems()
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Episode],
            IsVirtualItem = false,
            Recursive = true,
        });
        return items.OfType<Video>().Where(IsEligible).ToArray();
    }

    public bool IsEligible(BaseItem item)
    {
        if (item is not (MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Episode)
            || item.IsVirtualItem || string.IsNullOrEmpty(item.Path) || !File.Exists(item.Path))
        {
            return false;
        }

        var libs = Config.LibraryIds;
        return libs.Count == 0 || _libraryManager.GetCollectionFolders(item).Any(f => libs.Contains(f.Id));
    }

    /// <summary>Returns true when the item has no up-to-date result.</summary>
    public bool NeedsAnalysis(Video item)
    {
        var existing = _store.Get(item.Id);
        return existing is null
            || existing.Fingerprint != FileFingerprint(item)
            || existing.DetectorFingerprint != DetectorRelease.Fingerprint(Config.Threshold);
    }

    /// <summary>Analyses one item and stores the result.</summary>
    public async Task AnalyzeAsync(Video item, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Current = item.Name;
            var result = new ItemResult
            {
                ItemId = item.Id,
                Fingerprint = FileFingerprint(item),
                DetectorFingerprint = DetectorRelease.Fingerprint(Config.Threshold),
                AnalyzedAt = DateTime.UtcNow,
            };
            try
            {
                result.AudioStreamIndex = DefaultAudioStreamIndex(item);
                result.Events = await DetectAsync(item.Path, result.AudioStreamIndex, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "TzevaAdom analysis failed for {Name}", item.Name);
                result.Status = "failed";
                result.Error = ex.Message;
            }

            _store.Save(result);
            await ApplyTagAsync(item, result, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("TzevaAdom analysed {Name}: {Count} siren event(s)", item.Name, result.Events.Count);
        }
        finally
        {
            Current = null;
            _lock.Release();
        }
    }

    /// <summary>Adds or removes the siren tag so it matches the stored result.</summary>
    public async Task ApplyTagAsync(BaseItem item, ItemResult? result, CancellationToken cancellationToken)
    {
        var tag = Config.TagText;
        var want = Config.TagEnabled && result is { Events.Count: > 0 };
        var has = item.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
        if (want == has || string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        item.Tags = want ? [.. item.Tags, tag] : item.Tags.Where(t => !string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)).ToArray();
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
    }

    internal static string FileFingerprint(BaseItem item)
    {
        var fi = new FileInfo(item.Path);
        return FormattableString.Invariant($"{item.Path}|{(fi.Exists ? fi.Length : -1)}|{(fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0)}");
    }

    private static int? DefaultAudioStreamIndex(Video item)
    {
        var audio = item.GetMediaStreams().Where(s => s.Type == MediaStreamType.Audio).ToList();
        return (audio.FirstOrDefault(s => s.IsDefault) ?? audio.FirstOrDefault())?.Index;
    }

    private async Task<System.Collections.Generic.List<SirenEvent>> DetectAsync(string path, int? streamIndex, CancellationToken cancellationToken)
    {
        using var detector = _detectorManager.Create();
        var builder = new EventBuilder(Config.Threshold);
        var scanner = new WindowScanner(detector, (start, scores) => builder.Add(start, SirenCategory.Score(scores, out var top), top));
        await AudioDecoder.DecodeAsync(
            _mediaEncoder.EncoderPath,
            AudioDecoder.Arguments(path, streamIndex, Config.FfmpegThreads),
            scanner.Push,
            WaitWhileTranscodingAsync,
            cancellationToken).ConfigureAwait(false);
        return builder.Build();
    }

    private async Task WaitWhileTranscodingAsync(CancellationToken cancellationToken)
    {
        while (_sessionManager.Sessions.Any(s => s.TranscodingInfo is not null))
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
    }
}
