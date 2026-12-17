using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

internal enum DeclaredTypeKind
{
    ReferenceType,
    ValueType,
}

internal sealed record ParsedFile(string RelPath, SyntaxTree Tree, CompilationUnitSyntax Root);

internal sealed record ParsedTypeName(IReadOnlyList<string> Segments, bool IsGlobalQualified);

internal sealed record AliasEntry(ParsedTypeName Target, UsingDirectiveSyntax Directive);

internal sealed class ClassGroup(string simpleName, string fullKey)
{
    public string SimpleName { get; } = simpleName;
    public string FullKey { get; } = fullKey;
    public List<(ParsedFile File, ClassDeclarationSyntax Decl)> Declarations { get; } = [];
}

internal sealed record ModAnalysisContext(
    Dictionary<string, ClassGroup> ClassGroups,
    Dictionary<string, HashSet<string>> BaseTypesByTypeKey,
    Dictionary<string, DeclaredTypeKind> DeclaredTypeKinds,
    HashSet<string> TypeKeysWithParameterlessPatchAll,
    IReadOnlyList<string> GlobalUsingNamespaces,
    Dictionary<string, AliasEntry> GlobalAliases);

internal static class RoslynModSyntaxContext
{
    internal static readonly HashSet<string> ExposableBaseTypeKeys = new(StringComparer.Ordinal)
    {
        "Verse.IExposable",
        "Verse.ModSettings",
        "Verse.ThingComp",
        "Verse.MapComponent",
        "Verse.GameComponent",
        "RimWorld.Planet.WorldComponent",
        "Verse.HediffComp",
        "Verse.Hediff",
        "Verse.Thing",
        "Verse.Building",
        "Verse.AI.JobDriver",
    };

    internal static readonly HashSet<string> HarmonyBaseTypeKeys = new(StringComparer.Ordinal)
    {
        "HarmonyLib.Harmony",
    };

    private static readonly HashSet<string> KnownReferenceTypeKeys = new(StringComparer.Ordinal)
    {
        "System.Object",
        "System.String",
        "Verse.Pawn",
        "Verse.Thing",
        "Verse.ThingWithComps",
        "Verse.ThingComp",
        "Verse.Map",
        "Verse.Game",
        "Verse.Building",
        "Verse.Hediff",
        "Verse.HediffComp",
        "RimWorld.Faction",
        "Verse.Window",
        "Verse.MapComponent",
        "Verse.GameComponent",
        "RimWorld.Planet.WorldComponent",
        "Verse.AI.JobDriver",
        "Verse.CompProperties",
        "Verse.Def",
        "Verse.ThingDef",
        "RimWorld.IncidentWorker",
        "RimWorld.StorytellerComp",
        "Verse.Mod",
        "Verse.ModSettings",
    };

    private const int MaxBaseResolutionPasses = 8;

    private static readonly HashSet<string> KnownExternalTypeKeys = BuildKnownExternalTypeKeys();

    private static readonly Dictionary<string, string> KnownExternalSimpleNameToKey =
        BuildKnownExternalSimpleNameMap(KnownExternalTypeKeys);

