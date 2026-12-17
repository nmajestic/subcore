using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

public class LinkTransportLifetimeTests
{
    private string _tempDir = null!;
    private string _socketPath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-link-life-").FullName;
        _socketPath = Path.Combine(_tempDir, "link.sock");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public async Task Handler_ignoring_ct_with_watchdog_times_out_promptly_without_spinning()
    {
        var heartbeatCalls = 0;
        var frame = 0;
        var abandonedTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new ConcurrentQueue<string>();

        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, _) => req.Method switch
            {
                "test.hang" => abandonedTcs.Task,
                LinkMethods.Ping => Task.FromResult<object?>(new { pong = true }),
                _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, "Unknown"),
            },
            heartbeatProvider: () =>
            {
                Interlocked.Increment(ref heartbeatCalls);
                return (Interlocked.Increment(ref frame), DateTime.UtcNow.Ticks);
            },
            startupGracePeriod: TimeSpan.FromSeconds(10),
            pausedThreshold: TimeSpan.FromSeconds(10),
            watchdogInterval: TimeSpan.FromMilliseconds(25),
            logError: msg => errors.Enqueue(msg))
        {
            HasCompletedStartup = true,
        };

        transport.Start();

        using var client = await ConnectRawAsync(_socketPath);

        var sw = Stopwatch.StartNew();
        var response = await SendRawRequestAsync(
            client,
            new LinkRpcRequest("t1", "test.hang", TimeoutMs: 120))
            .WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        var callsAfterTimeout = Volatile.Read(ref heartbeatCalls);

        // Fault the abandoned handler task and verify the connection still works cleanly.
        abandonedTcs.TrySetException(new InvalidOperationException("Late abandoned handler failure"));
        var pingResponse = await SendRawRequestAsync(
            client,
            new LinkRpcRequest("p1", LinkMethods.Ping))
            .WaitAsync(TimeSpan.FromSeconds(5));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(response.Id, Is.EqualTo("t1"));
            Assert.That(response.Ok, Is.False);
            Assert.That(response.Error, Is.Not.Null);
            Assert.That(response.Error!.Code, Is.EqualTo(LinkErrorCodes.Timeout));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(4)));
            Assert.That(callsAfterTimeout, Is.LessThan(40), "Watchdog loop should not spin when cancelled.");
            Assert.That(pingResponse.Ok, Is.True);
            Assert.That(errors, Is.Empty);
        }
    }

    [Test]
    public async Task Handler_ignoring_ct_without_watchdog_times_out_promptly_and_observes_abandoned_fault()
    {
        var abandonedTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var unobserved = new ConcurrentQueue<Exception>();

        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            using var transport = new LinkSocketTransport(
                _socketPath,
                (req, _) => req.Method switch
                {
                    "test.hang" => abandonedTcs.Task,
                    LinkMethods.Ping => Task.FromResult<object?>(new { pong = true }),
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, "Unknown"),
                },
                heartbeatProvider: null);

            transport.Start();

            using var client = await ConnectRawAsync(_socketPath);

            var response = await SendRawRequestAsync(
                client,
                new LinkRpcRequest("t2", "test.hang", TimeoutMs: 120))
                .WaitAsync(TimeSpan.FromSeconds(5));

            abandonedTcs.TrySetException(new InvalidOperationException("Abandoned fault after timeout"));

            var pingResponse = await SendRawRequestAsync(
                client,
                new LinkRpcRequest("p2", LinkMethods.Ping))
                .WaitAsync(TimeSpan.FromSeconds(5));

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(response.Id, Is.EqualTo("t2"));
                Assert.That(response.Ok, Is.False);
                Assert.That(response.Error, Is.Not.Null);
                Assert.That(response.Error!.Code, Is.EqualTo(LinkErrorCodes.Timeout));
                Assert.That(pingResponse.Ok, Is.True);
                Assert.That(unobserved, Is.Empty);
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Test]
    public async Task Transport_dispose_during_inflight_handler_shuts_down_cleanly_without_timeout_reply()
    {
        var heartbeatCalls = 0;
        var frame = 0;
        var handlerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var abandonedTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, _) =>
            {
                if (req.Method == "test.hang")
                {
                    handlerStarted.TrySetResult();
                    return abandonedTcs.Task;
                }

                return Task.FromResult<object?>(new { ok = true });
            },
            heartbeatProvider: () =>
            {
                Interlocked.Increment(ref heartbeatCalls);
                return (Interlocked.Increment(ref frame), DateTime.UtcNow.Ticks);
            },
            watchdogInterval: TimeSpan.FromMilliseconds(25));

        transport.Start();

        using var client = await ConnectRawAsync(_socketPath);
        await client.Writer.WriteAsync(LinkProtocol.SerializeLine(new LinkRpcRequest("s1", "test.hang", TimeoutMs: 30_000)));
        await client.Writer.FlushAsync();

        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        transport.Dispose();

        string? line = null;
        try
        {
            line = await client.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }

        abandonedTcs.TrySetException(new InvalidOperationException("Abandoned on shutdown"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(line, Is.Null, "Shutdown should close the connection rather than emitting a Cancelled/Timeout RPC reply.");
            Assert.That(Volatile.Read(ref heartbeatCalls), Is.LessThan(50));
        }
    }

    [Test]
    public async Task Client_closes_the_connection_when_a_request_is_only_partly_sent()
    {
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        listener.Listen(1);

        // Answers the handshake and then stops reading, like a frozen game.
        var acceptTask = Task.Run(async () =>
        {
            var server = await listener.AcceptAsync();
            var stream = new NetworkStream(server, ownsSocket: true);
            var reader = new StreamReader(stream);
            var request = JsonDocument.Parse((await reader.ReadLineAsync())!).RootElement;
            var reply = $$"""{"id":"{{request.GetProperty("id").GetString()}}","ok":true,"result":{"protocol_version":1} }""" + "\n";
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(reply));
            return stream;
        });

        await using var client = await LinkClient.ConnectAsync(_socketPath);
        await using var serverStream = await acceptTask.WaitAsync(TimeSpan.FromSeconds(5));

        var tooLargeForTheSocketBuffer = new { text = new string('x', 32 * 1024 * 1024) };
        Assert.That(
            async () => await client.CallAsync("test.large", tooLargeForTheSocketBuffer, TimeSpan.FromMilliseconds(300)),
            Throws.InstanceOf<OperationCanceledException>());

        var next = Assert.ThrowsAsync<SubcoreException>(
            async () => await client.CallAsync("test.next", timeout: TimeSpan.FromSeconds(5)));
        Assert.That(next!.Message, Does.Contain("connection closed"));
    }

    [Test]
    public async Task BroadcastEvent_preserves_per_client_order_across_concurrent_rpcs()
    {
        using var transport = CreateHandshakeTransport(_socketPath);
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(_socketPath);

        const int eventCount = 150;
        var received = new List<int>(eventCount);
        var allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        client.EventReceived += evt =>
        {
            if (evt.Event != "test.seq")
                return;

            var seq = evt.Data!.Value.GetProperty("seq").GetInt32();
            lock (received)
            {
                received.Add(seq);
                if (received.Count == eventCount)
                    allReceived.TrySetResult();
            }
        };

        var rpcTasks = new List<Task<JsonElement>>();
        for (var i = 0; i < eventCount; i++)
        {
            transport.BroadcastEvent("test.seq", new { seq = i });
            if (i % 15 == 0)
                rpcTasks.Add(client.CallAsync("test.echo", new { idx = i }));
        }

        await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var rpcResults = await Task.WhenAll(rpcTasks).WaitAsync(TimeSpan.FromSeconds(10));

        List<int> snapshot;
        lock (received)
            snapshot = [.. received];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshot, Is.EqualTo(Enumerable.Range(0, eventCount).ToList()));
            Assert.That(rpcResults.Length, Is.EqualTo(10));
        }
    }

    [Test]
    public async Task BroadcastEvent_never_blocks_on_stalled_client_and_bounds_queued_events()
    {
        const int maxQueued = 16;
        using var transport = new LinkSocketTransport(
            _socketPath,
            (req, _) => Task.FromResult<object?>(req.Method switch
            {
                LinkMethods.Handshake => CreateHandshakeResult(),
                LinkMethods.Ping => CreatePingResult(),
                _ => new { ok = true },
            }),
            maxQueuedEventsPerClient: maxQueued);

        transport.Start();

        // Connect a stalled client that never reads from its socket, and a healthy client.
        using var stalledClient = await ConnectRawAsync(_socketPath);
        await using var healthyClient = await LinkClient.ConnectAsync(_socketPath);

        var healthyReceived = new List<int>();
        var finalMarkerSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        healthyClient.EventReceived += evt =>
        {
            if (evt.Event == "test.bulk")
            {
                lock (healthyReceived)
                    healthyReceived.Add(evt.Data!.Value.GetProperty("seq").GetInt32());
            }
            else if (evt.Event == "test.done")
            {
                finalMarkerSeen.TrySetResult();
            }
        };

        // Ensure stalledClient is registered in _clients before broadcasting.
        var warmup = await SendRawRequestAsync(stalledClient, new LinkRpcRequest("w", LinkMethods.Ping))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(warmup.Ok, Is.True);

        // Broadcast enough large events (~8 MB) to overflow OS Unix socket buffers many times over.
        const int totalEvents = 2000;
        var padding = new string('x', 4096);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < totalEvents; i++)
            transport.BroadcastEvent("test.bulk", new { seq = i, pad = padding });
        transport.BroadcastEvent("test.done", new { ok = true });
        sw.Stop();

        await finalMarkerSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var healthyPing = await healthyClient.PingAsync(TimeSpan.FromSeconds(5));

        // Now drain whatever reached stalledClient and close the transport so reading terminates.
        transport.Dispose();

        var stalledSeqs = new List<int>();
        while (true)
        {
            string? line;
            try
            {
                line = await stalledClient.Reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (IOException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            if (line is null)
                break;

            if (LinkProtocol.TryParseIncomingMessage(line, out _, out var evt, out _)
                && evt is { Event: "test.bulk" })
            {
                stalledSeqs.Add(evt.Data!.Value.GetProperty("seq").GetInt32());
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "BroadcastEvent must never block on a stalled client.");
            Assert.That(healthyPing.Pong, Is.True);
            Assert.That(stalledSeqs.Count, Is.LessThan(totalEvents), "Stalled client queue must drop excess events instead of growing unboundedly.");
            for (var i = 1; i < stalledSeqs.Count; i++)
            {
                Assert.That(stalledSeqs[i], Is.GreaterThan(stalledSeqs[i - 1]), "Delivered events must stay strictly ordered.");
            }
        }
    }

    [Test]
    public async Task BroadcastEvent_with_disconnecting_clients_has_no_unhandled_write_lock_errors()
    {
        var errors = new ConcurrentQueue<string>();
        using var transport = new LinkSocketTransport(
            _socketPath,
            async (req, ct) =>
            {
                await Task.Delay(5, ct).ConfigureAwait(false);
                return req.Method switch
                {
                    LinkMethods.Handshake => CreateHandshakeResult(),
                    LinkMethods.Ping => CreatePingResult(),
                    _ => req.Params,
                };
            },
            logError: msg => errors.Enqueue(msg));

        transport.Start();

        await using var steadyClient = await LinkClient.ConnectAsync(_socketPath);

        var churnTasks = Enumerable.Range(0, 12).Select(async i =>
        {
            using var raw = await ConnectRawAsync(_socketPath);
            _ = raw.Writer.WriteAsync(LinkProtocol.SerializeLine(new LinkRpcRequest($"c-{i}", LinkMethods.Ping)));
            await raw.Writer.FlushAsync();
            await Task.Delay(i % 4);
            raw.Dispose();
        }).ToArray();

        for (var i = 0; i < 60; i++)
        {
            transport.BroadcastEvent("test.churn", new { seq = i });
            if (i % 10 == 0)
                await Task.Yield();
        }

        await Task.WhenAll(churnTasks).WaitAsync(TimeSpan.FromSeconds(10));

        var ping = await steadyClient.PingAsync(TimeSpan.FromSeconds(5));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ping.Pong, Is.True);
            Assert.That(errors, Is.Empty);
        }
    }

    [Test]
    public async Task LinkClient_concurrent_send_vs_dispose_stress_yields_only_LinkClient_ObjectDisposedException()
    {
        using var transport = CreateHandshakeTransport(_socketPath, delayMs: 2);
        transport.Start();

        var unexpectedExceptions = new ConcurrentQueue<Exception>();

        for (var round = 0; round < 24; round++)
        {
            var client = await LinkClient.ConnectAsync(_socketPath);
            var useAsyncDispose = round % 2 == 0;
            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var senders = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
            {
                await startGate.Task.ConfigureAwait(false);
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        var result = await client.CallAsync<JsonElement>(
                            "test.echo",
                            new { round, i, attempt },
                            timeout: TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        if (result.GetProperty("i").GetInt32() != i)
                            unexpectedExceptions.Enqueue(new AssertionException("Mismatched RPC echo payload."));
                    }
                    catch (ObjectDisposedException ex) when (ex.ObjectName == nameof(LinkClient))
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        unexpectedExceptions.Enqueue(ex);
                        break;
                    }
                }
            })).ToArray();

            var disposers = Enumerable.Range(0, 3).Select(idx => Task.Run(async () =>
            {
                await startGate.Task.ConfigureAwait(false);
                if (idx == 0)
                    await Task.Delay(round % 5).ConfigureAwait(false);

                if (useAsyncDispose)
                    await client.DisposeAsync().ConfigureAwait(false);
                else
                    client.Dispose();
            })).ToArray();

            startGate.SetResult();

            await Task.WhenAll(senders.Concat(disposers)).WaitAsync(TimeSpan.FromSeconds(15));

            var postDispose = Assert.ThrowsAsync<ObjectDisposedException>(() => client.CallAsync("test.echo"))!;
            Assert.That(postDispose.ObjectName, Is.EqualTo(nameof(LinkClient)));
        }

        Assert.That(unexpectedExceptions, Is.Empty, () =>
            "Unexpected exceptions during concurrent send vs dispose:\n" +
            string.Join("\n", unexpectedExceptions.Select(e => $"{e.GetType().FullName} ({(e is ObjectDisposedException ode ? ode.ObjectName : "")}): {e.Message}")));
    }

    [Test]
    public async Task LinkClient_DisposeAsync_is_genuinely_async_and_both_dispose_methods_are_idempotent()
    {
        using var transport = CreateHandshakeTransport(_socketPath);
        transport.Start();

        var client = await LinkClient.ConnectAsync(_socketPath);
        var enteredEvent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEvent = new ManualResetEventSlim(false);

        client.EventReceived += evt =>
        {
            if (evt.Event != "test.hold")
                return;

            enteredEvent.TrySetResult();
            releaseEvent.Wait(TimeSpan.FromSeconds(5));
        };

        try
        {
            transport.BroadcastEvent("test.hold");
            await enteredEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // ReadLoopAsync is currently blocked inside EventReceived.
            // A genuinely async DisposeAsync() must return an incomplete ValueTask without blocking the caller.
            var disposeValueTask = client.DisposeAsync();
            Assert.That(disposeValueTask.IsCompleted, Is.False, "DisposeAsync() must not block synchronously waiting on the read loop.");

            // Second concurrent DisposeAsync() shares the same async disposal cleanly.
            var secondDisposeValueTask = client.DisposeAsync();
            Assert.That(secondDisposeValueTask.IsCompleted, Is.False);

            releaseEvent.Set();

            await disposeValueTask.AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            await secondDisposeValueTask.AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            // Subsequent sync and async disposes are idempotent no-ops.
            client.Dispose();
            client.Dispose();
            await client.DisposeAsync();

            var ex = Assert.ThrowsAsync<ObjectDisposedException>(() => client.PingAsync())!;
            Assert.That(ex.ObjectName, Is.EqualTo(nameof(LinkClient)));
        }
        finally
        {
            releaseEvent.Set();
            releaseEvent.Dispose();
            await client.DisposeAsync();
        }
    }

    [Test]
    public async Task LinkClient_Dispose_called_from_EventReceived_does_not_deadlock()
    {
        using var transport = CreateHandshakeTransport(_socketPath);
        transport.Start();

        var client = await LinkClient.ConnectAsync(_socketPath);
        var disposedInHandler = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        client.EventReceived += evt =>
        {
            if (evt.Event != "test.close")
                return;

            client.Dispose();
            disposedInHandler.TrySetResult();
        };

        transport.BroadcastEvent("test.close");
        await disposedInHandler.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        var ex = Assert.ThrowsAsync<ObjectDisposedException>(() => client.PingAsync())!;
        Assert.That(ex.ObjectName, Is.EqualTo(nameof(LinkClient)));
    }

    private static LinkSocketTransport CreateHandshakeTransport(string socketPath, int delayMs = 0) =>
        new(
            socketPath,
            async (req, ct) =>
            {
                if (delayMs > 0 && req.Method != LinkMethods.Handshake)
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);

                return req.Method switch
                {
                    LinkMethods.Handshake => CreateHandshakeResult(),
                    LinkMethods.Ping => CreatePingResult(),
                    "test.echo" => req.Params,
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };
            });

    private static LinkHandshakeResult CreateHandshakeResult() =>
        new(
            LinkMarkers.ProtocolVersion,
            LinkMarkers.LinkVersion,
            "1.7.5028",
            Environment.ProcessId,
            "Playing",
            true,
            ["ludeon.rimworld", LinkMarkers.PackageId],
            [LinkMethods.Handshake, LinkMethods.Ping]);

    private static LinkPingResult CreatePingResult() =>
        new(
            true,
            Environment.CurrentManagedThreadId,
            true,
            120,
            "Playing",
            500,
            3.5);

    private sealed class ConnectedRawClient(Socket socket, NetworkStream stream, StreamReader reader, StreamWriter writer) : IDisposable
    {
        public StreamReader Reader { get; } = reader;
        public StreamWriter Writer { get; } = writer;

        public void Dispose()
        {
            try { Writer.Dispose(); } catch { }
            try { Reader.Dispose(); } catch { }
            try { stream.Dispose(); } catch { }
            try { socket.Dispose(); } catch { }
        }
    }

    private static async Task<ConnectedRawClient> ConnectRawAsync(string socketPath)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath));
        var stream = new NetworkStream(socket, ownsSocket: false);
        var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        return new ConnectedRawClient(socket, stream, reader, writer);
    }

    private static async Task<LinkRpcResponse> SendRawRequestAsync(ConnectedRawClient client, LinkRpcRequest request)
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
