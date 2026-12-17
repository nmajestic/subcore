using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Subcore.Link;

public static partial class LiveObjectInspector
{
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

    internal static bool TryReadInstanceMember(object instance, Type type, string name, out object? value)
    {
        const BindingFlags pubFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        const BindingFlags nonPubFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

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

    private static object RequirePlayingRoot(object? value, string rootName) =>
        value ?? throw new LinkTransportException(
            LinkErrorCodes.NotPlaying,
            $"Root '{rootName}' is unavailable because no game/map is currently active.");
}
