using System.Diagnostics;
using RimWorld;
using UnityEngine;
using Verse;

namespace Subcore.Link;

/// <summary>Hosts the active <see cref="LinkSocketTransport"/> and built-in RPC handlers inside RimWorld.</summary>
internal static class LinkSocketServer
{
    private static readonly object Gate = new();

    private static LinkSocketTransport? _transport;
    private static LinkCommandRegistry? _registry;
    private static Stopwatch? _uptime;

    public static bool IsActive
    {
        get
        {
            lock (Gate)
                return _transport is not null;
        }
    }

    public static void Start(string socketPath, LinkBehaviour behaviour)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        ArgumentNullException.ThrowIfNull(behaviour);

        lock (Gate)
        {
            if (_transport is not null)
                return;

            _uptime = Stopwatch.StartNew();
            var registry = new LinkCommandRegistry();
            RegisterBuiltIns(registry);
            registry.RegisterModulesFromAssembly(typeof(LinkModEntry).Assembly);
            _registry = registry;

            var transport = new LinkSocketTransport(
                socketPath,
                (request, ct) => DispatchAsync(request, ct, behaviour, registry),
                heartbeatProvider: behaviour.GetHeartbeat,
                logError: msg => Log.Error($"[Subcore Link] {msg}"));

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            Application.quitting += OnApplicationQuitting;

            transport.Start();
            _transport = transport;
        }
    }

    public static void MarkStartupComplete()
    {
        lock (Gate)
        {
            if (_transport is not null)
                _transport.HasCompletedStartup = true;
        }
    }

    public static void TryBroadcastEvent(string eventName, object? data = null)
    {
        LinkSocketTransport? transport;
        lock (Gate)
            transport = _transport;

        transport?.BroadcastEvent(eventName, data);
    }

    public static void Stop()
    {
        LinkSocketTransport? transport;
        lock (Gate)
        {
            transport = _transport;
            _transport = null;
            _registry = null;
        }

        if (transport is null)
            return;

        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Application.quitting -= OnApplicationQuitting;
        transport.Dispose();
    }

    private static Task<object?> DispatchAsync(
        LinkRpcRequest request,
        CancellationToken ct,
        LinkBehaviour behaviour,
        LinkCommandRegistry registry)
    {
        if (!registry.TryGet(request.Method, out var registration) || registration is null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.MethodNotFound,
                $"Unknown method '{request.Method}'.");
        }

        var context = new LinkCommandContext(
            request.Params,
            ct,
            TryBroadcastEvent,
            registry,
            registration.IsMultiTick);

        return behaviour.EnqueueCommand(registration, context);
    }

    private static void RegisterBuiltIns(LinkCommandRegistry registry)
    {
        registry.Register(LinkMethods.Handshake, ctx =>
        {
            var activeMods = ModsConfig.ActiveModsInLoadOrder
                .Select(mod => mod.PackageId.ToLowerInvariant())
                .ToArray();

            return new LinkHandshakeResult(
                LinkMarkers.ProtocolVersion,
                LinkMarkers.LinkVersion,
                VersionControl.CurrentVersionStringWithRev,
                Environment.ProcessId,
                Current.ProgramState.ToString(),
                IsHarmonyLoaded(),
                activeMods,
                ctx.Registry.RegisteredMethods);
        });

        registry.Register(LinkMethods.Ping, _ => new LinkPingResult(
            Pong: true,
            MainThreadId: Environment.CurrentManagedThreadId,
            IsMainThread: UnityData.IsInMainThread,
            FrameCount: Time.frameCount,
            ProgramState: Current.ProgramState.ToString(),
            TicksGame: Find.TickManager?.TicksGame,
            UptimeSeconds: _uptime?.Elapsed.TotalSeconds ?? 0));

        registry.Register(LinkMethods.Status, ctx => new
        {
            ProgramState = Current.ProgramState.ToString(),
            TicksGame = Find.TickManager?.TicksGame,
            HasMap = Find.CurrentMap is not null,
            ActiveModCount = ModsConfig.ActiveModsInLoadOrder.Count(),
            FrameCount = Time.frameCount,
            RegisteredMethodCount = ctx.Registry.RegisteredMethods.Count,
            UptimeSeconds = _uptime?.Elapsed.TotalSeconds ?? 0,
        });
    }

    private static bool IsHarmonyLoaded()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(assembly.GetName().Name, "0Harmony", StringComparison.OrdinalIgnoreCase))
                return true;

            if (assembly.GetType("HarmonyLib.Harmony", throwOnError: false) is not null)
                return true;
        }

        return false;
    }

    private static void OnProcessExit(object? sender, EventArgs e) => Stop();

    private static void OnApplicationQuitting() => Stop();
}
