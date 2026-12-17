using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Evals;

/// <summary>
/// Checks that a Harmony postfix turns every original result <c>x</c> into <c>max(x, 1)</c> by running its
/// syntax tree on sample values. The compiled patch cannot be run, because the game's reference assemblies
/// have no method bodies.
/// </summary>
/// <remarks>
/// Conditions that depend on the game (for example <c>__instance.def.useHitPoints</c>) are tried as true and
/// as false, and the clamp must hold for one fixed choice. Numbers that depend on the game (for example
/// <c>__instance.MaxHitPoints</c>) are assumed to be large.
/// </remarks>
public static class ClampPostfixChecker
{
    private const int MaxUnknownConditions = 8;
    private const int MaxCallDepth = 8;
    private const long LargeGameValue = 1_000_000;

    private static readonly long[] IntegerSamples = [-5, 0, 1, 2, 50, 5_000];
    private static readonly double[] FloatSamples = [-5, 0, 0.5, 1, 1.5, 50, 5_000];

    public static (bool Ok, string Detail) Check(MethodDeclarationSyntax postfix)
    {
        ArgumentNullException.ThrowIfNull(postfix);

        var parameters = postfix.ParameterList.Parameters;
        var returnsValue = postfix.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };
        var resultParam = returnsValue
            ? parameters.FirstOrDefault()
            : parameters.FirstOrDefault(p => p.Identifier.ValueText == "__result" && p.Modifiers.Any(SyntaxKind.RefKeyword));
        if (resultParam is null)
            return (false, "has no 'ref __result' parameter and does not return the new result.");

