using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Link;

/// <summary>Hard-capped bounds for live C# object graph inspection.</summary>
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

/// <summary>Hard-capped bounds for read-only live C# expression evaluation.</summary>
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

/// <summary>Root and selector hooks supplied by RimWorld handlers or unit-test harnesses.</summary>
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

/// <summary>Reflection helpers for resolving runtime types across loaded assemblies.</summary>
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

        // 1. Exact FullName match (including nested '+' syntax).
        foreach (var asm in assemblies)
        {
            var t = asm.GetType(trimmed, throwOnError: false, ignoreCase: false);
            if (t is not null)
                return t;
        }

        // 2. Try nested-type '+' replacements from right to left (e.g. Ns.Outer.Inner -> Ns.Outer+Inner).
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

        // 3. Case-insensitive FullName or unique simple Name match.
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

/// <summary>
/// Bounded, cycle-safe live C# object graph inspector and path resolver.
/// Pure BCL so unit tests can exercise all caps and traversal rules without launching RimWorld.
/// </summary>
public static class LiveObjectInspector
{
    public const int DefaultMaxDepth = 2;
    public const int HardMaxDepth = 5;
    public const int DefaultMaxItems = 20;
    public const int HardMaxItems = 50;
    public const int DefaultMaxBytes = 4096;
    public const int HardMaxBytes = 4096;
    public const int MinMaxBytes = 256;

    private const int MaxStringChars = 256;
    private const int MaxCountScan = 1000;

    private sealed class TraversalState(InspectOptions options)
    {
        public InspectOptions Options { get; } = options;
        public HashSet<object> Ancestors { get; } = new(ReferenceEqualityComparer.Instance);
        public int CyclesDetected { get; set; }
        public int LeftOut { get; set; }
        public bool Truncated { get; set; }
        public int SoftByteBudget { get; } = options.MaxBytes * 4;
        public int EstimatedBytes { get; set; }
    }

    /// <summary>Resolves a reflection path and returns a strictly bounded JSON inspection payload.</summary>
    public static JsonElement Inspect(
        string path,
        LiveInspectRootResolver roots,
        InspectOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (string.IsNullOrWhiteSpace(path))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'path' is required.");

        var normalized = (options ?? new InspectOptions()).Normalize();
        var resolved = ResolvePath(path.Trim(), roots);

        var state = new TraversalState(normalized);
        var valueNode = SerializeValue(resolved, depth: 0, state);

        var typeName = resolved switch
        {
            null => "null",
            StaticTypeTarget st => LiveTypeResolver.FormatTypeName(st.Type),
            _ => LiveTypeResolver.FormatTypeName(resolved.GetType()),
        };

        var envelope = new JsonObject
        {
            ["path"] = path.Trim(),
            ["type"] = typeName,
            ["value"] = valueNode,
            ["truncated"] = state.Truncated,
            ["left_out"] = state.LeftOut,
            ["cycles_detected"] = state.CyclesDetected,
            ["max_depth"] = normalized.MaxDepth,
            ["max_items"] = normalized.MaxItems,
        };

        return EnforceMaxBytes(envelope, "value", normalized.MaxBytes);
    }

    /// <summary>Serializes an already-resolved value into a strictly bounded JSON envelope.</summary>
    public static JsonElement BuildBoundedResult(
        JsonObject envelope,
        string valuePropertyName,
        object? value,
        InspectOptions? options = null)
    {
        var normalized = (options ?? new InspectOptions()).Normalize();
        var state = new TraversalState(normalized);
        var valueNode = SerializeValue(value, depth: 0, state);

        envelope[valuePropertyName] = valueNode;
        envelope["truncated"] = state.Truncated;
        envelope["left_out"] = state.LeftOut;
        if (state.CyclesDetected > 0)
            envelope["cycles_detected"] = state.CyclesDetected;

        return EnforceMaxBytes(envelope, valuePropertyName, normalized.MaxBytes);
    }

    /// <summary>Resolves a root + member/comp/indexer path into a live object or static type target.</summary>
    public static object? ResolvePath(string path, LiveInspectRootResolver roots)
    {
        var segments = SplitPathSegments(path);
        if (segments.Count == 0)
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Path cannot be empty.");

        var (current, nextIndex) = ResolveRoot(segments, roots);

        for (var i = nextIndex; i < segments.Count; i++)
        {
            var seg = segments[i];
            if (current is null)
                return null;

            current = ApplySegment(current, seg, roots, path);
        }

        return current;
    }

    /// <summary>Resolves a single component selector (<c>comp:&lt;TypeName&gt;</c>) on a target object.</summary>
    public static object ResolveComponent(object target, string typeName, LiveInspectRootResolver roots)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(typeName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Component type name cannot be empty.");

        var trimmed = typeName.Trim();
        if (roots.ResolveComponent is not null)
        {
            var custom = roots.ResolveComponent(target, trimmed);
            if (custom is not null)
                return custom;
        }

        var targetType = target.GetType();
        IEnumerable? compCollection = null;

        string[] candidateMembers = ["AllComps", "components", "Components", "comps", "Comps"];
        foreach (var memberName in candidateMembers)
        {
            if (TryReadInstanceMember(target, targetType, memberName, out var candidate)
                && candidate is IEnumerable enumerable
                && candidate is not string)
            {
                compCollection = enumerable;
                break;
            }
        }

        if (compCollection is not null)
        {
            foreach (var item in compCollection)
            {
                if (item is not null && TypeMatchesName(item.GetType(), trimmed))
                    return item;
            }
        }

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Component '{trimmed}' not found on object of type '{LiveTypeResolver.FormatTypeName(targetType)}'.");
    }

    /// <summary>Trims a JSON response envelope in-place so its UTF-8 byte size is strictly within <paramref name="maxBytes"/>.</summary>
    public static JsonElement EnforceMaxBytes(JsonObject envelope, string payloadKey, int maxBytes)
    {
        var clampedMax = Math.Clamp(maxBytes, MinMaxBytes, HardMaxBytes);

        if (MeasureUtf8Bytes(envelope) <= clampedMax)
            return ParseElement(envelope);

        envelope["truncated"] = true;
        var extraLeftOut = 0;

        // Pass 1: iteratively trim largest array or object entries inside the payload.
        for (var attempt = 0; attempt < 256 && MeasureUtf8Bytes(envelope) > clampedMax; attempt++)
        {
            var payload = envelope[payloadKey];
            if (payload is null)
                break;

            var trimmed = TryTrimOneItem(payload, ref extraLeftOut);
            if (!trimmed)
                break;

            AddLeftOut(envelope, extraLeftOut);
            extraLeftOut = 0;
        }

        if (extraLeftOut > 0)
            AddLeftOut(envelope, extraLeftOut);

        if (MeasureUtf8Bytes(envelope) <= clampedMax)
            return ParseElement(envelope);

        // Pass 2: keep empty array for array payloads (e.g. trace "calls") or replace with compact truncated preview.
        var existingPayload = envelope[payloadKey];
        var isArrayPayload = existingPayload is JsonArray;
        var removedCount = CountPayloadItems(existingPayload);
        if (removedCount > 0)
            AddLeftOut(envelope, removedCount);

        if (isArrayPayload)
        {
            envelope[payloadKey] = new JsonArray();
        }
        else
        {
            var previewRaw = existingPayload?.ToJsonString() ?? string.Empty;
            envelope[payloadKey] = string.Empty;
            var overhead = MeasureUtf8Bytes(envelope);
            var available = clampedMax - overhead - 24;

            if (available > 16)
            {
                var preview = TruncateUtf8(previewRaw, available) + "...(truncated)";
                envelope[payloadKey] = preview;
                while (MeasureUtf8Bytes(envelope) > clampedMax && preview.Length > 16)
                {
                    preview = preview[..(preview.Length / 2)] + "...";
                    envelope[payloadKey] = preview;
                }
            }
            else
            {
                envelope[payloadKey] = "<truncated>";
            }
        }

        if (MeasureUtf8Bytes(envelope) <= clampedMax)
            return ParseElement(envelope);

        // Pass 3: absolute minimal valid JSON guarantee.
        var minimal = new JsonObject
        {
            ["truncated"] = true,
            ["left_out"] = GetIntNode(envelope, "left_out") + (isArrayPayload ? 0 : 1),
        };
        if (isArrayPayload)
            minimal[payloadKey] = new JsonArray();

        return ParseElement(minimal);
    }

    internal static (object? Root, int NextIndex) ResolveRoot(
        IReadOnlyList<PathSegment> segments,
        LiveInspectRootResolver roots)
    {
        var first = segments[0];
        if (first.Kind != PathSegmentKind.Member)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Path must start with a root selector (game, map, pawn:<idOrName>, thing:<id>, def:<defName>, static:<TypeName>).");
        }

        var text = first.Text;
        var colon = text.IndexOf(':');
        var rootKind = (colon >= 0 ? text[..colon] : text).Trim().ToLowerInvariant();
        var rootArg = colon >= 0 ? Unquote(text[(colon + 1)..].Trim()) : string.Empty;

