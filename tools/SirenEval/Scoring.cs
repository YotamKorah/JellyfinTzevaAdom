using System.Security.Cryptography;
using System.Text.Json;
using Jellyfin.Plugin.TzevaAdom.Analysis;
using Jellyfin.Plugin.TzevaAdom.Detection;

namespace SirenEval;

/// <summary>Cached detector output for one audio file: the scores of a few classes for every window.</summary>
public sealed class ScoreFile
{
    public string Detector { get; set; } = "";

    /// <summary>Gets or sets the SHA-256 of the audio file the scores came from.</summary>
    public string AudioSha256 { get; set; } = "";

    public double Hop { get; set; }

    public double Duration { get; set; }

    /// <summary>Gets or sets the classes stored in <see cref="Windows"/>, in order.</summary>
    public int[] Classes { get; set; } = [];

    /// <summary>Gets or sets, per window, the score of each class in <see cref="Classes"/>.</summary>
    public List<float[]> Windows { get; set; } = [];

    /// <summary>Gets or sets, per window, the three highest-scoring classes as [class, score, class, score, ...]. For looking into false alarms.</summary>
    public List<float[]> Top { get; set; } = [];
}

public static class Scoring
{
    /// <summary>Siren classes plus a few near misses that are worth keeping for analysis (382 Alarm).</summary>
    public static readonly int[] StoredClasses = [.. new[] { 316, 317, 318, 319, 382, 390, 391 }.Union(SirenCategory.Classes).Order()];

    public static string ScoreDir(string root) => Path.Combine(root, ".cache", "scores", DetectorRelease.Version);

    public static string ScorePath(string root, string id) => Path.Combine(ScoreDir(root), id + ".json");

    public static ScoreFile? Load(string root, string id)
    {
        var path = ScorePath(root, id);
        return File.Exists(path) ? JsonSerializer.Deserialize<ScoreFile>(File.ReadAllText(path), TestSet.Json) : null;
    }

    /// <summary>Scores every item that has no up-to-date score file.</summary>
    public static async Task ScoreAllAsync(string root, List<TestItem> items, ISoundEventDetector detector, string ffmpeg, bool force)
    {
        Directory.CreateDirectory(ScoreDir(root));
        int done = 0, skipped = 0, missing = 0;
        foreach (var item in items)
        {
            if (!File.Exists(item.AudioPath))
            {
                Console.Error.WriteLine($"  missing audio: {item.Id} (run testset/fetch.py)");
                missing++;
                continue;
            }

            var sha = await HashAsync(item.AudioPath);
            var existing = Load(root, item.Id);
            if (!force && existing is not null && existing.AudioSha256 == sha && existing.Classes.SequenceEqual(StoredClasses))
            {
                skipped++;
                continue;
            }

            var file = await ScoreAsync(item.AudioPath, detector, ffmpeg);
            file.AudioSha256 = sha;
            await File.WriteAllTextAsync(ScorePath(root, item.Id), JsonSerializer.Serialize(file, TestSet.Json));
            Console.WriteLine($"  scored {item.Id}: {file.Windows.Count} windows");
            done++;
        }

        Console.WriteLine($"Scored {done}, up to date {skipped}, missing audio {missing}.");
    }

    private static async Task<ScoreFile> ScoreAsync(string audioPath, ISoundEventDetector detector, string ffmpeg)
    {
        var file = new ScoreFile
        {
            Detector = DetectorRelease.Version,
            Hop = WindowScanner.HopSamples / (double)detector.SampleRate,
            Classes = StoredClasses,
        };
        long samples = 0;
        var scanner = new WindowScanner(detector, (_, scores) =>
        {
            var arr = scores.ToArray();
            file.Windows.Add(StoredClasses.Select(c => Round(arr[c])).ToArray());
            var top = new float[6];
            var order = Enumerable.Range(0, arr.Length).OrderByDescending(i => arr[i]).Take(3).ToArray();
            for (var k = 0; k < order.Length; k++)
            {
                top[2 * k] = order[k];
                top[(2 * k) + 1] = Round(arr[order[k]]);
            }

            file.Top.Add(top);
        });
        await AudioDecoder.DecodeAsync(
            ffmpeg,
            AudioDecoder.Arguments(audioPath, null, 2),
            s =>
            {
                samples += s.Length;
                scanner.Push(s);
            },
            null,
            CancellationToken.None);
        file.Duration = samples / (double)AudioDecoder.SampleRate;
        return file;
    }

    private static float Round(float v) => MathF.Round(v, 4);

    public static async Task<string> HashAsync(string path)
    {
        await using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(fs));
    }

    /// <summary>Downloads the pinned model and runtime for this platform into the cache, checking their hashes.</summary>
    public static async Task<(string Runtime, string Model)> EnsureDetectorAsync(string root)
    {
        var runtime = DetectorRelease.RuntimeForPlatform ?? throw new PlatformNotSupportedException("No detector runtime for this platform.");
        var dir = Path.Combine(root, ".cache", "detector", DetectorRelease.Version);
        Directory.CreateDirectory(dir);
        var model = Path.Combine(dir, "yamnet.tflite");
        var lib = Path.Combine(dir, runtime.FileName);
        using var http = new HttpClient();
        await DownloadVerifiedAsync(http, DetectorRelease.ModelUrl, DetectorRelease.ModelSha256, model);
        await DownloadVerifiedAsync(http, runtime.Url, runtime.Sha256, lib);
        return (lib, model);
    }

    private static async Task DownloadVerifiedAsync(HttpClient http, string url, string sha256, string destination)
    {
        if (File.Exists(destination) && await HashAsync(destination) == sha256)
        {
            return;
        }

        Console.WriteLine($"Downloading {url}");
        var tmp = destination + ".download";
        await using (var fs = File.Create(tmp))
        {
            await using var body = await http.GetStreamAsync(new Uri(url));
            await body.CopyToAsync(fs);
        }

        var actual = await HashAsync(tmp);
        if (actual != sha256)
        {
            File.Delete(tmp);
            throw new InvalidDataException($"SHA-256 mismatch for {url}: expected {sha256}, got {actual}.");
        }

        File.Move(tmp, destination, true);
    }
}
