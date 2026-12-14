using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Verse;

namespace Subcore.Link;

/// <summary>Execution context passed to Subcore Link command handlers.</summary>
public sealed class LinkCommandContext(
    JsonElement? parameters,
    CancellationToken cancellationToken,
    Action<string, object?> broadcastEvent,
    LinkCommandRegistry registry,
    bool isMultiTick)
{
    public JsonElement? Params { get; } = parameters;
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public Action<string, object?> BroadcastEvent { get; } = broadcastEvent;
    public LinkCommandRegistry Registry { get; } = registry;
    public bool IsMultiTick { get; } = isMultiTick;

    public string? GetString(string name)
    {
        if (Params is not { ValueKind: JsonValueKind.Object } obj)
            return null;

        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    public int GetInt(string name, int defaultValue = 0)
    {
        if (Params is not { ValueKind: JsonValueKind.Object } obj)
            return defaultValue;

        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out var value)
            ? value
            : defaultValue;
    }

    public bool GetBool(string name, bool defaultValue = false)
    {
        if (Params is not { ValueKind: JsonValueKind.Object } obj)
            return defaultValue;

        if (!obj.TryGetProperty(name, out var prop))
            return defaultValue;

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => defaultValue,
        };
    }

    public double GetDouble(string name, double defaultValue = 0)
    {
        if (Params is not { ValueKind: JsonValueKind.Object } obj)
            return defaultValue;

        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDouble(out var value)
            ? value
            : defaultValue;
    }
}

/// <summary>Error thrown by command handlers to emit a structured JSON-RPC error response.</summary>
public sealed class LinkCommandException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Cooperative multi-tick command that steps once per <c>Update()</c> until complete.</summary>
public interface ILinkMultiTickOperation
{
    bool Step(Stopwatch frameBudget, out object? result);
}

/// <summary>Auto-discovered module that registers Link RPC handlers into <see cref="LinkCommandRegistry"/>.</summary>
public interface ILinkCommandModule
{
    void Register(LinkCommandRegistry registry);
}

public sealed class LinkCommandRegistration
{
    public string Method { get; }
    public bool RequiresPlaying { get; }
    public bool IsMultiTick => MultiTickFactory is not null;
    public Func<LinkCommandContext, object?>? Handler { get; }
    public Func<LinkCommandContext, ILinkMultiTickOperation>? MultiTickFactory { get; }

    internal LinkCommandRegistration(
        string method,
        Func<LinkCommandContext, object?> handler,
        bool requiresPlaying)
    {
        Method = method;
        Handler = handler;
        RequiresPlaying = requiresPlaying;
    }

    internal LinkCommandRegistration(
        string method,
        Func<LinkCommandContext, ILinkMultiTickOperation> multiTickFactory,
        bool requiresPlaying)
    {
        Method = method;
        MultiTickFactory = multiTickFactory;
        RequiresPlaying = requiresPlaying;
    }
}

/// <summary>Registry of JSON-RPC command handlers with assembly auto-discovery.</summary>
public sealed class LinkCommandRegistry
{
    private readonly Dictionary<string, LinkCommandRegistration> _commands = new(StringComparer.Ordinal);

    public IReadOnlyList<string> RegisteredMethods
    {
        get
        {
            var keys = _commands.Keys.ToList();
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }
    }

    public void Register(string method, Func<LinkCommandContext, object?> handler, bool requiresPlaying = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(handler);
        _commands[method] = new LinkCommandRegistration(method, handler, requiresPlaying);
    }

    public void RegisterMultiTick(
        string method,
        Func<LinkCommandContext, ILinkMultiTickOperation> factory,
        bool requiresPlaying = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(factory);
        _commands[method] = new LinkCommandRegistration(method, factory, requiresPlaying);
    }

    public bool TryGet(string method, out LinkCommandRegistration? registration) =>
        _commands.TryGetValue(method, out registration);

    public void RegisterModulesFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).ToArray()!;
        }

        foreach (var type in types)
        {
            if (type.IsAbstract || type.IsInterface || !typeof(ILinkCommandModule).IsAssignableFrom(type))
                continue;

            if (type.GetConstructor(Type.EmptyTypes) is null)
                continue;

            try
            {
                if (Activator.CreateInstance(type) is ILinkCommandModule module)
                    module.Register(this);
            }
            catch (Exception ex)
            {
                Log.Error($"[Subcore Link] Failed to register command module '{type.FullName}': {ex}");
            }
        }
    }
}
