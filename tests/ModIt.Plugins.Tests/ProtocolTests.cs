using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;
using ModIt.Plugins.Sdk.Testing;

namespace ModIt.Plugins.Tests;

public sealed class ProtocolTests
{
    /// <summary>Two connected peers over in-process anonymous pipes.</summary>
    private sealed class Pair : IAsyncDisposable
    {
        private readonly AnonymousPipeServerStream _aToB = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _bToA = new(PipeDirection.Out);
        private readonly AnonymousPipeClientStream _bIn;
        private readonly AnonymousPipeClientStream _aIn;

        public Pair(RpcRequestHandler aHandler, RpcRequestHandler bHandler)
        {
            _bIn = new AnonymousPipeClientStream(PipeDirection.In, _aToB.ClientSafePipeHandle);
            _aIn = new AnonymousPipeClientStream(PipeDirection.In, _bToA.ClientSafePipeHandle);
            A = new JsonRpcConnection(_aIn, _aToB, aHandler);
            B = new JsonRpcConnection(_bIn, _bToA, bHandler);
            A.Start();
            B.Start();
        }

        public JsonRpcConnection A { get; }

        public JsonRpcConnection B { get; }

        public void CloseBOutput() => _bToA.Dispose();

        public async ValueTask DisposeAsync()
        {
            _aToB.Dispose();
            _bToA.Dispose();
            await A.DisposeAsync();
            await B.DisposeAsync();
        }
    }

    private static Task<JsonNode?> Echo(string method, JsonNode? p, CancellationToken ct) => method switch
    {
        "echo" => Task.FromResult(p?.DeepClone()),
        "fail" => throw new RpcErrorException(RpcErrorCodes.ApplicationError, "nope", "MIT-TEST"),
        "slow" => Task.Delay(Timeout.Infinite, ct).ContinueWith<JsonNode?>(_ => null, TaskScheduler.Default),
        _ => throw new RpcErrorException(RpcErrorCodes.MethodNotFound, "no such method"),
    };

    [Fact]
    public async Task Requests_RoundTrip_BothDirections_Concurrently()
    {
        await using var pair = new Pair(Echo, Echo);
        var fromA = Enumerable.Range(0, 50).Select(i => pair.A.RequestAsync("echo", new { n = i }, TimeSpan.FromSeconds(10)));
        var fromB = Enumerable.Range(0, 50).Select(i => pair.B.RequestAsync("echo", new { n = i }, TimeSpan.FromSeconds(10)));
        var results = await Task.WhenAll(fromA.Concat(fromB));
        Assert.Equal(100, results.Length);
        Assert.Equal(49, results[49]!["n"]!.GetValue<int>());
    }

    [Fact]
    public async Task RemoteErrors_CarryCodes()
    {
        await using var pair = new Pair(Echo, Echo);
        var ex = await Assert.ThrowsAsync<RemoteRpcException>(() => pair.A.RequestAsync("fail", null, TimeSpan.FromSeconds(5)));
        Assert.Equal("MIT-TEST", ex.ModItCode);
        var missing = await Assert.ThrowsAsync<RemoteRpcException>(() => pair.A.RequestAsync("missing", null, TimeSpan.FromSeconds(5)));
        Assert.Equal(RpcErrorCodes.MethodNotFound, missing.Code);
    }

