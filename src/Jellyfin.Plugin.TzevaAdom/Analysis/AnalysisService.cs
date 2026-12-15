using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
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
    /// <summary>YAMNet classes in the siren category.</summary>
    public static readonly int[] SirenClasses = [316, 317, 318, 319, 390, 391];

    private const int HopSamples = 7680; // 0.48 s at 16 kHz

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
            || existing.DetectorFingerprint != DetectorManager.Fingerprint(Config.Threshold);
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
                DetectorFingerprint = DetectorManager.Fingerprint(Config.Threshold),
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
        var window = detector.WindowSampleCount;
        var rate = (double)detector.SampleRate;
        var scores = new float[LiteRtYamnetDetector.ClassCount];
        var builder = new EventBuilder(Config.Threshold);

        var psi = new ProcessStartInfo(_mediaEncoder.EncoderPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-threads", Config.FfmpegThreads.ToString(CultureInfo.InvariantCulture), "-i", path })
        {
            psi.ArgumentList.Add(a);
        }

        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add(streamIndex is { } i ? "0:" + i.ToString(CultureInfo.InvariantCulture) : "0:a:0");
        foreach (var a in new[] { "-vn", "-sn", "-dn", "-ac", "1", "-ar", "16000", "-f", "f32le", "pipe:1" })
        {
            psi.ArgumentList.Add(a);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
            // Not allowed on every platform; ignore.
        }

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await using var stdout = process.StandardOutput.BaseStream;
        var samples = new float[window * 4];
        var filled = 0;
        long consumed = 0; // samples dropped from the front of the buffer
        var byteBuf = ArrayPool<byte>.Shared.Rent(65536);
        var carry = 0;
        try
        {
            while (true)
            {
                await WaitWhileTranscodingAsync(cancellationToken).ConfigureAwait(false);
                var read = await stdout.ReadAsync(byteBuf.AsMemory(carry, byteBuf.Length - carry), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var total = carry + read;
                var count = total / 4;
                if (filled + count > samples.Length)
                {
                    Array.Resize(ref samples, Math.Max(samples.Length * 2, filled + count));
                }

                Buffer.BlockCopy(byteBuf, 0, samples, filled * 4, count * 4);
                filled += count;
                carry = total - (count * 4);
                Array.Copy(byteBuf, count * 4, byteBuf, 0, carry);

                var offset = 0;
                while (offset + window <= filled)
                {
                    detector.Classify(samples.AsSpan(offset, window), scores);
                    var top = SirenClasses.MaxBy(c => scores[c]);
                    builder.Add((consumed + offset) / rate, scores[top], top);
                    offset += HopSamples;
                }

                Array.Copy(samples, offset, samples, 0, filled - offset);
                filled -= offset;
                consumed += offset;
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("ffmpeg failed: " + (await stderrTask.ConfigureAwait(false)).Trim());
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(byteBuf);
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }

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
