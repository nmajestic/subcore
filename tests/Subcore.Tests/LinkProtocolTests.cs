using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Link;

namespace Subcore.Tests;

public class LinkProtocolTests
{
    private sealed class FakeMainThreadPump : IDisposable
    {
        private readonly ConcurrentQueue<(Func<object?> Work, TaskCompletionSource<object?> Tcs, CancellationToken Ct)> _queue = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _thread;

        private int _frame;
        private long _utcTicks;
        private volatile bool _paused;

        public int ThreadId { get; }

        public FakeMainThreadPump()
        {
            var ready = new ManualResetEventSlim(false);
            var threadId = 0;

            _thread = new Thread(() =>
            {
                threadId = Environment.CurrentManagedThreadId;
                Volatile.Write(ref _frame, 1);
                Interlocked.Exchange(ref _utcTicks, DateTime.UtcNow.Ticks);
                ready.Set();

                while (!_cts.IsCancellationRequested)
                {
                    if (!_paused)
                    {
                        Interlocked.Increment(ref _frame);
                        Interlocked.Exchange(ref _utcTicks, DateTime.UtcNow.Ticks);

                        while (_queue.TryDequeue(out var item))
                        {
                            if (item.Ct.IsCancellationRequested)
                            {
                                item.Tcs.TrySetCanceled(item.Ct);
                                continue;
                            }

                            try
                            {
                                item.Tcs.TrySetResult(item.Work());
                            }
                            catch (Exception ex)
                            {
                                item.Tcs.TrySetException(ex);
                            }
                        }
                    }

                    Thread.Sleep(5);
                }
            })
            {
                IsBackground = true,
                Name = "FakeMainThreadPump",
            };

            _thread.Start();
            ready.Wait();
            ThreadId = threadId;
        }

        public bool Paused
        {
            get => _paused;
            set => _paused = value;
        }

        public (int Frame, long UtcTicks) GetHeartbeat() =>
            (Volatile.Read(ref _frame), Interlocked.Read(ref _utcTicks));

        public Task<object?> EnqueueAsync(Func<object?> work, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return tcs.Task;
            }

            _queue.Enqueue((work, tcs, ct));
            return tcs.Task;
        }