        var samples = IsIntegerType(resultParam.Type)
            ? IntegerSamples.Select(v => (object)v)
            : FloatSamples.Select(v => (object)v);
        var run = new Run(postfix, resultParam.Identifier.ValueText, returnsValue);
        return run.CheckAll([.. samples]);
    }

    private static bool IsIntegerType(TypeSyntax? type) =>
        type is PredefinedTypeSyntax pre
            && pre.Keyword.Kind() is SyntaxKind.IntKeyword or SyntaxKind.LongKeyword or SyntaxKind.ShortKeyword or SyntaxKind.ByteKeyword
        || type?.ToString() is "Int32" or "System.Int32" or "Int64" or "System.Int64";

    private static bool IsFloatType(TypeSyntax type) =>
        type is PredefinedTypeSyntax pre && pre.Keyword.Kind() is SyntaxKind.FloatKeyword or SyntaxKind.DoubleKeyword
        || type.ToString() is "Single" or "System.Single" or "Double" or "System.Double";

    private sealed class UnsupportedSyntaxException(string message) : Exception(message);

    /// <param name="Data">A <see cref="long"/>, <see cref="double"/> or <see cref="bool"/>, or null when only the game knows it.</param>
    /// <param name="FromResult">Whether the value was computed from the patched method's result.</param>
    /// <param name="FromGame">Whether the value depends on game state.</param>
    private readonly record struct Value(object? Data, bool FromResult = false, bool FromGame = false)
    {
        public static Value Game(bool fromResult = false) => new(null, fromResult, FromGame: true);
    }

    private enum Flow
    {
        Next,
        Return,
    }

    private sealed class Frame(MethodDeclarationSyntax method)
    {
        public MethodDeclarationSyntax Method { get; } = method;
        public Dictionary<string, Value> Variables { get; } = new(StringComparer.Ordinal);
        public Value Returned { get; set; } = Value.Game();
    }

    private sealed class Run(MethodDeclarationSyntax postfix, string resultName, bool returnsValue)
    {
        private readonly List<string> _unknownConditions = [];
        private readonly Dictionary<string, bool> _assumed = new(StringComparer.Ordinal);
        private int _depth;

        public (bool Ok, string Detail) CheckAll(IReadOnlyList<object> samples)
        {
            string? firstFailure = null;
            var mask = 0;
            while (mask < 1 << _unknownConditions.Count)
            {
                _assumed.Clear();
                for (var i = 0; i < _unknownConditions.Count; i++)
                    _assumed[_unknownConditions[i]] = (mask & (1 << i)) == 0;

                // New conditions found on the way start out as true, so the masks tried before stay covered.
                var failure = FirstFailure(samples);
                if (failure is null)
                    return (true, "clamps the result to at least 1.");

                firstFailure ??= failure;
                if (_unknownConditions.Count > MaxUnknownConditions)
                    return (false, "depends on too many game conditions to check.");
                mask++;
            }

            return (false, firstFailure ?? "could not be checked.");
        }

        private string? FirstFailure(IReadOnlyList<object> samples)
        {
            foreach (var sample in samples)
            {
                try
                {
                    var frame = new Frame(postfix);
                    foreach (var parameter in postfix.ParameterList.Parameters)
                        frame.Variables[parameter.Identifier.ValueText] = Value.Game();
                    frame.Variables[resultName] = new Value(sample, FromResult: true);

                    Invoke(frame);
                    var final = returnsValue ? frame.Returned : frame.Variables[resultName];
                    if (final.Data is null or bool)
                        return "sets the result to a value only the game knows.";

                    var original = ToDouble(sample);
                    var expected = Math.Max(original, 1);
                    var actual = ToDouble(final.Data);
                    if (Math.Abs(actual - expected) > 1e-6)
                        return $"turns {Format(original)} into {Format(actual)} (expected {Format(expected)}).";
                }
                catch (UnsupportedSyntaxException ex)
                {
                    return ex.Message;
                }
            }

            return null;
        }

        private static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);

        private void Invoke(Frame frame)
        {
            if (++_depth > MaxCallDepth)
                throw new UnsupportedSyntaxException("calls itself too deeply to check.");

            try
            {
                if (frame.Method.ExpressionBody is { } arrow)
                    frame.Returned = Evaluate(arrow.Expression, frame);
                else if (frame.Method.Body is { } body)
                    Execute(body, frame);
            }
            finally
            {
                _depth--;
            }
        }

        private Flow Execute(StatementSyntax statement, Frame frame)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    foreach (var inner in block.Statements)
                    {
                        if (Execute(inner, frame) == Flow.Return)
                            return Flow.Return;
                    }

                    return Flow.Next;

                case LocalDeclarationStatementSyntax local:
                    foreach (var variable in local.Declaration.Variables)
                    {
                        var value = variable.Initializer is { } init ? Evaluate(init.Value, frame) : Value.Game();
                        frame.Variables[variable.Identifier.ValueText] = Convert(value, local.Declaration.Type);
                    }

                    return Flow.Next;

                case ExpressionStatementSyntax expression:
                    Evaluate(expression.Expression, frame);
                    return Flow.Next;

                case IfStatementSyntax branch:
                    if (IsTrue(branch.Condition, frame))
                        return Execute(branch.Statement, frame);
                    return branch.Else is { } otherwise ? Execute(otherwise.Statement, frame) : Flow.Next;

                case ReturnStatementSyntax ret:
                    if (ret.Expression is not null)
                        frame.Returned = Evaluate(ret.Expression, frame);
                    return Flow.Return;

                case TryStatementSyntax attempt:
                    var flow = Execute(attempt.Block, frame);
                    if (attempt.Finally is { } last)
                        Execute(last.Block, frame);
                    return flow;

                case EmptyStatementSyntax or LocalFunctionStatementSyntax:
                    return Flow.Next;

                default:
                    if (CanSkip(statement))
                        return Flow.Next;
                    throw new UnsupportedSyntaxException(
                        $"uses a {statement.Kind()} that this check cannot follow. Clamp the result with Mathf.Max or an if statement.");
            }
        }

        /// <summary>Loops and similar statements are skipped when they neither leave the method nor write a variable it uses.</summary>
        private static bool CanSkip(StatementSyntax statement) =>
            !statement.DescendantNodesAndSelf().Any(node => node switch
            {
                ReturnStatementSyntax or ThrowStatementSyntax or ThrowExpressionSyntax or GotoStatementSyntax => true,
                AssignmentExpressionSyntax assign => WritesVariable(assign.Left),
                PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } pre =>
                    WritesVariable(pre.Operand),
                PostfixUnaryExpressionSyntax post => WritesVariable(post.Operand),
                ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && WritesVariable(argument.Expression),
                RefExpressionSyntax => true,
                _ => false,
            });

        private static bool WritesVariable(ExpressionSyntax target) =>
            Unwrap(target) is IdentifierNameSyntax or TupleExpressionSyntax;

        private bool IsTrue(ExpressionSyntax condition, Frame frame)
        {
            var value = Evaluate(condition, frame);
            if (value.Data is bool known)
                return known;
            if (value.FromResult)
                throw new UnsupportedSyntaxException($"has a condition this check cannot follow: {condition}");

            var key = condition.ToString();
            if (_assumed.TryGetValue(key, out var assumed))
                return assumed;

            _unknownConditions.Add(key);
            _assumed[key] = true;
            return true;
        }

        private Value Evaluate(ExpressionSyntax expression, Frame frame)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax paren:
                    return Evaluate(paren.Expression, frame);

                case CheckedExpressionSyntax check:
                    return Evaluate(check.Expression, frame);

                case LiteralExpressionSyntax literal:
                    return new Value(ReadConstant(literal.Token.Value));

                case IdentifierNameSyntax id:
                    return frame.Variables.TryGetValue(id.Identifier.ValueText, out var variable)
                        ? variable
                        : ReadField(frame.Method.FirstAncestorOrSelf<TypeDeclarationSyntax>(), id.Identifier.ValueText, frame);

                case MemberAccessExpressionSyntax member:
                    return ReadMember(member, frame);

                case CastExpressionSyntax cast:
                    return Convert(Evaluate(cast.Expression, frame), cast.Type);

                case ConditionalExpressionSyntax conditional:
                    return Evaluate(IsTrue(conditional.Condition, frame) ? conditional.WhenTrue : conditional.WhenFalse, frame);

                case AssignmentExpressionSyntax assign:
                    return Assign(assign, frame);

                case PrefixUnaryExpressionSyntax prefix:
                    return EvaluatePrefix(prefix, frame);

                case PostfixUnaryExpressionSyntax postfixUnary:
                    var before = Evaluate(postfixUnary.Operand, frame);
                    if (postfixUnary.IsKind(SyntaxKind.PostIncrementExpression))
                        Store(postfixUnary.Operand, Arithmetic(SyntaxKind.AddExpression, before, new Value(1L)), frame);
                    else if (postfixUnary.IsKind(SyntaxKind.PostDecrementExpression))
                        Store(postfixUnary.Operand, Arithmetic(SyntaxKind.SubtractExpression, before, new Value(1L)), frame);
                    return before;

                case BinaryExpressionSyntax binary:
                    return EvaluateBinary(binary, frame);

                case IsPatternExpressionSyntax isPattern:
                    var subject = Evaluate(isPattern.Expression, frame);
                    return Matches(subject, isPattern.Pattern, frame) is { } matched
                        ? new Value(matched, subject.FromResult)
                        : Value.Game(subject.FromResult);

                case SwitchExpressionSyntax choice:
                    return EvaluateSwitch(choice, frame);

                case InvocationExpressionSyntax call:
                    return Call(call, frame);

                default:
                    return Value.Game(DependsOnResult(expression, frame));
            }
        }

        private Value EvaluatePrefix(PrefixUnaryExpressionSyntax prefix, Frame frame)
        {
            switch (prefix.Kind())
            {
                case SyntaxKind.LogicalNotExpression:
                    return new Value(!IsTrue(prefix.Operand, frame));
                case SyntaxKind.UnaryPlusExpression:
                    return Evaluate(prefix.Operand, frame);
                case SyntaxKind.UnaryMinusExpression:
                    return Arithmetic(SyntaxKind.SubtractExpression, new Value(0L), Evaluate(prefix.Operand, frame));
                case SyntaxKind.PreIncrementExpression:
                case SyntaxKind.PreDecrementExpression:
                    var kind = prefix.IsKind(SyntaxKind.PreIncrementExpression)
                        ? SyntaxKind.AddExpression
                        : SyntaxKind.SubtractExpression;
                    return Store(prefix.Operand, Arithmetic(kind, Evaluate(prefix.Operand, frame), new Value(1L)), frame);
                default:
                    return Value.Game(DependsOnResult(prefix, frame));
            }
        }

        private Value EvaluateBinary(BinaryExpressionSyntax binary, Frame frame)
        {
            switch (binary.Kind())
            {
                case SyntaxKind.LogicalAndExpression:
                    return new Value(IsTrue(binary.Left, frame) && IsTrue(binary.Right, frame));
                case SyntaxKind.LogicalOrExpression:
                    return new Value(IsTrue(binary.Left, frame) || IsTrue(binary.Right, frame));
                case SyntaxKind.AddExpression:
                case SyntaxKind.SubtractExpression:
                case SyntaxKind.MultiplyExpression:
                case SyntaxKind.DivideExpression:
                case SyntaxKind.ModuloExpression:
                    return Arithmetic(binary.Kind(), Evaluate(binary.Left, frame), Evaluate(binary.Right, frame));
                case SyntaxKind.LessThanExpression:
                case SyntaxKind.LessThanOrEqualExpression:
                case SyntaxKind.GreaterThanExpression:
                case SyntaxKind.GreaterThanOrEqualExpression:
                case SyntaxKind.EqualsExpression:
                case SyntaxKind.NotEqualsExpression:
                    return Compare(binary.Kind(), Evaluate(binary.Left, frame), Evaluate(binary.Right, frame));
                default:
                    return Value.Game(DependsOnResult(binary, frame));
            }
        }

        private Value EvaluateSwitch(SwitchExpressionSyntax choice, Frame frame)
        {
            var subject = Evaluate(choice.GoverningExpression, frame);
            foreach (var arm in choice.Arms)
            {
                if (Matches(subject, arm.Pattern, frame) is not { } matched)
                    throw new UnsupportedSyntaxException($"has a switch this check cannot follow: {arm.Pattern}");
                if (matched && (arm.WhenClause is null || IsTrue(arm.WhenClause.Condition, frame)))
                    return Evaluate(arm.Expression, frame);
            }

            throw new UnsupportedSyntaxException("has a switch without a matching case.");
        }

        private bool? Matches(Value subject, PatternSyntax pattern, Frame frame)
        {
            switch (pattern)
            {
                case DiscardPatternSyntax:
                    return true;
                case VarPatternSyntax { Designation: SingleVariableDesignationSyntax name }:
                    frame.Variables[name.Identifier.ValueText] = subject;
                    return true;
                case ParenthesizedPatternSyntax paren:
                    return Matches(subject, paren.Pattern, frame);
                case UnaryPatternSyntax not:
                    return !Matches(subject, not.Pattern, frame);
                case BinaryPatternSyntax both:
                    var left = Matches(subject, both.Left, frame);
                    var right = Matches(subject, both.Right, frame);
                    return both.IsKind(SyntaxKind.AndPattern) ? left & right : left | right;
                case ConstantPatternSyntax constant:
                    return Compare(SyntaxKind.EqualsExpression, subject, Evaluate(constant.Expression, frame)).Data as bool?;
                case RelationalPatternSyntax relational:
                    var kind = relational.OperatorToken.Kind() switch
                    {
                        SyntaxKind.LessThanToken => SyntaxKind.LessThanExpression,
                        SyntaxKind.LessThanEqualsToken => SyntaxKind.LessThanOrEqualExpression,
                        SyntaxKind.GreaterThanToken => SyntaxKind.GreaterThanExpression,
                        _ => SyntaxKind.GreaterThanOrEqualExpression,
                    };
                    return Compare(kind, subject, Evaluate(relational.Expression, frame)).Data as bool?;
                default:
                    return null;
            }
        }

        private Value Assign(AssignmentExpressionSyntax assign, Frame frame)
        {
            var value = Evaluate(assign.Right, frame);
            var kind = assign.Kind() switch
            {
                SyntaxKind.SimpleAssignmentExpression => SyntaxKind.None,
                SyntaxKind.AddAssignmentExpression => SyntaxKind.AddExpression,
                SyntaxKind.SubtractAssignmentExpression => SyntaxKind.SubtractExpression,
                SyntaxKind.MultiplyAssignmentExpression => SyntaxKind.MultiplyExpression,
                SyntaxKind.DivideAssignmentExpression => SyntaxKind.DivideExpression,
                SyntaxKind.ModuloAssignmentExpression => SyntaxKind.ModuloExpression,
                _ => SyntaxKind.UnknownAccessorDeclaration,
            };
            if (kind == SyntaxKind.UnknownAccessorDeclaration)
                value = Value.Game(DependsOnResult(assign, frame));
            else if (kind != SyntaxKind.None)
                value = Arithmetic(kind, Evaluate(assign.Left, frame), value);

            return Store(assign.Left, value, frame);
        }

        private static Value Store(ExpressionSyntax target, Value value, Frame frame)
        {
            target = Unwrap(target);
            if (target is TupleExpressionSyntax)
                throw new UnsupportedSyntaxException("assigns a tuple, which this check cannot follow.");

            if (target is IdentifierNameSyntax id && frame.Variables.TryGetValue(id.Identifier.ValueText, out var previous))
            {
                // An integer variable stays an integer, such as after 'x *= 0.5f' on a cast-free compound assignment.
                if (previous.Data is long && value.Data is double number)
                    value = value with { Data = (long)number };
                frame.Variables[id.Identifier.ValueText] = value;
            }

            return value;
        }

        private Value Call(InvocationExpressionSyntax call, Frame frame)
        {
            var (receiver, name) = call.Expression switch
            {
                IdentifierNameSyntax id => (null, id.Identifier.ValueText),
                MemberAccessExpressionSyntax member => (member.Expression.ToString(), member.Name.Identifier.ValueText),
                _ => (string.Empty, string.Empty),
            };
            var arguments = call.ArgumentList.Arguments;

            if (FindHelper(receiver, name, arguments.Count, frame) is { } helper)
                return CallHelper(helper, arguments, frame);

            var values = arguments.Select(a => Evaluate(a.Expression, frame)).ToList();
            if ((receiver is null || receiver.Split('.', ':')[^1] is "Math" or "Mathf" or "MathF" or "GenMath")
                && EvaluateMath(name, values) is { } math)
            {
                return math;
            }

            foreach (var argument in arguments)
            {
                if (argument.RefKindKeyword.IsKind(SyntaxKind.None) || argument.RefKindKeyword.IsKind(SyntaxKind.InKeyword))
                    continue;
                if (Unwrap(argument.Expression) is IdentifierNameSyntax written && frame.Variables.ContainsKey(written.Identifier.ValueText))
                    frame.Variables[written.Identifier.ValueText] = Value.Game();
                else if (argument.Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax declared })
                    frame.Variables[declared.Identifier.ValueText] = Value.Game();
            }

            return Value.Game(DependsOnResult(call, frame) || values.Any(v => v.FromResult));
        }

        private static MethodDeclarationSyntax? FindHelper(string? receiver, string name, int argumentCount, Frame frame)
        {
            var type = frame.Method.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (type is null || (receiver is not null && receiver.Split('.')[^1] != type.Identifier.ValueText))
                return null;

            var candidates = type.Members.OfType<MethodDeclarationSyntax>()
                .Where(m => m.Identifier.ValueText == name
                    && m.ParameterList.Parameters.Count == argumentCount
                    && m.Modifiers.Any(SyntaxKind.StaticKeyword))
                .ToList();
            return candidates.Count == 1 ? candidates[0] : null;
        }

        private Value CallHelper(MethodDeclarationSyntax helper, SeparatedSyntaxList<ArgumentSyntax> arguments, Frame caller)
        {
            var frame = new Frame(helper);
            var parameters = helper.ParameterList.Parameters;
            for (var i = 0; i < arguments.Count; i++)
            {
                var value = arguments[i].Expression is DeclarationExpressionSyntax ? Value.Game() : Evaluate(arguments[i].Expression, caller);
                frame.Variables[ParameterFor(i)] = value;
            }

            Invoke(frame);

            for (var i = 0; i < arguments.Count; i++)
            {
                if (arguments[i].RefKindKeyword.IsKind(SyntaxKind.None))
                    continue;
                var value = frame.Variables[ParameterFor(i)];
                if (arguments[i].Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax declared })
                    caller.Variables[declared.Identifier.ValueText] = value;
                else
                    Store(arguments[i].Expression, value, caller);
            }

            return Convert(frame.Returned, helper.ReturnType);

            string ParameterFor(int index) =>
                arguments[index].NameColon?.Name.Identifier.ValueText ?? parameters[index].Identifier.ValueText;
        }

        private static Value? EvaluateMath(string name, List<Value> values)
        {
            if (values.Count == 0 || values.Any(v => v.Data is bool))
                return null;

            var fromResult = values.Any(v => v.FromResult);
            var fromGame = values.Any(v => v.FromGame);
            var numbers = values.Select(AsNumber).ToList();
            object? data = (name, numbers.Count) switch
            {
                ("Max", >= 2) => numbers.Aggregate((a, b) => ToDouble(a) >= ToDouble(b) ? a : b),
                ("Min", >= 2) => numbers.Aggregate((a, b) => ToDouble(a) <= ToDouble(b) ? a : b),
                ("Clamp", 3) => ToDouble(numbers[0]) < ToDouble(numbers[1]) ? numbers[1]
                    : ToDouble(numbers[0]) > ToDouble(numbers[2]) ? numbers[2]
                    : numbers[0],
                ("Abs", 1) => numbers[0] is long whole ? Math.Abs(whole) : Math.Abs(ToDouble(numbers[0])),
                ("RoundToInt", 1) => (long)Math.Round(ToDouble(numbers[0])),
                ("FloorToInt", 1) => (long)Math.Floor(ToDouble(numbers[0])),
                ("CeilToInt", 1) => (long)Math.Ceiling(ToDouble(numbers[0])),
                ("Round", 1) => Math.Round(ToDouble(numbers[0])),
                ("Floor", 1) => Math.Floor(ToDouble(numbers[0])),
                ("Ceil" or "Ceiling", 1) => Math.Ceiling(ToDouble(numbers[0])),
                _ => null,
            };
            if (data is null)
                return null;

            // Mixing int and float arguments picks the float overload.
            if (data is long number && numbers.Any(n => n is double))
                data = (double)number;
            return new Value(data, fromResult, fromGame);
        }

        private Value ReadMember(MemberAccessExpressionSyntax member, Frame frame)
        {
            var name = member.Name.Identifier.ValueText;
            var owner = member.Expression.ToString();
            var limit = (owner, name) switch
            {
                ("int" or "Int32" or "System.Int32", "MaxValue") => new Value((long)int.MaxValue),
                ("int" or "Int32" or "System.Int32", "MinValue") => new Value((long)int.MinValue),
                ("float" or "Single" or "System.Single", "MaxValue") => new Value((double)float.MaxValue),
                ("float" or "Single" or "System.Single", "MinValue") => new Value((double)float.MinValue),
                ("float" or "Mathf" or "UnityEngine.Mathf", "PositiveInfinity" or "Infinity") => new Value(double.PositiveInfinity),
                _ => default,
            };
            if (limit.Data is not null)
                return limit;

            var type = frame.Method.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            while (type is not null)
            {
                if (type.Identifier.ValueText == owner.Split('.')[^1])
                    return ReadField(type, name, frame);
                var sibling = type.Parent?.ChildNodes().OfType<TypeDeclarationSyntax>()
                    .FirstOrDefault(t => t.Identifier.ValueText == owner.Split('.')[^1]);
                if (sibling is not null)
                    return ReadField(sibling, name, frame);
                type = type.Parent as TypeDeclarationSyntax;
            }

            return Value.Game(DependsOnResult(member.Expression, frame));
        }

        private Value ReadField(TypeDeclarationSyntax? type, string name, Frame frame)
        {
            for (; type is not null; type = type.Parent as TypeDeclarationSyntax)
            {
                foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (!field.Modifiers.Any(SyntaxKind.ConstKeyword) && !field.Modifiers.Any(SyntaxKind.StaticKeyword))
                        continue;

                    var variable = field.Declaration.Variables.FirstOrDefault(v => v.Identifier.ValueText == name);
                    if (variable?.Initializer is null)
                        continue;

                    if (++_depth > MaxCallDepth)
                        throw new UnsupportedSyntaxException($"uses a constant this check cannot follow: {name}");
                    try
                    {
                        return Convert(Evaluate(variable.Initializer.Value, frame), field.Declaration.Type);
                    }
                    finally
                    {
                        _depth--;
                    }
                }
            }

            return Value.Game();
        }

        private static bool DependsOnResult(ExpressionSyntax expression, Frame frame) =>
            expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                .Any(id => frame.Variables.TryGetValue(id.Identifier.ValueText, out var value) && value.FromResult);

        private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax paren)
                expression = paren.Expression;
            return expression;
        }

        private static Value Convert(Value value, TypeSyntax type)
        {
            if (value.Data is double number && IsIntegerType(type))
                return value with { Data = (long)number };
            if (value.Data is long whole && IsFloatType(type))
                return value with { Data = (double)whole };
            return value;
        }

        private static Value Arithmetic(SyntaxKind kind, Value left, Value right)
        {
            var fromResult = left.FromResult || right.FromResult;
            var fromGame = left.FromGame || right.FromGame;
            if (left.Data is bool || right.Data is bool)
                return Value.Game(fromResult);

            var (a, b) = (AsNumber(left), AsNumber(right));
            if (a is long x && b is long y)
            {
                if (y == 0 && kind is SyntaxKind.DivideExpression or SyntaxKind.ModuloExpression)
                    throw new UnsupportedSyntaxException("divides by zero.");

                return new Value(
                    kind switch
                    {
                        SyntaxKind.AddExpression => x + y,
                        SyntaxKind.SubtractExpression => x - y,
                        SyntaxKind.MultiplyExpression => x * y,
                        SyntaxKind.DivideExpression => x / y,
                        _ => x % y,
                    },
                    fromResult,
                    fromGame);
            }

            var (p, q) = (ToDouble(a), ToDouble(b));
            return new Value(
                kind switch
                {
                    SyntaxKind.AddExpression => p + q,
                    SyntaxKind.SubtractExpression => p - q,
                    SyntaxKind.MultiplyExpression => p * q,
                    SyntaxKind.DivideExpression => p / q,
                    _ => p % q,
                },
                fromResult,
                fromGame);
        }

        private static Value Compare(SyntaxKind kind, Value left, Value right)
        {
            var fromResult = left.FromResult || right.FromResult;
            var fromGame = left.FromGame || right.FromGame;

            // Only a comparison with the result needs a concrete game value. Others are tried both ways.
            if (fromGame && !fromResult)
                return Value.Game();

            if (left.Data is bool a && right.Data is bool b)
            {
                return kind switch
                {
                    SyntaxKind.EqualsExpression => new Value(a == b, fromResult),
                    SyntaxKind.NotEqualsExpression => new Value(a != b, fromResult),
                    _ => Value.Game(fromResult),
                };
            }

            if (left.Data is bool || right.Data is bool)
                return Value.Game(fromResult);

            var (x, y) = (ToDouble(AsNumber(left)), ToDouble(AsNumber(right)));
            return new Value(
                kind switch
                {
                    SyntaxKind.LessThanExpression => x < y,
                    SyntaxKind.LessThanOrEqualExpression => x <= y,
                    SyntaxKind.GreaterThanExpression => x > y,
                    SyntaxKind.GreaterThanOrEqualExpression => x >= y,
                    SyntaxKind.EqualsExpression => x.Equals(y),
                    _ => !x.Equals(y),
                },
                fromResult,
                fromGame);
        }

        private static object AsNumber(Value value) =>
            value.Data
            ?? (value.FromResult
                ? throw new UnsupportedSyntaxException("passes the result through code this check cannot follow.")
                : LargeGameValue);
    }

    private static double ToDouble(object value) =>
        System.Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static object? ReadConstant(object? token) =>
        token switch
        {
            bool flag => flag,
            int or long or short or byte or uint => System.Convert.ToInt64(token, CultureInfo.InvariantCulture),
            float or double or decimal => System.Convert.ToDouble(token, CultureInfo.InvariantCulture),
            _ => null,
        };
}
