using System.Reflection;

namespace Subcore.Link;

public sealed record InspectOptions(
    int MaxDepth = LiveObjectInspector.DefaultMaxDepth,
    int MaxItems = LiveObjectInspector.DefaultMaxItems,
    int MaxBytes = LiveObjectInspector.DefaultMaxBytes)
{
    public InspectOptions Normalize() => new(
        MaxDepth: MaxDepth < 0
            ? LiveObjectInspector.DefaultMaxDepth
            : Math.Clamp(MaxDepth, 0, LiveObjectInspector.HardMaxDepth),
        MaxItems: MaxItems <= 0
            ? LiveObjectInspector.DefaultMaxItems
            : Math.Clamp(MaxItems, 1, LiveObjectInspector.HardMaxItems),
        MaxBytes: MaxBytes <= 0
            ? LiveObjectInspector.DefaultMaxBytes
            : Math.Clamp(MaxBytes, LiveObjectInspector.MinMaxBytes, LiveObjectInspector.HardMaxBytes));
}

public sealed record EvalOptions(
    int MaxDepth = LiveObjectInspector.DefaultMaxDepth,
    int MaxItems = LiveObjectInspector.DefaultMaxItems,
    int MaxBytes = LiveObjectInspector.DefaultMaxBytes,
    int TimeoutMs = LiveExpressionEvaluator.DefaultTimeoutMs)
{
    public EvalOptions Normalize() => new(
        MaxDepth: MaxDepth < 0
            ? LiveObjectInspector.DefaultMaxDepth
            : Math.Clamp(MaxDepth, 0, LiveObjectInspector.HardMaxDepth),
        MaxItems: MaxItems <= 0
            ? LiveObjectInspector.DefaultMaxItems
            : Math.Clamp(MaxItems, 1, LiveObjectInspector.HardMaxItems),
        MaxBytes: MaxBytes <= 0
            ? LiveObjectInspector.DefaultMaxBytes
            : Math.Clamp(MaxBytes, LiveObjectInspector.MinMaxBytes, LiveObjectInspector.HardMaxBytes),
        TimeoutMs: TimeoutMs <= 0
            ? LiveExpressionEvaluator.DefaultTimeoutMs
            : Math.Clamp(TimeoutMs, LiveExpressionEvaluator.MinTimeoutMs, LiveExpressionEvaluator.HardMaxTimeoutMs));
}

public sealed class LiveInspectRootResolver
{
    public Func<object?>? ResolveGame { get; init; }
    public Func<object?>? ResolveMap { get; init; }
    public Func<object?>? ResolveWorld { get; init; }
    public Func<string, object?>? ResolvePawn { get; init; }
    public Func<int, object?>? ResolveThing { get; init; }
    public Func<string, string?, object?>? ResolveDef { get; init; }
    public Func<string, Type?>? ResolveType { get; init; }
    public Func<object, string, object?>? ResolveComponent { get; init; }
    public Func<object, string, (bool Found, object? Value)>? ResolveNamedIndex { get; init; }
}

/// <summary>Internal marker distinguishing static type inspection from a <see cref="Type"/> instance value.</summary>
internal sealed class StaticTypeTarget(Type type)
{
    public Type Type { get; } = type;
}

public static class LiveTypeResolver
{
    private static readonly Dictionary<string, Type> TypeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bool"] = typeof(bool),
        ["byte"] = typeof(byte),
        ["sbyte"] = typeof(sbyte),
        ["short"] = typeof(short),
        ["ushort"] = typeof(ushort),
        ["int"] = typeof(int),
        ["uint"] = typeof(uint),
        ["long"] = typeof(long),
        ["ulong"] = typeof(ulong),
        ["float"] = typeof(float),
        ["double"] = typeof(double),
        ["decimal"] = typeof(decimal),
        ["char"] = typeof(char),
        ["string"] = typeof(string),
        ["object"] = typeof(object),
    };

    public static Type? ResolveType(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return null;

        var trimmed = typeName.Trim();
        if (TypeAliases.TryGetValue(trimmed, out var alias))
            return alias;

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();

        foreach (var asm in assemblies)
        {
            var t = asm.GetType(trimmed, throwOnError: false, ignoreCase: false);
            if (t is not null)
                return t;
        }

        if (trimmed.Contains('.'))
        {
            var candidate = trimmed;
            while (candidate.LastIndexOf('.') is int dot and > 0)
            {
                candidate = string.Concat(candidate.AsSpan(0, dot), "+", candidate.AsSpan(dot + 1));
                foreach (var asm in assemblies)
                {
                    var t = asm.GetType(candidate, throwOnError: false, ignoreCase: false);
                    if (t is not null)
                        return t;
                }
            }
        }

        Type? uniqueSimpleMatch = null;
        var multipleSimpleMatches = false;

        foreach (var asm in assemblies)
        {
            var t = asm.GetType(trimmed, throwOnError: false, ignoreCase: true);
            if (t is not null)
                return t;

            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(x => x is not null).ToArray()!;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                if (string.Equals(type.FullName, trimmed, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(type.FullName?.Replace('+', '.'), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }

                if (!trimmed.Contains('.') && !trimmed.Contains('+')
                    && string.Equals(type.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    if (uniqueSimpleMatch is null)
                        uniqueSimpleMatch = type;
                    else
                        multipleSimpleMatches = true;
                }
            }
        }

        return multipleSimpleMatches ? null : uniqueSimpleMatch;
    }

    public static string FormatTypeName(Type? type)
    {
        if (type is null)
            return "null";

        if (!type.IsGenericType)
            return (type.FullName ?? type.Name).Replace('+', '.');

        var genericName = type.Name;
        var tickIndex = genericName.IndexOf('`');
        if (tickIndex >= 0)
            genericName = genericName[..tickIndex];

        var prefix = string.IsNullOrEmpty(type.Namespace) ? string.Empty : type.Namespace + ".";
        var args = string.Join(", ", type.GetGenericArguments().Select(a => a.Name));
        return $"{prefix}{genericName}<{args}>";
    }
}
