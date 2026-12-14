using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Link;

namespace Subcore.Core.Link;

/// <summary>Error returned by a remote Subcore Link instance over JSON-RPC.</summary>
public sealed class LinkRemoteException(int code, string message) : SubcoreException(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Host-side NDJSON JSON-RPC client for communicating with a running Subcore Link instance
/// over a Unix domain socket.
/// </summary>
public sealed class LinkClient : IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<LinkRpcResponse>> _pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task _readTask;

    private long _nextRequestId;
    private int _disposed;

    private LinkClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(_stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        _readTask = Task.Run(() => ReadLoopAsync(_disposeCts.Token));
    }

    /// <summary>Fired whenever Subcore Link pushes an asynchronous event frame.</summary>
    public event Action<LinkRpcEvent>? EventReceived;

    /// <summary>Handshake metadata returned by Subcore Link upon connection.</summary>
    public LinkHandshakeResult? HandshakeInfo { get; private set; }

    /// <summary>
    /// Connects to a Subcore Link Unix socket and completes the protocol-checked handshake.
    /// </summary>
    public static async Task<LinkClient> ConnectAsync(
        string socketPath,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);

        var effectiveTimeout = timeout ?? DefaultTimeout;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (effectiveTimeout > TimeSpan.Zero)
                connectCts.CancelAfter(effectiveTimeout);

            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectCts.Token).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var client = new LinkClient(socket);
        try
        {
            client.HandshakeInfo = await client.HandshakeAsync(effectiveTimeout, ct).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Connects to the currently active test game's Subcore Link socket recorded in <see cref="RuntimeSessionStore"/>.
    /// </summary>
    public static Task<LinkClient> ConnectActiveAsync(
        HostEnvironment host,
        string? profile = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        var socketPath = LinkSocketPaths.ResolveActiveSocketPath(host, profile);
        if (socketPath is null)
        {
            throw new SubcoreException(
                "No running Subcore test game with Link connected. Launch a test game first with `subcore launch` or `subcore_dev(action='launch')`.");
        }

        return ConnectAsync(socketPath, timeout, ct);
    }

    /// <summary>Sends a JSON-RPC request and awaits the matching response.</summary>
    public Task<JsonElement> CallAsync(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default) =>
        SendRequestAsync(method, parameters, timeout, protocolVersion: null, ct);

    /// <summary>Sends a JSON-RPC request and deserializes the result into <typeparamref name="T"/>.</summary>
    public async Task<T> CallAsync<T>(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var result = await CallAsync(method, parameters, timeout, ct).ConfigureAwait(false);
        if (result.ValueKind == JsonValueKind.Undefined)
            throw new SubcoreException($"Link RPC '{method}' returned an empty result.");

        return result.Deserialize<T>(LinkProtocol.JsonOptions)
            ?? throw new SubcoreException($"Link RPC '{method}' returned null for {typeof(T).Name}.");
    }

    /// <summary>Calls the Link <c>ping</c> method.</summary>
    public Task<LinkPingResult> PingAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        CallAsync<LinkPingResult>(LinkMethods.Ping, parameters: null, timeout, ct);

    /// <summary>Best-effort removal of a stale Unix socket file when a game stops.</summary>
    public static void TryCleanupSocketFile(string? socketPath)
    {
        if (string.IsNullOrWhiteSpace(socketPath))
            return;

        try
        {
            if (File.Exists(socketPath))
                File.Delete(socketPath);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try { _disposeCts.Cancel(); } catch { }
        try { _socket.Dispose(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _writer.Dispose(); } catch { }
        try { _stream.Dispose(); } catch { }
        _writeLock.Dispose();

        FailAllPending(new ObjectDisposedException(nameof(LinkClient)));

        try { _readTask.Wait(TimeSpan.FromMilliseconds(250)); } catch { }
        _disposeCts.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<LinkHandshakeResult> HandshakeAsync(TimeSpan timeout, CancellationToken ct)
    {
        var result = await SendRequestAsync(
            LinkMethods.Handshake,
            parameters: null,
            timeout,
            protocolVersion: LinkMarkers.ProtocolVersion,
            ct).ConfigureAwait(false);

        if (result.ValueKind == JsonValueKind.Undefined)
            throw new SubcoreException("Link handshake returned an empty result.");

        return result.Deserialize<LinkHandshakeResult>(LinkProtocol.JsonOptions)
            ?? throw new SubcoreException("Link handshake returned null.");
    }

    private async Task<JsonElement> SendRequestAsync(
        string method,
        object? parameters,
        TimeSpan? timeout,
        int? protocolVersion,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var effectiveTimeout = timeout ?? DefaultTimeout;
        int? timeoutMs = effectiveTimeout > TimeSpan.Zero
            ? (int)Math.Clamp(effectiveTimeout.TotalMilliseconds, 1, int.MaxValue)
            : null;

        var id = Interlocked.Increment(ref _nextRequestId).ToString(CultureInfo.InvariantCulture);
        var request = new LinkRpcRequest(
            id,
            method,
            LinkProtocol.ToJsonElement(parameters),
            timeoutMs,
            protocolVersion);

        var tcs = new TaskCompletionSource<LinkRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, tcs))
            throw new InvalidOperationException($"Duplicate Link request id '{id}'.");

        try
        {
            var line = LinkProtocol.SerializeLine(request);

            using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token);
            if (effectiveTimeout > TimeSpan.Zero)
                callCts.CancelAfter(effectiveTimeout);

            await _writeLock.WaitAsync(callCts.Token).ConfigureAwait(false);
            try
            {
                await _writer.WriteAsync(line.AsMemory(), callCts.Token).ConfigureAwait(false);
                await _writer.FlushAsync(callCts.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            var response = await tcs.Task.WaitAsync(callCts.Token).ConfigureAwait(false);
            if (!response.Ok)
            {
                var code = response.Error?.Code ?? LinkErrorCodes.InternalError;
                var message = response.Error?.Message ?? $"Link RPC '{method}' failed.";
                throw new LinkRemoteException(code, message);
            }

            return response.Result ?? default;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (!LinkProtocol.TryParseIncomingMessage(line, out var response, out var evt, out _))
                    continue;

                if (evt is not null)
                {
                    try
                    {
                        EventReceived?.Invoke(evt);
                    }
                    catch
                    {
                    }
                    continue;
                }

                if (response is not null && response.Id is not null
                    && _pending.TryRemove(response.Id, out var tcs))
                {
                    tcs.TrySetResult(response);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
        finally
        {
            FailAllPending(new SubcoreException("Subcore Link connection closed."));
        }
    }

    private void FailAllPending(Exception ex)
    {
        foreach (var (id, tcs) in _pending)
        {
            if (_pending.TryRemove(id, out _))
                tcs.TrySetException(ex);
        }
    }
}