        switch (rootKind)
        {
            case "game":
                return (RequirePlayingRoot(roots.ResolveGame?.Invoke(), "game"), 1);

            case "map":
                return (RequirePlayingRoot(roots.ResolveMap?.Invoke(), "map"), 1);

            case "world":
                return (RequirePlayingRoot(roots.ResolveWorld?.Invoke(), "world"), 1);

            case "pawn":
                if (string.IsNullOrWhiteSpace(rootArg))
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Root 'pawn:' requires an id or name (e.g. pawn:Bob).");
                if (roots.ResolvePawn is null)
                    throw new LinkTransportException(LinkErrorCodes.NotPlaying, "Pawn root resolver is unavailable.");
                var pawn = roots.ResolvePawn(rootArg)
                    ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Pawn '{rootArg}' not found.");
                return (pawn, 1);

            case "thing":
                if (string.IsNullOrWhiteSpace(rootArg)
                    || !int.TryParse(rootArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var thingId))
                {
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Root 'thing:' requires an integer thingIDNumber (e.g. thing:1234).");
                }
                if (roots.ResolveThing is null)
                    throw new LinkTransportException(LinkErrorCodes.NotPlaying, "Thing root resolver is unavailable.");
                var thing = roots.ResolveThing(thingId)
                    ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Thing '{thingId}' not found.");
                return (thing, 1);

            case "def":
                if (string.IsNullOrWhiteSpace(rootArg))
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Root 'def:' requires a defName (e.g. def:Steel or def:ThingDef:Steel).");
                if (roots.ResolveDef is null)
                    throw new LinkTransportException(LinkErrorCodes.NotAvailable, "Def root resolver is unavailable.");

                string? defType = null;
                var defName = rootArg;
                var secondColon = rootArg.IndexOf(':');
                if (secondColon > 0 && secondColon < rootArg.Length - 1)
                {
                    defType = rootArg[..secondColon].Trim();
                    defName = rootArg[(secondColon + 1)..].Trim();
                }

                var def = roots.ResolveDef(defName, defType)
                    ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Def '{rootArg}' not found.");
                return (def, 1);

            case "static":
                return ResolveStaticRoot(rootArg, segments, roots);

            default:
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown root '{text}'. Expected: game, map, world, pawn:<idOrName>, thing:<id>, def:<defName>, or static:<FullTypeName>.");
        }
    }

    internal static (object? Root, int NextIndex) ResolveStaticRoot(
        string initialTypePart,
        IReadOnlyList<PathSegment> segments,
        LiveInspectRootResolver roots)
    {
        if (string.IsNullOrWhiteSpace(initialTypePart))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Root 'static:' requires a type name (e.g. static:Verse.Find).");

        var resolveType = roots.ResolveType ?? LiveTypeResolver.ResolveType;

        // Explicit :: delimiter (e.g. static:MyType::StaticField or static:MyNs.MyType::StaticField).
        var doubleColonSeg = -1;
        for (var i = 0; i < segments.Count; i++)
        {
            var segText = i == 0 ? initialTypePart : segments[i].Text;
            if (segments[i].Kind != PathSegmentKind.Member
                || (i > 0 && segText.StartsWith("comp:", StringComparison.OrdinalIgnoreCase)))
            {
                break;
            }

            if (segText.Contains("::", StringComparison.Ordinal))
            {
                doubleColonSeg = i;
                break;
            }
        }

        if (doubleColonSeg >= 0)
        {
            var segText = doubleColonSeg == 0 ? initialTypePart : segments[doubleColonSeg].Text;
            var doubleColon = segText.IndexOf("::", StringComparison.Ordinal);
            var typePrefixSb = new StringBuilder();
            for (var i = 0; i < doubleColonSeg; i++)
            {
                if (i > 0)
                    typePrefixSb.Append('.');
                typePrefixSb.Append(i == 0 ? initialTypePart : segments[i].Text);
            }
            if (doubleColonSeg > 0)
                typePrefixSb.Append('.');
            typePrefixSb.Append(segText[..doubleColon]);

            var explicitTypeName = typePrefixSb.ToString();
            var memberAfter = segText[(doubleColon + 2)..];
            var explicitType = resolveType(explicitTypeName)
                ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Type '{explicitTypeName}' not found.");

            object? target = new StaticTypeTarget(explicitType);
            if (!string.IsNullOrWhiteSpace(memberAfter))
                target = ReadMember(target, memberAfter);

            return (target, doubleColonSeg + 1);
        }

        // Collect contiguous plain member segments to find the longest valid Type name.
        var maxTypeEnd = 1;
        while (maxTypeEnd < segments.Count
            && segments[maxTypeEnd].Kind == PathSegmentKind.Member
            && !segments[maxTypeEnd].Text.StartsWith("comp:", StringComparison.OrdinalIgnoreCase))
        {
            maxTypeEnd++;
        }

        for (var end = maxTypeEnd; end >= 1; end--)
        {
            var sb = new StringBuilder(initialTypePart);
            for (var i = 1; i < end; i++)
                sb.Append('.').Append(segments[i].Text);

            var candidateName = sb.ToString();
            var resolvedType = resolveType(candidateName);
            if (resolvedType is not null)
                return (new StaticTypeTarget(resolvedType), end);
        }

        var fullAttempt = new StringBuilder(initialTypePart);
        for (var i = 1; i < maxTypeEnd; i++)
            fullAttempt.Append('.').Append(segments[i].Text);

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Static type '{fullAttempt}' not found in loaded assemblies.");
    }

    internal static object? ApplySegment(
        object current,
        PathSegment segment,
        LiveInspectRootResolver roots,
        string fullPath)
    {
        if (segment.Kind == PathSegmentKind.Index)
            return ApplyIndex(current, segment.Text, roots, fullPath);

        if (segment.Text.StartsWith("comp:", StringComparison.OrdinalIgnoreCase))
        {
            if (current is StaticTypeTarget)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Cannot apply '{segment.Text}' to a static type.");
            }

            return ResolveComponent(current, segment.Text[5..], roots);
        }

        return ReadMember(current, segment.Text, roots, fullPath);
    }

    internal static object? ReadMember(
        object current,
        string memberName,
        LiveInspectRootResolver? roots = null,
        string? fullPath = null)
    {
        if (current is StaticTypeTarget staticTarget)
        {
            if (TryReadStaticMember(staticTarget.Type, memberName, out var staticVal))
                return staticVal;

            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Static member '{memberName}' not found on type '{LiveTypeResolver.FormatTypeName(staticTarget.Type)}'.");
        }

        // Allow dot-indexed access (e.g. list.0 or statBases.MaxHitPoints).
        if (current is IList list && int.TryParse(memberName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
        {
            if (idx < 0 || idx >= list.Count)
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Index '{idx}' out of range (count: {list.Count}).");
            return list[idx];
        }

        var type = current.GetType();
        if (TryReadInstanceMember(current, type, memberName, out var val))
            return val;

        if (roots?.ResolveNamedIndex is not null)
        {
            var (found, namedVal) = roots.ResolveNamedIndex(current, memberName);
            if (found)
                return namedVal;
        }

        if (TryResolveNamedCollectionElement(current, memberName, out var namedElement))
            return namedElement;

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Member '{memberName}' not found on type '{LiveTypeResolver.FormatTypeName(type)}'"
            + (fullPath is null ? "." : $" while resolving '{fullPath}'."));
    }

    internal static object? ApplyIndex(
        object current,
        string rawIndex,
        LiveInspectRootResolver? roots = null,
        string? fullPath = null)
    {
        if (current is StaticTypeTarget)
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Cannot index a static type directly.");

        var trimmed = rawIndex.Trim();
        var keyText = Unquote(trimmed);
        var isQuoted = trimmed.Length >= 2
            && ((trimmed[0] == '"' && trimmed[^1] == '"')
                || (trimmed[0] == '\'' && trimmed[^1] == '\''));

        if (isQuoted)
            return ApplyIndex(current, (object?)keyText, roots, fullPath, rawIndex);

        if (long.TryParse(keyText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
        {
            object numKey = parsedLong is >= int.MinValue and <= int.MaxValue ? (int)parsedLong : parsedLong;
            return ApplyIndex(current, numKey, roots, fullPath, rawIndex);
        }

        return ApplyIndex(current, (object?)keyText, roots, fullPath, rawIndex);
    }

    internal static object? ApplyIndex(
        object current,
        object? indexValue,
        LiveInspectRootResolver? roots = null,
        string? fullPath = null,
        string? rawIndex = null)
    {
        if (current is StaticTypeTarget)
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Cannot index a static type directly.");

        if (indexValue is null)
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Index cannot be null.");

        var isStringKey = indexValue is string;
        var keyText = indexValue as string ?? Convert.ToString(indexValue, CultureInfo.InvariantCulture) ?? string.Empty;
        var displayIndex = rawIndex ?? keyText;

        if (current is IDictionary dict)
        {
            if (isStringKey)
            {
                if (dict.Contains(keyText))
                    return dict[keyText];

                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key is string entryKey && string.Equals(entryKey, keyText, StringComparison.OrdinalIgnoreCase))
                        return entry.Value;
                }

                foreach (DictionaryEntry entry in dict)
                {
                    if (entry.Key is not null
                        && entry.Key is not (byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
                        && string.Equals(entry.Key.ToString(), keyText, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry.Value;
                    }
                }

                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Dictionary key '{keyText}' not found.");
            }

            if (dict.Contains(indexValue))
                return dict[indexValue];

            if (TryGetIntegerIndex(indexValue, out var intKey) && dict.Contains(intKey))
                return dict[intKey];

            if (indexValue is int i32 && dict.Contains((long)i32))
                return dict[(long)i32];

            if (dict.Contains(keyText))
                return dict[keyText];

            foreach (DictionaryEntry entry in dict)
            {
                if (string.Equals(entry.Key?.ToString(), keyText, StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
            }

            throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Dictionary key '{keyText}' not found.");
        }

        if (!isStringKey && TryGetIntegerIndex(indexValue, out var index))
        {
            if (current is IList list)
            {
                if (index < 0 || index >= list.Count)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Index '{index}' out of range (count: {list.Count}).");
                return list[index];
            }

            if (current is IEnumerable enumerable && current is not string)
            {
                if (index < 0)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Index '{index}' cannot be negative.");

                var i = 0;
                foreach (var item in enumerable)
                {
                    if (i == index)
                        return item;
                    i++;
                }

                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Index '{index}' out of range (count: {i}).");
            }
        }

        if (roots?.ResolveNamedIndex is not null)
        {
            var (found, namedVal) = roots.ResolveNamedIndex(current, keyText);
            if (found)
                return namedVal;
        }

        if (TryResolveNamedCollectionElement(current, keyText, out var matched))
            return matched;

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Cannot index '{LiveTypeResolver.FormatTypeName(current.GetType())}' with '[{displayIndex}]'"
            + (fullPath is null ? "." : $" while resolving '{fullPath}'."));
    }

    private static bool TryGetIntegerIndex(object value, out int index)
    {
        switch (value)
        {
            case int i:
                index = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                index = (int)l;
                return true;
            case short s:
                index = s;
                return true;
            case byte b:
                index = b;
                return true;
            case sbyte sb:
                index = sb;
                return true;
            case ushort us:
                index = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                index = (int)ui;
                return true;
            case double d when !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d && d is >= int.MinValue and <= int.MaxValue:
                index = (int)d;
                return true;
            default:
                index = 0;
                return false;
        }
    }

    internal static bool TryReadInstanceMember(object instance, Type type, string name, out object? value)
    {
        const BindingFlags pubFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        const BindingFlags nonPubFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        // Exact match: public then non-public walking inheritance chain.
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(instance, t, name, pubFlags, out value))
                return true;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(instance, t, name, nonPubFlags, out value))
                return true;
        }

        // Case-insensitive fallback.
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(instance, t, name, pubFlags | BindingFlags.IgnoreCase, out value))
                return true;
        }

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(instance, t, name, nonPubFlags | BindingFlags.IgnoreCase, out value))
                return true;
        }

        value = null;
        return false;
    }

    internal static bool TryReadStaticMember(Type type, string name, out object? value)
    {
        const BindingFlags pubFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy;
        const BindingFlags nonPubFlags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        if (TryGetMemberOnType(null, type, name, pubFlags, out value))
            return true;

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(null, t, name, nonPubFlags, out value))
                return true;
        }

        if (TryGetMemberOnType(null, type, name, pubFlags | BindingFlags.IgnoreCase, out value))
            return true;

        for (var t = type; t is not null; t = t.BaseType)
        {
            if (TryGetMemberOnType(null, t, name, nonPubFlags | BindingFlags.IgnoreCase, out value))
                return true;
        }

        value = null;
        return false;
    }

    private static bool TryGetMemberOnType(
        object? instance,
        Type type,
        string name,
        BindingFlags flags,
        out object? value)
    {
        var prop = FindProperty(type, name, flags);
        if (prop is not null)
        {
            try
            {
                value = prop.GetValue(instance);
                return true;
            }
            catch (TargetInvocationException ex)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InternalError,
                    $"Property '{type.Name}.{prop.Name}' threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}: {ex.InnerException?.Message ?? ex.Message}");
            }
        }

        var field = FindField(type, name, flags);
        if (field is not null)
        {
            value = field.GetValue(instance);
            return true;
        }

        value = null;
        return false;
    }

    private static PropertyInfo? FindProperty(Type type, string name, BindingFlags flags)
    {
        var ignoreCase = (flags & BindingFlags.IgnoreCase) != 0;
        var searchFlags = flags & ~BindingFlags.IgnoreCase;

        PropertyInfo? bestExact = null;
        var bestExactDepth = int.MaxValue;
        PropertyInfo? bestInsensitive = null;
        var bestInsensitiveDepth = int.MaxValue;

        foreach (var prop in type.GetProperties(searchFlags))
        {
            if (prop.GetIndexParameters().Length != 0 || prop.GetMethod is null)
                continue;

            var exact = string.Equals(prop.Name, name, StringComparison.Ordinal);
            if (!exact && (!ignoreCase || !string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;

            var depth = GetInheritanceDistance(type, prop.DeclaringType);
            if (exact)
            {
                if (bestExact is null || depth < bestExactDepth)
                {
                    bestExact = prop;
                    bestExactDepth = depth;
                }
            }
            else if (bestInsensitive is null || depth < bestInsensitiveDepth)
            {
                bestInsensitive = prop;
                bestInsensitiveDepth = depth;
            }
        }

        return bestExact ?? bestInsensitive;
    }

    private static FieldInfo? FindField(Type type, string name, BindingFlags flags)
    {
        var ignoreCase = (flags & BindingFlags.IgnoreCase) != 0;
        var searchFlags = flags & ~BindingFlags.IgnoreCase;

        FieldInfo? bestExact = null;
        var bestExactDepth = int.MaxValue;
        FieldInfo? bestInsensitive = null;
        var bestInsensitiveDepth = int.MaxValue;

        foreach (var field in type.GetFields(searchFlags))
        {
            var exact = string.Equals(field.Name, name, StringComparison.Ordinal);
            if (!exact && (!ignoreCase || !string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase)))
                continue;

            var depth = GetInheritanceDistance(type, field.DeclaringType);
            if (exact)
            {
                if (bestExact is null || depth < bestExactDepth)
                {
                    bestExact = field;
                    bestExactDepth = depth;
                }
            }
            else if (bestInsensitive is null || depth < bestInsensitiveDepth)
            {
                bestInsensitive = field;
                bestInsensitiveDepth = depth;
            }
        }

        return bestExact ?? bestInsensitive;
    }

    private static int GetInheritanceDistance(Type derived, Type? declaringType)
    {
        if (declaringType is null)
            return int.MaxValue;

        var distance = 0;
        for (var t = derived; t is not null; t = t.BaseType)
        {
            if (t == declaringType)
                return distance;
            distance++;
        }

        return int.MaxValue;
    }

    private static bool TryResolveNamedCollectionElement(object current, string key, out object? value)
    {
        if (current is IEnumerable enumerable && current is not string)
        {
            foreach (var item in enumerable)
            {
                if (item is null)
                    continue;

                var itemType = item.GetType();
                if (TryReadInstanceMember(item, itemType, "defName", out var defNameObj)
                    && defNameObj is string defName
                    && string.Equals(defName, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = item;
                    return true;
                }

                // Support RimWorld StatModifier list indexing by stat.defName.
                if (TryReadInstanceMember(item, itemType, "stat", out var statObj)
                    && statObj is not null
                    && TryReadInstanceMember(statObj, statObj.GetType(), "defName", out var statDefNameObj)
                    && statDefNameObj is string statDefName
                    && string.Equals(statDefName, key, StringComparison.OrdinalIgnoreCase)
                    && TryReadInstanceMember(item, itemType, "value", out var statVal))
                {
                    value = statVal;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static JsonNode? SerializeValue(object? value, int depth, TraversalState state)
    {
        if (value is null)
            return null;

        if (state.EstimatedBytes >= state.SoftByteBudget)
        {
            state.Truncated = true;
            state.LeftOut++;
            return JsonValue.Create("<budget-truncated>");
        }

        switch (value)
        {
            case bool b:
                state.EstimatedBytes += 5;
                return JsonValue.Create(b);
            case byte v:
                state.EstimatedBytes += 4;
                return JsonValue.Create(v);
            case sbyte v:
                state.EstimatedBytes += 4;
                return JsonValue.Create(v);
            case short v:
                state.EstimatedBytes += 6;
                return JsonValue.Create(v);
            case ushort v:
                state.EstimatedBytes += 6;
                return JsonValue.Create(v);
            case int v:
                state.EstimatedBytes += 10;
                return JsonValue.Create(v);
            case uint v:
                state.EstimatedBytes += 10;
                return JsonValue.Create(v);
            case long v:
                state.EstimatedBytes += 12;
                return JsonValue.Create(v);
            case ulong v:
                state.EstimatedBytes += 12;
                return JsonValue.Create(v);
            case decimal v:
                state.EstimatedBytes += 16;
                return JsonValue.Create(v);
            case float v:
                state.EstimatedBytes += 12;
                return float.IsNaN(v) || float.IsInfinity(v)
                    ? JsonValue.Create(v.ToString(CultureInfo.InvariantCulture))
                    : JsonValue.Create(v);
            case double v:
                state.EstimatedBytes += 14;
                return double.IsNaN(v) || double.IsInfinity(v)
                    ? JsonValue.Create(v.ToString(CultureInfo.InvariantCulture))
                    : JsonValue.Create(v);
            case char c:
                state.EstimatedBytes += 4;
                return JsonValue.Create(c.ToString());
            case string s:
                return SerializeString(s, state);
            case Enum e:
                state.EstimatedBytes += 16;
                return JsonValue.Create(e.ToString());
            case Guid g:
                state.EstimatedBytes += 40;
                return JsonValue.Create(g.ToString("D"));
            case DateTime dt:
                state.EstimatedBytes += 32;
                return JsonValue.Create(dt.ToString("O", CultureInfo.InvariantCulture));
            case DateTimeOffset dto:
                state.EstimatedBytes += 36;
                return JsonValue.Create(dto.ToString("O", CultureInfo.InvariantCulture));
            case TimeSpan ts:
                state.EstimatedBytes += 20;
                return JsonValue.Create(ts.ToString());
            case Type t:
                state.EstimatedBytes += 32;
                return JsonValue.Create(LiveTypeResolver.FormatTypeName(t));
            case Delegate d:
                state.EstimatedBytes += 32;
                return JsonValue.Create($"<delegate:{LiveTypeResolver.FormatTypeName(d.GetType())}>");
            case IntPtr or UIntPtr:
                state.EstimatedBytes += 16;
                return JsonValue.Create(value.ToString());
            case MemberInfo mi:
                state.EstimatedBytes += 32;
                return JsonValue.Create($"{mi.MemberType}:{mi.DeclaringType?.Name}.{mi.Name}");
            case StaticTypeTarget st:
                return SerializeStaticType(st.Type, depth, state);
        }

        var runtimeType = value.GetType();
        var isRefType = !runtimeType.IsValueType;

        if (isRefType && !state.Ancestors.Add(value))
        {
            state.CyclesDetected++;
            state.EstimatedBytes += 32;
            return new JsonObject
            {
                ["$cycle"] = LiveTypeResolver.FormatTypeName(runtimeType),
            };
        }

        try
        {
            if (value is IDictionary dict)
                return SerializeDictionary(dict, depth, state);

            if (value is IEnumerable enumerable)
                return SerializeEnumerable(enumerable, runtimeType, depth, state);

            if (depth >= state.Options.MaxDepth)
            {
                state.Truncated = true;
                var summary = FormatCompactSummary(value);
                state.EstimatedBytes += summary.Length + 4;
                return JsonValue.Create(summary);
            }

            return SerializeObjectMembers(value, runtimeType, depth, state);
        }
        finally
        {
            if (isRefType)
                state.Ancestors.Remove(value);
        }
    }

    private static JsonNode SerializeString(string s, TraversalState state)
    {
        if (s.Length <= MaxStringChars)
        {
            state.EstimatedBytes += s.Length + 4;
            return JsonValue.Create(s)!;
        }

        state.Truncated = true;
        var truncated = string.Concat(s.AsSpan(0, MaxStringChars), $"... (+{s.Length - MaxStringChars} chars)");
        state.EstimatedBytes += truncated.Length + 4;
        return JsonValue.Create(truncated)!;
    }

    private static JsonNode SerializeDictionary(IDictionary dict, int depth, TraversalState state)
    {
        int total;
        try
        {
            total = dict.Count;
        }
        catch (Exception ex)
        {
            var err = $"<error:{ex.GetType().Name}>";
            state.EstimatedBytes += err.Length + 4;
            return JsonValue.Create(err)!;
        }

        if (depth >= state.Options.MaxDepth)
        {
            if (total > 0)
            {
                state.Truncated = true;
                state.LeftOut += total;
            }
            var summary = $"<{LiveTypeResolver.FormatTypeName(dict.GetType())} count={total}>";
            state.EstimatedBytes += summary.Length + 4;
            return JsonValue.Create(summary)!;
        }

        var obj = new JsonObject();
        var taken = 0;

        try
        {
            foreach (DictionaryEntry entry in dict)
            {
                if (taken >= state.Options.MaxItems)
                    break;

                string key;
                try
                {
                    key = entry.Key?.ToString() ?? "<null>";
                }
                catch (Exception ex)
                {
                    key = $"<error:{ex.GetType().Name}>";
                }

                if (key.Length > 64)
                    key = key[..64] + "...";

                if (obj.ContainsKey(key))
                    key = $"{key}#{taken}";

                state.EstimatedBytes += key.Length + 4;
                obj[key] = SerializeValue(entry.Value, depth + 1, state);
                taken++;
            }
        }
        catch (Exception ex)
        {
            var err = $"<error:{ex.GetType().Name}>";
            state.EstimatedBytes += err.Length + 4;
            if (taken == 0)
                return JsonValue.Create(err)!;

            obj["$error"] = err;
            return obj;
        }

        var omitted = Math.Max(0, total - taken);
        if (omitted > 0)
        {
            state.Truncated = true;
            state.LeftOut += omitted;
            obj["$left_out"] = omitted;
        }

        return obj;
    }

    private static JsonNode SerializeEnumerable(IEnumerable enumerable, Type runtimeType, int depth, TraversalState state)
    {
        int? knownCount = null;
        if (enumerable is ICollection col)
        {
            try
            {
                knownCount = col.Count;
            }
            catch (Exception ex)
            {
                var err = $"<error:{ex.GetType().Name}>";
                state.EstimatedBytes += err.Length + 4;
                return JsonValue.Create(err)!;
            }
        }

        if (depth >= state.Options.MaxDepth)
        {
            if (knownCount is null or > 0)
                state.Truncated = true;
            if (knownCount is > 0)
                state.LeftOut += knownCount.Value;

            var countLabel = knownCount.HasValue ? knownCount.Value.ToString(CultureInfo.InvariantCulture) : "?";
            var summary = $"<{LiveTypeResolver.FormatTypeName(runtimeType)} count={countLabel}>";
            state.EstimatedBytes += summary.Length + 4;
            return JsonValue.Create(summary)!;
        }

        var items = new JsonArray();
        var seen = 0;
        var scanLimit = state.Options.MaxItems + MaxCountScan;
        var hitScanCap = false;

        try
        {
            foreach (var item in enumerable)
            {
                seen++;
                if (items.Count < state.Options.MaxItems)
                {
                    items.Add(SerializeValue(item, depth + 1, state));
                }
                else if (knownCount.HasValue)
                {
                    seen = knownCount.Value;
                    break;
                }
                else if (seen >= scanLimit)
                {
                    hitScanCap = true;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            var err = $"<error:{ex.GetType().Name}>";
            state.EstimatedBytes += err.Length + 4;
            if (items.Count == 0)
                return JsonValue.Create(err)!;

            return new JsonObject
            {
                ["$type"] = LiveTypeResolver.FormatTypeName(runtimeType),
                ["$error"] = err,
                ["$items"] = items,
            };
        }

        var total = knownCount ?? seen;
        var omitted = Math.Max(0, total - items.Count);
        if (omitted > 0 || hitScanCap)
        {
            state.Truncated = true;
            state.LeftOut += omitted;
            return new JsonObject
            {
                ["$type"] = LiveTypeResolver.FormatTypeName(runtimeType),
                ["$total"] = total,
                ["$left_out"] = omitted,
                ["$items"] = items,
            };
        }

        return items;
    }

    private static JsonNode SerializeStaticType(Type type, int depth, TraversalState state)
    {
        var members = CollectMembers(type, isStatic: true);
        return SerializeMemberList(instance: null, type, members, depth, state);
    }

    private static JsonNode SerializeObjectMembers(object instance, Type type, int depth, TraversalState state)
    {
        var members = CollectMembers(type, isStatic: false);
        return SerializeMemberList(instance, type, members, depth, state);
    }

    private static JsonNode SerializeMemberList(
        object? instance,
        Type type,
        List<MemberAccessor> members,
        int depth,
        TraversalState state)
    {
        var obj = new JsonObject();
        if (depth > 0)
            obj["$type"] = LiveTypeResolver.FormatTypeName(type);

        var taken = 0;
        foreach (var member in members)
        {
            if (taken >= state.Options.MaxItems)
                break;

            object? val;
            try
            {
                val = member.GetValue(instance);
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException is not null
                    ? tie.InnerException
                    : ex;
                val = $"<error:{inner.GetType().Name}>";
            }

            state.EstimatedBytes += member.Name.Length + 6;
            obj[member.Name] = SerializeValue(val, depth + 1, state);
            taken++;
        }

        var omitted = Math.Max(0, members.Count - taken);
        if (omitted > 0)
        {
            state.Truncated = true;
            state.LeftOut += omitted;
            obj["$left_out"] = omitted;
        }

        return obj;
    }

    private readonly record struct MemberAccessor(string Name, bool IsPublic, Func<object?, object?> GetValue);

    private static List<MemberAccessor> CollectMembers(Type type, bool isStatic)
    {
        var result = new List<MemberAccessor>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var scopeFlag = isStatic ? BindingFlags.Static : BindingFlags.Instance;

        var types = new List<Type>();
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
            types.Add(t);

        void Collect(BindingFlags visFlag, bool isPublic)
        {
            var flags = scopeFlag | visFlag | BindingFlags.DeclaredOnly;
            foreach (var t in types)
            {
                foreach (var prop in t.GetProperties(flags))
                {
                    if (prop.GetIndexParameters().Length > 0 || prop.GetMethod is null)
                        continue;

                    if (seenNames.Add(prop.Name))
                    {
                        var captured = prop;
                        result.Add(new MemberAccessor(prop.Name, isPublic, inst => captured.GetValue(inst)));
                    }
                }

                foreach (var field in t.GetFields(flags))
                {
                    if (field.Name.EndsWith("k__BackingField", StringComparison.Ordinal))
                        continue;

                    if (seenNames.Add(field.Name))
                    {
                        var captured = field;
                        result.Add(new MemberAccessor(field.Name, isPublic, inst => captured.GetValue(inst)));
                    }
                }
            }
        }

        Collect(BindingFlags.Public, isPublic: true);
        Collect(BindingFlags.NonPublic, isPublic: false);

        result.Sort((a, b) =>
        {
            var vis = b.IsPublic.CompareTo(a.IsPublic);
            return vis != 0 ? vis : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });

        return result;
    }

    private static bool TypeMatchesName(Type type, string name)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.FullName, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.FullName?.Replace('+', '.'), name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (t.FullName is not null
                && (t.FullName.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)
                    || t.FullName.EndsWith("+" + name, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        foreach (var iface in type.GetInterfaces())
        {
            if (string.Equals(iface.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(iface.FullName, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string FormatCompactSummary(object? value, int maxLength = 80)
    {
        if (value is null)
            return "null";

        if (value is string s)
            return s.Length <= maxLength ? s : string.Concat(s.AsSpan(0, maxLength - 3), "...");

        if (value is bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or Enum)
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        var type = value.GetType();
        var typeName = LiveTypeResolver.FormatTypeName(type);

        if (value is ICollection col)
            return $"<{typeName} count={col.Count}>";

        string? text = null;
        try
        {
            text = value.ToString();
        }
        catch
        {
            // Ignore ToString failures on destroyed/uninitialized objects.
        }

        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, type.FullName, StringComparison.Ordinal))
            return $"<{typeName}>";

        if (text.Length > maxLength)
            text = string.Concat(text.AsSpan(0, maxLength - 3), "...");

        return $"{typeName}({text})";
    }

    private static object RequirePlayingRoot(object? value, string rootName) =>
        value ?? throw new LinkTransportException(
            LinkErrorCodes.NotPlaying,
            $"Root '{rootName}' is unavailable because no game/map is currently active.");

    internal enum PathSegmentKind
    {
        Member,
        Index,
    }

    internal readonly record struct PathSegment(PathSegmentKind Kind, string Text);

    internal static List<PathSegment> SplitPathSegments(string path)
    {
        var segments = new List<PathSegment>();
        var sb = new StringBuilder();
        var i = 0;

        while (i < path.Length)
        {
            var ch = path[i];

            if (ch is '"' or '\'')
            {
                var quote = ch;
                sb.Append(ch);
                i++;
                while (i < path.Length)
                {
                    var inner = path[i];
                    sb.Append(inner);
                    i++;
                    if (inner == '\\' && i < path.Length)
                    {
                        sb.Append(path[i]);
                        i++;
                        continue;
                    }

                    if (inner == quote)
                        break;
                }
                continue;
            }

            if (ch == '.')
            {
                FlushMember(segments, sb);
                i++;
                continue;
            }

            if (ch == '[')
            {
                FlushMember(segments, sb);
                var close = FindMatchingBracket(path, i);
                if (close < 0)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unclosed '[' in path '{path}'.");

                var indexContent = path.Substring(i + 1, close - i - 1);
                segments.Add(new PathSegment(PathSegmentKind.Index, indexContent));
                i = close + 1;
                continue;
            }

            sb.Append(ch);
            i++;
        }

        FlushMember(segments, sb);
        return segments;
    }

    private static void FlushMember(List<PathSegment> segments, StringBuilder sb)
    {
        if (sb.Length == 0)
            return;

        var text = sb.ToString().Trim();
        sb.Clear();
        if (text.Length > 0)
            segments.Add(new PathSegment(PathSegmentKind.Member, text));
    }

    private static int FindMatchingBracket(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '"' or '\'')
            {
                var quote = ch;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i += 2;
                        continue;
                    }
                    if (text[i] == quote)
                        break;
                    i++;
                }
                continue;
            }

            if (ch == '[')
                depth++;
            else if (ch == ']')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }

    private static int MeasureUtf8Bytes(JsonNode node) =>
        Encoding.UTF8.GetByteCount(node.ToJsonString());

    private static JsonElement ParseElement(JsonNode node)
    {
        var json = node.ToJsonString();
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static bool TryTrimOneItem(JsonNode node, ref int extraLeftOut)
    {
        if (node is JsonArray arr)
        {
            if (arr.Count == 0)
                return false;

            // Trim from largest child first if the array only has 1 element; otherwise drop trailing elements.
            if (arr.Count > 1)
            {
                arr.RemoveAt(arr.Count - 1);
                extraLeftOut++;
                return true;
            }

            var only = arr[0];
            if (only is not null && TryTrimOneItem(only, ref extraLeftOut))
                return true;

            arr.RemoveAt(0);
            extraLeftOut++;
            return true;
        }

        if (node is JsonObject obj)
        {
            // Prefer trimming $items array inside wrapped collections first.
            if (obj["$items"] is JsonArray wrappedItems && wrappedItems.Count > 0)
            {
                wrappedItems.RemoveAt(wrappedItems.Count - 1);
                var prev = GetIntNode(obj, "$left_out");
                obj["$left_out"] = prev + 1;
                extraLeftOut++;
                return true;
            }

            // Pick the largest non-metadata property to either recurse into or drop.
            string? largestKey = null;
            var largestSize = -1;
            var nonMetaCount = 0;

            foreach (var kvp in obj)
            {
                if (kvp.Key.StartsWith('$'))
                    continue;

                nonMetaCount++;
                var sz = kvp.Value?.ToJsonString().Length ?? 4;
                if (sz > largestSize)
                {
                    largestSize = sz;
                    largestKey = kvp.Key;
                }
            }

            if (largestKey is null)
                return false;

            if (nonMetaCount == 1 && obj[largestKey] is { } child && TryTrimOneItem(child, ref extraLeftOut))
                return true;

            obj.Remove(largestKey);
            var prevOmitted = GetIntNode(obj, "$left_out");
            obj["$left_out"] = prevOmitted + 1;
            extraLeftOut++;
            return true;
        }

        return false;
    }

    private static int CountPayloadItems(JsonNode? node) => node switch
    {
        JsonArray arr => arr.Count,
        JsonObject obj => obj.Count(kvp => !kvp.Key.StartsWith('$')),
        _ => 1,
    };

    private static void AddLeftOut(JsonObject envelope, int delta)
    {
        if (delta <= 0)
            return;

        envelope["left_out"] = GetIntNode(envelope, "left_out") + delta;
    }

    private static int GetIntNode(JsonObject obj, string key) =>
        obj[key] is JsonValue jv && jv.TryGetValue<int>(out var v) ? v : 0;

    private static string TruncateUtf8(string text, int maxUtf8Bytes)
    {
        if (maxUtf8Bytes <= 0 || text.Length == 0)
            return string.Empty;

        var bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes <= maxUtf8Bytes)
            return text;

        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (used + runeBytes > maxUtf8Bytes)
                break;

            sb.Append(rune);
            used += runeBytes;
        }

        return sb.ToString();
    }
}

/// <summary>
/// Safe read-only expression evaluator supporting root selectors, chained member/index access,
/// LINQ-like collection queries (<c>Count</c>/<c>Where</c>/<c>First</c>/<c>Select</c>/<c>Any</c>/<c>All</c>/<c>Sum</c>),
/// and strictly allowlisted read-only parameterless getters with timeout and byte caps.
/// </summary>
public static class LiveExpressionEvaluator
{
    public const int DefaultTimeoutMs = 1000;
    public const int MinTimeoutMs = 50;
    public const int HardMaxTimeoutMs = 5000;
    private const int MaxEvalSteps = 10_000;
    private const int MaxCollectionIterations = 10_000;

    private static readonly string[] BlockedNamespacePrefixes =
    [
        "System.Diagnostics",
        "System.IO",
        "System.Linq.Expressions",
        "System.Net",
        "System.Reflection",
        "System.Runtime.CompilerServices",
        "System.Runtime.InteropServices",
        "System.Runtime.Loader",
        "System.Security",
        "System.Threading",
        "Microsoft.Win32",
        "UnityEngine.SceneManagement",
        "HarmonyLib",
    ];

    private static readonly HashSet<string> BlockedTypeFullNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.Diagnostics.Process",
        "System.Environment",
        "System.AppDomain",
        "System.GC",
        "System.Activator",
        "System.Type",
        "UnityEngine.Application",
        "UnityEngine.Object",
        "UnityEngine.PlayerPrefs",
        "UnityEngine.Resources",
    };

    private static readonly HashSet<string> DisallowedMethodNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "GetType",
        "GetUniqueLoadID",
    };

    private static readonly string[] DisallowedMethodPrefixes =
    [
        "Set", "Add", "Remove", "Delete", "Clear", "Destroy", "Kill", "Spawn", "Despawn",
        "Create", "Write", "Save", "Load", "Open", "Close", "Start", "Stop", "Run", "Exec",
        "Invoke", "Apply", "Patch", "Unpatch", "Reset", "Init", "Register", "Unregister",
        "Notify", "Trigger", "Fire", "Do", "Make", "TryExecute", "TryStart", "Damage",
        "TakeDamage", "Heal", "Force", "Move", "Teleport", "Drop", "Push", "Pop",
        "Enqueue", "Dequeue", "Swap", "Sort", "Reverse", "Resize", "Dispose", "Quit",
        "Exit", "Send", "Post", "Put", "Download", "Upload", "Mutate", "Increment",
        "Decrement", "Modify", "Update", "Change", "Assign", "Draft", "Undraft", "Pause",
        "Unpause", "Tick", "GetOrCreate", "GetOrAdd", "GetOrGenerate", "FindOrCreate",
        "GetAndRemove", "GetNext",
    ];

    private static readonly string[] AllowedReadOnlyMethodPrefixes =
    [
        "Get", "Is", "Has", "Can", "Should", "Allows", "Count", "Total",
        "Summary", "Calculate", "Compute", "Find", "Lookup", "Contains",
    ];

    private static readonly HashSet<string> SafeStringMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "Contains", "StartsWith", "EndsWith", "ToLower", "ToLowerInvariant",
        "ToUpper", "ToUpperInvariant", "Trim", "IndexOf",
    };

    public static JsonElement Evaluate(
        string expression,
        LiveInspectRootResolver roots,
        EvalOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (string.IsNullOrWhiteSpace(expression))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'expr' is required.");

        var normalized = (options ?? new EvalOptions()).Normalize();
        var trimmed = expression.Trim();

        var sw = Stopwatch.StartNew();
        var tokens = Tokenize(trimmed);
        var parser = new Parser(tokens, trimmed);
        var ast = parser.ParseExpression();
        parser.EnsureEnd();

        var evalCtx = new EvalContext(roots, sw, normalized.TimeoutMs);
        var rawResult = EvaluateNode(ast, evalCtx, scope: null);
        CheckNotBlocked(rawResult);
        sw.Stop();

        var typeName = rawResult switch
        {
            null => "null",
            StaticTypeTarget st => LiveTypeResolver.FormatTypeName(st.Type),
            _ => LiveTypeResolver.FormatTypeName(rawResult.GetType()),
        };

        var envelope = new JsonObject
        {
            ["expr"] = trimmed,
            ["type"] = typeName,
            ["elapsed_ms"] = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
        };

        var inspectOpts = new InspectOptions(normalized.MaxDepth, normalized.MaxItems, normalized.MaxBytes);
        return LiveObjectInspector.BuildBoundedResult(envelope, "value", rawResult, inspectOpts);
    }

    internal static bool IsBlockedType(Type? type) =>
        type is not null && IsBlockedTypeCore(type, visited: null);

    private static bool IsBlockedTypeCore(Type type, HashSet<Type>? visited)
    {
        while (type.HasElementType && type.GetElementType() is { } elem)
            type = elem;

        if (visited is not null && !visited.Add(type))
            return false;

        if (typeof(Type).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type))
            return true;

        if (IsTypeDirectlyBlocked(type))
            return true;

        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (def != type && IsTypeDirectlyBlocked(def))
                return true;
        }

        if (type.DeclaringType is { } declaring)
        {
            visited ??= [type];
            if (IsBlockedTypeCore(declaring, visited))
                return true;
        }

        var genericArgs = type.GenericTypeArguments;
        if (genericArgs.Length > 0)
        {
            visited ??= [type];
            foreach (var arg in genericArgs)
            {
                if (IsBlockedTypeCore(arg, visited))
                    return true;
            }
        }

        for (var baseType = type.BaseType; baseType is not null && baseType != typeof(object) && baseType != typeof(ValueType); baseType = baseType.BaseType)
        {
            visited ??= [type];
            if (IsBlockedTypeCore(baseType, visited))
                return true;
        }

        return false;
    }

    private static bool IsTypeDirectlyBlocked(Type type)
    {
        var fullName = type.FullName ?? type.Name;
        if (BlockedTypeFullNames.Contains(fullName))
            return true;

        var ns = type.Namespace;
        if (!string.IsNullOrEmpty(ns))
        {
            foreach (var prefix in BlockedNamespacePrefixes)
            {
                if (string.Equals(ns, prefix, StringComparison.OrdinalIgnoreCase)
                    || ns.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static void ValidateReadOnlyMethod(MethodInfo method, int argCount)
    {
        if (IsBlockedType(method.DeclaringType))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unsafe or blocked type '{LiveTypeResolver.FormatTypeName(method.DeclaringType)}' is not allowed in read-only eval.");
        }

        if (DisallowedMethodNames.Contains(method.Name))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{method.Name}' is not allowed in read-only eval.");
        }

        if (method.ReturnType == typeof(void))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{method.Name}' returns void and is not allowed in read-only eval.");
        }

        if (IsBlockedType(method.ReturnType))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{method.Name}' returns blocked type '{LiveTypeResolver.FormatTypeName(method.ReturnType)}' and is not allowed in read-only eval.");
        }

        var parameters = method.GetParameters();
        foreach (var p in parameters)
        {
            if (p.IsOut || p.ParameterType.IsByRef)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Method '{method.Name}' has ref/out parameters and is not allowed in read-only eval.");
            }
        }

        if (string.Equals(method.Name, "ToString", StringComparison.Ordinal) && argCount == 0)
            return;

        if (method.DeclaringType == typeof(string) && SafeStringMethods.Contains(method.Name))
            return;

        foreach (var disallowed in DisallowedMethodPrefixes)
        {
            if (method.Name.StartsWith(disallowed, StringComparison.OrdinalIgnoreCase))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Mutating or unsafe method '{method.Name}' is not allowed in read-only eval.");
            }
        }

        if (argCount > 0)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{method.Name}' with arguments is not allowed in read-only eval (only parameterless read-only getters, LINQ queries, and safe string checks are permitted).");
        }

        var allowed = false;
        foreach (var prefix in AllowedReadOnlyMethodPrefixes)
        {
            if (method.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                allowed = true;
                break;
            }
        }

        if (!allowed)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{method.Name}' is not an allowed read-only getter in eval.");
        }
    }

    private sealed class EvalContext(LiveInspectRootResolver roots, Stopwatch watch, int timeoutMs)
    {
        private int _steps;
        public LiveInspectRootResolver Roots { get; } = roots;

        public void CheckBudget()
        {
            if (++_steps > MaxEvalSteps)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.Timeout,
                    $"Expression exceeded maximum evaluation step budget ({MaxEvalSteps} steps).");
            }

            if (watch.ElapsedMilliseconds > timeoutMs)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.Timeout,
                    $"Expression evaluation timed out after {timeoutMs} ms.");
            }
        }
    }

    private sealed record EvalScope(string ParamName, object? Value, EvalScope? Parent)
    {
        public bool TryLookup(string name, out object? value)
        {
            for (var s = this; s is not null; s = s.Parent)
            {
                if (string.Equals(s.ParamName, name, StringComparison.Ordinal))
                {
                    value = s.Value;
                    return true;
                }
            }

            value = null;
            return false;
        }
    }

    private enum TokenKind
    {
        Eof,
        Identifier,
        Number,
        String,
        Dot,
        QuestionDot,
        Colon,
        DoubleColon,
        LParen,
        RParen,
        LBracket,
        RBracket,
        Comma,
        Arrow,
        EqEq,
        NotEq,
        Lt,
        LtEq,
        Gt,
        GtEq,
        AndAnd,
        OrOr,
        Bang,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Position);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        var i = 0;

        while (i < input.Length)
        {
            var ch = input[i];

            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == ';')
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Statement separators (';') are not allowed in read-only eval.");

            if (ch is '"' or '\'')
            {
                var start = i;
                var quote = ch;
                i++;
                var sb = new StringBuilder();
                var closed = false;
                while (i < input.Length)
                {
                    if (input[i] == '\\' && i + 1 < input.Length)
                    {
                        sb.Append(input[i + 1] switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            var other => other,
                        });
                        i += 2;
                        continue;
                    }

                    if (input[i] == quote)
                    {
                        i++;
                        closed = true;
                        break;
                    }

                    sb.Append(input[i]);
                    i++;
                }

                if (!closed)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Unterminated string literal in expression.");

                tokens.Add(new Token(TokenKind.String, sb.ToString(), start));
                continue;
            }

            if (char.IsDigit(ch))
            {
                var start = i;
                var seenDot = false;
                while (i < input.Length && (char.IsDigit(input[i]) || (!seenDot && input[i] == '.' && i + 1 < input.Length && char.IsDigit(input[i + 1]))))
                {
                    if (input[i] == '.')
                        seenDot = true;
                    i++;
                }

                tokens.Add(new Token(TokenKind.Number, input[start..i], start));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_'))
                    i++;

                var ident = input[start..i];
                if (string.Equals(ident, "new", StringComparison.Ordinal))
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Object allocation ('new') is not allowed in read-only eval.");

                tokens.Add(new Token(TokenKind.Identifier, ident, start));
                continue;
            }

            var next = i + 1 < input.Length ? input[i + 1] : '\0';

            if (ch == '=' && next == '>')
            {
                tokens.Add(new Token(TokenKind.Arrow, "=>", i));
                i += 2;
                continue;
            }

            if (ch == '=' && next == '=')
            {
                tokens.Add(new Token(TokenKind.EqEq, "==", i));
                i += 2;
                continue;
            }

            if (ch == '=')
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Assignments ('=') are not allowed in read-only eval.");

            if (ch == '!' && next == '=')
            {
                tokens.Add(new Token(TokenKind.NotEq, "!=", i));
                i += 2;
                continue;
            }

            if (ch == '<' && next == '=')
            {
                tokens.Add(new Token(TokenKind.LtEq, "<=", i));
                i += 2;
                continue;
            }

            if (ch == '>' && next == '=')
            {
                tokens.Add(new Token(TokenKind.GtEq, ">=", i));
                i += 2;
                continue;
            }

            if (ch == '&' && next == '&')
            {
                tokens.Add(new Token(TokenKind.AndAnd, "&&", i));
                i += 2;
                continue;
            }

            if (ch == '|' && next == '|')
            {
                tokens.Add(new Token(TokenKind.OrOr, "||", i));
                i += 2;
                continue;
            }

            if (ch == '?' && next == '.')
            {
                tokens.Add(new Token(TokenKind.QuestionDot, "?.", i));
                i += 2;
                continue;
            }

            if (ch == ':' && next == ':')
            {
                tokens.Add(new Token(TokenKind.DoubleColon, "::", i));
                i += 2;
                continue;
            }

            if ((ch == '+' && next is '+' or '=')
                || (ch == '-' && next is '-' or '=')
                || (ch == '*' && next == '=')
                || (ch == '/' && next == '='))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Mutating operator '{ch}{next}' is not allowed in read-only eval.");
            }

            var kind = ch switch
            {
                '.' => TokenKind.Dot,
                ':' => TokenKind.Colon,
                '(' => TokenKind.LParen,
                ')' => TokenKind.RParen,
                '[' => TokenKind.LBracket,
                ']' => TokenKind.RBracket,
                ',' => TokenKind.Comma,
                '<' => TokenKind.Lt,
                '>' => TokenKind.Gt,
                '!' => TokenKind.Bang,
                '+' => TokenKind.Plus,
                '-' => TokenKind.Minus,
                '*' => TokenKind.Star,
                '/' => TokenKind.Slash,
                '%' => TokenKind.Percent,
                _ => throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unexpected character '{ch}' at position {i} in expression."),
            };

            tokens.Add(new Token(kind, ch.ToString(), i));
            i++;
        }

        tokens.Add(new Token(TokenKind.Eof, string.Empty, input.Length));
        return tokens;
    }

    private abstract record ExprNode;
    private sealed record LiteralNode(object? Value) : ExprNode;
    private sealed record IdentNode(string Name) : ExprNode;
    private sealed record RootNode(string Kind, string Arg) : ExprNode;
    private sealed record StaticChainNode(IReadOnlyList<string> Parts) : ExprNode;
    private sealed record MemberNode(ExprNode Target, string Name, bool NullConditional) : ExprNode;
    private sealed record CompNode(ExprNode Target, string TypeName, bool NullConditional) : ExprNode;
    private sealed record IndexNode(ExprNode Target, ExprNode IndexExpr) : ExprNode;
    private sealed record CallNode(ExprNode Target, string MethodName, IReadOnlyList<ExprNode> Args, bool NullConditional) : ExprNode;
    private sealed record LambdaNode(string ParamName, ExprNode Body) : ExprNode;
    private sealed record UnaryNode(TokenKind Op, ExprNode Operand) : ExprNode;
    private sealed record BinaryNode(TokenKind Op, ExprNode Left, ExprNode Right) : ExprNode;

    private sealed class Parser(List<Token> tokens, string raw)
    {
        private int _pos;

        private Token Current => tokens[_pos];
        private Token Peek(int offset) => _pos + offset < tokens.Count ? tokens[_pos + offset] : tokens[^1];

        private Token Advance()
        {
            var t = Current;
            if (_pos < tokens.Count - 1)
                _pos++;
            return t;
        }

        private bool Match(TokenKind kind)
        {
            if (Current.Kind != kind)
                return false;
            Advance();
            return true;
        }

        private Token Expect(TokenKind kind, string expected)
        {
            if (Current.Kind != kind)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Expected {expected} at position {Current.Position} in '{raw}', got '{Current.Text}'.");
            }

            return Advance();
        }

        public void EnsureEnd()
        {
            if (Current.Kind != TokenKind.Eof)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Unexpected token '{Current.Text}' at position {Current.Position} in '{raw}'.");
            }
        }

        public ExprNode ParseExpression() => ParseOr();

        private ExprNode ParseOr()
        {
            var left = ParseAnd();
            while (Match(TokenKind.OrOr))
                left = new BinaryNode(TokenKind.OrOr, left, ParseAnd());
            return left;
        }

        private ExprNode ParseAnd()
        {
            var left = ParseEquality();
            while (Match(TokenKind.AndAnd))
                left = new BinaryNode(TokenKind.AndAnd, left, ParseEquality());
            return left;
        }

        private ExprNode ParseEquality()
        {
            var left = ParseRelational();
            while (Current.Kind is TokenKind.EqEq or TokenKind.NotEq)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseRelational());
            }
            return left;
        }

        private ExprNode ParseRelational()
        {
            var left = ParseAdditive();
            while (Current.Kind is TokenKind.Lt or TokenKind.LtEq or TokenKind.Gt or TokenKind.GtEq)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseAdditive());
            }
            return left;
        }

        private ExprNode ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseMultiplicative());
            }
            return left;
        }

        private ExprNode ParseMultiplicative()
        {
            var left = ParseUnary();
            while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
            {
                var op = Advance().Kind;
                left = new BinaryNode(op, left, ParseUnary());
            }
            return left;
        }

        private ExprNode ParseUnary()
        {
            if (Current.Kind is TokenKind.Bang or TokenKind.Minus)
            {
                var op = Advance().Kind;
                return new UnaryNode(op, ParseUnary());
            }

            return ParsePostfix();
        }

        private ExprNode ParsePostfix()
        {
            var expr = ParsePrimary();

            while (true)
            {
                if (Current.Kind is TokenKind.Dot or TokenKind.QuestionDot)
                {
                    var nullCond = Advance().Kind == TokenKind.QuestionDot;
                    var name = Expect(TokenKind.Identifier, "member name").Text;

                    if (string.Equals(name, "comp", StringComparison.OrdinalIgnoreCase) && Match(TokenKind.Colon))
                    {
                        var compTypeName = ParseQualifiedTypeArg();
                        expr = new CompNode(expr, compTypeName, nullCond);
                        continue;
                    }

                    if (Match(TokenKind.LParen))
                    {
                        var args = ParseArgumentList();
                        expr = new CallNode(expr, name, args, nullCond);
                        continue;
                    }

                    expr = new MemberNode(expr, name, nullCond);
                    continue;
                }

                if (Match(TokenKind.LBracket))
                {
                    var indexExpr = ParseExpression();
                    Expect(TokenKind.RBracket, "']'");
                    expr = new IndexNode(expr, indexExpr);
                    continue;
                }

                break;
            }

            return expr;
        }

        private ExprNode ParsePrimary()
        {
            if (Match(TokenKind.LParen))
            {
                var inner = ParseExpression();
                Expect(TokenKind.RParen, "')'");
                return inner;
            }

            if (Current.Kind == TokenKind.String)
                return new LiteralNode(Advance().Text);

            if (Current.Kind == TokenKind.Number)
            {
                var numText = Advance().Text;
                if (numText.Contains('.')
                    && double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    return new LiteralNode(d);
                }

                if (long.TryParse(numText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                    return new LiteralNode(l is >= int.MinValue and <= int.MaxValue ? (object)(int)l : l);

                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid numeric literal '{numText}'.");
            }

            if (Current.Kind == TokenKind.Identifier)
            {
                var ident = Advance().Text;
                var lower = ident.ToLowerInvariant();

                if (lower == "null")
                    return new LiteralNode(null);
                if (lower == "true")
                    return new LiteralNode(true);
                if (lower == "false")
                    return new LiteralNode(false);

                // Root selectors with ':' (pawn:<arg>, thing:<id>, def:<name>, static:<TypeName>)
                if (Current.Kind == TokenKind.Colon && lower is "pawn" or "thing" or "def" or "static")
                {
                    Advance(); // consume ':'
                    if (lower == "static")
                        return ParseStaticRoot();

                    if (lower == "def")
                    {
                        var firstPart = ParseSelectorToken();
                        if (Match(TokenKind.Colon))
                        {
                            var secondPart = ParseSelectorToken();
                            return new RootNode("def", $"{firstPart}:{secondPart}");
                        }

                        return new RootNode("def", firstPart);
                    }

                    var arg = ParseSelectorToken();
                    return new RootNode(lower, arg);
                }

                if (lower is "game" or "map" or "world")
                    return new RootNode(lower, string.Empty);

                return new IdentNode(ident);
            }

            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unexpected token '{Current.Text}' at position {Current.Position} in '{raw}'.");
        }

        private ExprNode ParseStaticRoot()
        {
            var parts = new List<string> { ParseTypeSegmentToken() };

            while (Current.Kind == TokenKind.Dot
                && Peek(1).Kind == TokenKind.Identifier
                && Peek(2).Kind != TokenKind.LParen
                && !(string.Equals(Peek(1).Text, "comp", StringComparison.OrdinalIgnoreCase) && Peek(2).Kind == TokenKind.Colon))
            {
                Advance(); // '.'
                parts.Add(ParseTypeSegmentToken());
            }

            if (Current.Kind == TokenKind.DoubleColon)
            {
                Advance();
                var explicitType = string.Join(".", parts);
                var member = Expect(TokenKind.Identifier, "static member name").Text;
                ExprNode root = new StaticChainNode([explicitType]);
                if (Match(TokenKind.LParen))
                    return new CallNode(root, member, ParseArgumentList(), NullConditional: false);
                return new MemberNode(root, member, NullConditional: false);
            }

            return new StaticChainNode(parts);
        }

        private string ParseTypeSegmentToken()
        {
            var part = Expect(TokenKind.Identifier, "type or member name").Text;
            var sb = new StringBuilder(part);
            while (Current.Kind == TokenKind.Plus && Peek(1).Kind == TokenKind.Identifier)
            {
                Advance(); // '+'
                sb.Append('+').Append(Advance().Text);
            }

            return sb.ToString();
        }

        private string ParseQualifiedTypeArg()
        {
            var sb = new StringBuilder(ParseTypeSegmentToken());
            while (Current.Kind == TokenKind.Dot && Peek(1).Kind == TokenKind.Identifier)
            {
                // Stop if this looks like a member access after a simple component name?
                // Allow Ns.CompName only when followed by another dot or end? Wait: comp:CompPowerTrader.Props
                // has ".Props" after it! So comp:<TypeName> consumes a single identifier (or '+' nested).
                break;
            }

            return sb.ToString();
        }

        private string ParseSelectorToken()
        {
            if (Current.Kind is TokenKind.String or TokenKind.Number or TokenKind.Identifier)
                return Advance().Text;

            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Expected selector argument at position {Current.Position} in '{raw}'.");
        }

        private List<ExprNode> ParseArgumentList()
        {
            var args = new List<ExprNode>();
            if (Match(TokenKind.RParen))
                return args;

            while (true)
            {
                args.Add(ParseArgument());
                if (Match(TokenKind.Comma))
                    continue;

                Expect(TokenKind.RParen, "')'");
                break;
            }

            return args;
        }

        private ExprNode ParseArgument()
        {
            // Lambda: x => expr
            if (Current.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.Arrow)
            {
                var paramName = Advance().Text;
                Advance(); // =>
                var body = ParseExpression();
                return new LambdaNode(paramName, body);
            }

            // Lambda: (x) => expr
            if (Current.Kind == TokenKind.LParen
                && Peek(1).Kind == TokenKind.Identifier
                && Peek(2).Kind == TokenKind.RParen
                && Peek(3).Kind == TokenKind.Arrow)
            {
                Advance(); // (
                var paramName = Advance().Text;
                Advance(); // )
                Advance(); // =>
                var body = ParseExpression();
                return new LambdaNode(paramName, body);
            }

            return ParseExpression();
        }
    }

    private static object? EvaluateNode(ExprNode node, EvalContext ctx, EvalScope? scope)
    {
        ctx.CheckBudget();

        switch (node)
        {
            case LiteralNode lit:
                return lit.Value;

            case IdentNode ident:
                if (scope is not null && scope.TryLookup(ident.Name, out var scopedValue))
                {
                    CheckNotBlocked(scopedValue);
                    return scopedValue;
                }

                if (scope?.Value is not null)
                {
                    CheckNotBlocked(scope.Value);
                    var implicitResult = LiveObjectInspector.ReadMember(scope.Value, ident.Name, ctx.Roots);
                    CheckNotBlocked(implicitResult);
                    return implicitResult;
                }

                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown identifier '{ident.Name}'. Start expressions with a root selector (game, map, pawn:<id>, thing:<id>, def:<name>, static:<Type>).");

            case RootNode root:
                {
                    var seg = string.IsNullOrEmpty(root.Arg)
                        ? new LiveObjectInspector.PathSegment(LiveObjectInspector.PathSegmentKind.Member, root.Kind)
                        : new LiveObjectInspector.PathSegment(LiveObjectInspector.PathSegmentKind.Member, $"{root.Kind}:{root.Arg}");
                    var (resolved, _) = LiveObjectInspector.ResolveRoot([seg], ctx.Roots);
                    CheckNotBlocked(resolved);
                    return resolved;
                }

            case StaticChainNode staticChain:
                return EvaluateStaticChain(staticChain, ctx);

            case MemberNode member:
                {
                    var target = EvaluateNode(member.Target, ctx, scope);
                    if (target is null)
                    {
                        if (member.NullConditional)
                            return null;
                        throw new LinkTransportException(
                            LinkErrorCodes.InvalidParams,
                            $"Cannot access member '{member.Name}' on null.");
                    }

                    CheckNotBlocked(target);
                    var result = LiveObjectInspector.ReadMember(target, member.Name, ctx.Roots);
                    CheckNotBlocked(result);
                    return result;
                }

            case CompNode comp:
                {
                    var target = EvaluateNode(comp.Target, ctx, scope);
                    if (target is null)
                    {
                        if (comp.NullConditional)
                            return null;
                        throw new LinkTransportException(
                            LinkErrorCodes.InvalidParams,
                            $"Cannot select component '{comp.TypeName}' on null.");
                    }

                    CheckNotBlocked(target);
                    var result = LiveObjectInspector.ResolveComponent(target, comp.TypeName, ctx.Roots);
                    CheckNotBlocked(result);
                    return result;
                }

            case IndexNode idx:
                {
                    var target = EvaluateNode(idx.Target, ctx, scope);
                    if (target is null)
                        throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Cannot index null.");

                    CheckNotBlocked(target);

                    object? indexVal;
                    if (idx.IndexExpr is IdentNode identIdx && (scope is null || !scope.TryLookup(identIdx.Name, out _)))
                    {
                        indexVal = identIdx.Name;
                    }
                    else
                    {
                        indexVal = EvaluateNode(idx.IndexExpr, ctx, scope);
                        CheckNotBlocked(indexVal);
                    }

                    var result = LiveObjectInspector.ApplyIndex(target, indexVal, ctx.Roots);
                    CheckNotBlocked(result);
                    return result;
                }

            case CallNode call:
                return EvaluateCall(call, ctx, scope);

            case UnaryNode unary:
                {
                    var operand = EvaluateNode(unary.Operand, ctx, scope);
                    return unary.Op switch
                    {
                        TokenKind.Bang => !ToBool(operand),
                        TokenKind.Minus => Negate(operand),
                        _ => throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unsupported unary operator '{unary.Op}'."),
                    };
                }

            case BinaryNode binary:
                return EvaluateBinary(binary, ctx, scope);

            default:
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Unsupported expression node.");
        }
    }

    private static object? EvaluateStaticChain(StaticChainNode chain, EvalContext ctx)
    {
        var resolveType = ctx.Roots.ResolveType ?? LiveTypeResolver.ResolveType;
        Type? resolvedType = null;
        var memberStart = chain.Parts.Count;

        for (var end = chain.Parts.Count; end >= 1; end--)
        {
            var candidate = string.Join(".", chain.Parts.Take(end));
            var t = resolveType(candidate);
            if (t is not null)
            {
                resolvedType = t;
                memberStart = end;
                break;
            }
        }

        if (resolvedType is null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Static type '{string.Join(".", chain.Parts)}' not found in loaded assemblies.");
        }

        if (IsBlockedType(resolvedType))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unsafe or blocked type '{LiveTypeResolver.FormatTypeName(resolvedType)}' is not allowed in read-only eval.");
        }

        object? current = new StaticTypeTarget(resolvedType);
        for (var i = memberStart; i < chain.Parts.Count; i++)
        {
            if (current is null)
                return null;

            current = LiveObjectInspector.ReadMember(current, chain.Parts[i], ctx.Roots);
            CheckNotBlocked(current);
        }

        return current;
    }

    private static object? EvaluateCall(CallNode call, EvalContext ctx, EvalScope? scope)
    {
        var target = EvaluateNode(call.Target, ctx, scope);
        if (target is null)
        {
            if (call.NullConditional)
                return null;
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Cannot invoke '{call.MethodName}()' on null.");
        }

        CheckNotBlocked(target);

        // Built-in safe LINQ-like operators on collections (excluding string).
        if (target is IEnumerable enumerable and not string
            && TryEvaluateCollectionOperator(enumerable, call.MethodName, call.Args, ctx, scope, out var opResult))
        {
            CheckNotBlocked(opResult);
            return opResult;
        }

        // Reject lambdas on arbitrary reflected methods.
        var evaluatedArgs = new object?[call.Args.Count];
        for (var i = 0; i < call.Args.Count; i++)
        {
            if (call.Args[i] is LambdaNode)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Method '{call.MethodName}' does not support lambda predicates.");
            }

            evaluatedArgs[i] = EvaluateNode(call.Args[i], ctx, scope);
        }

        var isStatic = target is StaticTypeTarget;
        var targetType = target is StaticTypeTarget st ? st.Type : target.GetType();
        var instance = isStatic ? null : target;

        if (IsBlockedType(targetType))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unsafe or blocked type '{LiveTypeResolver.FormatTypeName(targetType)}' is not allowed in read-only eval.");
        }

        var method = FindMatchingMethod(targetType, call.MethodName, evaluatedArgs, isStatic)
            ?? throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Method '{call.MethodName}' with {evaluatedArgs.Length} argument(s) not found on '{LiveTypeResolver.FormatTypeName(targetType)}'.");

        ValidateReadOnlyMethod(method, evaluatedArgs.Length);

        try
        {
            var result = method.Invoke(instance, evaluatedArgs);
            CheckNotBlocked(result);
            return result;
        }
        catch (TargetInvocationException ex)
        {
            var inner = ex.InnerException ?? ex;
            throw new LinkTransportException(
                LinkErrorCodes.InternalError,
                $"Method '{call.MethodName}' threw {inner.GetType().Name}: {inner.Message}");
        }
    }

    private static bool TryEvaluateCollectionOperator(
        IEnumerable enumerable,
        string methodName,
        IReadOnlyList<ExprNode> args,
        EvalContext ctx,
        EvalScope? scope,
        out object? result)
    {
        var op = methodName.ToLowerInvariant();

        switch (op)
        {
            case "count":
                if (args.Count == 0)
                {
                    if (enumerable is ICollection col)
                    {
                        result = col.Count;
                        return true;
                    }

                    var c = 0;
                    foreach (var _ in IterateBounded(enumerable, ctx))
                        c++;
                    result = c;
                    return true;
                }

                if (args.Count == 1)
                {
                    var pred = ExpectLambda(args[0], "Count");
                    var c = 0;
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        if (ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                            c++;
                    }
                    result = c;
                    return true;
                }
                break;

            case "any":
                if (args.Count == 0)
                {
                    foreach (var _ in IterateBounded(enumerable, ctx))
                    {
                        result = true;
                        return true;
                    }
                    result = false;
                    return true;
                }

                if (args.Count == 1)
                {
                    var pred = ExpectLambda(args[0], "Any");
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        if (ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                        {
                            result = true;
                            return true;
                        }
                    }
                    result = false;
                    return true;
                }
                break;

            case "all":
                if (args.Count == 1)
                {
                    var pred = ExpectLambda(args[0], "All");
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        if (!ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                        {
                            result = false;
                            return true;
                        }
                    }
                    result = true;
                    return true;
                }
                break;

            case "first":
            case "firstordefault":
                {
                    var allowDefault = op == "firstordefault";
                    LambdaNode? pred = args.Count == 1 ? ExpectLambda(args[0], methodName) : null;
                    if (args.Count <= 1)
                    {
                        foreach (var item in IterateBounded(enumerable, ctx))
                        {
                            if (pred is null || ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                            {
                                CheckNotBlocked(item);
                                result = item;
                                return true;
                            }
                        }

                        if (allowDefault)
                        {
                            result = null;
                            return true;
                        }

                        throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Sequence contains no matching element.");
                    }
                    break;
                }

            case "last":
            case "lastordefault":
                {
                    var allowDefault = op == "lastordefault";
                    LambdaNode? pred = args.Count == 1 ? ExpectLambda(args[0], methodName) : null;
                    if (args.Count <= 1)
                    {
                        var found = false;
                        object? last = null;
                        foreach (var item in IterateBounded(enumerable, ctx))
                        {
                            if (pred is null || ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                            {
                                last = item;
                                found = true;
                            }
                        }

                        if (found || allowDefault)
                        {
                            CheckNotBlocked(last);
                            result = last;
                            return true;
                        }

                        throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Sequence contains no matching element.");
                    }
                    break;
                }

            case "where":
                if (args.Count == 1)
                {
                    var pred = ExpectLambda(args[0], "Where");
                    var matched = new List<object?>();
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        if (ToBool(EvaluateNode(pred.Body, ctx, new EvalScope(pred.ParamName, item, scope))))
                        {
                            CheckNotBlocked(item);
                            matched.Add(item);
                        }
                    }
                    result = matched;
                    return true;
                }
                break;

            case "select":
                if (args.Count == 1)
                {
                    var proj = ExpectLambda(args[0], "Select");
                    var projected = new List<object?>();
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        var projectedItem = EvaluateNode(proj.Body, ctx, new EvalScope(proj.ParamName, item, scope));
                        CheckNotBlocked(projectedItem);
                        projected.Add(projectedItem);
                    }
                    result = projected;
                    return true;
                }
                break;

            case "take":
                if (args.Count == 1)
                {
                    var count = EvaluateIntArg(args[0], "Take", ctx, scope);
                    var taken = new List<object?>();
                    if (count > 0)
                    {
                        foreach (var item in IterateBounded(enumerable, ctx))
                        {
                            CheckNotBlocked(item);
                            taken.Add(item);
                            if (taken.Count >= count)
                                break;
                        }
                    }
                    result = taken;
                    return true;
                }
                break;

            case "skip":
                if (args.Count == 1)
                {
                    var count = Math.Max(0, EvaluateIntArg(args[0], "Skip", ctx, scope));
                    var remaining = new List<object?>();
                    var i = 0;
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        if (i++ >= count)
                        {
                            CheckNotBlocked(item);
                            remaining.Add(item);
                        }
                    }
                    result = remaining;
                    return true;
                }
                break;

            case "sum":
            case "min":
            case "max":
                if (args.Count <= 1)
                {
                    LambdaNode? selector = args.Count == 1 ? ExpectLambda(args[0], methodName) : null;
                    double acc = op == "min" ? double.PositiveInfinity : op == "max" ? double.NegativeInfinity : 0.0;
                    var hasAny = false;
                    foreach (var item in IterateBounded(enumerable, ctx))
                    {
                        var val = selector is null
                            ? item
                            : EvaluateNode(selector.Body, ctx, new EvalScope(selector.ParamName, item, scope));
                        if (!TryToDouble(val, out var d))
                            continue;
                        hasAny = true;
                        acc = op switch
                        {
                            "sum" => acc + d,
                            "min" => Math.Min(acc, d),
                            "max" => Math.Max(acc, d),
                            _ => acc,
                        };
                    }
                    result = hasAny ? acc : (op == "sum" ? 0.0 : null);
                    return true;
                }
                break;
        }

        result = null;
        return false;
    }

    private static IEnumerable<object?> IterateBounded(IEnumerable enumerable, EvalContext ctx)
    {
        var count = 0;
        foreach (var item in enumerable)
        {
            ctx.CheckBudget();
            if (++count > MaxCollectionIterations)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.Timeout,
                    $"Collection iteration exceeded safe cap ({MaxCollectionIterations} items).");
            }

            yield return item;
        }
    }

    private static LambdaNode ExpectLambda(ExprNode node, string opName)
    {
        if (node is LambdaNode lambda)
            return lambda;

        // Allow shorthand predicate/selector without explicit `x =>` by binding implicit `_`.
        return new LambdaNode("_", node);
    }

    private static int EvaluateIntArg(ExprNode arg, string opName, EvalContext ctx, EvalScope? scope)
    {
        var raw = EvaluateNode(arg, ctx, scope);
        if (raw is null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"'{opName}' requires an integer argument (got null).");
        }

        try
        {
            return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"'{opName}' requires an integer argument (got '{raw}'): {ex.Message}");
        }
    }

    private static MethodInfo? FindMatchingMethod(Type type, string name, object?[] args, bool isStatic)
    {
        var flags = (isStatic ? BindingFlags.Static | BindingFlags.FlattenHierarchy : BindingFlags.Instance)
            | BindingFlags.Public;

        MethodInfo? fallbackCaseInsensitive = null;
        foreach (var m in type.GetMethods(flags))
        {
            if (m.IsGenericMethodDefinition)
                continue;

            var exact = string.Equals(m.Name, name, StringComparison.Ordinal);
            if (!exact && !string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;

            var parameters = m.GetParameters();
            if (parameters.Length != args.Length)
                continue;

            var compatible = true;
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg is null)
                {
                    if (parameters[i].ParameterType.IsValueType
                        && Nullable.GetUnderlyingType(parameters[i].ParameterType) is null)
                    {
                        compatible = false;
                        break;
                    }
                }
                else if (!parameters[i].ParameterType.IsInstanceOfType(arg))
                {
                    compatible = false;
                    break;
                }
            }

            if (!compatible)
                continue;

            if (exact)
                return m;

            fallbackCaseInsensitive ??= m;
        }

        return fallbackCaseInsensitive;
    }

    private static object? EvaluateBinary(BinaryNode binary, EvalContext ctx, EvalScope? scope)
    {
        if (binary.Op == TokenKind.AndAnd)
            return ToBool(EvaluateNode(binary.Left, ctx, scope)) && ToBool(EvaluateNode(binary.Right, ctx, scope));

        if (binary.Op == TokenKind.OrOr)
            return ToBool(EvaluateNode(binary.Left, ctx, scope)) || ToBool(EvaluateNode(binary.Right, ctx, scope));

        var left = EvaluateNode(binary.Left, ctx, scope);
        var right = EvaluateNode(binary.Right, ctx, scope);

        return binary.Op switch
        {
            TokenKind.EqEq => AreEqual(left, right),
            TokenKind.NotEq => !AreEqual(left, right),
            TokenKind.Lt => Compare(left, right) < 0,
            TokenKind.LtEq => Compare(left, right) <= 0,
            TokenKind.Gt => Compare(left, right) > 0,
            TokenKind.GtEq => Compare(left, right) >= 0,
            TokenKind.Plus => Add(left, right),
            TokenKind.Minus => Arithmetic(left, right, (a, b) => a - b),
            TokenKind.Star => Arithmetic(left, right, (a, b) => a * b),
            TokenKind.Slash => Arithmetic(left, right, (a, b) => b == 0 ? throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Division by zero.") : a / b),
            TokenKind.Percent => Arithmetic(left, right, (a, b) => b == 0 ? throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Modulo by zero.") : a % b),
            _ => throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unsupported operator '{binary.Op}'."),
        };
    }

    private static void CheckNotBlocked(object? value)
    {
        if (value is null)
            return;

        var type = value is StaticTypeTarget st ? st.Type : value.GetType();
        if (IsBlockedType(type))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unsafe or blocked type '{LiveTypeResolver.FormatTypeName(type)}' is not allowed in read-only eval.");
        }
    }

    private static bool ToBool(object? value) => value switch
    {
        null => false,
        bool b => b,
        int i => i != 0,
        long l => l != 0,
        float f => f != 0f,
        double d => d != 0.0,
        string s => s.Length > 0,
        _ => true,
    };

    private static bool TryToDouble(object? value, out double result)
    {
        switch (value)
        {
            case byte v: result = v; return true;
            case sbyte v: result = v; return true;
            case short v: result = v; return true;
            case ushort v: result = v; return true;
            case int v: result = v; return true;
            case uint v: result = v; return true;
            case long v: result = v; return true;
            case ulong v: result = v; return true;
            case float v: result = v; return true;
            case double v: result = v; return true;
            case decimal v: result = (double)v; return true;
            default: result = 0; return false;
        }
    }

    private static bool AreEqual(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;
        if (TryToDouble(left, out var ld) && TryToDouble(right, out var rd))
            return Math.Abs(ld - rd) <= 1e-9;
        if (left is Enum le && right is string rs)
            return string.Equals(le.ToString(), rs, StringComparison.OrdinalIgnoreCase);
        if (right is Enum re && left is string ls)
            return string.Equals(re.ToString(), ls, StringComparison.OrdinalIgnoreCase);
        return Equals(left, right);
    }

    private static int Compare(object? left, object? right)
    {
        if (TryToDouble(left, out var ld) && TryToDouble(right, out var rd))
            return ld.CompareTo(rd);
        if (left is string ls && right is string rs)
            return string.Compare(ls, rs, StringComparison.Ordinal);
        if (left is IComparable cmp && right is not null && left.GetType() == right.GetType())
            return cmp.CompareTo(right);

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Cannot compare '{left?.GetType().Name ?? "null"}' and '{right?.GetType().Name ?? "null"}'.");
    }

    private static object Add(object? left, object? right)
    {
        if (left is string || right is string)
            return string.Concat(left, right);

        return Arithmetic(left, right, (a, b) => a + b);
    }

    private static object Arithmetic(object? left, object? right, Func<double, double, double> op)
    {
        if (TryToDouble(left, out var ld) && TryToDouble(right, out var rd))
            return op(ld, rd);

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Arithmetic operator requires numeric operands (got '{left?.GetType().Name ?? "null"}' and '{right?.GetType().Name ?? "null"}').");
    }

    private static object Negate(object? value)
    {
        if (value is int i)
            return -i;
        if (value is long l)
            return -l;
        if (TryToDouble(value, out var d))
            return -d;

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"Unary '-' requires a numeric operand (got '{value?.GetType().Name ?? "null"}').");
    }
}
