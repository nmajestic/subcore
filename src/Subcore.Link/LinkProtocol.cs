using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subcore.Link;

/// <summary>Canonical JSON-RPC error codes for Subcore Link.</summary>
public static class LinkErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    public const int ProtocolMismatch = -32001;
    public const int NotPlaying = -32002;
    public const int MainLoopPaused = -32003;
    public const int Timeout = -32004;
    public const int Cancelled = -32005;
    public const int RestartRequired = -32006;
    public const int NotAvailable = -32007;
}

/// <summary>Canonical JSON-RPC method names shared between Subcore Link and the host.</summary>
public static class LinkMethods
{
    public const string Handshake = "handshake";
    public const string Ping = "ping";
    public const string Status = "status";

    public const string StateOverview = "state.overview";
    public const string StatePawns = "state.pawns";
    public const string StateThings = "state.things";
    public const string StateDef = "state.def";
    public const string StateStoryteller = "state.storyteller";
    public const string StateMessages = "state.messages";
    public const string StatePerf = "state.perf";
    public const string StateInspect = "state.inspect";
    public const string StateEval = "state.eval";
    public const string StateTrace = "state.trace";
    public const string StateUiTree = "state.ui_tree";

    public const string ActSpawn = "act.spawn";
    public const string ActIncident = "act.incident";
    public const string ActTime = "act.time";
    public const string ActPawn = "act.pawn";
    public const string ActDevAction = "act.dev_action";
    public const string ActSaveReload = "act.save_reload";

    public const string HarmonyPatches = "harmony.patches";

    public const string SimAdvance = "sim.advance";
    public const string SimSetup = "sim.setup";

    public const string CaptureScreen = "capture.screen";
    public const string CaptureWindow = "capture.window";
    public const string CaptureDef = "capture.def";
    public const string CaptureMap = "capture.map";
    public const string CaptureWindowsList = "capture.windows";

    public const string ReloadXml = "reload.xml";
    public const string ReloadCSharp = "reload.csharp";
    public const string ReloadCapabilities = "reload.capabilities";
}

/// <summary>Canonical pushed event names emitted by Subcore Link.</summary>
public static class LinkEvents
{
    public const string DefsLoaded = "defs_loaded";
    public const string MenuReady = "menu_ready";
    public const string MapReady = "map_ready";
    public const string LogError = "log_error";
}

public sealed record LinkRpcRequest(
    string? Id,
    string Method,
    JsonElement? Params = null,
    int? TimeoutMs = null,
    int? ProtocolVersion = null);

public sealed record LinkRpcError(
    int Code,
    string Message,
    JsonElement? Data = null);

public sealed record LinkRpcResponse(
    string? Id,
    bool Ok,
    JsonElement? Result = null,
    LinkRpcError? Error = null);

public sealed record LinkRpcEvent(
    string Event,
    DateTimeOffset Timestamp,
    JsonElement? Data = null);

public sealed record LinkHandshakeResult(
    int ProtocolVersion,
    string LinkVersion,
    string GameVersion,
    int Pid,
    string ProgramState,
    bool HarmonyLoaded,
    IReadOnlyList<string> ActiveMods,
    IReadOnlyList<string> Methods);

public sealed record LinkPingResult(
    bool Pong,
    int MainThreadId,
    bool IsMainThread,
    int FrameCount,
    string ProgramState,
    int? TicksGame,
    double UptimeSeconds);

