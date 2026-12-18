using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Link;

namespace Subcore.Core.Link;

public sealed class LinkRemoteException(int code, string message) : SubcoreException(message)
{
    public int Code { get; } = code;
}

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
    private readonly CancellationToken _disposeToken;
    private readonly object _stateLock = new();
    private readonly TaskCompletionSource _noActiveOperations = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _disposeCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _readTask;

    private long _nextRequestId;
    private int _activeOperations;
    private bool _disposing;
    private bool _writeInterrupted;
    private Task? _disposeTask;

    private LinkClient(Socket socket, Action<LinkRpcEvent>? onEvent = null)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(_stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        _disposeToken = _disposeCts.Token;
        if (onEvent is not null)
            EventReceived += onEvent;
        _readTask = Task.Run(() => ReadLoopAsync(_disposeToken));
    }

    public event Action<LinkRpcEvent>? EventReceived;

    public LinkHandshakeResult? HandshakeInfo { get; private set; }

    public static async Task<LinkClient> ConnectAsync(
        string socketPath,
        TimeSpan? timeout = null,
        CancellationToken ct = default,
        Action<LinkRpcEvent>? onEvent = null)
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

        var client = new LinkClient(socket, onEvent);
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

    /// <summary>
    /// Invokes a Link RPC method and returns the raw JSON result element.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown with <see cref="ObjectDisposedException.ObjectName"/> equal to <c>LinkClient</c>
    /// if the client is disposed before or during the request.
    /// </exception>
    public Task<JsonElement> CallAsync(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default) =>
        SendRequestAsync(method, parameters, timeout, protocolVersion: null, ct);

    /// <summary>
    /// Invokes a Link RPC method and deserializes the JSON result into <typeparamref name="T"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown with <see cref="ObjectDisposedException.ObjectName"/> equal to <c>LinkClient</c>
    /// if the client is disposed before or during the request.
    /// </exception>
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

    /// <summary>
    /// Sends a ping RPC to the connected Link server.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown with <see cref="ObjectDisposedException.ObjectName"/> equal to <c>LinkClient</c>
    /// if the client is disposed before or during the request.
    /// </exception>
    public Task<LinkPingResult> PingAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
        CallAsync<LinkPingResult>(LinkMethods.Ping, parameters: null, timeout, ct);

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
        var disposeTask = DisposeCoreAsync();
        try
        {
            disposeTask.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        var disposeTask = DisposeCoreAsync();
        return disposeTask.IsCompletedSuccessfully
            ? ValueTask.CompletedTask
            : new ValueTask(disposeTask);
    }

    private Task DisposeCoreAsync()
    {
        bool shouldInitiate;
        Task disposeTask;

        lock (_stateLock)
        {
            if (_disposeTask is not null)
                return _disposeTask;

            _disposing = true;
            if (_activeOperations == 0)
                _noActiveOperations.TrySetResult();

            shouldInitiate = true;
            _disposeTask = _disposeCompleted.Task;
            disposeTask = _disposeTask;
        }

        if (shouldInitiate)
        {
            try { _disposeCts.Cancel(); } catch { }
            FailAllPending(CreateDisposedException());
            try { _socket.Shutdown(SocketShutdown.Both); } catch { }

            _ = FinishDisposeAsync();
        }

        return disposeTask;
    }

    private async Task FinishDisposeAsync()
    {
        try
        {
            await _noActiveOperations.Task.ConfigureAwait(false);
            try
            {
                await _readTask.ConfigureAwait(false);
            }
            catch
            {
            }

            DisposeResources();
        }
        finally
        {
            _disposeCompleted.TrySetResult();
        }
    }

    private void DisposeResources()
    {
        try { _writer.Dispose(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { _stream.Dispose(); } catch { }
        try { _socket.Dispose(); } catch { }
        try { _writeLock.Dispose(); } catch { }
        try { _disposeCts.Dispose(); } catch { }
    }

    private bool TryEnterOperation()
    {
        lock (_stateLock)
        {
            if (_disposing)
                return false;

            _activeOperations++;
            return true;
        }
    }

    private void ExitOperation()
    {
        bool signalDrained;
        lock (_stateLock)
        {
            _activeOperations--;
            signalDrained = _disposing && _activeOperations == 0;
        }

        if (signalDrained)
            _noActiveOperations.TrySetResult();
    }

    private static ObjectDisposedException CreateDisposedException() =>
        new(nameof(LinkClient));

    private static void ObservePendingTask(Task task)
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted)
                _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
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
        if (!TryEnterOperation())
            throw CreateDisposedException();

        var id = Interlocked.Increment(ref _nextRequestId).ToString(CultureInfo.InvariantCulture);
        var tcs = new TaskCompletionSource<LinkRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var effectiveTimeout = timeout ?? DefaultTimeout;
            int? timeoutMs = effectiveTimeout > TimeSpan.Zero
                ? (int)Math.Clamp(effectiveTimeout.TotalMilliseconds, 1, int.MaxValue)
                : null;

            var request = new LinkRpcRequest(
                id,
                method,
                LinkProtocol.ToJsonElement(parameters),
                timeoutMs,
                protocolVersion);

            if (!_pending.TryAdd(id, tcs))
                throw new InvalidOperationException($"Duplicate Link request id '{id}'.");

            var line = LinkProtocol.SerializeLine(request);

            LinkRpcResponse response;
            try
            {
                using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeToken);
                if (effectiveTimeout > TimeSpan.Zero)
                    callCts.CancelAfter(effectiveTimeout);

                await _writeLock.WaitAsync(callCts.Token).ConfigureAwait(false);
                try
                {
                    if (_disposeToken.IsCancellationRequested)
                        throw CreateDisposedException();

                    if (_writeInterrupted)
                        throw CreateClosedException();

                    callCts.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await _writer.WriteAsync(line.AsMemory(), callCts.Token).ConfigureAwait(false);
                        await _writer.FlushAsync(callCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Part of the line may already be sent, and the next request would be appended to it.
                        CloseAfterInterruptedWrite();
                        throw;
                    }
                }
                finally
                {
                    _writeLock.Release();
                }

                response = await tcs.Task.WaitAsync(callCts.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_disposeToken.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw CreateDisposedException();
            }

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
            ObservePendingTask(tcs.Task);
            ExitOperation();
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
            FailAllPending(
                _disposeToken.IsCancellationRequested
                    ? CreateDisposedException()
                    : CreateClosedException());
        }
    }

    private void CloseAfterInterruptedWrite()
    {
        _writeInterrupted = true;
        try
        {
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
        }
    }

    private static SubcoreException CreateClosedException() =>
        new("Subcore Link connection closed.");

    private void FailAllPending(Exception ex)
    {
        foreach (var (id, tcs) in _pending)
        {
            if (_pending.TryRemove(id, out _))
                tcs.TrySetException(ex);
        }
    }
}
