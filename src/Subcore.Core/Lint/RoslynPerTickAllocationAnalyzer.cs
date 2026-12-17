using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

internal static class RoslynPerTickAllocationAnalyzer
{
    private static readonly HashSet<string> TickMethodNames = new(StringComparer.Ordinal)
    {
        "Tick",
        "TickRare",
        "CompTick",
        "CompTickRare",
        "MapComponentTick",
        "GameComponentTick",
        "WorldComponentTick",
    };

    private static readonly HashSet<string> AllocationLinqMethods = new(StringComparer.Ordinal)
    {
        "Where",
        "Select",
        "ToList",
        "ToArray",
        "OrderBy",
        "OrderByDescending",
    };

    private static readonly HashSet<string> AllocationCollectionTypes = new(StringComparer.Ordinal)
    {
        "List",
        "HashSet",
        "Dictionary",
    };

    internal static void AnalyzePerTickAllocations(ParsedFile file, List<LintIssue> issues)
    {
        foreach (var method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var methodName = method.Identifier.ValueText;
            if (!TickMethodNames.Contains(methodName))
                continue;

            SyntaxNode? body = (SyntaxNode?)method.Body ?? method.ExpressionBody;
            if (body is null)
                continue;

            var stringIdentifiers = CollectStringIdentifiersInScope(method);

            foreach (var invocation in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!TryGetLinqMethodName(invocation, out _))
                    continue;

                // Report a chained LINQ pipeline once at the outermost LINQ invocation.
                if (IsInnerLinqChainCall(invocation))
                    continue;

                if (IsGuardedByHashIntervalTick(invocation, method))
                    continue;

                var chain = CollectLinqChainNames(invocation, out var firstNode);
                var chainLabel = string.Join("/", chain.Select(m => "." + m + "()"));
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "performance",
                    "per_tick_allocation",
                    $"Per-tick LINQ allocation ({chainLabel}) inside {methodName}().",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(firstNode),
                    "Guard with IsHashIntervalTick or replace LINQ with a reusable loop/buffer."));
            }

            foreach (var creation in body.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                var collectionType = TryGetAllocatedCollectionType(creation);
                if (collectionType is null)
                    continue;

                if (IsGuardedByHashIntervalTick(creation, method))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "performance",
                    "per_tick_allocation",
                    $"Per-tick 'new {collectionType}<>' allocation inside {methodName}().",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(creation),
                    $"Reuse a cached {collectionType} field (Clear before reuse) or guard with IsHashIntervalTick."));
            }

            foreach (var addExpr in body.DescendantNodes().OfType<BinaryExpressionSyntax>())
            {
                if (!addExpr.IsKind(SyntaxKind.AddExpression))
                    continue;

                // Report a '+' chain once at the outermost BinaryExpressionSyntax.
                if (addExpr.Parent is BinaryExpressionSyntax parentAdd && parentAdd.IsKind(SyntaxKind.AddExpression))
                    continue;

                if (!IsRuntimeStringConcatenation(addExpr, stringIdentifiers))
                    continue;

                if (IsGuardedByHashIntervalTick(addExpr, method))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "performance",
                    "per_tick_allocation",
                    $"Per-tick string concatenation inside {methodName}().",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(addExpr),
                    "Cache the string, use a StringBuilder, or guard with IsHashIntervalTick."));
            }

            foreach (var addAssign in body.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (!addAssign.IsKind(SyntaxKind.AddAssignmentExpression))
                    continue;

                if (!IsStringTypedExpression(addAssign.Left, stringIdentifiers)
                    && !IsStringTypedExpression(addAssign.Right, stringIdentifiers))
                {
                    continue;
                }

                if (IsGuardedByHashIntervalTick(addAssign, method))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "performance",
                    "per_tick_allocation",
                    $"Per-tick string concatenation ('+=') inside {methodName}().",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(addAssign),
                    "Use a reusable StringBuilder or guard with IsHashIntervalTick."));
            }

            foreach (var interpolated in body.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
            {
                if (!interpolated.Contents.OfType<InterpolationSyntax>().Any())
                    continue;

                if (interpolated.Ancestors().TakeWhile(a => a != body).OfType<InterpolatedStringExpressionSyntax>().Any())
                    continue;

                if (interpolated.Ancestors().TakeWhile(a => a != body).OfType<LocalDeclarationStatementSyntax>()
                    .Any(d => d.Modifiers.Any(SyntaxKind.ConstKeyword)))
                {
                    continue;
                }

                if (IsDirectOperandOfStringConcat(interpolated))
                    continue;

                if (IsGuardedByHashIntervalTick(interpolated, method))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "performance",
                    "per_tick_allocation",
                    $"Per-tick string interpolation inside {methodName}().",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(interpolated),
                    "Cache the string, use a StringBuilder, or guard with IsHashIntervalTick."));
            }
        }
    }

    private static bool IsDirectOperandOfStringConcat(InterpolatedStringExpressionSyntax interpolated)
    {
        SyntaxNode current = interpolated;
        while (current.Parent is ParenthesizedExpressionSyntax paren)
            current = paren;

        if (current.Parent is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
            return true;

        return current.Parent is AssignmentExpressionSyntax assign
            && assign.IsKind(SyntaxKind.AddAssignmentExpression)
            && assign.Right == current;
    }

    private static bool TryGetLinqMethodName(InvocationExpressionSyntax invocation, out string methodName)
    {
        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            var name = memberAccess.Name.Identifier.ValueText;
            if (AllocationLinqMethods.Contains(name))
            {
                methodName = name;
                return true;
            }
        }

        methodName = string.Empty;
        return false;
    }

    private static bool IsInnerLinqChainCall(InvocationExpressionSyntax invocation)
    {
        return invocation.Parent is MemberAccessExpressionSyntax parentAccess
            && parentAccess.Expression == invocation
            && parentAccess.Parent is InvocationExpressionSyntax parentInvocation
            && TryGetLinqMethodName(parentInvocation, out _);
    }

    private static List<string> CollectLinqChainNames(InvocationExpressionSyntax outermost, out SyntaxNode firstNode)
    {
        var names = new List<string>();
        SyntaxNode earliest = outermost;
        InvocationExpressionSyntax? current = outermost;

        while (current is not null && TryGetLinqMethodName(current, out var name))
        {
            names.Add(name);
            earliest = ((MemberAccessExpressionSyntax)current.Expression).Name;
            if (current.Expression is MemberAccessExpressionSyntax access
                && access.Expression is InvocationExpressionSyntax inner)
            {
                current = inner;
            }
            else
            {
                break;
            }
        }

        names.Reverse();
        firstNode = earliest;
        return names;
    }

    private static string? TryGetAllocatedCollectionType(BaseObjectCreationExpressionSyntax creation)
    {
        if (creation is ObjectCreationExpressionSyntax explicitCreation)
        {
            var simple = RoslynModSyntaxContext.ExtractSimpleTypeName(explicitCreation.Type);
            return AllocationCollectionTypes.Contains(simple) ? simple : null;
        }

        if (creation is ImplicitObjectCreationExpressionSyntax)
        {
            if (creation.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax varDecl } })
            {
                var simple = RoslynModSyntaxContext.ExtractSimpleTypeName(varDecl.Type);
                return AllocationCollectionTypes.Contains(simple) ? simple : null;
            }
        }

        return null;
    }

    private static HashSet<string> CollectStringIdentifiersInScope(MethodDeclarationSyntax method)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var param in method.ParameterList.Parameters)
        {
            if (param.Type is not null && IsStringTypeSyntax(param.Type))
                ids.Add(param.Identifier.ValueText);
        }

        foreach (var varDecl in method.DescendantNodes().OfType<VariableDeclarationSyntax>())
        {
            if (IsStringTypeSyntax(varDecl.Type))
            {
                foreach (var v in varDecl.Variables)
                    ids.Add(v.Identifier.ValueText);
            }
            else if (varDecl.Type.IsVar)
            {
                foreach (var v in varDecl.Variables)
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)
                        || v.Initializer?.Value is InterpolatedStringExpressionSyntax)
                    {
                        ids.Add(v.Identifier.ValueText);
                    }
                }
            }
        }

        if (method.Parent is TypeDeclarationSyntax enclosingType)
        {
            foreach (var field in enclosingType.Members.OfType<FieldDeclarationSyntax>())
            {
                if (IsStringTypeSyntax(field.Declaration.Type))
                {
                    foreach (var v in field.Declaration.Variables)
                        ids.Add(v.Identifier.ValueText);
                }
            }

            foreach (var prop in enclosingType.Members.OfType<PropertyDeclarationSyntax>())
            {
                if (IsStringTypeSyntax(prop.Type))
                    ids.Add(prop.Identifier.ValueText);
            }
        }

        return ids;
    }

    private static bool IsStringTypeSyntax(TypeSyntax type)
    {
        var simple = RoslynModSyntaxContext.ExtractSimpleTypeName(type);
        return simple is "string" or "String";
    }

    private static bool IsRuntimeStringConcatenation(BinaryExpressionSyntax addExpr, HashSet<string> stringIdentifiers)
    {
        var operands = new List<ExpressionSyntax>();
        FlattenAddOperands(addExpr, operands);

        var hasStringOperand = false;
        var allConstantStringLiterals = true;

        foreach (var operand in operands)
        {
            var unwrapped = RoslynModSyntaxContext.UnwrapParentheses(operand);
            var isLiteral = unwrapped is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression);
            if (!isLiteral)
                allConstantStringLiterals = false;

            if (isLiteral || IsStringTypedExpression(unwrapped, stringIdentifiers))
                hasStringOperand = true;
        }

        return hasStringOperand && !allConstantStringLiterals;
    }

    private static void FlattenAddOperands(BinaryExpressionSyntax expr, List<ExpressionSyntax> operands)
    {
        if (expr.Left is BinaryExpressionSyntax leftAdd && leftAdd.IsKind(SyntaxKind.AddExpression))
            FlattenAddOperands(leftAdd, operands);
        else
            operands.Add(expr.Left);

        if (expr.Right is BinaryExpressionSyntax rightAdd && rightAdd.IsKind(SyntaxKind.AddExpression))
            FlattenAddOperands(rightAdd, operands);
        else
            operands.Add(expr.Right);
    }

    private static bool IsStringTypedExpression(ExpressionSyntax expr, HashSet<string> stringIdentifiers)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        return expr switch
        {
            LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression) => true,
            InterpolatedStringExpressionSyntax => true,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma }
                when ma.Name.Identifier.ValueText.Equals("ToString", StringComparison.Ordinal) => true,
            IdentifierNameSyntax id => stringIdentifiers.Contains(id.Identifier.ValueText),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax id }
                => stringIdentifiers.Contains(id.Identifier.ValueText),
            _ => false,
        };
    }

    private static bool IsGuardedByHashIntervalTick(SyntaxNode node, MethodDeclarationSyntax enclosingMethod)
    {
        SyntaxNode? current = node;
        while (current is not null && current != enclosingMethod)
        {
            if (current.Parent is IfStatementSyntax ifStmt)
            {
                if (ifStmt.Statement == current && IsPositiveHashIntervalCondition(ifStmt.Condition))
                    return true;

                if (ifStmt.Else?.Statement == current && IsNegatedHashIntervalCondition(ifStmt.Condition))
                    return true;
            }

            if (current.Parent is BlockSyntax block && current is StatementSyntax stmt)
            {
                foreach (var sibling in block.Statements)
                {
                    if (sibling == stmt)
                        break;

                    if (sibling is IfStatementSyntax prevIf
                        && IsNegatedHashIntervalCondition(prevIf.Condition)
                        && AlwaysExits(prevIf.Statement))
                    {
                        return true;
                    }
                }
            }

            current = current.Parent;
        }

        return false;
    }

    private static bool IsHashIntervalTickCall(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (expr is not InvocationExpressionSyntax invocation)
            return false;

        return invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText.Equals("IsHashIntervalTick", StringComparison.Ordinal),
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText.Equals("IsHashIntervalTick", StringComparison.Ordinal),
            _ => false,
        };
    }

    private static bool IsPositiveHashIntervalCondition(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (IsHashIntervalTickCall(expr) || IsPositiveTicksModuloCondition(expr))
            return true;

        if (expr is PrefixUnaryExpressionSyntax prefix && prefix.IsKind(SyntaxKind.LogicalNotExpression))
            return IsNegatedHashIntervalCondition(prefix.Operand);

        if (expr is BinaryExpressionSyntax bin)
        {
            if (bin.IsKind(SyntaxKind.LogicalAndExpression))
                return IsPositiveHashIntervalCondition(bin.Left) || IsPositiveHashIntervalCondition(bin.Right);

            if (bin.IsKind(SyntaxKind.EqualsExpression))
            {
                return (IsHashIntervalTickCall(bin.Left) && IsBooleanLiteral(bin.Right, true))
                    || (IsHashIntervalTickCall(bin.Right) && IsBooleanLiteral(bin.Left, true));
            }

            if (bin.IsKind(SyntaxKind.NotEqualsExpression))
            {
                return (IsHashIntervalTickCall(bin.Left) && IsBooleanLiteral(bin.Right, false))
                    || (IsHashIntervalTickCall(bin.Right) && IsBooleanLiteral(bin.Left, false));
            }
        }

        return false;
    }

    private static bool IsNegatedHashIntervalCondition(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (expr is PrefixUnaryExpressionSyntax prefix && prefix.IsKind(SyntaxKind.LogicalNotExpression))
            return IsPositiveHashIntervalCondition(prefix.Operand);

        if (IsNegatedTicksModuloCondition(expr))
            return true;

        if (expr is BinaryExpressionSyntax bin)
        {
            if (bin.IsKind(SyntaxKind.LogicalOrExpression))
                return IsNegatedHashIntervalCondition(bin.Left) || IsNegatedHashIntervalCondition(bin.Right);

            if (bin.IsKind(SyntaxKind.EqualsExpression))
            {
                return (IsHashIntervalTickCall(bin.Left) && IsBooleanLiteral(bin.Right, false))
                    || (IsHashIntervalTickCall(bin.Right) && IsBooleanLiteral(bin.Left, false));
            }

            if (bin.IsKind(SyntaxKind.NotEqualsExpression))
            {
                return (IsHashIntervalTickCall(bin.Left) && IsBooleanLiteral(bin.Right, true))
                    || (IsHashIntervalTickCall(bin.Right) && IsBooleanLiteral(bin.Left, true));
            }
        }

        return false;
    }

    private static bool IsPositiveTicksModuloCondition(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        return expr is BinaryExpressionSyntax bin
            && bin.IsKind(SyntaxKind.EqualsExpression)
            && (IsTicksModuloExpression(bin.Left) || IsTicksModuloExpression(bin.Right));
    }

    private static bool IsNegatedTicksModuloCondition(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (expr is not BinaryExpressionSyntax bin)
            return false;

        if (bin.IsKind(SyntaxKind.NotEqualsExpression))
            return IsTicksModuloExpression(bin.Left) || IsTicksModuloExpression(bin.Right);

        if (bin.IsKind(SyntaxKind.GreaterThanExpression))
            return IsTicksModuloExpression(bin.Left) && IsZeroLiteral(bin.Right);

        if (bin.IsKind(SyntaxKind.LessThanExpression))
            return IsZeroLiteral(bin.Left) && IsTicksModuloExpression(bin.Right);

        return false;
    }

    private static bool IsTicksModuloExpression(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (expr is not BinaryExpressionSyntax bin || !bin.IsKind(SyntaxKind.ModuloExpression))
            return false;

        var right = RoslynModSyntaxContext.UnwrapParentheses(bin.Right);
        if (TryGetIntegerLiteral(right, out var divisor) && divisor <= 1)
            return false;

        return bin.Left.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(id => id.Identifier.ValueText.Equals("TicksGame", StringComparison.Ordinal)
                || id.Identifier.ValueText.Equals("TicksAbs", StringComparison.Ordinal));
    }

    private static bool IsZeroLiteral(ExpressionSyntax expr) =>
        TryGetIntegerLiteral(RoslynModSyntaxContext.UnwrapParentheses(expr), out var value) && value == 0;

    private static bool TryGetIntegerLiteral(ExpressionSyntax expr, out long value)
    {
        if (expr is LiteralExpressionSyntax lit
            && lit.IsKind(SyntaxKind.NumericLiteralExpression)
            && lit.Token.Value is IConvertible convertible)
        {
            try
            {
                value = Convert.ToInt64(convertible, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
            {
            }
        }

        value = 0;
        return false;
    }

    private static bool IsBooleanLiteral(ExpressionSyntax expr, bool expected)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        return expected
            ? expr.IsKind(SyntaxKind.TrueLiteralExpression)
            : expr.IsKind(SyntaxKind.FalseLiteralExpression);
    }

    private static bool AlwaysExits(StatementSyntax stmt)
    {
        return stmt switch
        {
            ReturnStatementSyntax or ThrowStatementSyntax => true,
            BlockSyntax block when block.Statements.Count > 0 => AlwaysExits(block.Statements[^1]),
            _ => false,
        };
    }
}
