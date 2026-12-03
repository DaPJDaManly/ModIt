using System.Net.Http.Headers;
using ModIt.Core;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>Sites see ModIt's name, version, system information and project page, and nothing about the user.</summary>
public sealed class UserAgentTests
{
    [Fact]
    public void TheUserAgent_NamesModIt_TheSystem_TheRuntime_AndTheProjectPage()
    {
        var agent = PluginHostOptions.DefaultUserAgent;
        Assert.StartsWith($"ModIt/{ModItApp.AppVersion} (", agent, StringComparison.Ordinal);
        Assert.Matches(@"^ModIt/\S+ \(\S+ \d+\.\d+\.\d+; [a-z0-9]+\) \.NET/\d+\.\d+\.\d+ \(\+https://github\.com/DaPJDaManly/ModIt\)$", agent);
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains("(Windows_NT ", agent, StringComparison.Ordinal);
        }

        using var request = new HttpRequestMessage();
        request.Headers.UserAgent.ParseAdd(agent);
        Assert.Equal(4, request.Headers.UserAgent.Count);
        Assert.DoesNotContain(Environment.UserName, agent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, agent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", agent, StringComparison.Ordinal);
    }
}
