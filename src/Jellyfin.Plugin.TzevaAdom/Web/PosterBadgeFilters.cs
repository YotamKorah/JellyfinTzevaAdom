using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.TzevaAdom.Analysis;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TzevaAdom.Web;

/// <summary>
/// The rules behind the poster badge for native apps. Native apps don't show tags and don't run
/// the web script, so items with sirens get a ⚠ badge drawn on their primary image instead.
/// <list type="number">
/// <item><see cref="ImageTagFilter"/> changes the primary image tag in item responses to native
/// apps, so they ask for a different URL than the web app does and cache it separately.</item>
/// <item><see cref="PosterImageFilter"/> sees that changed tag on the image request and serves
/// the image with the badge drawn on. The stored image is never changed.</item>
/// </list>
/// </summary>
internal static class PosterBadgeRules
{
    /// <summary>Added to an image tag to ask for the badged image.</summary>
    internal static readonly string Marker = "-tzevaadom" + PosterBadge.Version;

    /// <summary>Client names of apps built on jellyfin-web. They get the web badge from the injected script instead.</summary>
    private static readonly HashSet<string> WebClients = new(StringComparer.OrdinalIgnoreCase)
    {
        "Jellyfin Web",
        "Jellyfin Android",
        "Jellyfin Media Player",
        "Jellyfin Desktop",
    };

    internal static bool IsMarked(string? tag) => tag is not null && tag.EndsWith(Marker, StringComparison.Ordinal);

    /// <summary>Returns true for an authenticated client that isn't built on jellyfin-web.</summary>
    internal static bool IsNativeClient(string? client) => !string.IsNullOrWhiteSpace(client) && !WebClients.Contains(client.Trim());

    /// <summary>
    /// Marks the primary image tag of every movie and episode with sirens in an API response.
    /// </summary>
    /// <returns>The number of items marked.</returns>
    internal static int MarkImageTags(object? value, Func<Guid, bool> hasSirens)
    {
        IEnumerable<BaseItemDto> items = value switch
        {
            BaseItemDto dto => [dto],
            QueryResult<BaseItemDto> query => query.Items ?? [],
            IEnumerable<BaseItemDto> list => list,
            _ => [],
        };

        var marked = 0;
        foreach (var dto in items)
        {
            if (dto?.ImageTags is null
                || dto.Type is not (BaseItemKind.Movie or BaseItemKind.Episode)
                || !dto.ImageTags.TryGetValue(ImageType.Primary, out var tag)
                || string.IsNullOrEmpty(tag)
                || IsMarked(tag)
                || !hasSirens(dto.Id))
            {
                continue;
            }

            dto.ImageTags[ImageType.Primary] = tag + Marker;
            marked++;
        }

        return marked;
    }

    /// <summary>
    /// Turns a lazy sequence of items into an array. Some endpoints return a LINQ query that builds
    /// new DTOs each time it is enumerated, so marks made on one enumeration would be lost when the
    /// response is written. Other values are returned as they are.
    /// </summary>
    internal static object? Materialize(object? value)
        => value is IEnumerable<BaseItemDto> list and not ICollection<BaseItemDto> and not IReadOnlyCollection<BaseItemDto>
            ? list.ToArray()
            : value;

    internal static bool HasSirens(ResultStore store, Guid itemId)
        => Plugin.Instance?.Configuration.PosterBadgeEnabled == true && store.Get(itemId) is { Events.Count: > 0 };
}

/// <summary>Marks primary image tags in item responses sent to native apps. See <see cref="PosterBadgeRules"/>.</summary>
public sealed class ImageTagFilter : IAsyncResultFilter
{
    private readonly ResultStore _store;
    private readonly ILogger<ImageTagFilter> _logger;

    public ImageTagFilter(ResultStore store, ILogger<ImageTagFilter> logger)
    {
        _store = store;
        _logger = logger;
    }

