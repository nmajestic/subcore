using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

internal static class RoslynHardcodedUiStringAnalyzer
{
    internal static void AnalyzeHardcodedUiStrings(ParsedFile file, List<LintIssue> issues)
    {
        foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax access)
                continue;

            var methodName = access.Name.Identifier.ValueText;
            var receiverName = RoslynModSyntaxContext.ExtractSimpleReceiverName(access.Expression);
            var args = invocation.ArgumentList.Arguments;

            if (methodName.Equals("Message", StringComparison.Ordinal)
                && receiverName.Equals("Messages", StringComparison.Ordinal))
            {
                var arg = FindArgument(args, "text", 0);
                CheckHardcodedUiLiteral(arg, "Messages.Message", file.RelPath, issues);
            }
            else if (methodName.Equals("ButtonText", StringComparison.Ordinal)
                && receiverName.Equals("Widgets", StringComparison.Ordinal))
            {
                var arg = FindArgument(args, "label", 1);
                CheckHardcodedUiLiteral(arg, "Widgets.ButtonText", file.RelPath, issues);
            }
            else if (methodName.Equals("ReceiveLetter", StringComparison.Ordinal))
            {
                CheckReceiveLetterArguments(args, file.RelPath, issues);
            }
        }

        foreach (var creation in file.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (!RoslynModSyntaxContext.ExtractSimpleTypeName(creation.Type).Equals("FloatMenuOption", StringComparison.Ordinal))
                continue;

            if (creation.ArgumentList is null)
                continue;

            var arg = FindArgument(creation.ArgumentList.Arguments, "label", 0);
            CheckHardcodedUiLiteral(arg, "new FloatMenuOption", file.RelPath, issues);
        }
    }

    private static void CheckReceiveLetterArguments(
        SeparatedSyntaxList<ArgumentSyntax> args,
        string relPath,
        List<LintIssue> issues)
    {
        var labelArg = FindArgument(args, "label", 0);
        if (labelArg is not null && !IsNamedArgument(labelArg, "debugInfo") && TryGetHardcodedUiLiteral(labelArg.Expression, out var labelVal))
        {
            EmitHardcodedUiIssue("LetterStack.ReceiveLetter", labelVal, relPath, RoslynModSyntaxContext.LineOf(labelArg), issues);
            return;
        }

        // Check second argument ('text') only when it is explicitly named 'text' or part of the (label, text, def, ...) overload.
        var textArg = FindArgument(args, "text", 1);
        if (textArg is not null
            && !IsNamedArgument(textArg, "debugInfo")
            && (IsNamedArgument(textArg, "text") || args.Count >= 3 || (labelArg is not null && LooksLikeStringOrTranslate(labelArg.Expression)))
            && TryGetHardcodedUiLiteral(textArg.Expression, out var textVal))
        {
            EmitHardcodedUiIssue("LetterStack.ReceiveLetter", textVal, relPath, RoslynModSyntaxContext.LineOf(textArg), issues);
        }
    }

    private static void CheckHardcodedUiLiteral(ArgumentSyntax? arg, string apiName, string relPath, List<LintIssue> issues)
    {
        if (arg is null)
            return;

        if (TryGetHardcodedUiLiteral(arg.Expression, out var value))
            EmitHardcodedUiIssue(apiName, value, relPath, RoslynModSyntaxContext.LineOf(arg), issues);
    }

    private static void EmitHardcodedUiIssue(string apiName, string literalValue, string relPath, int line, List<LintIssue> issues)
    {
        var singleLine = literalValue.Replace("\r", " ").Replace("\n", " ").Trim();
        var preview = singleLine.Length > 32 ? singleLine[..29] + "..." : singleLine;
        issues.Add(new LintIssue(
            LintSeverity.Warning,
            "translations",
            "hardcoded_ui_string",
            $"Hardcoded string \"{preview}\" passed to {apiName}() without .Translate().",
            relPath,
            line,
            "Move the UI text to Languages/English/Keyed/ and call .Translate()."));
    }

    private static bool TryGetHardcodedUiLiteral(ExpressionSyntax expr, out string value)
    {
        expr = UnwrapParenthesesAndTaggedStringCast(expr);
        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            var text = lit.Token.ValueText;
            if (text.Length >= 4 && text.Any(char.IsLetter))
            {
                value = text;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool LooksLikeStringOrTranslate(ExpressionSyntax expr)
    {
        expr = RoslynModSyntaxContext.UnwrapParentheses(expr);
        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
            return true;
        if (expr is InterpolatedStringExpressionSyntax)
            return true;
        if (expr is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax ma }
            && ma.Name.Identifier.ValueText.Equals("Translate", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static ArgumentSyntax? FindArgument(SeparatedSyntaxList<ArgumentSyntax> args, string named, int positionalIndex)
    {
        foreach (var arg in args)
        {
            if (IsNamedArgument(arg, named))
                return arg;
        }

        if (positionalIndex < args.Count && args[positionalIndex].NameColon is null)
            return args[positionalIndex];

        return null;
    }

    private static bool IsNamedArgument(ArgumentSyntax arg, string name) =>
        arg.NameColon is not null
        && arg.NameColon.Name.Identifier.ValueText.Equals(name, StringComparison.Ordinal);

    private static ExpressionSyntax UnwrapParenthesesAndTaggedStringCast(ExpressionSyntax expr)
    {
        while (true)
        {
            if (expr is ParenthesizedExpressionSyntax paren)
            {
                expr = paren.Expression;
            }
            else if (expr is CastExpressionSyntax cast
                && RoslynModSyntaxContext.ExtractSimpleTypeName(cast.Type).Equals("TaggedString", StringComparison.Ordinal))
            {
                expr = cast.Expression;
            }
            else
            {
                return expr;
            }
        }
    }
}
