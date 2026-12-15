using Jellyfin.Plugin.TzevaAdom.Web;
using Xunit;

namespace Jellyfin.Plugin.TzevaAdom.Tests;

public class ScriptInjectionTests
{
    [Fact]
    public void AddsScriptBeforeBodyEnd()
    {
        var html = ScriptInjectionStartupFilter.Inject("<html><body><div></div></body></html>");
        Assert.Contains(ScriptInjectionStartupFilter.ScriptTag + "</body>", html);
    }

    [Fact]
    public void IsIdempotent()
    {
        var once = ScriptInjectionStartupFilter.Inject("<body></body>");
        Assert.Equal(once, ScriptInjectionStartupFilter.Inject(once));
    }

    [Fact]
    public void LeavesHtmlWithoutBodyAlone() => Assert.Equal("<p>x</p>", ScriptInjectionStartupFilter.Inject("<p>x</p>"));
}