        public void Dispose()
        {
            _cts.Cancel();
            _thread.Join(TimeSpan.FromSeconds(1));
            _cts.Dispose();
        }
    }

    private string _tempDir = null!;
    private string _socketPath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-link-proto-").FullName;
        _socketPath = Path.Combine(_tempDir, "nested", "link.sock");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void Socket_sets_0600_permissions_cleans_stale_file_and_removes_on_dispose()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_socketPath)!);
        File.WriteAllText(_socketPath, "stale");

        using var transport = new LinkSocketTransport(
            _socketPath,
            (_, _) => Task.FromResult<object?>(null));

        transport.Start();

        Assert.That(File.Exists(_socketPath), Is.True);
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_socketPath);
            Assert.That(mode, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }

        transport.Dispose();
        Assert.That(File.Exists(_socketPath), Is.False);
    }

    [Test]
    public async Task Handshake_succeeds_and_rejects_protocol_version_mismatch()
    {
        using var pump = new FakeMainThreadPump();
        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, ct) => pump.EnqueueAsync(() => req.Method switch
            {
                LinkMethods.Handshake => new LinkHandshakeResult(
                    LinkMarkers.ProtocolVersion,
                    LinkMarkers.LinkVersion,
                    "1.7.5028 rev893",
                    Environment.ProcessId,
                    "Playing",
                    false,
                    ["ludeon.rimworld"],
                    [LinkMethods.Handshake, LinkMethods.Ping]),
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, "Unknown"),
            }, ct),
            heartbeatProvider: pump.GetHeartbeat);

        transport.Start();

        using var client = await ConnectAsync(_socketPath);

        var okResponse = await SendRequestAsync(
            client,
            new LinkRpcRequest("1", LinkMethods.Handshake, ProtocolVersion: LinkMarkers.ProtocolVersion));

        Assert.That(okResponse.Id, Is.EqualTo("1"));
        Assert.That(okResponse.Ok, Is.True);
        var handshake = okResponse.Result!.Value.Deserialize<LinkHandshakeResult>(LinkProtocol.JsonOptions)!;
        Assert.That(handshake.ProtocolVersion, Is.EqualTo(LinkMarkers.ProtocolVersion));
        Assert.That(handshake.LinkVersion, Is.EqualTo(LinkMarkers.LinkVersion));
        Assert.That(handshake.Methods, Does.Contain(LinkMethods.Handshake));

        var badResponse = await SendRequestAsync(
            client,
            new LinkRpcRequest("2", LinkMethods.Handshake, ProtocolVersion: LinkMarkers.ProtocolVersion + 99));

        Assert.That(badResponse.Id, Is.EqualTo("2"));
        Assert.That(badResponse.Ok, Is.False);
        Assert.That(badResponse.Error, Is.Not.Null);
        Assert.That(badResponse.Error!.Code, Is.EqualTo(LinkErrorCodes.ProtocolMismatch));
    }

    [Test]
    public async Task Ping_executes_on_pump_thread_and_delivers_broadcast_events()
    {
        using var pump = new FakeMainThreadPump();
        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, ct) => pump.EnqueueAsync(() => req.Method switch
            {
                LinkMethods.Ping => new LinkPingResult(
                    Pong: true,
                    MainThreadId: Environment.CurrentManagedThreadId,
                    IsMainThread: Environment.CurrentManagedThreadId == pump.ThreadId,
                    FrameCount: pump.GetHeartbeat().Frame,
                    ProgramState: "Playing",
                    TicksGame: 42,
                    UptimeSeconds: 1.5),
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, "Unknown"),
            }, ct),
            heartbeatProvider: pump.GetHeartbeat);

        transport.Start();

        using var client = await ConnectAsync(_socketPath);

        var pingResponse = await SendRequestAsync(client, new LinkRpcRequest("p1", LinkMethods.Ping));
        Assert.That(pingResponse.Ok, Is.True);
        var ping = pingResponse.Result!.Value.Deserialize<LinkPingResult>(LinkProtocol.JsonOptions)!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ping.Pong, Is.True);
            Assert.That(ping.IsMainThread, Is.True);
            Assert.That(ping.MainThreadId, Is.EqualTo(pump.ThreadId));
            Assert.That(ping.TicksGame, Is.EqualTo(42));
        }

        transport.BroadcastEvent(LinkEvents.MenuReady, new { programState = "Entry" });

        var line = await client.Reader.ReadLineAsync();
        Assert.That(line, Is.Not.Null);
        Assert.That(LinkProtocol.TryParseIncomingMessage(line!, out var resp, out var evt, out var err), Is.True, err);
        Assert.That(resp, Is.Null);
        Assert.That(evt, Is.Not.Null);
        Assert.That(evt!.Event, Is.EqualTo(LinkEvents.MenuReady));
        Assert.That(evt.Data!.Value.GetProperty("program_state").GetString(), Is.EqualTo("Entry"));
    }

    [Test]
    public async Task Paused_main_loop_returns_MainLoopPaused_instead_of_hanging()
    {
        using var pump = new FakeMainThreadPump();
        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, ct) => pump.EnqueueAsync(() => new { ok = true }, ct),
            heartbeatProvider: pump.GetHeartbeat,
            startupGracePeriod: TimeSpan.FromSeconds(5),
            pausedThreshold: TimeSpan.FromMilliseconds(120),
            watchdogInterval: TimeSpan.FromMilliseconds(20))
        {
            HasCompletedStartup = true,
        };

        transport.Start();

        // Wait until at least one frame is observed, then pause the simulated pump.
        using var client = await ConnectAsync(_socketPath);
        var warm = await SendRequestAsync(client, new LinkRpcRequest("w1", LinkMethods.Ping));
        Assert.That(warm.Ok, Is.True);

        pump.Paused = true;

        var pausedResponse = await SendRequestAsync(client, new LinkRpcRequest("p2", LinkMethods.Ping));
        Assert.That(pausedResponse.Id, Is.EqualTo("p2"));
        Assert.That(pausedResponse.Ok, Is.False);
        Assert.That(pausedResponse.Error, Is.Not.Null);
        Assert.That(pausedResponse.Error!.Code, Is.EqualTo(LinkErrorCodes.MainLoopPaused));
    }

    [Test]
    public async Task Malformed_json_returns_ParseError_without_crashing_server()
    {
        using var pump = new FakeMainThreadPump();
        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, ct) => pump.EnqueueAsync(() => new { pong = true }, ct),
            heartbeatProvider: pump.GetHeartbeat);

        transport.Start();

        using var client = await ConnectAsync(_socketPath);

        await client.Writer.WriteLineAsync("{not valid json");
        await client.Writer.FlushAsync();

        var errorLine = await client.Reader.ReadLineAsync();
        Assert.That(errorLine, Is.Not.Null);
        Assert.That(LinkProtocol.TryParseIncomingMessage(errorLine!, out var errorResp, out var evt, out var parseErr), Is.True, parseErr);
        Assert.That(evt, Is.Null);
        Assert.That(errorResp, Is.Not.Null);
        Assert.That(errorResp!.Ok, Is.False);
        Assert.That(errorResp.Error!.Code, Is.EqualTo(LinkErrorCodes.ParseError));

        var validResp = await SendRequestAsync(client, new LinkRpcRequest("ok-1", LinkMethods.Ping));
        Assert.That(validResp.Id, Is.EqualTo("ok-1"));
        Assert.That(validResp.Ok, Is.True);
    }

    private sealed class ConnectedClient(Socket socket, NetworkStream stream, StreamReader reader, StreamWriter writer) : IDisposable
    {
        public StreamReader Reader { get; } = reader;
        public StreamWriter Writer { get; } = writer;

        public void Dispose()
        {
            Writer.Dispose();
            Reader.Dispose();
            stream.Dispose();
            socket.Dispose();
        }
    }

    private static async Task<ConnectedClient> ConnectAsync(string socketPath)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
        var stream = new NetworkStream(socket, ownsSocket: false);
        var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        return new ConnectedClient(socket, stream, reader, writer);
    }

    private static async Task<LinkRpcResponse> SendRequestAsync(ConnectedClient client, LinkRpcRequest request)
    {
        await client.Writer.WriteAsync(LinkProtocol.SerializeLine(request));
        await client.Writer.FlushAsync();

        var line = await client.Reader.ReadLineAsync();
        Assert.That(line, Is.Not.Null);
        Assert.That(LinkProtocol.TryParseIncomingMessage(line!, out var response, out _, out var error), Is.True, error);
        Assert.That(response, Is.Not.Null);
        return response!;
    }
}
