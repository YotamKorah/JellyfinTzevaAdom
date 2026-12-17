// Milestone 0 probe: runs YAMNet through LiteRT on a raw f32le 16 kHz mono file and prints, per window,
// the siren score the plugin uses (SirenCategory) and the top classes.
// Usage: DetectorProbe <libLiteRt> <yamnet.tflite> <audio.f32>
using Jellyfin.Plugin.TzevaAdom.Analysis;
using Jellyfin.Plugin.TzevaAdom.Detection;

var bytes = File.ReadAllBytes(args[2]);
var samples = new float[bytes.Length / 4];
Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
using var det = new LiteRtYamnetDetector(args[0], args[1]);
var scores = new float[LiteRtYamnetDetector.ClassCount];
const int hop = 7680;
for (var off = 0; off + det.WindowSampleCount <= samples.Length; off += hop)
{
    det.Classify(samples.AsSpan(off, det.WindowSampleCount), scores);
    var top = scores.Select((s, i) => (s, i)).OrderByDescending(x => x.s).Take(3);
    var sirenScore = SirenCategory.Score(scores, out _);
    Console.WriteLine($"{off / 16000.0,6:F2}s siren={sirenScore:F3} top: {string.Join(", ", top.Select(t => $"{t.i}:{t.s:F2}"))}");
}
