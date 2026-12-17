using System.Collections;
using System.Globalization;
using System.Reflection;

namespace Subcore.Link;

public static partial class LiveExpressionEvaluator
{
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

        if (target is IEnumerable enumerable and not string
            && TryEvaluateCollectionOperator(enumerable, call.MethodName, call.Args, ctx, scope, out var opResult))
        {
            CheckNotBlocked(opResult);
            return opResult;
        }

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

        throw new LinkTransportException(
            LinkErrorCodes.InvalidParams,
            $"'{opName}' requires a lambda argument (e.g. x => ...).");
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