    [Fact]
    public async Task Timeout_IsReported_AndCancelsRemoteWork()
    {
        await using var pair = new Pair(Echo, Echo);
        await Assert.ThrowsAsync<TimeoutException>(() => pair.A.RequestAsync("slow", null, TimeSpan.FromMilliseconds(300)));
        Assert.NotNull(await pair.A.RequestAsync("echo", new { ok = true }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ClosedConnection_FailsPendingRequests()
    {
        await using var pair = new Pair(Echo, Echo);
        var pending = pair.A.RequestAsync("slow", null, TimeSpan.FromSeconds(30));
        pair.CloseBOutput();
        await Assert.ThrowsAsync<ConnectionLostException>(() => pending);
        Assert.True(pair.A.IsClosed);
    }

    [Fact]
    public async Task Framing_RejectsOversizedAndMalformedMessages()
    {
        var huge = Encoding.ASCII.GetBytes($"Content-Length: {MessageFraming.MaxMessageBytes + 1}\r\n\r\n");
        await Assert.ThrowsAsync<ProtocolException>(() => MessageFraming.ReadAsync(new MemoryStream(huge), CancellationToken.None));

        var noLength = Encoding.ASCII.GetBytes("Foo: bar\r\n\r\n{}");
        await Assert.ThrowsAsync<ProtocolException>(() => MessageFraming.ReadAsync(new MemoryStream(noLength), CancellationToken.None));

        var bad = Encoding.ASCII.GetBytes("Content-Length: -5\r\n\r\n");
        await Assert.ThrowsAsync<ProtocolException>(() => MessageFraming.ReadAsync(new MemoryStream(bad), CancellationToken.None));

        Assert.Null(await MessageFraming.ReadAsync(new MemoryStream(), CancellationToken.None));
    }

    [Theory]
    [InlineData("^1.0", true)]
    [InlineData("^1", true)]
    [InlineData("1.x", true)]
    [InlineData("^1.5", false)]
    [InlineData("^2.0", false)]
    [InlineData("^0.9", false)]
    public void ApiCompatibility(string range, bool expected) => Assert.Equal(expected, ManifestValidator.IsApiCompatible(range));

    [Fact]
    public async Task FakeHost_EnforcesPermissionsAndHandles()
    {
        var host = new FakeHost();
        host.Handles["archive:1"] = new Dictionary<string, string> { ["readme.txt"] = "hello" };
        Assert.Equal("hello", (await host.ReadTextAsync("archive:1", "readme.txt")).Text);
        await Assert.ThrowsAsync<RpcErrorException>(() => host.ReadTextAsync("archive:2", "readme.txt"));

        host.Granted.Remove(Permissions.Storage);
        var ex = await Assert.ThrowsAsync<RpcErrorException>(() => host.KvSetAsync("k", "v"));
        Assert.Equal(ErrorCodes.PermissionDenied, ex.ModItCode);
    }

    [Fact]
    public async Task Sdk_GamePlugin_CanBeHostedInProcess()
    {
        // The SDK runtime over in-memory pipes: initialize, describe, shutdown.
        using var hostToPlugin = new AnonymousPipeServerStream(PipeDirection.Out);
        using var pluginToHost = new AnonymousPipeServerStream(PipeDirection.Out);
        using var pluginIn = new AnonymousPipeClientStream(PipeDirection.In, hostToPlugin.ClientSafePipeHandle);
        using var hostIn = new AnonymousPipeClientStream(PipeDirection.In, pluginToHost.ClientSafePipeHandle);

        var run = Task.Run(() => PluginRuntime.RunAsync(new TinyGame(), pluginIn, pluginToHost));
        await using var host = new JsonRpcConnection(hostIn, hostToPlugin, (_, _, _) => Task.FromResult<JsonNode?>(null));
        host.Start();

        var init = await host.RequestAsync<InitializeResult>(Methods.Initialize, new InitializeParams("test", ApiVersion.Current, "tiny", [], "test"), TimeSpan.FromSeconds(5));
        Assert.Contains("game.describe", init!.Capabilities);
        var describe = await host.RequestAsync<GameDescribeResult>(Methods.GameDescribe, null, TimeSpan.FromSeconds(5));
        Assert.Equal("tiny", describe!.Games[0].GameType);
        await host.RequestAsync(Methods.Shutdown, null, TimeSpan.FromSeconds(5));
        await host.NotifyAsync(Methods.Exit, null);
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private sealed class TinyGame : GamePlugin
    {
        public override Task<GameDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new GameDescribeResult([new GameTypeInfo { GameType = "tiny", DisplayName = "Tiny", Roots = new Dictionary<string, string> { ["game"] = "" } }]));

        public override Task<PlanInstallResult> PlanInstallAsync(PlanInstallParams request, CancellationToken cancellationToken) =>
            Task.FromResult(new PlanInstallResult { Rules = [new MappingRuleDto("", "game", "")] });
    }
}
