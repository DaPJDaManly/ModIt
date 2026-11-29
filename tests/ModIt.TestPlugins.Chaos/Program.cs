using System.Text.Json.Nodes;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

// Startup misbehaviour, selected by manifest entry.arguments.
if (args.Contains("--no-handshake"))
{
    Thread.Sleep(Timeout.Infinite);
}

if (args.Contains("--garbage"))
{
    using var stdout = Console.OpenStandardOutput();
    stdout.Write("this is not a protocol message\r\n\r\n"u8);
    stdout.Flush();
    Thread.Sleep(Timeout.Infinite);
}

if (args.Contains("--exit-immediately"))
{
    return 3;
}

return await PluginRuntime.RunAsync(new ChaosPlugin());

/// <summary>A game plugin that misbehaves on request, for host robustness and security tests.</summary>
public sealed class ChaosPlugin : GamePlugin
{
    public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new GameDescribeResult(
        [
            new GameTypeInfo { GameType = "chaos", DisplayName = "Chaos test game", Roots = new Dictionary<string, string> { ["game"] = "" } },
        ]));

    public override Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new PlanInstallResult { Rules = [new MappingRuleDto("", "game", "")] });

    protected override async Task<JsonNode?> OnRequestAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        var arg = parameters?["arg"]?.GetValue<string>() ?? "";
        switch (method)
        {
            case "test/hang":
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return null;
            case "test/crash":
                Environment.FailFast("chaos plugin crash on request");
                return null;
            case "test/escapeRead":
                // Direct file system access, bypassing the host: the OS sandbox must stop this.
                try
                {
                    return JsonValue.Create("READ:" + File.ReadAllText(arg));
                }
                catch (Exception ex)
                {
                    return JsonValue.Create("DENIED:" + ex.GetType().Name);
                }

            case "test/hostRead":
            {
                // Through the host broker with a handle/path chosen by the test.
                var parts = arg.Split('|', 2);
                var result = await Host.ReadTextAsync(parts[0], parts.Length > 1 ? parts[1] : "", cancellationToken: cancellationToken);
                return JsonValue.Create(result.Text);
            }

            case "test/kv":
                await Host.KvSetAsync("greeting", arg, cancellationToken);
                return JsonValue.Create(await Host.KvGetAsync("greeting", cancellationToken));
            case "test/flood":
            {
                // Many concurrent host calls; the host must stay responsive and apply its rate limit.
                var denied = 0;
                var calls = Enumerable.Range(0, int.Parse(arg)).Select(async _ =>
                {
                    try
                    {
                        await Host.KvGetAsync("x", cancellationToken);
                    }
                    catch (RemoteRpcException)
                    {
                        Interlocked.Increment(ref denied);
                    }
                });
                await Task.WhenAll(calls);
                return JsonValue.Create(denied);
            }
            default:
                return await base.OnRequestAsync(method, parameters, cancellationToken);
        }
    }
}
