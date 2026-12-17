using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

internal static class RoslynCSharpRulesAnalyzer
{
    private static readonly HashSet<string> ExposeMethodNames = new(StringComparer.Ordinal)
    {
        "ExposeData",
        "PostExposeData",
    };

    internal static void AnalyzeExposableFields(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        if (!RoslynModSyntaxContext.InheritsAny(group.FullKey, RoslynModSyntaxContext.ExposableBaseTypeKeys, context.BaseTypesByTypeKey))
            return;

        var exposeMethods = new List<MethodDeclarationSyntax>();
        var methodsByName = new Dictionary<string, List<MethodDeclarationSyntax>>(StringComparer.Ordinal);

        foreach (var (_, classDecl) in group.Declarations)
        {
            foreach (var method in classDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                var name = method.Identifier.ValueText;
                if (!methodsByName.TryGetValue(name, out var list))
                {
                    list = [];
                    methodsByName[name] = list;
                }

                list.Add(method);

                if (ExposeMethodNames.Contains(name)
                    && method.ParameterList.Parameters.Count == 0
                    && (method.Body is not null || method.ExpressionBody is not null))
                {
                    exposeMethods.Add(method);
                }
            }
        }

        if (exposeMethods.Count == 0)
            return;

        var exposeMethodLabel = exposeMethods.Any(m => m.Identifier.ValueText.Equals("ExposeData", StringComparison.Ordinal))
            ? "ExposeData()"
            : "PostExposeData()";

        var referencedIdentifiers = new HashSet<string>(StringComparer.Ordinal);
        var helperNamesCalled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var expose in exposeMethods)
        {
            SyntaxNode body = (SyntaxNode?)expose.Body ?? expose.ExpressionBody!;
            CollectReferencedFieldNames(body, referencedIdentifiers, helperNamesCalled);
        }

        // Also follow 1-level local helper methods invoked from ExposeData()/PostExposeData().
        foreach (var helperName in helperNamesCalled)
        {
            if (ExposeMethodNames.Contains(helperName))
                continue;

            if (!methodsByName.TryGetValue(helperName, out var helpers))
                continue;

            foreach (var helper in helpers)
            {
                SyntaxNode? body = (SyntaxNode?)helper.Body ?? helper.ExpressionBody;
                if (body is not null)
                    CollectReferencedFieldNames(body, referencedIdentifiers, calledMethods: null);
            }
        }

