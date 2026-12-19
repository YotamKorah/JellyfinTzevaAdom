using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>
/// Keeps the siren tag on items in step with their results: adds it back after a metadata
/// refresh removes it, and moves or removes it when an admin changes or turns off the tag.
/// </summary>
public sealed class TagService : IHostedService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ResultStore _store;
    private readonly ILogger<TagService> _logger;
    private readonly string _appliedTagFile;
    private readonly SemaphoreSlim _reconcileLock = new(1, 1);
    private string? _appliedTag;

    public TagService(ILibraryManager libraryManager, ResultStore store, ILogger<TagService> logger)
    {
        _libraryManager = libraryManager;
        _store = store;
        _logger = logger;
        _appliedTagFile = Path.Combine(Plugin.Instance!.DataRoot, "applied-tag.txt");
        try
        {
            _appliedTag = File.Exists(_appliedTagFile) ? File.ReadAllText(_appliedTagFile).Trim() : null;
        }
        catch (IOException)
        {
            _appliedTag = null;
        }
    }

    private static Configuration.PluginConfiguration Config => Plugin.Instance!.Configuration;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated += OnItemUpdated;
        Plugin.Instance!.ConfigurationChanged += OnConfigurationChanged;
        _ = ReconcileInBackground();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemUpdated -= OnItemUpdated;
        Plugin.Instance!.ConfigurationChanged -= OnConfigurationChanged;
        return Task.CompletedTask;
    }

    /// <summary>Adds or removes the siren tag so it matches the stored result.</summary>
    public Task ApplyAsync(BaseItem item, ItemResult? result, CancellationToken cancellationToken)
        => ApplyAsync(item, Wants(result), Config.TagText, ReadAppliedTag(), cancellationToken);

    /// <summary>Brings the tag of every analysed item in step with the current settings.</summary>
    public async Task ReconcileAllAsync(CancellationToken cancellationToken)
    {
        await _reconcileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Read the settings once: a settings change during this pass gets its own pass, which
            // must start from the tag text this pass actually put on the items.
            var tag = Config.TagText;
            var previousTag = ReadAppliedTag();
            var changed = 0;
            var failed = 0;
            foreach (var result in _store.All())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = _libraryManager.GetItemById(result.ItemId);
                if (item is null)
                {
                    continue;
                }

                try
                {
                    if (await ApplyAsync(item, Wants(result), tag, previousTag, cancellationToken).ConfigureAwait(false))
                    {
                        changed++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    _logger.LogWarning(ex, "TzevaAdom could not update the siren tag on {Name}", item.Name);
                }
            }

            // Keep the old tag text while any item may still carry it, so the next pass removes it.
            if (failed == 0)
            {
                WriteAppliedTag(tag);
            }

            if (changed > 0)
            {
                _logger.LogInformation("TzevaAdom updated the siren tag on {Count} item(s)", changed);
            }
        }
        finally
        {
            _reconcileLock.Release();
        }
    }

    /// <summary>
    /// Works out an item's new tags. Returns null when they don't need to change.
    /// </summary>
    /// <param name="current">The item's tags now.</param>
    /// <param name="want">Whether the item should carry the siren tag.</param>
    /// <param name="tag">The siren tag text now configured.</param>
    /// <param name="previousTag">The tag text used before the last settings change, removed if it differs.</param>
    internal static string[]? ComputeTags(IReadOnlyList<string> current, bool want, string tag, string? previousTag)
    {
        var tags = current.ToList();
        var changed = false;
        if (!string.IsNullOrWhiteSpace(previousTag) && !string.Equals(previousTag, tag, StringComparison.OrdinalIgnoreCase))
        {
            changed |= tags.RemoveAll(t => string.Equals(t, previousTag, StringComparison.OrdinalIgnoreCase)) > 0;
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var has = tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
            if (want && !has)
            {
                tags.Add(tag);
                changed = true;
            }
            else if (!want && has)
            {
                tags.RemoveAll(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
                changed = true;
            }
        }

        return changed ? tags.ToArray() : null;
    }

    /// <returns>True when the item's tags were changed.</returns>
    private static async Task<bool> ApplyAsync(BaseItem item, bool want, string tag, string? previousTag, CancellationToken cancellationToken)
    {
        var tags = ComputeTags(item.Tags, want, tag, previousTag);
        if (tags is null)
        {
            return false;
        }

        item.Tags = tags;
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static bool Wants(ItemResult? result) => Config.TagEnabled && result is { Events.Count: > 0 };

    /// <summary>Gets the tag text the items were last brought in step with.</summary>
    private string? ReadAppliedTag() => _appliedTag;

    private void WriteAppliedTag(string tag)
    {
        if (string.Equals(_appliedTag, tag, StringComparison.Ordinal))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_appliedTagFile)!);
        File.WriteAllText(_appliedTagFile, tag);
        _appliedTag = tag;
    }

    private void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        // A metadata refresh can replace the tags. Put the siren tag back if it went missing.
        // ApplyAsync saves the item, which raises ItemUpdated again; by then nothing needs to change.
        var result = _store.Get(e.Item.Id);
        if (result is null || ComputeTags(e.Item.Tags, Wants(result), Config.TagText, ReadAppliedTag()) is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ApplyAsync(e.Item, result, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "TzevaAdom could not restore the siren tag on {Name}", e.Item.Name);
            }
        });
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration e) => _ = ReconcileInBackground();

    private async Task ReconcileInBackground()
    {
        try
        {
            await Task.Yield();
            await ReconcileAllAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TzevaAdom could not update the siren tags");
        }
    }
}
