using System;
using System.Linq;
using System.Net.Mime;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.TzevaAdom.Analysis;
using Jellyfin.Plugin.TzevaAdom.Configuration;
using Jellyfin.Plugin.TzevaAdom.Detection;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TzevaAdom.Api;

/// <summary>Endpoints for the web client script and the admin page.</summary>
[ApiController]
[Route("TzevaAdom")]
public class TzevaAdomController : ControllerBase
{
    private const string AdminPolicy = "RequiresElevation";

    private readonly DetectorManager _detector;
    private readonly ResultStore _store;
    private readonly AnalysisService _analysis;
    private readonly LibraryWatcher _watcher;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;

    public TzevaAdomController(DetectorManager detector, ResultStore store, AnalysisService analysis, LibraryWatcher watcher, ILibraryManager libraryManager, IUserManager userManager)
    {
        _detector = detector;
        _store = store;
        _analysis = analysis;
        _watcher = watcher;
        _libraryManager = libraryManager;
        _userManager = userManager;
    }

    /// <summary>Serves the script injected into jellyfin-web.</summary>
    [HttpGet("web/client.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult GetClientScript()
    {
        var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.TzevaAdom.Web.client.js");
        return stream is null ? NotFound() : File(stream, "application/javascript; charset=utf-8");
    }

    /// <summary>Gets the calling user's alert settings.</summary>
    [HttpGet("Me")]
    [Authorize]
    public ActionResult<UserPreference> GetMyPreference()
    {
        var userId = CurrentUserId();
        return userId is null ? Unauthorized() : PreferenceFor(userId.Value);
    }

    /// <summary>Gets the siren events of an item the caller can access.</summary>
    [HttpGet("Items/{itemId}/Events")]
    [Authorize]
    public ActionResult<SirenEvent[]> GetEvents([FromRoute] Guid itemId)
    {
        var userId = CurrentUserId();
        var user = userId is null ? null : _userManager.GetUserById(userId.Value);
        var item = _libraryManager.GetItemById(itemId);
        if (user is null || item is null || !item.IsVisible(user))
        {
            return NotFound();
        }

        return _store.Get(itemId)?.Events.ToArray() ?? [];
    }

    /// <summary>Gets detector and analysis status.</summary>
    [HttpGet("Status")]
    [Authorize(Policy = AdminPolicy)]
    public ActionResult<object> GetStatus()
    {
        var results = _store.All();
        return new
        {
            DetectorVersion = DetectorRelease.Version,
            PlatformSupported = DetectorRelease.PlatformSupported,
            Installed = _detector.IsInstalled,
            Installing = _detector.Installing,
            InstallError = _detector.LastError,
            Analysed = results.Count(r => r.Status == "ok"),
            Failed = results.Count(r => r.Status == "failed"),
            WithSirens = results.Count(r => r.Events.Count > 0),
            Queued = _watcher.Queued,
            Current = _analysis.Current,
            Items = results.Where(r => r.Events.Count > 0 || r.Status == "failed")
                .OrderByDescending(r => r.AnalyzedAt)
                .Take(200)
                .Select(r => new
                {
                    r.ItemId,
                    Name = _libraryManager.GetItemById(r.ItemId)?.Name,
                    r.Status,
                    r.Error,
                    r.Events,
                }),
        };
    }

    /// <summary>Downloads and verifies the detector.</summary>
    [HttpPost("Detector/Install")]
    [Authorize(Policy = AdminPolicy)]
    public async Task<ActionResult> InstallDetector(CancellationToken cancellationToken)
    {
        if (!DetectorRelease.PlatformSupported)
        {
            return BadRequest("No detector is available for this server's platform.");
        }

        try
        {
            await _detector.InstallAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, ex.Message);
        }

        return NoContent();
    }

    internal static UserPreference PreferenceFor(Guid userId)
    {
        var config = Plugin.Instance!.Configuration;
        var p = config.UserPreferences.FirstOrDefault(x => x.UserId == userId) ?? config.DefaultPreference;
        return new UserPreference
        {
            UserId = userId,
            Enabled = p.Enabled,
            Action = p.Action,
            LeadSeconds = Math.Clamp(p.LeadSeconds, 0, 60),
            VolumePercent = Math.Clamp(p.VolumePercent, 0, 100),
        };
    }

    private Guid? CurrentUserId()
    {
        var value = User.Claims.FirstOrDefault(c => c.Type == "Jellyfin-UserId")?.Value;
        return Guid.TryParse(value, out var id) ? id : null;
    }
}
