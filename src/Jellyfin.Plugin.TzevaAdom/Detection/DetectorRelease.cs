using System;
using System.Runtime.InteropServices;
using Jellyfin.Plugin.TzevaAdom.Analysis;

namespace Jellyfin.Plugin.TzevaAdom.Detection;

/// <summary>
/// The pinned detector release: model and runtime download locations and their SHA-256 hashes.
/// Has no Jellyfin dependencies, so tools can share it.
/// </summary>
public static class DetectorRelease
{
    /// <summary>Identifies the model and runtime pair. Changing it means a new install folder and re-analysis.</summary>
    public const string Version = "yamnet-f32-1_litert-2.4.1";

    public const string ModelUrl = "https://storage.googleapis.com/mediapipe-models/audio_classifier/yamnet/float32/1/yamnet.tflite";

    public const string ModelSha256 = "4d8b4a53282dc83ef04e3e7dbc4fbc98082e34e44ed798e16c3a0cdd4c584faf";

    private const string RuntimeBase = "https://storage.googleapis.com/litert/binaries/2.4.1/";

    /// <summary>Gets the runtime download for this server's platform, or null if unsupported.</summary>
    public static (string Url, string Sha256, string FileName)? RuntimeForPlatform
    {
        get
        {
            var arch = RuntimeInformation.ProcessArchitecture;
            if (OperatingSystem.IsLinux() && arch == Architecture.X64)
            {
                return (RuntimeBase + "linux_x86_64/libLiteRt.so", "4c7e2a4d63b9c83d43bd89eeea5826cec38947763031881658a442a96fdc5e15", "libLiteRt.so");
            }

            if (OperatingSystem.IsLinux() && arch == Architecture.Arm64)
            {
                return (RuntimeBase + "linux_arm64/libLiteRt.so", "4b118879f95f6abe71032d07ff30ca74563e470c286df571d6337c102632a90c", "libLiteRt.so");
            }

            if (OperatingSystem.IsWindows() && arch == Architecture.X64)
            {
                return (RuntimeBase + "windows_x86_64/libLiteRt.dll", "53b670367453f5bb88984fa5f8731228d974b8212131391e023521b7feb68fd9", "libLiteRt.dll");
            }

            return null;
        }
    }

    /// <summary>Gets a value indicating whether this platform has a supported detector.</summary>
    public static bool PlatformSupported => RuntimeForPlatform is not null;

    /// <summary>Gets a short description of the detector and settings, stored with results.</summary>
    public static string Fingerprint(double threshold) =>
        FormattableString.Invariant($"{Version}|{ModelSha256[..12]}|c={string.Join(',', SirenCategory.Classes)}|t={threshold:F3}");
}