    public Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        try
        {
            if (context.Result is ObjectResult { Value: not null } result
                && PosterBadgeRules.IsNativeClient(context.HttpContext.User.FindFirst("Jellyfin-Client")?.Value))
            {
                result.Value = PosterBadgeRules.Materialize(result.Value);
                PosterBadgeRules.MarkImageTags(result.Value, id => PosterBadgeRules.HasSirens(_store, id));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "TzevaAdom could not mark image tags");
        }

        return next();
    }
}

/// <summary>Serves badged primary images when a marked tag is asked for. See <see cref="PosterBadgeRules"/>.</summary>
public sealed class PosterImageFilter : IAsyncActionFilter
{
    private static readonly HashSet<string> ImageActions = new(StringComparer.Ordinal) { "GetItemImage", "GetItemImageByIndex", "GetItemImage2" };

    private readonly ResultStore _store;
    private readonly ILogger<PosterImageFilter> _logger;
    private readonly string _cacheDir;
    private bool _drawingBroken;

    public PosterImageFilter(ResultStore store, IApplicationPaths paths, ILogger<PosterImageFilter> logger)
    {
        _store = store;
        _logger = logger;
        _cacheDir = Path.Combine(paths.CachePath, "tzevaadom", "posters");
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (_drawingBroken || !IsBadgedImageRequest(context))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var executed = await next().ConfigureAwait(false);
        if (executed.Exception is not null || executed.Result is not PhysicalFileResult file)
        {
            return;
        }

        try
        {
            var badged = GetOrCreate(file.FileName, file.ContentType);
            if (badged is not null)
            {
                executed.Result = new PhysicalFileResult(badged, file.ContentType);
            }
        }
        catch (Exception ex) when (IsSkiaMissing(ex))
        {
            // Jellyfin's SkiaSharp is missing or changed: stop trying and serve plain images.
            _drawingBroken = true;
            _logger.LogWarning(ex, "TzevaAdom can't draw poster badges with this Jellyfin's SkiaSharp; poster badges are off");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TzevaAdom could not draw a poster badge on {File}", file.FileName);
        }
    }

    private static bool IsSkiaMissing(Exception ex) => ex is TypeLoadException or MissingMethodException or DllNotFoundException or BadImageFormatException
        || (ex is FileNotFoundException or FileLoadException && ex.Message.Contains("SkiaSharp", StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets the cache file name for a badged copy of a source image.</summary>
    internal static string CacheName(string source, long length, long modifiedTicks, string contentType)
    {
        var key = FormattableString.Invariant($"{source}|{length}|{modifiedTicks}|{contentType}|{PosterBadge.Version}");
        var ext = contentType.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png"
            : contentType.Contains("webp", StringComparison.OrdinalIgnoreCase) ? ".webp" : ".jpg";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + ext;
    }

    private bool IsBadgedImageRequest(ActionExecutingContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "Image" } action
            || !ImageActions.Contains(action.ActionName)
            || !context.ActionArguments.TryGetValue("tag", out var tag)
            || !PosterBadgeRules.IsMarked(tag as string)
            || !context.ActionArguments.TryGetValue("imageType", out var type)
            || type is not ImageType.Primary
            || !context.ActionArguments.TryGetValue("itemId", out var id)
            || id is not Guid itemId)
        {
            return false;
        }

        return PosterBadgeRules.HasSirens(_store, itemId);
    }

    private string? GetOrCreate(string source, string contentType)
    {
        var info = new FileInfo(source);
        if (!info.Exists)
        {
            return null;
        }

        var path = Path.Combine(_cacheDir, CacheName(source, info.Length, info.LastWriteTimeUtc.Ticks, contentType));
        if (File.Exists(path))
        {
            return path;
        }

        Directory.CreateDirectory(_cacheDir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!PosterBadge.TryDraw(source, tmp, contentType))
            {
                return null;
            }

            File.Move(tmp, path, true);
            return path;
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }
}