    private static HashSet<string> BuildKnownExternalTypeKeys()
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        all.UnionWith(ExposableBaseTypeKeys);
        all.UnionWith(HarmonyBaseTypeKeys);
        all.UnionWith(KnownReferenceTypeKeys);
        return all;
    }

    private static Dictionary<string, string> BuildKnownExternalSimpleNameMap(HashSet<string> fullKeys)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fullKey in fullKeys)
        {
            var dot = fullKey.LastIndexOf('.');
            var simple = dot >= 0 ? fullKey[(dot + 1)..] : fullKey;
            map[simple] = fullKey;
        }

        return map;
    }

    internal static ModAnalysisContext BuildModContext(List<ParsedFile> files)
    {
        var classGroups = new Dictionary<string, ClassGroup>(StringComparer.Ordinal);
        var baseTypesByTypeKey = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var declaredTypeKinds = new Dictionary<string, DeclaredTypeKind>(StringComparer.Ordinal);
        var typeKeysWithParameterlessPatchAll = new HashSet<string>(StringComparer.Ordinal);
        var globalUsingNamespaces = new List<string>();
        var globalAliases = new Dictionary<string, AliasEntry>(StringComparer.Ordinal);
        var typesWithBases = new List<(TypeDeclarationSyntax Decl, string FullKey)>();

        foreach (var file in files)
        {
            foreach (var usingDirective in file.Root.Usings)
            {
                if (!usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                    continue;

                if (usingDirective.Alias is not null)
                {
                    if (usingDirective.NamespaceOrType is not null
                        && TryExtractParsedTypeName(usingDirective.NamespaceOrType, out var aliasTarget))
                    {
                        globalAliases[usingDirective.Alias.Name.Identifier.ValueText] = new AliasEntry(aliasTarget, usingDirective);
                    }
                }
                else if (usingDirective.NamespaceOrType is not null
                    && TryExtractParsedTypeName(usingDirective.NamespaceOrType, out var nsTarget))
                {
                    globalUsingNamespaces.Add(string.Join(".", nsTarget.Segments));
                }
            }

            foreach (var baseTypeDecl in file.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                var fullKey = GetTypeKey(baseTypeDecl);
                declaredTypeKinds[fullKey] = ClassifyDeclaredType(baseTypeDecl);

                if (baseTypeDecl is ClassDeclarationSyntax classDecl)
                {
                    var simpleName = classDecl.Identifier.ValueText;
                    if (!classGroups.TryGetValue(fullKey, out var group))
                    {
                        group = new ClassGroup(simpleName, fullKey);
                        classGroups[fullKey] = group;
                    }

                    group.Declarations.Add((file, classDecl));
                }

                if (baseTypeDecl is TypeDeclarationSyntax typeDecl)
                {
                    if (typeDecl.BaseList is not null)
                        typesWithBases.Add((typeDecl, fullKey));

                    var hasParameterlessPatchAll = typeDecl.Members
                        .OfType<MethodDeclarationSyntax>()
                        .Any(m => m.Identifier.ValueText.Equals("PatchAll", StringComparison.Ordinal)
                            && m.ParameterList.Parameters.Count == 0);
                    if (hasParameterlessPatchAll)
                        typeKeysWithParameterlessPatchAll.Add(fullKey);
                }
            }
        }

        var context = new ModAnalysisContext(
            classGroups,
            baseTypesByTypeKey,
            declaredTypeKinds,
            typeKeysWithParameterlessPatchAll,
            globalUsingNamespaces,
            globalAliases);

        // A base type can be a nested type that is itself inherited, so it may only resolve once the
        // bases of its outer type are known. Repeat until nothing changes.
        for (var pass = 0; pass < MaxBaseResolutionPasses; pass++)
        {
            var changed = false;
            foreach (var typeGroup in typesWithBases.GroupBy(t => t.FullKey, StringComparer.Ordinal))
            {
                var bases = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (typeDecl, _) in typeGroup)
                {
                    foreach (var bt in typeDecl.BaseList!.Types)
                    {
                        var resolvedBase = ResolveTypeKey(bt.Type, typeDecl, context, excludeSelfType: true);
                        if (!string.IsNullOrEmpty(resolvedBase))
                            bases.Add(resolvedBase);
                    }
                }

                if (baseTypesByTypeKey.TryGetValue(typeGroup.Key, out var previous) && previous.SetEquals(bases))
                    continue;

                baseTypesByTypeKey[typeGroup.Key] = bases;
                changed = true;
            }

            if (!changed)
                break;
        }

        return context;
    }

    private static DeclaredTypeKind ClassifyDeclaredType(BaseTypeDeclarationSyntax decl) =>
        decl switch
        {
            ClassDeclarationSyntax or InterfaceDeclarationSyntax => DeclaredTypeKind.ReferenceType,
            RecordDeclarationSyntax rec => rec.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                ? DeclaredTypeKind.ValueType
                : DeclaredTypeKind.ReferenceType,
            _ => DeclaredTypeKind.ValueType,
        };

    internal static bool HasAttribute(SyntaxList<AttributeListSyntax> attributeLists, string simpleAttributeName)
    {
        foreach (var list in attributeLists)
        {
            foreach (var attr in list.Attributes)
            {
                var name = ExtractSimpleName(attr.Name);
                if (name.Equals(simpleAttributeName, StringComparison.Ordinal)
                    || name.Equals(simpleAttributeName + "Attribute", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static bool InheritsAny(
        string typeKey,
        HashSet<string> targetBaseKeys,
        Dictionary<string, HashSet<string>> baseTypesByTypeKey)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(typeKey);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current))
                continue;

            if (!baseTypesByTypeKey.TryGetValue(current, out var bases))
                continue;

            foreach (var b in bases)
            {
                if (targetBaseKeys.Contains(b))
                    return true;
                stack.Push(b);
            }
        }

        return false;
    }

    internal static bool IsKnownReferenceType(TypeSyntax type, SyntaxNode contextNode, ModAnalysisContext context)
    {
        while (type is NullableTypeSyntax nullable)
            type = nullable.ElementType;

        if (type is ArrayTypeSyntax)
            return true;

        var resolvedKey = ResolveTypeKey(type, contextNode, context);
        if (string.IsNullOrEmpty(resolvedKey))
            return false;

        if (context.DeclaredTypeKinds.TryGetValue(resolvedKey, out var declaredKind))
            return declaredKind == DeclaredTypeKind.ReferenceType;

        return KnownReferenceTypeKeys.Contains(resolvedKey);
    }

    internal static string? ResolveTypeKey(
        TypeSyntax type,
        SyntaxNode contextNode,
        ModAnalysisContext context,
        bool excludeSelfType = false)
    {
        while (type is NullableTypeSyntax nullable)
            type = nullable.ElementType;

        if (type is PredefinedTypeSyntax pre)
        {
            return pre.Keyword.ValueText switch
            {
                "object" => "System.Object",
                "string" => "System.String",
                var kw => kw,
            };
        }

        if (!TryExtractParsedTypeName(type, out var parsed))
            return null;

        return ResolveParsedTypeName(parsed, contextNode, context, excludeSelfType);
    }

    internal static string? ResolveExpressionAsTypeKey(
        ExpressionSyntax expr,
        SyntaxNode contextNode,
        ModAnalysisContext context)
    {
        if (!TryExtractExpressionTypeName(expr, out var parsed))
            return null;

        return ResolveParsedTypeName(parsed, contextNode, context, excludeSelfType: false);
    }

    private static string? ResolveParsedTypeName(
        ParsedTypeName parsed,
        SyntaxNode contextNode,
        ModAnalysisContext context,
        bool excludeSelfType)
    {
        var segments = parsed.Segments;
        var isGlobal = parsed.IsGlobalQualified;
        var effectiveScopeNode = contextNode;
        var aliasExpanded = false;

        if (!isGlobal && segments.Count > 0 && TryFindAlias(segments[0], contextNode, context, out var aliasEntry))
        {
            var combined = new List<string>(aliasEntry.Target.Segments.Count + segments.Count - 1);
            combined.AddRange(aliasEntry.Target.Segments);
            for (var i = 1; i < segments.Count; i++)
                combined.Add(segments[i]);

            segments = combined;
            isGlobal = aliasEntry.Target.IsGlobalQualified;
            effectiveScopeNode = aliasEntry.Directive;
            aliasExpanded = true;
        }

        var joined = string.Join(".", segments);
        if (isGlobal)
            return TryLookupKnownType(joined, context) ?? joined;

        if (!aliasExpanded)
        {
            foreach (var enclosingType in effectiveScopeNode.AncestorsAndSelf().OfType<TypeDeclarationSyntax>())
            {
                if (excludeSelfType && enclosingType == contextNode)
                    continue;

                var encKey = GetTypeKey(enclosingType);
                if (TryLookupKnownType($"{encKey}.{joined}", context) is { } nestedHit)
                    return nestedHit;

                if (segments.Count == 1
                    && segments[0].Equals(enclosingType.Identifier.ValueText, StringComparison.Ordinal))
                {
                    return encKey;
                }

                if (segments.Count > 1
                    && segments[0].Equals(enclosingType.Identifier.ValueText, StringComparison.Ordinal))
                {
                    var rest = string.Join(".", segments.Skip(1));
                    if (TryLookupKnownType($"{encKey}.{rest}", context) is { } selfNestedHit)
                        return selfNestedHit;
                }
            }
        }

        var enclosingNamespaces = effectiveScopeNode.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().ToList();
        var nsPrefixStack = new List<(BaseNamespaceDeclarationSyntax Decl, List<string> Prefixes)>(enclosingNamespaces.Count);
        var currentPrefixParts = new List<string>();
        foreach (var nsDecl in enclosingNamespaces)
        {
            var nsSegs = ExtractNameSegments(nsDecl.Name);
            var prefixesForDecl = new List<string>(nsSegs.Count);
            foreach (var seg in nsSegs)
            {
                currentPrefixParts.Add(seg);
                prefixesForDecl.Add(string.Join(".", currentPrefixParts));
            }

            nsPrefixStack.Add((nsDecl, prefixesForDecl));
        }

        for (var i = nsPrefixStack.Count - 1; i >= 0; i--)
        {
            var (nsDecl, prefixes) = nsPrefixStack[i];
            var innermostNs = prefixes[^1];

            if (TryLookupKnownType($"{innermostNs}.{joined}", context) is { } nsHit)
                return nsHit;

            if (!aliasExpanded && TryResolveViaUsings(nsDecl.Usings, joined, innermostNs, context) is { } nsUsingHit)
                return nsUsingHit;

            for (var p = prefixes.Count - 2; p >= 0; p--)
            {
                if (TryLookupKnownType($"{prefixes[p]}.{joined}", context) is { } parentNsHit)
                    return parentNsHit;
            }
        }

        if (TryLookupKnownType(joined, context) is { } globalHit)
            return globalHit;

        if (!aliasExpanded)
        {
            if (effectiveScopeNode.SyntaxTree.GetCompilationUnitRoot() is { } root
                && TryResolveViaUsings(root.Usings, joined, currentNamespace: null, context) is { } fileUsingHit)
            {
                return fileUsingHit;
            }

            foreach (var globalNs in context.GlobalUsingNamespaces)
            {
                if (TryLookupKnownType($"{globalNs}.{joined}", context) is { } globalUsingHit)
                    return globalUsingHit;
            }
        }

        if (segments.Count == 1 && KnownExternalSimpleNameToKey.TryGetValue(segments[0], out var knownExternalKey))
            return knownExternalKey;

        return joined;
    }

    private static bool TryFindAlias(
        string aliasName,
        SyntaxNode contextNode,
        ModAnalysisContext context,
        out AliasEntry entry)
    {
        foreach (var nsDecl in contextNode.Ancestors().OfType<BaseNamespaceDeclarationSyntax>())
        {
            if (TryFindAliasInUsings(nsDecl.Usings, aliasName, out entry))
                return true;
        }

        if (contextNode.SyntaxTree.GetCompilationUnitRoot() is { } root
            && TryFindAliasInUsings(root.Usings, aliasName, out entry))
        {
            return true;
        }

        return context.GlobalAliases.TryGetValue(aliasName, out entry!);
    }

    private static bool TryFindAliasInUsings(
        SyntaxList<UsingDirectiveSyntax> usings,
        string aliasName,
        out AliasEntry entry)
    {
        foreach (var u in usings)
        {
            if (u.Alias is not null
                && u.Alias.Name.Identifier.ValueText.Equals(aliasName, StringComparison.Ordinal)
                && u.NamespaceOrType is not null
                && TryExtractParsedTypeName(u.NamespaceOrType, out var target))
            {
                entry = new AliasEntry(target, u);
                return true;
            }
        }

        entry = null!;
        return false;
    }

    private static string? TryResolveViaUsings(
        SyntaxList<UsingDirectiveSyntax> usings,
        string joined,
        string? currentNamespace,
        ModAnalysisContext context)
    {
        foreach (var u in usings)
        {
            if (u.Alias is not null || u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) || u.NamespaceOrType is null)
                continue;

            if (!TryExtractParsedTypeName(u.NamespaceOrType, out var target))
                continue;

            var targetName = string.Join(".", target.Segments);
            if (!target.IsGlobalQualified && !string.IsNullOrEmpty(currentNamespace))
            {
                if (TryLookupKnownType($"{currentNamespace}.{targetName}.{joined}", context) is { } relativeHit)
                    return relativeHit;
            }

            if (TryLookupKnownType($"{targetName}.{joined}", context) is { } directHit)
                return directHit;
        }

        return null;
    }

    private static string? TryLookupKnownType(string fullKey, ModAnalysisContext context)
    {
        if (context.DeclaredTypeKinds.ContainsKey(fullKey) || KnownExternalTypeKeys.Contains(fullKey))
            return fullKey;

        // Outer.Inner also names a nested type that Outer inherits from one of its base types.
        var dot = fullKey.LastIndexOf('.');
        if (dot <= 0 || TryLookupKnownType(fullKey[..dot], context) is not { } ownerKey)
            return null;

        var memberName = fullKey[(dot + 1)..];
        var visited = new HashSet<string>(StringComparer.Ordinal) { ownerKey };
        var pending = new Queue<string>();
        pending.Enqueue(ownerKey);
        while (pending.TryDequeue(out var current))
        {
            if (!context.BaseTypesByTypeKey.TryGetValue(current, out var bases))
                continue;

            foreach (var baseKey in bases)
            {
                if (!visited.Add(baseKey))
                    continue;

                var candidate = $"{baseKey}.{memberName}";
                if (context.DeclaredTypeKinds.ContainsKey(candidate))
                    return candidate;

                pending.Enqueue(baseKey);
            }
        }

        return null;
    }

    private static bool TryExtractParsedTypeName(TypeSyntax type, out ParsedTypeName parsed)
    {
        while (type is NullableTypeSyntax nullable)
            type = nullable.ElementType;

        if (type is not NameSyntax name)
        {
            parsed = null!;
            return false;
        }

        var segments = new List<string>();
        var isGlobal = false;
        if (!AppendNameSegments(name, segments, ref isGlobal) || segments.Count == 0)
        {
            parsed = null!;
            return false;
        }

        parsed = new ParsedTypeName(segments, isGlobal);
        return true;
    }

    private static bool TryExtractExpressionTypeName(ExpressionSyntax expr, out ParsedTypeName parsed)
    {
        expr = UnwrapParentheses(expr);
        var segments = new List<string>();
        var isGlobal = false;

        if (!AppendExpressionNameSegments(expr, segments, ref isGlobal) || segments.Count == 0)
        {
            parsed = null!;
            return false;
        }

        parsed = new ParsedTypeName(segments, isGlobal);
        return true;
    }

    private static bool AppendNameSegments(NameSyntax name, List<string> segments, ref bool isGlobal)
    {
        switch (name)
        {
            case IdentifierNameSyntax id:
                segments.Add(id.Identifier.ValueText);
                return true;
            case GenericNameSyntax gen:
                segments.Add(gen.Identifier.ValueText);
                return true;
            case QualifiedNameSyntax qual:
                return AppendNameSegments(qual.Left, segments, ref isGlobal)
                    && AppendNameSegments(qual.Right, segments, ref isGlobal);
            case AliasQualifiedNameSyntax alias:
                if (alias.Alias.Identifier.ValueText.Equals("global", StringComparison.Ordinal))
                    isGlobal = true;
                else
                    segments.Add(alias.Alias.Identifier.ValueText);
                return AppendNameSegments(alias.Name, segments, ref isGlobal);
            default:
                return false;
        }
    }

    private static bool AppendExpressionNameSegments(ExpressionSyntax expr, List<string> segments, ref bool isGlobal)
    {
        switch (expr)
        {
            case NameSyntax name:
                return AppendNameSegments(name, segments, ref isGlobal);
            case MemberAccessExpressionSyntax ma:
                return AppendExpressionNameSegments(ma.Expression, segments, ref isGlobal)
                    && AppendNameSegments(ma.Name, segments, ref isGlobal);
            default:
                return false;
        }
    }

    private static List<string> ExtractNameSegments(NameSyntax name)
    {
        var segments = new List<string>();
        var ignoredGlobal = false;
        AppendNameSegments(name, segments, ref ignoredGlobal);
        return segments;
    }

    internal static string ExtractSimpleTypeName(TypeSyntax type)
    {
        return type switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax gen => gen.Identifier.ValueText,
            QualifiedNameSyntax qual => ExtractSimpleTypeName(qual.Right),
            AliasQualifiedNameSyntax alias => ExtractSimpleTypeName(alias.Name),
            PredefinedTypeSyntax pre => pre.Keyword.ValueText,
            NullableTypeSyntax nullable => ExtractSimpleTypeName(nullable.ElementType),
            _ => string.Empty,
        };
    }

    private static string ExtractSimpleName(NameSyntax name)
    {
        return name switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            GenericNameSyntax gen => gen.Identifier.ValueText,
            QualifiedNameSyntax qual => ExtractSimpleName(qual.Right),
            AliasQualifiedNameSyntax alias => ExtractSimpleName(alias.Name),
            _ => string.Empty,
        };
    }

    internal static string ExtractSimpleReceiverName(ExpressionSyntax receiver)
    {
        return receiver switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => ExtractSimpleName(alias.Name),
            _ => string.Empty,
        };
    }

    internal static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expr)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
            expr = paren.Expression;
        return expr;
    }

    internal static string GetTypeKey(BaseTypeDeclarationSyntax typeDecl)
    {
        var parts = new List<string> { typeDecl.Identifier.ValueText };
        var parent = typeDecl.Parent;
        while (parent is not null)
        {
            switch (parent)
            {
                case TypeDeclarationSyntax outerType:
                    parts.Add(outerType.Identifier.ValueText);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    var nsSegs = ExtractNameSegments(ns.Name);
                    for (var i = nsSegs.Count - 1; i >= 0; i--)
                        parts.Add(nsSegs[i]);
                    break;
            }

            parent = parent.Parent;
        }

        parts.Reverse();
        return string.Join(".", parts);
    }

    internal static int LineOf(SyntaxNode node) =>
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    internal static int LineOf(SyntaxToken token) =>
        token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
