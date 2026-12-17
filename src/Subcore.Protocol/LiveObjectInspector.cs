using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Link;

// Pure BCL so unit tests can exercise all caps and traversal rules without launching RimWorld.
public static partial class LiveObjectInspector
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

    public static JsonElement EnforceMaxBytes(JsonObject envelope, string payloadKey, int maxBytes)
    {
        var clampedMax = Math.Clamp(maxBytes, MinMaxBytes, HardMaxBytes);

        if (MeasureUtf8Bytes(envelope) <= clampedMax)
            return ParseElement(envelope);

        envelope["truncated"] = true;
        var extraLeftOut = 0;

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

        var minimal = new JsonObject
        {
            ["truncated"] = true,
            ["left_out"] = GetIntNode(envelope, "left_out") + (isArrayPayload ? 0 : 1),
        };
        if (isArrayPayload)
            minimal[payloadKey] = new JsonArray();

        return ParseElement(minimal);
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
            if (obj["$items"] is JsonArray wrappedItems && wrappedItems.Count > 0)
            {
                wrappedItems.RemoveAt(wrappedItems.Count - 1);
                var prev = GetIntNode(obj, "$left_out");
                obj["$left_out"] = prev + 1;
                extraLeftOut++;
                return true;
            }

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
