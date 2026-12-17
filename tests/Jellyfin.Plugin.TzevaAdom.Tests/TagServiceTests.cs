using Jellyfin.Plugin.TzevaAdom.Analysis;
using Xunit;

namespace Jellyfin.Plugin.TzevaAdom.Tests;

public class TagServiceTests
{
    private const string Tag = "⚠ Sirens";

    [Fact]
    public void AddsTagWhenWanted() => Assert.Equal(["Drama", Tag], TagService.ComputeTags(["Drama"], true, Tag, Tag));

    [Fact]
    public void LeavesTagAloneWhenAlreadyThere() => Assert.Null(TagService.ComputeTags(["Drama", Tag], true, Tag, Tag));

    [Fact]
    public void MatchesTagIgnoringCase() => Assert.Null(TagService.ComputeTags(["⚠ SIRENS"], true, Tag, null));

    [Fact]
    public void RemovesTagWhenNotWanted() => Assert.Equal(["Drama"], TagService.ComputeTags(["Drama", Tag], false, Tag, Tag));

    [Fact]
    public void NothingToDoWithoutTagOrSirens() => Assert.Null(TagService.ComputeTags(["Drama"], false, Tag, null));

    [Fact]
    public void MovesRenamedTag() =>
        Assert.Equal(["Drama", "⚠ צבע אדום"], TagService.ComputeTags(["Drama", Tag], true, "⚠ צבע אדום", Tag));

    [Fact]
    public void RemovesOldTagEvenWhenNotWanted() => Assert.Equal(["Drama"], TagService.ComputeTags(["Drama", Tag], false, "⚠ צבע אדום", Tag));

    [Fact]
    public void EmptyTagTextOnlyRemovesTheOldTag()
    {
        Assert.Equal(["Drama"], TagService.ComputeTags(["Drama", Tag], true, "", Tag));
        Assert.Null(TagService.ComputeTags(["Drama"], true, "  ", null));
    }
}
