using System.Net.Http.Headers;
using ModIt.Core;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>Sites see ModIt's name, version and project page, and nothing about the user.</summary>
public sealed class UserAgentTests
{
    [Fact]
    public void TheUserAgent_NamesModIt_ItsVersion_AndItsProjectPage()
    {
        var agent = PluginHostOptions.DefaultUserAgent;
        Assert.Equal($"ModIt/{ModItApp.AppVersion} (+https://github.com/DaPJDaManly/ModIt)", agent);
        Assert.True(ProductInfoHeaderValue.TryParse(agent.Split(' ')[0], out _));
        Assert.DoesNotContain(Environment.UserName, agent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", agent, StringComparison.Ordinal);
    }
}
