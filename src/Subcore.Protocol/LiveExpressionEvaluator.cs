using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Link;

public static partial class LiveExpressionEvaluator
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
}
