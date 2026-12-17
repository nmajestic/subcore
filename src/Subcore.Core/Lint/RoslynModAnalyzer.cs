using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Subcore.Core.Lint;

public static class RoslynModAnalyzer
{
    private static readonly CSharpParseOptions ParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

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

    private static readonly HashSet<string> ExposableBaseTypeKeys = new(StringComparer.Ordinal)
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

    private static readonly HashSet<string> ExposeMethodNames = new(StringComparer.Ordinal)
    {
        "ExposeData",
        "PostExposeData",
    };

    private static readonly HashSet<string> HarmonyBaseTypeKeys = new(StringComparer.Ordinal)
    {
        "HarmonyLib.Harmony",
    };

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

    public static void Analyze(string modRoot, List<LintIssue> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(issues);

        var sourceFiles = EnumerateModSourceFiles(modRoot);
        if (sourceFiles.Count == 0)
            return;

        var parsed = new List<ParsedFile>(sourceFiles.Count);
        foreach (var (fullPath, relPath) in sourceFiles)
        {
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(text, ParseOptions, path: relPath);
            var root = tree.GetCompilationUnitRoot();
            parsed.Add(new ParsedFile(relPath, tree, root));
        }

        if (parsed.Count == 0)
            return;

        var context = BuildModContext(parsed);

        foreach (var file in parsed)
        {
            AnalyzePerTickAllocations(file, issues);
            AnalyzeHarmonyInvocations(file, context, issues);
            AnalyzeHardcodedUiStrings(file, issues);
        }

        foreach (var classGroup in context.ClassGroups.Values)
        {
            AnalyzeExposableFields(classGroup, context, issues);
            AnalyzeDefOfHygiene(classGroup, context, issues);
            AnalyzeHarmonyPatchClass(classGroup, context, issues);
        }
    }

