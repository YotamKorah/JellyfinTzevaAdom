using Jellyfin.Plugin.TzevaAdom.Analysis;

namespace SirenEval;

/// <summary>Event-building settings under test. Defaults match the plugin.</summary>
public sealed record Settings(double Threshold = 0.35, double Hysteresis = 0.6, double MinDuration = 1.0, double MergeGap = 10.0, int[]? Classes = null)
{
    /// <summary>Gets the classes that make up the siren score: <see cref="Classes"/>, or the plugin's.</summary>
    public int[] SirenClasses => Classes ?? SirenCategory.Classes;
}

/// <summary>A labelled siren event and whether a detected event overlapped it.</summary>
public sealed record LabelResult(TestItem Item, double Start, double End, bool Hit, double? OnsetError);

/// <summary>A detected event and whether it overlapped a labelled one.</summary>
public sealed record DetectionResult(TestItem Item, SirenEvent Event, bool True);

public sealed class Report
{
    public required Settings Settings { get; init; }

    /// <summary>Gets the labelled events that count towards recall.</summary>
    public List<LabelResult> Labels { get; } = [];

    /// <summary>Gets the labelled events of known-miss items: reported, not in recall.</summary>
    public List<LabelResult> KnownMisses { get; } = [];

    public List<DetectionResult> Detections { get; } = [];

    /// <summary>Gets or sets the total audio duration, in hours.</summary>
    public double Hours { get; set; }

    /// <summary>Gets or sets the audio duration outside labelled events, in hours. False alarms are counted per hour of this.</summary>
    public double NegativeHours { get; set; }

    public double Recall => Labels.Count == 0 ? double.NaN : Labels.Count(l => l.Hit) / (double)Labels.Count;

    public double Precision => Detections.Count == 0 ? double.NaN : Detections.Count(d => d.True) / (double)Detections.Count;

    public int FalseAlarms => Detections.Count(d => !d.True);

    public double FalseAlarmsPerHour => NegativeHours <= 0 ? double.NaN : FalseAlarms / NegativeHours;
}

public static class Evaluation
{
    /// <summary>Runs event building on the cached scores of each item and matches the result against the labels.</summary>
    public static Report Run(IEnumerable<(TestItem Item, ScoreFile Scores)> items, Settings settings)
    {
        var report = new Report { Settings = settings };
        foreach (var (item, scores) in items)
        {
            if (!settings.SirenClasses.All(scores.Classes.Contains))
            {
                throw new InvalidDataException($"Scores for {item.Id} lack some siren classes; run score --force.");
            }

            var detected = Detect(scores, settings);
            foreach (var label in item.Events)
            {
                var overlapping = detected.Where(d => Overlaps(d.Start, d.End, label[0], label[1])).ToList();
                (item.KnownMiss ? report.KnownMisses : report.Labels).Add(new LabelResult(
                    item, label[0], label[1], overlapping.Count > 0, overlapping.Count > 0 ? overlapping.Min(d => d.Start) - label[0] : null));
            }

            foreach (var d in detected)
            {
                report.Detections.Add(new DetectionResult(item, d, item.Events.Any(l => Overlaps(d.Start, d.End, l[0], l[1]))));
            }

            report.Hours += scores.Duration / 3600;
            report.NegativeHours += Math.Max(0, scores.Duration - item.Events.Sum(l => Math.Min(l[1], scores.Duration) - l[0])) / 3600;
        }

        return report;
    }

    /// <summary>The plugin's event building on cached scores, the same way <c>AnalysisService</c> does it.</summary>
    public static List<SirenEvent> Detect(ScoreFile scores, Settings settings)
    {
        var builder = new EventBuilder(settings.Threshold, minDuration: settings.MinDuration, mergeGap: settings.MergeGap, hysteresis: settings.Hysteresis);
        var columns = settings.SirenClasses.Select(c => Array.IndexOf(scores.Classes, c)).ToArray();
        for (var w = 0; w < scores.Windows.Count; w++)
        {
            var row = scores.Windows[w];
            var best = columns[0];
            foreach (var c in columns)
            {
                if (row[c] > row[best])
                {
                    best = c;
                }
            }

            builder.Add(w * scores.Hop, row[best], scores.Classes[best]);
        }

        return builder.Build();
    }

    private static bool Overlaps(double aStart, double aEnd, double bStart, double bEnd) => aStart < bEnd && bStart < aEnd;
}
