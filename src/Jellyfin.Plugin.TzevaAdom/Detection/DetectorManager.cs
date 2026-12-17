using System;
using System.IO;
using System.Net.Http;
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
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DetectorManager> _logger;
    private readonly SemaphoreSlim _installLock = new(1, 1);

    public DetectorManager(IHttpClientFactory httpClientFactory, ILogger<DetectorManager> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public string InstallDir => Path.Combine(Plugin.Instance!.DataRoot, "detector", DetectorRelease.Version);

    public string ModelPath => Path.Combine(InstallDir, "yamnet.tflite");

    public string? RuntimePath => DetectorRelease.RuntimeForPlatform is { } r ? Path.Combine(InstallDir, r.FileName) : null;

    /// <summary>Gets a value indicating whether both files are in place.</summary>
    public bool IsInstalled => File.Exists(ModelPath) && RuntimePath is { } p && File.Exists(p);

    /// <summary>Gets the error of the last install attempt, if it failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>Gets a value indicating whether an install is running.</summary>
    public bool Installing => _installLock.CurrentCount == 0;

    /// <summary>Downloads and verifies the detector.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken)
    {
        var runtime = DetectorRelease.RuntimeForPlatform ?? throw new PlatformNotSupportedException("No detector runtime for this platform.");
        await _installLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LastError = null;
            Directory.CreateDirectory(InstallDir);
            await DownloadVerified(DetectorRelease.ModelUrl, DetectorRelease.ModelSha256, ModelPath, cancellationToken).ConfigureAwait(false);
            await DownloadVerified(runtime.Url, runtime.Sha256, RuntimePath!, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("TzevaAdom detector {Version} installed in {Dir}", DetectorRelease.Version, InstallDir);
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