    internal static List<(string FullPath, string RelPath)> EnumerateModSourceFiles(string modRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var sourceDir = Path.Combine(root, "Source");
        if (!Directory.Exists(sourceDir))
            return [];

        var results = new List<(string FullPath, string RelPath)>();
        foreach (var csFile in Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var relFromSource = Path.GetRelativePath(sourceDir, csFile).Replace('\\', '/');
            if (ShouldExcludeSourceFile(relFromSource))
                continue;

            var relFromRoot = Path.GetRelativePath(root, csFile).Replace('\\', '/');
            results.Add((csFile, relFromRoot));
        }

        results.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelPath, b.RelPath));
        return results;
    }

    internal static bool ShouldExcludeSourceFile(string relFromSource)
    {
        var segments = relFromSource.Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i];
            if (segment.StartsWith('.')
                || segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("Tests", StringComparison.OrdinalIgnoreCase)
                || segment.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static ModAnalysisContext BuildModContext(List<ParsedFile> files)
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

        foreach (var (typeDecl, fullKey) in typesWithBases)
        {
            if (!baseTypesByTypeKey.TryGetValue(fullKey, out var bases))
            {
                bases = new HashSet<string>(StringComparer.Ordinal);
                baseTypesByTypeKey[fullKey] = bases;
            }

            foreach (var bt in typeDecl.BaseList!.Types)
            {
                var resolvedBase = ResolveTypeKey(bt.Type, typeDecl, context, excludeSelfType: true);
                if (!string.IsNullOrEmpty(resolvedBase))
                    bases.Add(resolvedBase);
            }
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

    private static void AnalyzePerTickAllocations(ParsedFile file, List<LintIssue> issues)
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
                    LineOf(firstNode),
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
                    LineOf(creation),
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
                    LineOf(addExpr),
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
                    LineOf(addAssign),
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
                    LineOf(interpolated),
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
            var simple = ExtractSimpleTypeName(explicitCreation.Type);
            return AllocationCollectionTypes.Contains(simple) ? simple : null;
        }

        if (creation is ImplicitObjectCreationExpressionSyntax)
        {
            if (creation.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax varDecl } })
            {
                var simple = ExtractSimpleTypeName(varDecl.Type);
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
        var simple = ExtractSimpleTypeName(type);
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
            var unwrapped = UnwrapParentheses(operand);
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
        expr = UnwrapParentheses(expr);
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
        expr = UnwrapParentheses(expr);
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
        expr = UnwrapParentheses(expr);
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
        expr = UnwrapParentheses(expr);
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
        expr = UnwrapParentheses(expr);
        return expr is BinaryExpressionSyntax bin
            && bin.IsKind(SyntaxKind.EqualsExpression)
            && (IsTicksModuloExpression(bin.Left) || IsTicksModuloExpression(bin.Right));
    }

    private static bool IsNegatedTicksModuloCondition(ExpressionSyntax expr)
    {
        expr = UnwrapParentheses(expr);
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
        expr = UnwrapParentheses(expr);
        if (expr is not BinaryExpressionSyntax bin || !bin.IsKind(SyntaxKind.ModuloExpression))
            return false;

        var right = UnwrapParentheses(bin.Right);
        if (TryGetIntegerLiteral(right, out var divisor) && divisor <= 1)
            return false;

        return bin.Left.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(id => id.Identifier.ValueText.Equals("TicksGame", StringComparison.Ordinal)
                || id.Identifier.ValueText.Equals("TicksAbs", StringComparison.Ordinal));
    }

    private static bool IsZeroLiteral(ExpressionSyntax expr) =>
        TryGetIntegerLiteral(UnwrapParentheses(expr), out var value) && value == 0;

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
        expr = UnwrapParentheses(expr);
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

    private static void AnalyzeExposableFields(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        if (!InheritsAny(group.FullKey, ExposableBaseTypeKeys, context.BaseTypesByTypeKey))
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

                if (HasAttribute(field.AttributeLists, "Unsaved"))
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
                        LineOf(variable),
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

    private static void AnalyzeDefOfHygiene(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        if (!group.Declarations.Any(d => HasAttribute(d.Decl.AttributeLists, "DefOf")))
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
                LineOf(first.Decl.Identifier),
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
                        LineOf(variable),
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
            var receiverName = ExtractSimpleReceiverName(access.Expression);
            if (!receiverName.Equals("DefOfHelper", StringComparison.Ordinal))
                return false;
        }

        if (invocation.ArgumentList.Arguments.Count != 1)
            return false;

        if (UnwrapParentheses(invocation.ArgumentList.Arguments[0].Expression) is not TypeOfExpressionSyntax typeOfExpr)
            return false;

        var resolvedType = ResolveTypeKey(typeOfExpr.Type, typeOfExpr, context);
        if (!string.IsNullOrEmpty(resolvedType) && context.DeclaredTypeKinds.ContainsKey(resolvedType))
            return resolvedType.Equals(group.FullKey, StringComparison.Ordinal);

        return ExtractSimpleTypeName(typeOfExpr.Type).Equals(group.SimpleName, StringComparison.Ordinal);
    }

    private static void AnalyzeHarmonyPatchClass(ClassGroup group, ModAnalysisContext context, List<LintIssue> issues)
    {
        var isHarmonyPatchClass = group.Declarations.Any(d => HasAttribute(d.Decl.AttributeLists, "HarmonyPatch"));

        foreach (var (file, classDecl) in group.Declarations)
        {
            foreach (var method in classDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                var methodName = method.Identifier.ValueText;
                var hasPatchAttr = HarmonyPatchMethodAttributes.Any(attr => HasAttribute(method.AttributeLists, attr));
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
                        LineOf(method.Identifier),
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
                            LineOf(param),
                            $"Remove 'ref'/'out' from parameter '{paramName}'."));
                    }
                    else if (paramName.Equals("__instance", StringComparison.Ordinal)
                        && param.Type is not null
                        && IsKnownReferenceType(param.Type, param, context))
                    {
                        issues.Add(new LintIssue(
                            LintSeverity.Error,
                            "harmony",
                            "harmony_invalid_instance_param",
                            $"Harmony 3.0 rejects 'ref'/'out' on reference-type '__instance' in '{group.SimpleName}.{methodName}'.",
                            file.RelPath,
                            LineOf(param),
                            "Remove 'ref'/'out' from '__instance' (only value-type targets allow 'ref __instance')."));
                    }
                }
            }
        }
    }

    private static void AnalyzeHarmonyInvocations(ParsedFile file, ModAnalysisContext context, List<LintIssue> issues)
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

                var enclosingKey = GetTypeKey(enclosingType);
                if (context.TypeKeysWithParameterlessPatchAll.Contains(enclosingKey))
                    continue;

                if (!InheritsAny(enclosingKey, HarmonyBaseTypeKeys, context.BaseTypesByTypeKey))
                    continue;

                issues.Add(new LintIssue(
                    LintSeverity.Error,
                    "harmony",
                    "harmony_parameterless_patchall",
                    "Parameterless Harmony.PatchAll() is deprecated/removed in Harmony 3.0.",
                    file.RelPath,
                    LineOf(unqualifiedId),
                    "Pass the assembly explicitly: harmony.PatchAll(typeof(ModEntry).Assembly)."));
                continue;
            }

            if (invocation.Expression is not MemberAccessExpressionSyntax access)
                continue;

            if (!access.Name.Identifier.ValueText.Equals("PatchAll", StringComparison.Ordinal))
                continue;

            if (IsNonHarmonyPatchAllReceiver(UnwrapParentheses(access.Expression), invocation, context))
                continue;

            issues.Add(new LintIssue(
                LintSeverity.Error,
                "harmony",
                "harmony_parameterless_patchall",
                "Parameterless Harmony.PatchAll() is deprecated/removed in Harmony 3.0.",
                file.RelPath,
                LineOf(access.Name),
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

            var enclosingKey = GetTypeKey(enclosingType);
            if (receiver is ThisExpressionSyntax
                && context.TypeKeysWithParameterlessPatchAll.Contains(enclosingKey))
            {
                return true;
            }

            return !InheritsAny(enclosingKey, HarmonyBaseTypeKeys, context.BaseTypesByTypeKey);
        }

        if (receiver is ObjectCreationExpressionSyntax creation)
        {
            var createdTypeKey = ResolveTypeKey(creation.Type, creation, context);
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

        var staticReceiverTypeKey = ResolveExpressionAsTypeKey(receiver, invocation, context);
        if (!string.IsNullOrEmpty(staticReceiverTypeKey)
            && !IsHarmonyTypeKey(staticReceiverTypeKey, context)
            && context.TypeKeysWithParameterlessPatchAll.Contains(staticReceiverTypeKey))
        {
            return true;
        }

        return false;
    }

    private static bool IsHarmonyTypeKey(string typeKey, ModAnalysisContext context) =>
        HarmonyBaseTypeKeys.Contains(typeKey)
        || InheritsAny(typeKey, HarmonyBaseTypeKeys, context.BaseTypesByTypeKey);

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
                    return ResolveTypeKey(param.Type, param, context);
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
                            return ResolveTypeKey(decl.Type, decl, context);

                        if (variable.Initializer is not null)
                        {
                            var initExpr = UnwrapParentheses(variable.Initializer.Value);
                            if (initExpr is ObjectCreationExpressionSyntax objCreate)
                                return ResolveTypeKey(objCreate.Type, objCreate, context);
                            if (initExpr is CastExpressionSyntax cast)
                                return ResolveTypeKey(cast.Type, cast, context);
                        }
                    }
                }
            }
        }

        var enclosingType = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (enclosingType is not null)
        {
            var typeKey = GetTypeKey(enclosingType);
            IEnumerable<TypeDeclarationSyntax> decls = context.ClassGroups.TryGetValue(typeKey, out var group)
                ? group.Declarations.Select(d => (TypeDeclarationSyntax)d.Decl)
                : [enclosingType];

            foreach (var decl in decls)
            {
                foreach (var field in decl.Members.OfType<FieldDeclarationSyntax>())
                {
                    if (field.Declaration.Variables.Any(v => v.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal)))
                        return ResolveTypeKey(field.Declaration.Type, field, context);
                }

                foreach (var prop in decl.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (prop.Identifier.ValueText.Equals(identifierName, StringComparison.Ordinal))
                        return ResolveTypeKey(prop.Type, prop, context);
                }
            }
        }

        return null;
    }

    private static void AnalyzeHardcodedUiStrings(ParsedFile file, List<LintIssue> issues)
    {
        foreach (var invocation in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax access)
                continue;

            var methodName = access.Name.Identifier.ValueText;
            var receiverName = ExtractSimpleReceiverName(access.Expression);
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
            if (!ExtractSimpleTypeName(creation.Type).Equals("FloatMenuOption", StringComparison.Ordinal))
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
            EmitHardcodedUiIssue("LetterStack.ReceiveLetter", labelVal, relPath, LineOf(labelArg), issues);
            return;
        }

        // Check second argument ('text') only when it is explicitly named 'text' or part of the (label, text, def, ...) overload.
        var textArg = FindArgument(args, "text", 1);
        if (textArg is not null
            && !IsNamedArgument(textArg, "debugInfo")
            && (IsNamedArgument(textArg, "text") || args.Count >= 3 || (labelArg is not null && LooksLikeStringOrTranslate(labelArg.Expression)))
            && TryGetHardcodedUiLiteral(textArg.Expression, out var textVal))
        {
            EmitHardcodedUiIssue("LetterStack.ReceiveLetter", textVal, relPath, LineOf(textArg), issues);
        }
    }

    private static void CheckHardcodedUiLiteral(ArgumentSyntax? arg, string apiName, string relPath, List<LintIssue> issues)
    {
        if (arg is null)
            return;

        if (TryGetHardcodedUiLiteral(arg.Expression, out var value))
            EmitHardcodedUiIssue(apiName, value, relPath, LineOf(arg), issues);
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
        expr = UnwrapParentheses(expr);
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

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> attributeLists, string simpleAttributeName)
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

    private static bool InheritsAny(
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

    private static bool IsKnownReferenceType(TypeSyntax type, SyntaxNode contextNode, ModAnalysisContext context)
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

    private static string? ResolveTypeKey(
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

    private static string? ResolveExpressionAsTypeKey(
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

    private static string ExtractSimpleTypeName(TypeSyntax type)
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

    private static string ExtractSimpleReceiverName(ExpressionSyntax receiver)
    {
        return receiver switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => ExtractSimpleName(alias.Name),
            _ => string.Empty,
        };
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expr)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
            expr = paren.Expression;
        return expr;
    }

    private static ExpressionSyntax UnwrapParenthesesAndTaggedStringCast(ExpressionSyntax expr)
    {
        while (true)
        {
            if (expr is ParenthesizedExpressionSyntax paren)
            {
                expr = paren.Expression;
            }
            else if (expr is CastExpressionSyntax cast
                && ExtractSimpleTypeName(cast.Type).Equals("TaggedString", StringComparison.Ordinal))
            {
                expr = cast.Expression;
            }
            else
            {
                return expr;
            }
        }
    }

    private static string GetTypeKey(BaseTypeDeclarationSyntax typeDecl)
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

    private static int LineOf(SyntaxNode node) =>
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static int LineOf(SyntaxToken token) =>
        token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private enum DeclaredTypeKind
    {
        ReferenceType,
        ValueType,
    }

    private sealed record ParsedFile(string RelPath, SyntaxTree Tree, CompilationUnitSyntax Root);

    private sealed record ParsedTypeName(IReadOnlyList<string> Segments, bool IsGlobalQualified);

    private sealed record AliasEntry(ParsedTypeName Target, UsingDirectiveSyntax Directive);

    private sealed class ClassGroup(string simpleName, string fullKey)
    {
        public string SimpleName { get; } = simpleName;
        public string FullKey { get; } = fullKey;
        public List<(ParsedFile File, ClassDeclarationSyntax Decl)> Declarations { get; } = [];
    }

    private sealed record ModAnalysisContext(
        Dictionary<string, ClassGroup> ClassGroups,
        Dictionary<string, HashSet<string>> BaseTypesByTypeKey,
        Dictionary<string, DeclaredTypeKind> DeclaredTypeKinds,
        HashSet<string> TypeKeysWithParameterlessPatchAll,
        IReadOnlyList<string> GlobalUsingNamespaces,
        Dictionary<string, AliasEntry> GlobalAliases);
}
