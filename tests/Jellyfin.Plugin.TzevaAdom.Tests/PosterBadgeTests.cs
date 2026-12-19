using Jellyfin.Data.Enums;
using Jellyfin.Plugin.TzevaAdom.Web;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using SkiaSharp;
using Xunit;

namespace Jellyfin.Plugin.TzevaAdom.Tests;

public class PosterBadgeTests
{
    private static readonly Guid WithSirens = Guid.NewGuid();
    private static readonly Guid Without = Guid.NewGuid();

    private static bool HasSirens(Guid id) => id == WithSirens;

    private static BaseItemDto Dto(Guid id, BaseItemKind type = BaseItemKind.Movie, string? tag = "abc") => new()
    {
        Id = id,
        Type = type,
        ImageTags = tag is null ? new Dictionary<ImageType, string>() : new Dictionary<ImageType, string> { [ImageType.Primary] = tag, [ImageType.Thumb] = "thumb" },
    };

    [Theory]
    [InlineData("Jellyfin Web", false)]
    [InlineData("jellyfin web", false)]
    [InlineData("Jellyfin Android", false)]
    [InlineData("Jellyfin Media Player", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Android TV", true)]
    [InlineData("Swiftfin iOS", true)]
    [InlineData("Findroid", true)]
    [InlineData("Roku", true)]
    public void RecognisesNativeClients(string? client, bool native) => Assert.Equal(native, PosterBadgeRules.IsNativeClient(client));

    [Fact]
    public void MarksPrimaryTagOfItemWithSirens()
    {
        var dto = Dto(WithSirens);
        Assert.Equal(1, PosterBadgeRules.MarkImageTags(dto, HasSirens));
        Assert.Equal("abc" + PosterBadgeRules.Marker, dto.ImageTags![ImageType.Primary]);
        Assert.True(PosterBadgeRules.IsMarked(dto.ImageTags[ImageType.Primary]));
        Assert.Equal("thumb", dto.ImageTags[ImageType.Thumb]);
    }

    [Fact]
    public void MarksOnlyOnce()
    {
        var dto = Dto(WithSirens);
        PosterBadgeRules.MarkImageTags(dto, HasSirens);
        Assert.Equal(0, PosterBadgeRules.MarkImageTags(dto, HasSirens));
        Assert.Equal("abc" + PosterBadgeRules.Marker, dto.ImageTags![ImageType.Primary]);
    }

    [Fact]
    public void LeavesOtherItemsAlone()
    {
        var items = new[] { Dto(Without), Dto(WithSirens, BaseItemKind.Series), Dto(WithSirens, tag: null), Dto(WithSirens, BaseItemKind.Episode) };
        Assert.Equal(1, PosterBadgeRules.MarkImageTags(items, HasSirens));
        Assert.Equal("abc", items[0].ImageTags![ImageType.Primary]);
        Assert.Equal("abc", items[1].ImageTags![ImageType.Primary]);
        Assert.Empty(items[2].ImageTags!);
        Assert.True(PosterBadgeRules.IsMarked(items[3].ImageTags![ImageType.Primary]));
    }

    [Fact]
    public void MarksQueryResults()
    {
        var result = new QueryResult<BaseItemDto> { Items = [Dto(WithSirens), Dto(Without)] };
        Assert.Equal(1, PosterBadgeRules.MarkImageTags(result, HasSirens));
    }

    [Fact]
    public void MarksLazySequencesOnceMaterialized()
    {
        // A LINQ query builds new DTOs on every enumeration; marks only survive on a materialized copy.
        var lazy = new[] { WithSirens, Without }.Select(id => Dto(id));
        var value = PosterBadgeRules.Materialize(lazy);
        Assert.IsType<BaseItemDto[]>(value);
        Assert.Equal(1, PosterBadgeRules.MarkImageTags(value, HasSirens));
        Assert.True(PosterBadgeRules.IsMarked(((BaseItemDto[])value)[0].ImageTags![ImageType.Primary]));
    }

    [Fact]
    public void LeavesMaterializedValuesAsTheyAre()
    {
        var items = new[] { Dto(WithSirens) };
        Assert.Same(items, PosterBadgeRules.Materialize(items));
        Assert.Equal("text", PosterBadgeRules.Materialize("text"));
        Assert.Null(PosterBadgeRules.Materialize(null));
    }

    [Fact]
    public void IgnoresOtherResponses()
    {
        Assert.Equal(0, PosterBadgeRules.MarkImageTags("text", HasSirens));
        Assert.Equal(0, PosterBadgeRules.MarkImageTags(null, HasSirens));
        Assert.Equal(0, PosterBadgeRules.MarkImageTags(new BaseItemDto { Id = WithSirens, Type = BaseItemKind.Movie }, HasSirens));
    }

    [Fact]
    public void UnmarkedTagsAreNotMarked()
    {
        Assert.False(PosterBadgeRules.IsMarked("abc"));
        Assert.False(PosterBadgeRules.IsMarked(null));
    }

    [Fact]
    public void CacheNameChangesWithTheSource()
    {
        var a = PosterImageFilter.CacheName("/cache/a.jpg", 10, 1, "image/jpeg");
        Assert.Equal(a, PosterImageFilter.CacheName("/cache/a.jpg", 10, 1, "image/jpeg"));
        Assert.NotEqual(a, PosterImageFilter.CacheName("/cache/a.jpg", 10, 2, "image/jpeg"));
        Assert.NotEqual(a, PosterImageFilter.CacheName("/cache/b.jpg", 10, 1, "image/jpeg"));
        Assert.EndsWith(".jpg", a);
        Assert.EndsWith(".webp", PosterImageFilter.CacheName("/cache/a.webp", 10, 1, "image/webp"));
    }

    [Theory]
    [InlineData("image/jpeg", SKEncodedImageFormat.Jpeg)]
    [InlineData("image/png", SKEncodedImageFormat.Png)]
    [InlineData("image/webp", SKEncodedImageFormat.Webp)]
    public void DrawsBadgeInTopLeftCorner(string contentType, SKEncodedImageFormat format)
    {
        var dir = Directory.CreateTempSubdirectory("tzevaadom-badge-");
        try
        {
            var source = Path.Combine(dir.FullName, "in");
            var output = Path.Combine(dir.FullName, "out");
            WriteSolidImage(source, 300, 450, SKColors.SteelBlue, format);

            Assert.True(PosterBadge.TryDraw(source, output, contentType));

            using var badged = SKBitmap.Decode(output);
            Assert.Equal(300, badged.Width);
            Assert.Equal(450, badged.Height);
            // The triangle's yellow body sits about two thirds of the way down the badge, off centre from the "!".
            var yellow = badged.GetPixel(30, 75);
            Assert.True(yellow.Red > 200 && yellow.Green > 150 && yellow.Blue < 100, $"expected yellow, got {yellow}");
            var corner = badged.GetPixel(280, 430);
            Assert.True(Near(corner, SKColors.SteelBlue), $"bottom-right should be unchanged, got {corner}");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RefusesFormatsItCantWrite()
    {
        var dir = Directory.CreateTempSubdirectory("tzevaadom-badge-");
        try
        {
            var source = Path.Combine(dir.FullName, "in");
            WriteSolidImage(source, 100, 100, SKColors.SteelBlue, SKEncodedImageFormat.Png);
            Assert.False(PosterBadge.TryDraw(source, Path.Combine(dir.FullName, "out"), "image/gif"));
            Assert.False(File.Exists(Path.Combine(dir.FullName, "out")));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void WriteSolidImage(string path, int width, int height, SKColor color, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static bool Near(SKColor a, SKColor b) =>
        Math.Abs(a.Red - b.Red) < 12 && Math.Abs(a.Green - b.Green) < 12 && Math.Abs(a.Blue - b.Blue) < 12;
}
