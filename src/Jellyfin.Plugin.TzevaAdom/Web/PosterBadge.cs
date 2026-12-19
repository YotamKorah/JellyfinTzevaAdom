using System;
using System.IO;
using SkiaSharp;

namespace Jellyfin.Plugin.TzevaAdom.Web;

/// <summary>
/// Draws the ⚠ badge onto a copy of an image. Uses the SkiaSharp that Jellyfin ships.
/// Keep every SkiaSharp type inside this class, so that a missing or changed SkiaSharp
/// fails only when <see cref="TryDraw"/> is called, where callers catch it.
/// </summary>
internal static class PosterBadge
{
    /// <summary>Bumped when the badge's look changes, so cached badged images are redrawn.</summary>
    internal const int Version = 1;

    /// <summary>
    /// Reads the image at <paramref name="source"/>, draws the badge in its top-left corner
    /// and writes it to <paramref name="destination"/> in the same format.
    /// </summary>
    /// <returns>False when the image can't be read or its format can't be written.</returns>
    internal static bool TryDraw(string source, string destination, string contentType)
    {
        var format = FormatFor(contentType);
        if (format is null)
        {
            return false;
        }

        using var bitmap = SKBitmap.Decode(source);
        if (bitmap is null || bitmap.Width < 16 || bitmap.Height < 16)
        {
            return false;
        }

        using (var canvas = new SKCanvas(bitmap))
        {
            Draw(canvas, bitmap.Width, bitmap.Height);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format.Value, 90);
        if (data is null || data.Size == 0)
        {
            return false;
        }

        using var output = File.Create(destination);
        data.SaveTo(output);
        return true;
    }

    private static SKEncodedImageFormat? FormatFor(string contentType)
    {
        var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return type switch
        {
            "image/jpeg" or "image/jpg" => SKEncodedImageFormat.Jpeg,
            "image/png" => SKEncodedImageFormat.Png,
            "image/webp" => SKEncodedImageFormat.Webp,
            _ => null,
        };
    }

    /// <summary>Draws a yellow warning triangle with an exclamation mark, sized to the image.</summary>
    private static void Draw(SKCanvas canvas, int width, int height)
    {
        float size = Math.Max(16f, Math.Min(width, height) * 0.28f);
        float margin = size * 0.12f;
        float stroke = size * 0.07f;
        float left = margin, top = margin;
        float triHeight = size * 0.87f;

        using var triangle = new SKPath();
        triangle.MoveTo(left + size / 2, top);
        triangle.LineTo(left + size, top + triHeight);
        triangle.LineTo(left, top + triHeight);
        triangle.Close();

        using var shadow = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.StrokeAndFill,
            StrokeWidth = stroke,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(0, 0, 0, 140),
            ImageFilter = SKImageFilter.CreateBlur(size * 0.06f, size * 0.06f),
        };
        canvas.Save();
        canvas.Translate(size * 0.02f, size * 0.04f);
        canvas.DrawPath(triangle, shadow);
        canvas.Restore();

        using var fill = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.StrokeAndFill,
            StrokeWidth = stroke,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(0xFF, 0xC1, 0x07),
        };
        canvas.DrawPath(triangle, fill);

        using var outline = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = stroke * 0.5f,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(0x21, 0x21, 0x21),
        };
        canvas.DrawPath(triangle, outline);

        using var mark = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(0x21, 0x21, 0x21) };
        float cx = left + size / 2;
        float barWidth = size * 0.11f;
        canvas.DrawRoundRect(new SKRect(cx - barWidth / 2, top + triHeight * 0.32f, cx + barWidth / 2, top + triHeight * 0.7f), barWidth / 2, barWidth / 2, mark);
        canvas.DrawCircle(cx, top + triHeight * 0.83f, barWidth * 0.62f, mark);
    }
}
