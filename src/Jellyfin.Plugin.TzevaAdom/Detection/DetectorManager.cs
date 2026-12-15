using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Detection;

/// <summary>
/// Downloads the detector (model and native runtime) from fixed upstream URLs, checks pinned SHA-256 hashes,
/// and creates detector instances. Nothing is downloaded until an admin asks for it.
/// </summary>
public class DetectorManager
{
    /// <summary>Identifies the model and runtime pair. Changing it means a new install folder and re-analysis.</summary>
    public const string Version = "yamnet-f32-1_litert-2.4.1";

    public const string ModelUrl = "https://storage.googleapis.com/mediapipe-models/audio_classifier/yamnet/float32/1/yamnet.tflite";

    public const string ModelSha256 = "4d8b4a53282dc83ef04e3e7dbc4fbc98082e34e44ed798e16c3a0cdd4c584faf";

    private const string RuntimeBase = "https://storage.googleapis.com/litert/binaries/2.4.1/";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DetectorManager> _logger;
    private readonly SemaphoreSlim _installLock = new(1, 1);

    public DetectorManager(IHttpClientFactory httpClientFactory, ILogger<DetectorManager> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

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
    public static string Fingerprint(double threshold) => FormattableString.Invariant($"{Version}|{ModelSha256[..12]}|t={threshold:F3}");

    public string InstallDir => Path.Combine(Plugin.Instance!.DataRoot, "detector", Version);

    public string ModelPath => Path.Combine(InstallDir, "yamnet.tflite");

    public string? RuntimePath => RuntimeForPlatform is { } r ? Path.Combine(InstallDir, r.FileName) : null;

    /// <summary>Gets a value indicating whether both files are in place.</summary>
    public bool IsInstalled => File.Exists(ModelPath) && RuntimePath is { } p && File.Exists(p);

    /// <summary>Gets the error of the last install attempt, if it failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets a value indicating whether an install is running.</summary>
    public bool Installing => _installLock.CurrentCount == 0;

    /// <summary>Downloads and verifies the detector.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken)
    {
        var runtime = RuntimeForPlatform ?? throw new PlatformNotSupportedException("No detector runtime for this platform.");
        await _installLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LastError = null;
            Directory.CreateDirectory(InstallDir);
            await DownloadVerified(ModelUrl, ModelSha256, ModelPath, cancellationToken).ConfigureAwait(false);
            await DownloadVerified(runtime.Url, runtime.Sha256, RuntimePath!, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("TzevaAdom detector {Version} installed in {Dir}", Version, InstallDir);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _logger.LogError(ex, "TzevaAdom detector install failed");
            throw;
        }
        finally
        {
            _installLock.Release();
        }
    }

    /// <summary>Creates a detector. Callers dispose it.</summary>
    public ISoundEventDetector Create()
    {
        if (!IsInstalled)
        {
            throw new InvalidOperationException("Detector not installed.");
        }

        return new LiteRtYamnetDetector(RuntimePath!, ModelPath);
    }

    private async Task DownloadVerified(string url, string sha256, string destination, CancellationToken cancellationToken)
    {
        if (File.Exists(destination) && await HashFile(destination, cancellationToken).ConfigureAwait(false) == sha256)
        {
            return;
        }

        var tmp = destination + ".download";
        using (var client = _httpClientFactory.CreateClient())
        using (var response = await client.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (fs.ConfigureAwait(false))
            {
                await response.Content.CopyToAsync(fs, cancellationToken).ConfigureAwait(false);
            }
        }

        var actual = await HashFile(tmp, cancellationToken).ConfigureAwait(false);
        if (actual != sha256)
        {
            File.Delete(tmp);
            throw new InvalidDataException($"SHA-256 mismatch for {url}: expected {sha256}, got {actual}.");
        }

        File.Move(tmp, destination, true);
    }

    private static async Task<string> HashFile(string path, CancellationToken cancellationToken)
    {
        var fs = File.OpenRead(path);
        await using (fs.ConfigureAwait(false))
        {
            var hash = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexStringLower(hash);
        }
    }
}
