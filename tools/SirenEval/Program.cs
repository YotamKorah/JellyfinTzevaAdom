// Scores the siren test set with the plugin's own detection code and measures recall and false alarms.
// See testset/README.md.
using System.Globalization;
using Jellyfin.Plugin.TzevaAdom.Detection;
using SirenEval;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var options = Options.Parse(args);
if (options.Command is null or "help" or "--help" or "-h")
{
    Console.WriteLine("""
        Usage: SirenEval <command> [options]

        Commands:
          fetch-detector   download the pinned YAMNet model and LiteRT runtime into testset/.cache/detector
          score            run the detector on every item that has no up-to-date cached scores
          eval             build events from cached scores and report recall, precision and false alarms
          sweep            eval over a range of thresholds

        Options:
          --testset <dir>     test set folder (default: <repo>/testset)
          --ffmpeg <path>     ffmpeg executable (default: ffmpeg)
          --force             score: re-score every item
          --split <s>         eval/sweep: tune, holdout or all (default: tune)
          --threshold <x>     eval: window score threshold (default 0.35)
          --hysteresis <x>    hold threshold as a fraction of the threshold (default 0.6)
          --min <s>           drop events shorter than this (default 1.0)
          --gap <s>           merge events closer than this (default 10.0)
          --classes <a,b>     YAMNet classes that make up the siren score (default: the plugin's)
          --details           eval: list every miss and false alarm
          --target <x>        sweep: recall to aim for (default 0.97)
          --from/--to/--step  sweep: threshold range (default 0.05, 0.90, 0.025)
        """);
    return 0;
}

var root = options.Get("testset") ?? Path.Combine(FindRepoRoot(), "testset");
var settings = new Settings(
    options.GetDouble("threshold", 0.35),
    options.GetDouble("hysteresis", 0.6),
    options.GetDouble("min", 1.0),
    options.GetDouble("gap", 10.0),
    options.Get("classes") is { } cl ? [.. cl.Split(',').Select(c => int.Parse(c, CultureInfo.InvariantCulture))] : null);

switch (options.Command)
{
    case "fetch-detector":
    {
        var (lib, model) = await Scoring.EnsureDetectorAsync(root);
        Console.WriteLine($"Detector {DetectorRelease.Version}: {lib}, {model}");
        return 0;
    }

    case "score":
    {
        var items = TestSet.Load(root);
        var (lib, model) = await Scoring.EnsureDetectorAsync(root);
        using var detector = new LiteRtYamnetDetector(lib, model);
        await Scoring.ScoreAllAsync(root, items, detector, options.Get("ffmpeg") ?? "ffmpeg", options.Has("force"));
        return 0;
    }

    case "eval":
    {
        var scored = LoadScored(root, options.Get("split") ?? "tune");
        var report = Evaluation.Run(scored, settings);
        Print(report, options.Get("split") ?? "tune", options.Has("details"));
        return 0;
    }

    case "sweep":
    {
        var scored = LoadScored(root, options.Get("split") ?? "tune");
        var target = options.GetDouble("target", 0.97);
        Console.WriteLine("threshold,recall,precision,false_alarms,false_alarms_per_hour");
        double? best = null;
        for (var t = options.GetDouble("from", 0.05); t <= options.GetDouble("to", 0.90) + 1e-9; t += options.GetDouble("step", 0.025))
        {
            var r = Evaluation.Run(scored, settings with { Threshold = t });
            Console.WriteLine($"{t:F3},{r.Recall:F4},{r.Precision:F4},{r.FalseAlarms},{r.FalseAlarmsPerHour:F2}");
            if (r.Recall >= target)
            {
                best = t;
            }
        }

        Console.WriteLine(best is { } b
            ? $"# highest threshold with recall >= {target:F2}: {b:F3}"
            : $"# no threshold reaches recall {target:F2}");
        return 0;
    }

    default:
        Console.Error.WriteLine($"Unknown command '{options.Command}'. Run with --help.");
        return 2;
}

static List<(TestItem Item, ScoreFile Scores)> LoadScored(string root, string split)
{
    var items = TestSet.Load(root).Where(i => split == "all" || i.Split == split).ToList();
    var scored = new List<(TestItem, ScoreFile)>();
    var unscored = new List<string>();
    foreach (var item in items)
    {
        if (Scoring.Load(root, item.Id) is { } s)
        {
            scored.Add((item, s));
        }
        else
        {
            unscored.Add(item.Id);
        }
    }

    if (unscored.Count > 0)
    {
        Console.Error.WriteLine($"Warning: {unscored.Count} item(s) have no scores and are left out (run score): {string.Join(", ", unscored.Take(10))}");
    }

    if (scored.Count == 0)
    {
        throw new InvalidOperationException($"No scored items in split '{split}'.");
    }

    return scored;
}

