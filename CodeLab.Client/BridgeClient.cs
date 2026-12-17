using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using CodeLab.Protocol;
namespace CodeLab.Client;

public enum LogLevel { Quiet, Normal, Debug, Trace }
public sealed class BridgeException(int code, string message, string? details = null) : Exception(message)
{
    public int Code { get; } = code;
    public string? Details { get; } = details;
}
public interface IBridgeTransport : IAsyncDisposable
{
    ValueTask ConnectAsync(string host, int port, CancellationToken cancellation);
    ValueTask<byte[]> ReceiveAsync(CancellationToken cancellation);
    ValueTask SendAsync(byte[] payload, CancellationToken cancellation);
}
public sealed class TcpBridgeTransport : IBridgeTransport
{
    private readonly TcpClient socket = new();
    public async ValueTask ConnectAsync(string host, int port, CancellationToken cancellation) => await socket.ConnectAsync(host, port, cancellation).ConfigureAwait(false);
    public ValueTask<byte[]> ReceiveAsync(CancellationToken cancellation) => Framing.ReadAsync(socket.GetStream(), cancellation);
    public ValueTask SendAsync(byte[] payload, CancellationToken cancellation) => Framing.WriteAsync(socket.GetStream(), payload, cancellation);
    public ValueTask DisposeAsync() { socket.Dispose(); return ValueTask.CompletedTask; }
}
public sealed class BridgeClient : IDisposable, IAsyncDisposable
{
    private readonly IBridgeTransport transport;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly SemaphoreSlim writer = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private Task? reader;
    private long sequence;
    private int disposed;
    private volatile bool connected;
    public bool IsConnected => connected;
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
    public LogLevel Logging { get; set; } = Enum.TryParse<LogLevel>(Environment.GetEnvironmentVariable("CODELAB_LOG_LEVEL"), true, out var level) ? level : LogLevel.Normal;
    public Action<string>? Log { get; set; } = Console.Error.WriteLine;
    public event Action<string, JsonElement>? EventReceived;
    public BridgeClient(IBridgeTransport? transport = null) => this.transport = transport ?? new TcpBridgeTransport();
    public async Task ConnectAsync(string host = "127.0.0.1", int port = 5050, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        if (connected) throw new InvalidOperationException("Соединение уже открыто.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        deadline.CancelAfter(Timeout);
        try
        {
            await transport.ConnectAsync(host, port, deadline.Token).ConfigureAwait(false);
            connected = true;
            reader = ReadLoop();
            Trace($"Подключение {host}:{port}");
            await CallAsync("hello", new { version = "1.0" }, cancellation).ConfigureAwait(false);
        }
        catch { await DisposeAsync().ConfigureAwait(false); throw; }
    }
    public void Connect(string host = "127.0.0.1", int port = 5050) => ConnectAsync(host, port).GetAwaiter().GetResult();
    public async Task<JsonElement> CallAsync(string method, object? parameters = null, CancellationToken cancellation = default)
    {
        if (!connected) throw new InvalidOperationException("Нет подключения к игре. Запустите игру и вызовите Game.Connect().");
        long id = Interlocked.Increment(ref sequence);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (pending.Count >= 128) throw new InvalidOperationException("Превышен лимит запросов клиента.");
        pending[id] = completion;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        deadline.CancelAfter(Timeout);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await writer.WaitAsync(deadline.Token).ConfigureAwait(false);
            try { await transport.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = parameters }), deadline.Token).ConfigureAwait(false); }
            finally { writer.Release(); }
            Trace($"→ #{id} {method}");
            var result = await completion.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            Trace($"← #{id} {watch.ElapsedMilliseconds} мс");
            return result;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && !lifetime.IsCancellationRequested)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw new TimeoutException($"Игра не завершила запрос #{id} ({method}) за {Timeout.TotalSeconds} с. Соединение закрыто для отмены действий.");
        }
        catch (OperationCanceledException)
        {
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally { pending.TryRemove(id, out _); }
    }
    private async Task ReadLoop()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var document = JsonDocument.Parse(await transport.ReceiveAsync(lifetime.Token).ConfigureAwait(false));
                var root = document.RootElement;
                if (!root.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0") throw new InvalidDataException("Неверная версия JSON-RPC.");
                if (root.TryGetProperty("id", out var key) && key.TryGetInt64(out long id) && pending.TryRemove(id, out var request))
                {
                    if (root.TryGetProperty("error", out var error))
                        request.TrySetException(new BridgeException(error.GetProperty("code").GetInt32(), error.GetProperty("message").GetString()!, error.TryGetProperty("data", out var data) ? data.ToString() : null));
                    else if (root.TryGetProperty("result", out var result)) request.TrySetResult(result.Clone());
                    else request.TrySetException(new InvalidDataException("Ответ не содержит result/error."));
                }
                else if (root.TryGetProperty("method", out var name))
                {
                    string eventMethod = name.GetString()!;
                    var value = root.TryGetProperty("params", out var p) ? p.Clone() : default;
                    // Обработчик события не должен задерживать приём ответов или вызывать взаимную блокировку синхронного API.
                    _ = Task.Run(() => { try { EventReceived?.Invoke(eventMethod, value); } catch (Exception e) { Trace(e.Message); } });
                }
            }
        }
        catch (Exception e) { FailAll(new IOException("Связь с игрой прервана.", e)); }
        finally { connected = false; }
    }
    private void FailAll(Exception error) { foreach (var id in pending.Keys) if (pending.TryRemove(id, out var request)) request.TrySetException(error); }
    private void Trace(string message) { if (Logging >= LogLevel.Debug) Log?.Invoke($"[CodeLab] {message}"); }
    public JsonElement Call(string method, object? parameters = null) => CallAsync(method, parameters).GetAwaiter().GetResult();
    public Task<JsonElement> SendCommandAsync(string name, object? args = null, CancellationToken cancellation = default) => CallAsync("command", new { name, args }, cancellation);
    public JsonElement SendCommand(string name, object? args = null) => SendCommandAsync(name, args).GetAwaiter().GetResult();
    public async Task<T> GetAsync<T>(string name, CancellationToken cancellation = default) => (await CallAsync("property.get", new { name }, cancellation).ConfigureAwait(false)).Deserialize<T>()!;
    public T Get<T>(string name) => GetAsync<T>(name).GetAwaiter().GetResult();
    public Task<JsonElement> SetAsync<T>(string name, T value, CancellationToken cancellation = default) => CallAsync("property.set", new { name, value }, cancellation);
    public Task<JsonElement> SubscribeAsync(string name, CancellationToken cancellation = default) => CallAsync("event.subscribe", new { name }, cancellation);
    public Task<JsonElement> UnsubscribeAsync(string name, CancellationToken cancellation = default) => CallAsync("event.unsubscribe", new { name }, cancellation);
    public async Task DisconnectAsync() { if (connected) { try { await CallAsync("session.disconnect").ConfigureAwait(false); } finally { await DisposeAsync().ConfigureAwait(false); } } else await DisposeAsync().ConfigureAwait(false); }
    public void Disconnect() => DisconnectAsync().GetAwaiter().GetResult();
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        connected = false;
        lifetime.Cancel();
        await transport.DisposeAsync().ConfigureAwait(false);
        FailAll(new IOException("Соединение закрыто."));
        if (reader is not null) await reader.ConfigureAwait(false);
    }
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
