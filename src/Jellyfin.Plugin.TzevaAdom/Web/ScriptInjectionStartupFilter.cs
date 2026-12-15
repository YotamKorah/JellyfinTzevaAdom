using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.TzevaAdom.Web;

/// <summary>
/// Adds the plugin's client script to jellyfin-web's index.html, without patching files on disk.
/// </summary>
public class ScriptInjectionStartupFilter : IStartupFilter
{
    internal const string ScriptTag = "<script src=\"../TzevaAdom/web/client.js\" defer></script>";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(InjectAsync);
            next(app);
        };
    }

    internal static string Inject(string html)
    {
        if (html.Contains("TzevaAdom/web/client.js", StringComparison.Ordinal))
        {
            return html;
        }

        var i = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? html : html.Insert(i, ScriptTag);
    }

    private static async Task InjectAsync(HttpContext context, Func<Task> next)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (!path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase))
        {
            await next().ConfigureAwait(false);
            return;
        }

        // Ask for an uncompressed, full response so the HTML can be rewritten.
        context.Request.Headers.AcceptEncoding = "identity";
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");
        context.Request.Headers.Remove("Range");

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next().ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }

        buffer.Position = 0;
        var contentType = context.Response.ContentType ?? string.Empty;
        if (context.Response.StatusCode == StatusCodes.Status200OK && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
        {
            var html = Encoding.UTF8.GetString(buffer.ToArray());
            var bytes = Encoding.UTF8.GetBytes(Inject(html));
            context.Response.ContentLength = bytes.Length;
            context.Response.Headers.ETag = default;
            await original.WriteAsync(bytes).ConfigureAwait(false);
        }
        else
        {
            await buffer.CopyToAsync(original).ConfigureAwait(false);
        }
    }
}