/// <summary>Shared JSON serialization and NDJSON framing helpers for Subcore Link.</summary>
public static class LinkProtocol
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static string SerializeLine<T>(T message) =>
        JsonSerializer.Serialize(message, JsonOptions) + "\n";

    public static JsonElement? ToJsonElement(object? value) =>
        value is null ? null : JsonSerializer.SerializeToElement(value, JsonOptions);

    public static bool TryParseRequest(string line, out LinkRpcRequest? request, out string? error)
    {
        request = null;
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "Empty request line.";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<LinkRpcRequest>(line, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Method))
            {
                error = "Request must be a JSON object with a non-empty 'method' field.";
                return false;
            }

            request = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryParseIncomingMessage(
        string line,
        out LinkRpcResponse? response,
        out LinkRpcEvent? evt,
        out string? error)
    {
        response = null;
        evt = null;
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "Empty message line.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Expected a JSON object.";
                return false;
            }

            if (doc.RootElement.TryGetProperty("event", out var eventProp)
                && eventProp.ValueKind == JsonValueKind.String)
            {
                evt = doc.RootElement.Deserialize<LinkRpcEvent>(JsonOptions);
                if (evt is null || string.IsNullOrWhiteSpace(evt.Event))
                {
                    error = "Invalid event payload.";
                    return false;
                }

                return true;
            }

            if (doc.RootElement.TryGetProperty("ok", out _) || doc.RootElement.TryGetProperty("id", out _))
            {
                response = doc.RootElement.Deserialize<LinkRpcResponse>(JsonOptions);
                if (response is null)
                {
                    error = "Invalid response payload.";
                    return false;
                }

                return true;
            }

            error = "Unrecognized message frame (expected 'event' or 'ok'/'id').";
            return false;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

/// <summary>Exception thrown by Link command handlers to return a specific JSON-RPC error code.</summary>
public sealed class LinkTransportException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// Pure-BCL Unix domain socket NDJSON JSON-RPC server transport with heartbeat-based paused-loop detection.
/// </summary>
public sealed class LinkSocketTransport : IDisposable
{
    private sealed class ClientConnection(Socket socket, StreamWriter writer) : IDisposable
    {
        public Socket Socket { get; } = socket;
        public StreamWriter Writer { get; } = writer;
        public SemaphoreSlim WriteLock { get; } = new(1, 1);

        public async Task SendLineAsync(string line, CancellationToken ct)
        {
            await WriteLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Writer.WriteAsync(line.AsMemory(), ct).ConfigureAwait(false);
                await Writer.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                WriteLock.Release();
            }
        }

