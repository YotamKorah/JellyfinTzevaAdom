using System.Text.Json;
using System.Text.Json.Serialization;

namespace SirenEval;

/// <summary>One labelled audio file. Same shape in manifest.json, the generated mixes and private.json.</summary>
public sealed class TestItem
{
    /// <summary>Gets or sets a unique id, e.g. "fs-123456" for Freesound sound 123456.</summary>
    public string Id { get; set; } = "";

    /// <summary>Gets or sets siren, trap, bed or mix.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Gets or sets a finer label, e.g. police, ambulance, israeli, car-alarm.</summary>
    public string? Subtype { get; set; }

    /// <summary>Gets or sets tune or holdout.</summary>
    public string Split { get; set; } = "tune";

    /// <summary>Gets or sets the siren segments, [start, end] in seconds. Empty for traps and beds.</summary>
    public List<double[]> Events { get; set; } = [];

    /// <summary>Gets or sets the audio file: absolute, or relative to the file that lists the item. Defaults to .cache/audio/&lt;id&gt;.*.</summary>
    public string? File { get; set; }

    /// <summary>Gets or sets the siren-to-bed level in dB, for mixes.</summary>
    public double? Snr { get; set; }

    /// <summary>Gets or sets a value indicating whether the detector is known not to catch this siren. Reported, but left out of recall.</summary>
    public bool KnownMiss { get; set; }

    [JsonIgnore]
    public string AudioPath { get; set; } = "";
}

public sealed class TestSetFile
{
    public List<TestItem> Items { get; set; } = [];
}

public static class TestSet
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = false,
    };

    /// <summary>Loads manifest.json, .cache/mixes/items.json and private.json, whichever exist.</summary>
    public static List<TestItem> Load(string root)
    {
        var items = new List<TestItem>();
        foreach (var listFile in new[]
        {
            Path.Combine(root, "manifest.json"),
            Path.Combine(root, ".cache", "mixes", "items.json"),
            Path.Combine(root, "private.json"),
        })
        {
            if (!System.IO.File.Exists(listFile))
            {
                continue;
            }

            var file = JsonSerializer.Deserialize<TestSetFile>(System.IO.File.ReadAllText(listFile), Json)
                ?? throw new InvalidDataException("Empty " + listFile);
            var dir = Path.GetDirectoryName(listFile)!;
            foreach (var item in file.Items)
            {
                item.AudioPath = item.File is { } f
                    ? Path.GetFullPath(Path.Combine(dir, f))
                    : FindCached(root, item.Id) ?? "";
                Validate(item, listFile);
                items.Add(item);
            }
        }

        var dup = items.GroupBy(i => i.Id).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null)
        {
            throw new InvalidDataException("Duplicate item id " + dup.Key);
        }

        return items;
    }

    private static string? FindCached(string root, string id)
    {
        var dir = Path.Combine(root, ".cache", "audio");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, id + ".*").FirstOrDefault() : null;
    }

    private static void Validate(TestItem item, string listFile)
    {
        string Where() => $"{item.Id} in {listFile}";
        if (item.Kind is not ("siren" or "trap" or "bed" or "mix"))
        {
            throw new InvalidDataException($"Unknown kind '{item.Kind}' for {Where()}");
        }

        if (item.Split is not ("tune" or "holdout"))
        {
            throw new InvalidDataException($"Unknown split '{item.Split}' for {Where()}");
        }

        if (item.Events.Any(e => e.Length != 2 || e[1] <= e[0] || e[0] < 0))
        {
            throw new InvalidDataException($"Bad event for {Where()}: each is [start, end] with end > start >= 0");
        }

        if (item.Kind == "siren" && item.Events.Count == 0)
        {
            throw new InvalidDataException($"Siren item without events: {Where()}");
        }

        if (item.KnownMiss && item.Kind != "siren")
        {
            throw new InvalidDataException($"knownMiss on a non-siren item: {Where()}");
        }

        if (item.Kind is "trap" or "bed" && item.Events.Count > 0)
        {
            throw new InvalidDataException($"{item.Kind} item with events: {Where()}");
        }
    }
}
