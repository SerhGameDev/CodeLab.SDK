using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CodeLab.Client;
using CodeLab.Protocol;
namespace CodeLab.Tests;

public class ProtocolTests
{
    [Fact] public async Task MultipleFramesRoundtrip()
    {
        using var buffer = new MemoryStream();
        await Framing.WriteAsync(buffer, Encoding.UTF8.GetBytes("Привет"));
        await Framing.WriteAsync(buffer, Encoding.UTF8.GetBytes("{}"));
        buffer.Position = 0;
        Assert.Equal("Привет", Encoding.UTF8.GetString(await Framing.ReadAsync(buffer)));
        Assert.Equal("{}", Encoding.UTF8.GetString(await Framing.ReadAsync(buffer)));
    }
    [Theory] [InlineData(0)] [InlineData(1048577)] public async Task RejectOversizedOrEmpty(int length)
    {
        byte[] prefix = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)length);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await Framing.ReadAsync(new MemoryStream(prefix)));
    }
    [Fact] public async Task TruncatedFrameFails()
    {
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await Framing.ReadAsync(new MemoryStream([0, 0, 0, 4, 65])));
    }
    sealed class Fragmented(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
    [Fact] public async Task FragmentedReads()
    {
        Assert.Equal("{}", Encoding.UTF8.GetString(await Framing.ReadAsync(new Fragmented([0,0,0,2,123,125]))));
    }
    sealed class Peer : IAsyncDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        public Peer() => listener.Start();
        public async Task Serve(Func<NetworkStream, Task> action)
        {
            using var socket = await listener.AcceptTcpClientAsync();
            var stream = socket.GetStream();
            using var hello = JsonDocument.Parse(await Framing.ReadAsync(stream));
            await Reply(stream, hello.RootElement.GetProperty("id").GetInt64(), new { version = "1.0" });
            await action(stream);
        }
        public ValueTask DisposeAsync() { listener.Stop(); return ValueTask.CompletedTask; }
    }
    static ValueTask Reply(Stream stream, long id, object? value) => Framing.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, result = value }));
    [Fact] public async Task ConcurrentResponsesAreMatchedOutOfOrder()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream =>
        {
            using var a = JsonDocument.Parse(await Framing.ReadAsync(stream));
            using var b = JsonDocument.Parse(await Framing.ReadAsync(stream));
            await Reply(stream, b.RootElement.GetProperty("id").GetInt64(), "second");
            await Reply(stream, a.RootElement.GetProperty("id").GetInt64(), "first");
        });
        await using var client = new BridgeClient();
        await client.ConnectAsync(port: peer.Port);
        var first = client.CallAsync("one"); var second = client.CallAsync("two");
        Assert.Equal("first", (await first).GetString()); Assert.Equal("second", (await second).GetString());
        await server;
    }
    [Fact] public async Task TimeoutClosesSession()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream => { await Framing.ReadAsync(stream); await Task.Delay(350); });
        await using var client = new BridgeClient { Timeout = TimeSpan.FromMilliseconds(150) };
        await client.ConnectAsync(port: peer.Port);
        await Assert.ThrowsAsync<TimeoutException>(() => client.CallAsync("game.wait"));
        Assert.False(client.IsConnected); await server;
    }
    [Fact] public async Task CancellationClosesSession()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream => { await Framing.ReadAsync(stream); await Task.Delay(250); });
        await using var client = new BridgeClient(); await client.ConnectAsync(port: peer.Port);
        using var cancel = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CallAsync("game.wait", cancellation: cancel.Token));
        Assert.False(client.IsConnected); await server;
    }
    [Fact] public async Task DisconnectCompletesPendingWait()
    {
        await using var peer = new Peer(); var server = peer.Serve(async stream => { await Framing.ReadAsync(stream); });
        await using var client = new BridgeClient(); await client.ConnectAsync(port: peer.Port);
        await Assert.ThrowsAsync<IOException>(() => client.CallAsync("game.wait")); await server;
    }
    [Fact] public async Task StructuredErrorIsPreserved()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream => {
            using var request = JsonDocument.Parse(await Framing.ReadAsync(stream));
            await Framing.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id = request.RootElement.GetProperty("id").GetInt64(), error = new { code = -32601, message = "Неизвестная команда", data = "missing" } }));
        });
        await using var client = new BridgeClient(); await client.ConnectAsync(port: peer.Port);
        var error = await Assert.ThrowsAsync<BridgeException>(() => client.SendCommandAsync("missing"));
        Assert.Equal(-32601, error.Code); Assert.Equal("missing", error.Details); await server;
    }
    [Fact] public async Task TypedProperties()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream => {
            foreach (object value in new object[] { 12, true, "robot" }) {
                using var request = JsonDocument.Parse(await Framing.ReadAsync(stream));
                await Reply(stream, request.RootElement.GetProperty("id").GetInt64(), value);
            }
        });
        await using var client = new BridgeClient(); await client.ConnectAsync(port: peer.Port);
        Assert.Equal(12, await client.GetAsync<int>("energy")); Assert.True(await client.GetAsync<bool>("won")); Assert.Equal("robot", await client.GetAsync<string>("name")); await server;
    }
    [Fact] public async Task EventNotificationSurvivesDocumentDisposal()
    {
        await using var peer = new Peer();
        var server = peer.Serve(async stream => {
            using var request = JsonDocument.Parse(await Framing.ReadAsync(stream));
            await Framing.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc="2.0", method="event", @params=new { name="scan", value=42 } }));
            await Reply(stream,request.RootElement.GetProperty("id").GetInt64(),true);
        });
        await using var client = new BridgeClient();
        var notification = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += (method, p) => { if(method=="event") notification.TrySetResult(p.GetProperty("value").GetInt32()); };
        await client.ConnectAsync(port:peer.Port); await client.SubscribeAsync("scan");
        Assert.Equal(42,await notification.Task.WaitAsync(TimeSpan.FromSeconds(2))); await server;
    }
    [Fact] public async Task MalformedResponseFailsPendingRequest()
    {
        await using var peer = new Peer(); var server=peer.Serve(async stream=> { await Framing.ReadAsync(stream); await Framing.WriteAsync(stream,Encoding.UTF8.GetBytes("{")); });
        await using var client=new BridgeClient(); await client.ConnectAsync(port:peer.Port);
        await Assert.ThrowsAsync<IOException>(()=>client.CallAsync("ping")); await server;
    }
    [Fact] public async Task OversizedWriteIsRejected()
    {
        using var buffer = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(async()=>await Framing.WriteAsync(buffer,new byte[Framing.MaxMessageSize+1]));
        Assert.Equal(0,buffer.Length);
    }
}