static void Print(Report r, string split, bool details)
{
    var s = r.Settings;
    Console.WriteLine($"Settings: classes {string.Join(',', s.SirenClasses)}, threshold {s.Threshold:F3}, hysteresis {s.Hysteresis:F2}, min {s.MinDuration:F1} s, gap {s.MergeGap:F1} s; split {split}");
    Console.WriteLine($"Audio: {r.Hours:F2} h, of which {r.NegativeHours:F2} h without sirens");
    Console.WriteLine($"Recall:       {r.Recall:P1} ({r.Labels.Count(l => l.Hit)}/{r.Labels.Count} siren events)");
    Console.WriteLine($"Precision:    {r.Precision:P1} ({r.Detections.Count(d => d.True)}/{r.Detections.Count} detections)");
    Console.WriteLine($"False alarms: {r.FalseAlarms} ({r.FalseAlarmsPerHour:F2} per hour without sirens)");
    if (r.KnownMisses.Count > 0)
    {
        Console.WriteLine($"Known misses: {r.KnownMisses.Count(l => l.Hit)}/{r.KnownMisses.Count} caught (not in recall): {string.Join(", ", r.KnownMisses.Select(l => l.Item.Id + (l.Hit ? " caught" : "")))}");
    }

    var onsets = r.Labels.Where(l => l.OnsetError is not null).Select(l => l.OnsetError!.Value).Order().ToList();
    if (onsets.Count > 0)
    {
        Console.WriteLine($"Onset error:  median {Percentile(onsets, 0.5):+0.00;-0.00} s, p90 {Percentile(onsets, 0.9):+0.00;-0.00} s, {onsets.Count(o => o > 1)} detected more than 1 s late");
    }

    PrintGroups("By subtype", r.Labels.GroupBy(l => l.Item.Subtype ?? "-"));
    PrintGroups("By SNR (mixes)", r.Labels.Where(l => l.Item.Snr is not null).GroupBy(l => FormattableString.Invariant($"{l.Item.Snr:+0;-0} dB")));
    PrintGroups("By kind", r.Labels.GroupBy(l => l.Item.Kind));

    var fa = r.Detections.Where(d => !d.True).GroupBy(d => d.Item.Kind + (d.Item.Subtype is { } st ? "/" + st : "")).OrderByDescending(g => g.Count());
    if (fa.Any())
    {
        Console.WriteLine("False alarms by source: " + string.Join(", ", fa.Select(g => $"{g.Key} {g.Count()}")));
    }

    if (details)
    {
        foreach (var l in r.Labels.Where(l => !l.Hit))
        {
            Console.WriteLine($"  MISS  {l.Item.Id} [{l.Start:F1}-{l.End:F1}] {l.Item.Subtype}");
        }

        foreach (var d in r.Detections.Where(d => !d.True))
        {
            Console.WriteLine($"  FALSE {d.Item.Id} [{d.Event.Start:F1}-{d.Event.End:F1}] peak {d.Event.PeakConfidence:F2} classes {string.Join("/", d.Event.Classes)}");
        }
    }
}

static void PrintGroups(string title, IEnumerable<IGrouping<string, LabelResult>> groups)
{
    var list = groups.OrderBy(g => g.Key).ToList();
    if (list.Count > 1 || (list.Count == 1 && list[0].Key != "-"))
    {
        Console.WriteLine($"{title}: " + string.Join(", ", list.Select(g => $"{g.Key} {g.Count(l => l.Hit)}/{g.Count()}")));
    }
}

static double Percentile(List<double> sorted, double p) => sorted[(int)Math.Min(sorted.Count - 1, Math.Floor(p * sorted.Count))];

static string FindRepoRoot()
{
    for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "JellyfinTzevaAdom.slnx")))
        {
            return dir.FullName;
        }
    }

    throw new InvalidOperationException("Run inside the repository or pass --testset.");
}

internal sealed class Options
{
    private readonly Dictionary<string, string?> _values = new();

    public string? Command { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                var key = args[i][2..];
                var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
                o._values[key] = value;
            }
            else
            {
                o.Command ??= args[i];
            }
        }

        return o;
    }

    public bool Has(string key) => _values.ContainsKey(key);

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public double GetDouble(string key, double fallback) =>
        Get(key) is { } v ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;
}
