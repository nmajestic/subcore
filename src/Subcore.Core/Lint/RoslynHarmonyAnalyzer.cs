using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

internal static class RoslynHarmonyAnalyzer
{
    private static readonly HashSet<string> HarmonyPatchMethodNames = new(StringComparer.Ordinal)
    {
        "Prefix",
        "Postfix",
        "Transpiler",
        "Finalizer",
    };

    private static readonly HashSet<string> HarmonyPatchMethodAttributes = new(StringComparer.Ordinal)
    {
        "HarmonyPrefix",
        "HarmonyPostfix",
        "HarmonyTranspiler",
        "HarmonyFinalizer",
    };

    private static readonly HashSet<string> NonAssignableHarmonyParams = new(StringComparer.Ordinal)
    {
        "__originalMethod",
        "__args",
        "__runOriginal",
    };

    internal static void AnalyzeHarmonyPatchClass(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        var isHarmonyPatchClass = group.Declarations.Any(d => RoslynModSyntaxContext.HasAttribute(d.Decl.AttributeLists, "HarmonyPatch"));

        foreach (var (file, classDecl) in group.Declarations)
        {
            foreach (var method in classDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                var methodName = method.Identifier.ValueText;
                var hasPatchAttr = HarmonyPatchMethodAttributes.Any(attr => RoslynModSyntaxContext.HasAttribute(method.AttributeLists, attr));
                var isPatchMethod = hasPatchAttr || (isHarmonyPatchClass && HarmonyPatchMethodNames.Contains(methodName));
                if (!isPatchMethod)
                    continue;

                if (!method.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "harmony",
                        "harmony_non_static_patch",
                        $"Harmony patch method '{group.SimpleName}.{methodName}' must be static.",
                        file.RelPath,
                        RoslynModSyntaxContext.LineOf(method.Identifier),
                        $"Add the 'static' modifier to '{methodName}'."));
                }

                foreach (var param in method.ParameterList.Parameters)
                {
                    var isRefOrOut = param.Modifiers.Any(m => m.IsKind(SyntaxKind.RefKeyword) || m.IsKind(SyntaxKind.OutKeyword));
                    if (!isRefOrOut)
                        continue;

                    var paramName = param.Identifier.ValueText;
                    if (NonAssignableHarmonyParams.Contains(paramName))
                    {
                        issues.Add(new LintIssue(
                            LintSeverity.Error,
                            "harmony",
                            "harmony_invalid_instance_param",
                            $"Harmony 3.0 rejects 'ref'/'out' on non-assignable special parameter '{paramName}' in '{group.SimpleName}.{methodName}'.",
                            file.RelPath,
                            RoslynModSyntaxContext.LineOf(param),
                            $"Remove 'ref'/'out' from parameter '{paramName}'."));
                    }
                    else if (paramName.Equals("__instance", StringComparison.Ordinal)
                        && param.Type is not null
                        && RoslynModSyntaxContext.IsKnownReferenceType(param.Type, param, context))
                    {
                        issues.Add(new LintIssue(
                            LintSeverity.Error,
                            "harmony",
                            "harmony_invalid_instance_param",
                            $"Harmony 3.0 rejects 'ref'/'out' on reference-type '__instance' in '{group.SimpleName}.{methodName}'.",
                            file.RelPath,
                            RoslynModSyntaxContext.LineOf(param),
                            "Remove 'ref'/'out' from '__instance' (only value-type targets allow 'ref __instance')."));
                    }
                }
            }
        }
    }

    internal static void AnalyzeHarmonyInvocations(ParsedFile file, ModAnalysisContext context, List<LintIssue> issues)
    {
        foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.ArgumentList.Arguments.Count != 0)
                continue;

            if (invocation.Expression is IdentifierNameSyntax unqualifiedId)
            {
                if (!unqualifiedId.Identifier.ValueText.Equals("PatchAll", StringComparison.Ordinal))
                    continue;

                var enclosingType = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                if (enclosingType is null)
                    continue;

                var enclosingKey = RoslynModSyntaxContext.GetTypeKey(enclosingType);
                if (context.TypeKeysWithParameterlessPatchAll.Contains(enclosingKey))
                    continue;

                if (!RoslynModSyntaxContext.InheritsAny(enclosingKey, RoslynModSyntaxContext.HarmonyBaseTypeKeys, context.BaseTypesByTypeKey))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "harmony",
                    "harmony_parameterless_patchall",
                    "Parameterless Harmony.PatchAll() is deprecated/removed in Harmony 3.0.",
                    file.RelPath,
                    RoslynModSyntaxContext.LineOf(unqualifiedId),
                    "Pass the assembly explicitly: harmony.PatchAll(typeof(ModEntry).Assembly)."));
                continue;
            }

            if (invocation.Expression is not MemberAccessExpressionSyntax access)
                continue;

            if (!access.Name.Identifier.ValueText.Equals("PatchAll", StringComparison.Ordinal))
                continue;

            if (IsNonHarmonyPatchAllReceiver(RoslynModSyntaxContext.UnwrapParentheses(access.Expression), invocation, context))
                continue;

            issues.Add(new LintIssue(
                LintSeverity.Error,
                "harmony",
                "harmony_parameterless_patchall",
                "Parameterless Harmony.PatchAll() is deprecated/removed in Harmony 3.0.",
                file.RelPath,
                RoslynModSyntaxContext.LineOf(access.Name),
                "Pass the assembly explicitly: harmony.PatchAll(typeof(ModEntry).Assembly)."));
        }
    }

    private static bool IsNonHarmonyPatchAllReceiver(
        ExpressionSyntax receiver,
        InvocationExpressionSyntax invocation,
        ModAnalysisContext context)
    {
        if (receiver is ThisExpressionSyntax or BaseExpressionSyntax)
        {
            var enclosingType = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            if (enclosingType is null)
                return false;

            var enclosingKey = RoslynModSyntaxContext.GetTypeKey(enclosingType);
            if (receiver is ThisExpressionSyntax
                && context.TypeKeysWithParameterlessPatchAll.Contains(enclosingKey))
            {
                return true;
            }

            return !RoslynModSyntaxContext.InheritsAny(enclosingKey, RoslynModSyntaxContext.HarmonyBaseTypeKeys, context.BaseTypesByTypeKey);
        }

        if (receiver is ObjectCreationExpressionSyntax creation)
        {
            var createdTypeKey = RoslynModSyntaxContext.ResolveTypeKey(creation.Type, creation, context);
            return !string.IsNullOrEmpty(createdTypeKey)
                && !IsHarmonyTypeKey(createdTypeKey, context)
                && (context.TypeKeysWithParameterlessPatchAll.Contains(createdTypeKey)
                    || context.DeclaredTypeKinds.ContainsKey(createdTypeKey));
        }

        if (receiver is IdentifierNameSyntax id)
        {
            var declaredTypeKey = TryResolveReceiverTypeKey(id.Identifier.ValueText, invocation, context);
            if (!string.IsNullOrEmpty(declaredTypeKey))
            {
                return !IsHarmonyTypeKey(declaredTypeKey, context)
                    && (context.TypeKeysWithParameterlessPatchAll.Contains(declaredTypeKey)
                        || context.DeclaredTypeKinds.ContainsKey(declaredTypeKey));
            }
        }

        var staticReceiverTypeKey = RoslynModSyntaxContext.ResolveExpressionAsTypeKey(receiver, invocation, context);
        if (!string.IsNullOrEmpty(staticReceiverTypeKey)
            && !IsHarmonyTypeKey(staticReceiverTypeKey, context)
            && context.TypeKeysWithParameterlessPatchAll.Contains(staticReceiverTypeKey))
        {
            return true;
        }

        return false;
    }

    private static bool IsHarmonyTypeKey(string typeKey, ModAnalysisContext context) =>
        RoslynModSyntaxContext.HarmonyBaseTypeKeys.Contains(typeKey)
        || RoslynModSyntaxContext.InheritsAny(typeKey, RoslynModSyntaxContext.HarmonyBaseTypeKeys, context.BaseTypesByTypeKey);

    private static string? TryResolveReceiverTypeKey(
        string identifierName,
        InvocationExpressionSyntax invocation,
        ModAnalysisContext context)
    {
        var enclosingMethod = invocation.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (enclosingMethod is not null)
        {
            foreach (var param in enclosingMethod.ParameterList.Parameters)
            {
                if (param.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal) && param.Type is not null)
                    return RoslynModSyntaxContext.ResolveTypeKey(param.Type, param, context);
            }

            SyntaxNode? body = (SyntaxNode?)enclosingMethod.Body ?? enclosingMethod.ExpressionBody;
            if (body is not null)
            {
                foreach (var decl in body.DescendantNodes().OfType<VariableDeclarationSyntax>())
                {
                    foreach (var variable in decl.Variables)
                    {
                        if (!variable.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal))
                            continue;

                        if (!decl.Type.IsVar)
                            return RoslynModSyntaxContext.ResolveTypeKey(decl.Type, decl, context);

                        if (variable.Initializer is not null)
                        {
                            var initExpr = RoslynModSyntaxContext.UnwrapParentheses(variable.Initializer.Value);
                            if (initExpr is ObjectCreationExpressionSyntax objCreate)
                                return RoslynModSyntaxContext.ResolveTypeKey(objCreate.Type, objCreate, context);
                            if (initExpr is CastExpressionSyntax cast)
                                return RoslynModSyntaxContext.ResolveTypeKey(cast.Type, cast, context);
                        }
                    }
                }
            }
        }

        var enclosingType = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (enclosingType is not null)
        {
            var typeKey = RoslynModSyntaxContext.GetTypeKey(enclosingType);
            IEnumerable<TypeDeclarationSyntax> decls = context.ClassGroups.TryGetValue(typeKey, out var group)
                ? group.Declarations.Select(d => (TypeDeclarationSyntax)d.Decl)
                : [enclosingType];

            foreach (var decl in decls)
            {
                foreach (var field in decl.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (field.Declaration.Variables.Any(v => v.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal)))
                        return RoslynModSyntaxContext.ResolveTypeKey(field.Declaration.Type, field, context);
                }

                foreach (var prop in decl.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (prop.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal))
                        return RoslynModSyntaxContext.ResolveTypeKey(prop.Type, prop, context);
                }
            }
        }

        return null;
    }
}