        foreach (var (file, classDecl) in group.Declarations)
        {
            foreach (var field in classDecl.Members.OfType<FieldDeclarationSyntax>())
            {
                if (field.Modifiers.Any(m =>
                    m.IsKind(SyntaxKind.StaticKeyword)
                    || m.IsKind(SyntaxKind.ReadOnlyKeyword)
                    || m.IsKind(SyntaxKind.ConstKeyword)))
                {
                    continue;
                }

                if (RoslynModSyntaxContext.HasAttribute(field.AttributeLists, "Unsaved"))
                    continue;

                foreach (var variable in field.Declaration.Variables)
                {
                    var fieldName = variable.Identifier.ValueText;
                    if (referencedIdentifiers.Contains(fieldName))
                        continue;

                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "csharp",
                        "missing_expose_data_field",
                        $"Field '{fieldName}' in '{group.SimpleName}' is not referenced in {exposeMethodLabel}.",
                        file.RelPath,
                        RoslynModSyntaxContext.LineOf(variable),
                        $"Scribe '{fieldName}' in {exposeMethodLabel} or mark it [Unsaved] / readonly."));
                }
            }
        }
    }

    private static void CollectReferencedFieldNames(
        SyntaxNode body,
        HashSet<string> referencedIdentifiers,
        HashSet<string>? calledMethods)
    {
        foreach (var id in body.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id)
            {
                if (ma.Expression is ThisExpressionSyntax)
                    referencedIdentifiers.Add(id.Identifier.ValueText);
            }
            else
            {
                referencedIdentifiers.Add(id.Identifier.ValueText);
            }
        }

        if (calledMethods is null)
            return;

        foreach (var inv in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            switch (inv.Expression)
            {
                case IdentifierNameSyntax id:
                    calledMethods.Add(id.Identifier.ValueText);
                    break;
                case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax id }:
                    calledMethods.Add(id.Identifier.ValueText);
                    break;
            }
        }
    }

    internal static void AnalyzeDefOfHygiene(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        if (!group.Declarations.Any(d => RoslynModSyntaxContext.HasAttribute(d.Decl.AttributeLists, "DefOf")))
            return;

        var hasValidInit = false;
        foreach (var (_, classDecl) in group.Declarations)
        {
            foreach (var ctor in classDecl.Members.OfType<ConstructorDeclarationSyntax>())
            {
                if (!ctor.Modifiers.Any(SyntaxKind.StaticKeyword))
                    continue;

                SyntaxNode? body = (SyntaxNode?)ctor.Body ?? ctor.ExpressionBody;
                if (body is null)
                    continue;

                foreach (var inv in body.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (IsDefOfEnsureInitializedCall(inv, group, context))
                    {
                        hasValidInit = true;
                        break;
                    }
                }

                if (hasValidInit)
                    break;
            }

            if (hasValidInit)
                break;
        }

        if (!hasValidInit)
        {
            var first = group.Declarations[0];
            issues.Add(new LintIssue(
                LintSeverity.Error,
                "csharp",
                "defof_missing_init",
                $"[DefOf] class '{group.SimpleName}' is missing a static constructor calling DefOfHelper.EnsureInitializedInCtor(typeof({group.SimpleName})).",
                first.File.RelPath,
                RoslynModSyntaxContext.LineOf(first.Decl.Identifier),
                $"Add 'static {group.SimpleName}() {{ DefOfHelper.EnsureInitializedInCtor(typeof({group.SimpleName})); }}'."));
        }

        foreach (var (file, classDecl) in group.Declarations)
        {
            foreach (var field in classDecl.Members.OfType<FieldDeclarationSyntax>())
            {
                if (field.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.ConstKeyword)))
                    continue;

                foreach (var variable in field.Declaration.Variables)
                {
                    var fieldName = variable.Identifier.ValueText;
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "csharp",
                        "defof_non_static_field",
                        $"[DefOf] field '{group.SimpleName}.{fieldName}' must be static.",
                        file.RelPath,
                        RoslynModSyntaxContext.LineOf(variable),
                        $"Add the 'static' modifier to '{fieldName}'."));
                }
            }
        }
    }

    private static bool IsDefOfEnsureInitializedCall(
        InvocationExpressionSyntax invocation,
        ClassGroup group,
        ModAnalysisContext context)
    {
        var methodName = invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            _ => string.Empty,
        };

        if (!methodName.Equals("EnsureInitializedInCtor", StringComparison.Ordinal))
            return false;

        if (invocation.Expression is MemberAccessExpressionSyntax access)
        {
            var receiverName = RoslynModSyntaxContext.ExtractSimpleReceiverName(access.Expression);
            if (!receiverName.Equals("DefOfHelper", StringComparison.Ordinal))
                return false;
        }

        if (invocation.ArgumentList.Arguments.Count != 1)
            return false;

        if (RoslynModSyntaxContext.UnwrapParentheses(invocation.ArgumentList.Arguments[0].Expression) is not TypeOfExpressionSyntax typeOfExpr)
            return false;

        var resolvedType = RoslynModSyntaxContext.ResolveTypeKey(typeOfExpr.Type, typeOfExpr, context);
        if (!string.IsNullOrEmpty(resolvedType) && context.DeclaredTypeKinds.ContainsKey(resolvedType))
            return resolvedType.Equals(group.FullKey, StringComparison.Ordinal);

        return RoslynModSyntaxContext.ExtractSimpleTypeName(typeOfExpr.Type).Equals(group.SimpleName, StringComparison.Ordinal);
    }
}