        public void Dispose()
        {
            try { Socket.Dispose(); } catch { }
            try { Writer.Dispose(); } catch { }
            WriteLock.Dispose();
        }
    }

    private readonly Func<LinkRpcRequest, CancellationToken, Task<object?>> _dispatchAsync;
    private readonly Func<(int Frame, long UtcTicks)>? _heartbeatProvider;
    private readonly Action<string>? _logError;
    private readonly ConcurrentDictionary<int, ClientConnection> _clients = new();
    private readonly CancellationTokenSource _cts = new();

    private Socket? _listener;
    private Task? _acceptTask;
    private int _nextClientId;
    private int _disposed;
    private volatile bool _hasCompletedStartup;

    private int _lastObservedFrame;
    private long _lastFrameChangedTimestamp;
    private bool _hasEverTicked;
    private readonly object _heartbeatLock = new();

    public string SocketPath { get; }
    public TimeSpan StartupGracePeriod { get; }
    public TimeSpan PausedThreshold { get; }
    public TimeSpan WatchdogInterval { get; }

    public bool HasCompletedStartup
    {
        get => _hasCompletedStartup;
        set => _hasCompletedStartup = value;
    }

    public LinkSocketTransport(
        string socketPath,
        Func<LinkRpcRequest, CancellationToken, Task<object?>> dispatchAsync,
        Func<(int Frame, long UtcTicks)>? heartbeatProvider = null,
        TimeSpan? startupGracePeriod = null,
        TimeSpan? pausedThreshold = null,
        TimeSpan? watchdogInterval = null,
        Action<string>? logError = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentNullException.ThrowIfNull(dispatchAsync);

        SocketPath = socketPath;
        _dispatchAsync = dispatchAsync;
        _heartbeatProvider = heartbeatProvider;
        StartupGracePeriod = startupGracePeriod ?? TimeSpan.FromSeconds(30);
        PausedThreshold = pausedThreshold ?? TimeSpan.FromSeconds(5);
        WatchdogInterval = watchdogInterval ?? TimeSpan.FromMilliseconds(250);
        _logError = logError;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var dir = Path.GetDirectoryName(Path.GetFullPath(SocketPath));
        if (!string.IsNullOrEmpty(dir))
        {
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    dir,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        if (File.Exists(SocketPath))
            File.Delete(SocketPath);

        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        _listener.Listen(16);

        lock (_heartbeatLock)
        {
            _lastFrameChangedTimestamp = Stopwatch.GetTimestamp();
            if (_heartbeatProvider is not null)
            {
                var (frame, _) = _heartbeatProvider();
                _lastObservedFrame = frame;
                _hasEverTicked = frame > 0;
            }
        }

        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void BroadcastEvent(string eventName, object? data = null)
    {
        if (Volatile.Read(ref _disposed) != 0 || _clients.IsEmpty)
            return;

        var evt = new LinkRpcEvent(
            eventName,
            DateTimeOffset.UtcNow,
            LinkProtocol.ToJsonElement(data));
        var line = LinkProtocol.SerializeLine(evt);

        foreach (var (id, client) in _clients)
        {
            _ = SendEventSafeAsync(id, client, line);
        }
    }

    private async Task SendEventSafeAsync(int clientId, ClientConnection client, string line)
    {
        try
        {
            await client.SendLineAsync(line, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            if (_clients.TryRemove(clientId, out var removed))
                removed.Dispose();
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket clientSocket;
            try
            {
                if (_listener is null)
                    break;

                clientSocket = await _listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogError($"Socket accept error: {ex.Message}");
                break;
            }

            var clientId = Interlocked.Increment(ref _nextClientId);
            _ = Task.Run(() => HandleClientAsync(clientId, clientSocket, ct), ct);
        }
    }

    private async Task HandleClientAsync(int clientId, Socket clientSocket, CancellationToken ct)
    {
        using var stream = new NetworkStream(clientSocket, ownsSocket: false);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        var connection = new ClientConnection(clientSocket, writer);

        if (!_clients.TryAdd(clientId, connection))
        {
            connection.Dispose();
            return;
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }

                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var response = await ProcessLineAsync(line, ct).ConfigureAwait(false);
                var responseLine = LinkProtocol.SerializeLine(response);
                await connection.SendLineAsync(responseLine, ct).ConfigureAwait(false);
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
        catch (Exception ex)
        {
            LogError($"Unhandled client loop error: {ex}");
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            connection.Dispose();
        }
    }

    private async Task<LinkRpcResponse> ProcessLineAsync(string line, CancellationToken ct)
    {
        if (!TryParseRequestWithCode(line, out var request, out var errorCode, out var parseError))
        {
            return new LinkRpcResponse(
                request?.Id,
                Ok: false,
                Error: new LinkRpcError(errorCode, parseError ?? "Invalid request."));
        }

        if (request!.Method == LinkMethods.Handshake
            && request.ProtocolVersion is int clientVersion
            && clientVersion != LinkMarkers.ProtocolVersion)
        {
            return new LinkRpcResponse(
                request.Id,
                Ok: false,
                Error: new LinkRpcError(
                    LinkErrorCodes.ProtocolMismatch,
                    $"Protocol version mismatch: client={clientVersion}, Link={LinkMarkers.ProtocolVersion}."));
        }

        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (request.TimeoutMs is int timeoutMs && timeoutMs > 0)
            requestCts.CancelAfter(timeoutMs);

        try
        {
            var dispatchTask = _dispatchAsync(request, requestCts.Token);
            var pausedError = await WaitWithPausedWatchdogAsync(dispatchTask, requestCts.Token).ConfigureAwait(false);
            if (pausedError is not null)
            {
                requestCts.Cancel();
                return new LinkRpcResponse(request.Id, Ok: false, Error: pausedError);
            }

            var result = await dispatchTask.ConfigureAwait(false);
            return new LinkRpcResponse(
                request.Id,
                Ok: true,
                Result: LinkProtocol.ToJsonElement(result));
        }
        catch (LinkTransportException ex)
        {
            return new LinkRpcResponse(
                request.Id,
                Ok: false,
                Error: new LinkRpcError(ex.Code, ex.Message));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && request.TimeoutMs is > 0)
        {
            return new LinkRpcResponse(
                request.Id,
                Ok: false,
                Error: new LinkRpcError(LinkErrorCodes.Timeout, $"Request '{request.Method}' timed out after {request.TimeoutMs} ms."));
        }
        catch (OperationCanceledException)
        {
            return new LinkRpcResponse(
                request.Id,
                Ok: false,
                Error: new LinkRpcError(LinkErrorCodes.Cancelled, $"Request '{request.Method}' was cancelled."));
        }
        catch (Exception ex)
        {
            LogError($"Error dispatching '{request.Method}': {ex}");
            return new LinkRpcResponse(
                request.Id,
                Ok: false,
                Error: new LinkRpcError(LinkErrorCodes.InternalError, ex.Message));
        }
    }

    private async Task<LinkRpcError?> WaitWithPausedWatchdogAsync(Task dispatchTask, CancellationToken ct)
    {
        if (_heartbeatProvider is null)
        {
            await dispatchTask.ConfigureAwait(false);
            return null;
        }

        while (!dispatchTask.IsCompleted)
        {
            var completed = await Task.WhenAny(dispatchTask, Task.Delay(WatchdogInterval, ct)).ConfigureAwait(false);
            if (completed == dispatchTask)
                break;

            var (frame, _) = _heartbeatProvider();
            var now = Stopwatch.GetTimestamp();
            TimeSpan elapsedSinceProgress;

            lock (_heartbeatLock)
            {
                if (frame != _lastObservedFrame)
                {
                    _lastObservedFrame = frame;
                    _lastFrameChangedTimestamp = now;
                    if (frame > 0)
                        _hasEverTicked = true;
                    continue;
                }

                elapsedSinceProgress = Stopwatch.GetElapsedTime(_lastFrameChangedTimestamp, now);
            }

            var threshold = _hasCompletedStartup && _hasEverTicked ? PausedThreshold : StartupGracePeriod;
            if (elapsedSinceProgress >= threshold)
            {
                return new LinkRpcError(
                    LinkErrorCodes.MainLoopPaused,
                    $"Game main loop is paused (last frame {elapsedSinceProgress.TotalSeconds:F1}s ago). If the game window is hidden, make it visible or launch with -NoWindow.");
            }
        }

        return null;
    }

    private static bool TryParseRequestWithCode(
        string line,
        out LinkRpcRequest? request,
        out int errorCode,
        out string? error)
    {
        request = null;
        errorCode = LinkErrorCodes.ParseError;
        error = null;

        try
        {
            request = JsonSerializer.Deserialize<LinkRpcRequest>(line, LinkProtocol.JsonOptions);
            if (request is null || string.IsNullOrWhiteSpace(request.Method))
            {
                errorCode = LinkErrorCodes.InvalidRequest;
                error = "Request must be a JSON object with a non-empty 'method' field.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            errorCode = LinkErrorCodes.ParseError;
            error = ex.Message;
            return false;
        }
    }

    private void LogError(string message)
    {
        try { _logError?.Invoke(message); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try { _cts.Cancel(); } catch { }
        try { _listener?.Dispose(); } catch { }

        foreach (var (_, client) in _clients)
            client.Dispose();
        _clients.Clear();

        try
        {
            if (File.Exists(SocketPath))
                File.Delete(SocketPath);
        }
        catch
        {
        }

        try { _acceptTask?.Wait(TimeSpan.FromMilliseconds(250)); } catch { }
        _cts.Dispose();
    }
}
