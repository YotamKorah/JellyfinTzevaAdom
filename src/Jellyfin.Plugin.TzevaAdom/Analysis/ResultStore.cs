using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Jellyfin.Plugin.TzevaAdom.Analysis;

/// <summary>
/// Stores one JSON file per item under &lt;DataPath&gt;/tzevaadom/results.
/// The MVP uses files; the specification's SQLite store replaces this later.
/// </summary>
public class ResultStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly string _dir;
    private readonly ConcurrentDictionary<Guid, ItemResult> _cache = new();
    private bool _loaded;

    public ResultStore(string dataRoot)
    {
        _dir = Path.Combine(dataRoot, "results");
    }

    public ItemResult? Get(Guid itemId)
    {
        EnsureLoaded();
        return _cache.TryGetValue(itemId, out var r) ? r : null;
    }

    public ItemResult[] All()
    {
        EnsureLoaded();
        return _cache.Values.ToArray();
    }

    public void Save(ItemResult result)
    {
        Directory.CreateDirectory(_dir);
        var path = PathFor(result.ItemId);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(result, JsonOptions));
        File.Move(tmp, path, true);
        _cache[result.ItemId] = result;
    }

    public void Delete(Guid itemId)
    {
        _cache.TryRemove(itemId, out _);
        var path = PathFor(itemId);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string PathFor(Guid id) => Path.Combine(_dir, id.ToString("N") + ".json");

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        lock (_cache)
        {
            if (_loaded)
            {
                return;
            }

            if (Directory.Exists(_dir))
            {
                foreach (var f in Directory.EnumerateFiles(_dir, "*.json"))
                {
                    try
                    {
                        var r = JsonSerializer.Deserialize<ItemResult>(File.ReadAllText(f), JsonOptions);
                        if (r is not null)
                        {
                            _cache[r.ItemId] = r;
                        }
                    }
                    catch (JsonException)
                    {
                        // A corrupt result is ignored; the item will be analysed again.
                    }
                }
            }

            _loaded = true;
        }
    }
}
