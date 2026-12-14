using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

/// <summary>
/// Generates idiomatic, compile-and-apply-ready Harmony 3.0 C# patch skeletons
/// from an indexed <see cref="SourceIndexHandle"/>.
/// </summary>
public static partial class PatchSkeletonGenerator
{
    private const int TinyMethodInstructionThreshold = 12;

    private static readonly string[] HotMethodFragments =
    [
        "Tick",
        "OnGUI",
        "Draw",
        "DoWindowContents",
        "Update",
        "FixedUpdate",
        "LateUpdate",
        "Render"
    ];

    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this",
        "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while"
    };

    private sealed record MemberCandidate(
        string Id,
        string TypeId,
        string Assembly,
        string Kind,
        string Name,
        string Signature,
        int MetadataToken,
        string TypeFullName,
        string TypeSimpleName,
        string AssemblyPath);

    private sealed record ResolvedTarget(
        MemberCandidate Candidate,
        bool ExplicitStateMachineMoveNext,
        string? ExplicitStateMachineMethodName);

    /// <summary>
    /// Resolves <paramref name="request"/> against the symbol graph in <paramref name="handle"/>,
    /// inspects the target IL metadata, and generates a Harmony 3.0 C# patch skeleton.
    /// </summary>
    public static PatchSkeletonResult Generate(
        SourceIndexHandle handle,
        PatchSkeletonRequest request,
        AssemblyRedirects? redirects = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(request);

        var rawTarget = request.Target ?? string.Empty;
        var patchKind = (request.PatchKind ?? string.Empty).Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(patchKind) || !SkeletonPatchKinds.All.Contains(patchKind))
        {
            return Failure(
                handle.BuildKey,
                rawTarget,
                patchKind,
                $"Unknown patch kind '{request.PatchKind}'. Expected one of: {string.Join(", ", SkeletonPatchKinds.All)}.");
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
            return Failure(handle.BuildKey, rawTarget, patchKind, "Target is required.");

        var target = rawTarget.Trim();
        var conns = new List<SqliteConnection>(2);
        try
        {
            conns.Add(SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true));
            if (request.IncludeMods &&
                !string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) &&
                File.Exists(handle.ModsSymbolsDbPath))
            {
                conns.Add(SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true));
            }

            var resolution = ResolveTarget(conns, target, handle.BuildKey, patchKind);
            if (resolution.ErrorResult is not null)
                return resolution.ErrorResult;

            var resolved = resolution.Target!;
            var candidate = resolved.Candidate;

            if (string.IsNullOrWhiteSpace(candidate.AssemblyPath) || !File.Exists(candidate.AssemblyPath))
            {
                return Failure(
                    handle.BuildKey,
                    target,
                    patchKind,
                    $"Assembly file for '{candidate.Assembly}' was not found on disk at '{candidate.AssemblyPath}'.",
                    candidate.Id,
                    candidate.Signature,
                    candidate.Assembly);
            }

            var searchDirs = CollectAssemblySearchDirs(conns);
            using var peFile = new PEFile(candidate.AssemblyPath);
            using var resolver = new DecompileResolver(candidate.AssemblyPath, redirects, searchDirs);
            var typeSystem = new DecompilerTypeSystem(peFile, resolver);
            var mainModule = typeSystem.MainModule;

            var entityHandle = MetadataTokens.EntityHandle(candidate.MetadataToken);
            if (entityHandle.Kind != HandleKind.MethodDefinition)
            {
                return Failure(
                    handle.BuildKey,
                    target,
                    patchKind,
                    $"Resolved member '{candidate.Id}' is not a method definition.",
                    candidate.Id,
                    candidate.Signature,
                    candidate.Assembly);
            }

            var methodHandle = (MethodDefinitionHandle)entityHandle;
            var method = mainModule.GetDefinition(methodHandle);
            if (method is null)
            {
                return Failure(
                    handle.BuildKey,
                    target,
                    patchKind,
                    $"Could not load method metadata for '{candidate.Id}' from '{candidate.AssemblyPath}'.",
                    candidate.Id,
                    candidate.Signature,
                    candidate.Assembly);
            }

            return GenerateFromMethod(
                handle,
                request,
                patchKind,
                target,
                resolved,
                peFile,
                methodHandle,
                method);
        }
        finally
        {
            foreach (var conn in conns)
                conn.Dispose();
        }
    }

    private static PatchSkeletonResult GenerateFromMethod(
        SourceIndexHandle handle,
        PatchSkeletonRequest request,
        string patchKind,
        string target,
        ResolvedTarget resolved,
        PEFile peFile,
        MethodDefinitionHandle methodHandle,
        IMethod method)
    {
        var candidate = resolved.Candidate;
        var hasIlBody = IlBodyHasher.TryDecodeBody(peFile, methodHandle, out _, out var instructions, out _);

        if (!hasIlBody && patchKind != SkeletonPatchKinds.Transpiler)
        {
            return Failure(
                handle.BuildKey,
                target,
                patchKind,
                $"Cannot generate a {patchKind} patch for '{candidate.Signature}': method has no IL body (abstract/extern/interface). Patch a concrete override or a caller instead.",
                candidate.Id,
                candidate.Signature,
                candidate.Assembly);
        }

        var warnings = new List<string>();

        if (hasIlBody && (instructions.Count <= TinyMethodInstructionThreshold || (method.IsAccessor && instructions.Count <= 16)))
        {
            warnings.Add(
                $"Target has only {instructions.Count} IL instructions and may be inlined by the JIT; consider patching callers or using [HarmonyInfix].");
        }

        if (IsHotMethod(method.Name))
        {
            warnings.Add(
                $"Target '{method.Name}' runs on a hot tick/render path; keep the patch allocation-free and fast.");
        }

        if (!string.Equals(candidate.Assembly, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(
                $"Target lives in '{candidate.Assembly}', outside WaylithClr.JitPatchableAssemblies (Assembly-CSharp); patching non-game/stub assemblies is unsupported or may behave differently.");
        }

        if (method.IsConstructor && method.IsStatic)
        {
            warnings.Add("Patching a static constructor can run prematurely under detour fallback.");
        }

        if (hasIlBody &&
            patchKind == SkeletonPatchKinds.Postfix &&
            instructions.Any(i => i.OpCode == ILOpCode.Throw) &&
            !instructions.Any(i => i.OpCode == ILOpCode.Ret))
        {
            warnings.Add("Target method never returns normally (always throws); a Postfix will never execute.");
        }

        CollectOtherPatchingModsWarning(handle, request, method, warnings);

        // Validate requested parameter names & private fields before emitting code
        var paramResolution = SelectParameters(method, request.IncludeParams, out var paramError);
        if (paramError is not null)
        {
            return Failure(
                handle.BuildKey,
                target,
                patchKind,
                paramError,
                candidate.Id,
                candidate.Signature,
                candidate.Assembly,
                warnings);
        }

        var resolvedFields = ResolvePrivateFields(method.DeclaringTypeDefinition, request.PrivateFields, out var fieldError);
        if (fieldError is not null)
        {
            return Failure(
                handle.BuildKey,
                target,
                patchKind,
                fieldError,
                candidate.Id,
                candidate.Signature,
                candidate.Assembly,
                warnings);
        }

        var ns = ResolveNamespace(request.Namespace, request.ModRoot);
        var className = !string.IsNullOrWhiteSpace(request.ClassName)
            ? SanitizeIdentifier(request.ClassName.Trim())
            : BuildDefaultClassName(candidate.TypeSimpleName, method.Name);

        var isIterator = resolved.ExplicitStateMachineMoveNext || HasAttribute(method, "System.Runtime.CompilerServices.IteratorStateMachineAttribute");
        var isAsync = HasAttribute(method, "System.Runtime.CompilerServices.AsyncStateMachineAttribute");
        var isStateMachine = isIterator || isAsync;

        var code = RenderPatchClass(
            ns,
            className,
            patchKind,
            method,
            resolved,
            isIterator,
            isAsync,
            isStateMachine,
            paramResolution,
            resolvedFields,
            request.IncludeState,
            request.GenericTypeArgs,
            warnings);

        var bootstrap = "new Harmony(\"your.mod.id\").PatchAll(typeof(ModEntry).Assembly);";

        return new PatchSkeletonResult(
            Ok: true,
            BuildKey: handle.BuildKey,
            Target: target,
            PatchKind: patchKind,
            ResolvedMemberId: candidate.Id,
            ResolvedSignature: candidate.Signature,
            TargetAssembly: candidate.Assembly,
            SuggestedFileName: $"{className}.cs",
            Code: code,
            BootstrapSnippet: bootstrap,
            Warnings: warnings,
            Error: null);
    }

    private static string RenderPatchClass(
        string ns,
        string className,
        string patchKind,
        IMethod method,
        ResolvedTarget resolved,
        bool isIterator,
        bool isAsync,
        bool isStateMachine,
        IReadOnlyList<IParameter> selectedParams,
        IReadOnlyList<IField> privateFields,
        bool includeState,
        string? genericTypeArgs,
        IReadOnlyList<string> warnings)
    {
        var sb = new StringBuilder();
        var declaringAccessible = method.DeclaringTypeDefinition is not null && IsTypeAccessible(method.DeclaringTypeDefinition);
        var needsSystem = patchKind == SkeletonPatchKinds.Finalizer ||
                          method.Parameters.Count > 0 ||
                          method.TypeParameters.Count > 0 ||
                          !declaringAccessible;
        var needsReflection = resolved.ExplicitStateMachineMoveNext ||
                              method.TypeParameters.Count > 0 ||
                              !declaringAccessible;

        if (needsSystem)
            sb.AppendLine("using System;");
        if (patchKind == SkeletonPatchKinds.Transpiler)
        {
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using System.Reflection.Emit;");
        }
        if (needsReflection)
            sb.AppendLine("using System.Reflection;");
        sb.AppendLine("using HarmonyLib;");
        sb.AppendLine();
        sb.Append("namespace ").Append(ns).AppendLine(";");
        sb.AppendLine();

        foreach (var warning in warnings)
            sb.Append("// WARNING: ").AppendLine(warning);

        var genericMap = BuildGenericArgMap(method, genericTypeArgs);
        var (attributes, targetMethodCode) = BuildTargeting(method, resolved, isIterator, isAsync, genericTypeArgs);
        foreach (var attr in attributes)
            sb.AppendLine(attr);

        sb.Append("public static class ").AppendLine(className);
        sb.AppendLine("{");

        if (targetMethodCode is not null)
        {
            sb.AppendLine(targetMethodCode);
            sb.AppendLine();
        }

        if (patchKind == SkeletonPatchKinds.Transpiler)
        {
            RenderTranspilerMethod(sb);
        }
        else
        {
            RenderHookMethod(
                sb,
                patchKind,
                method,
                isIterator,
                isStateMachine,
                selectedParams,
                privateFields,
                includeState,
                genericMap);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void RenderTranspilerMethod(StringBuilder sb)
    {
        sb.AppendLine("    [HarmonyTranspiler]");
        sb.AppendLine("    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)");
        sb.AppendLine("    {");
        sb.AppendLine("        var matcher = new CodeMatcher(instructions, generator);");
        sb.AppendLine("        // Example: match a call or property getter (Harmony 3.0 CodeMatch.GetsProperty / SetsProperty)");
        sb.AppendLine("        // matcher.MatchStartForward(CodeMatch.Calls(...))");
        sb.AppendLine("        //        .ThrowIfInvalid(\"Expected target instruction not found\");");
        sb.AppendLine("        return matcher.InstructionEnumeration();");
        sb.AppendLine("    }");
    }

    private static void RenderHookMethod(
        StringBuilder sb,
        string patchKind,
        IMethod method,
        bool isIterator,
        bool isStateMachine,
        IReadOnlyList<IParameter> selectedParams,
        IReadOnlyList<IField> privateFields,
        bool includeState,
        IReadOnlyDictionary<string, string>? genericMap)
    {
        var parameters = new List<string>();
        var comments = new List<string>();

        if (patchKind == SkeletonPatchKinds.Finalizer)
            parameters.Add("Exception? __exception");

        var declaringType = method.DeclaringTypeDefinition;
        if (!method.IsStatic && declaringType is not null)
        {
            if (isStateMachine)
            {
                comments.Add("// Note: __instance inside a state machine MoveNext() is the compiler-generated state machine.");
            }
            else if (declaringType.Kind == TypeKind.Struct)
            {
                var typeName = IsTypeAccessible(declaringType)
                    ? FormatCSharpType(declaringType)
                    : "object";
                parameters.Add(typeName == "object" ? "object __instance" : $"ref {typeName} __instance");
            }
            else
            {
                var typeName = IsTypeAccessible(declaringType)
                    ? FormatCSharpType(declaringType)
                    : "object";
                parameters.Add($"{typeName} __instance");
            }
        }

        if (patchKind is SkeletonPatchKinds.Postfix or SkeletonPatchKinds.Prefix)
        {
            if (isIterator && patchKind == SkeletonPatchKinds.Postfix)
            {
                parameters.Add("ref bool __result");
            }
            else if (!isStateMachine && method.ReturnType.Kind != TypeKind.Void)
            {
                if (IsTypeAccessible(method.ReturnType))
                {
                    var retType = FormatCSharpType(method.ReturnType, genericMap);
                    parameters.Add($"ref {retType} __result");
                }
                else
                {
                    parameters.Add("object __result");
                }
            }
        }

        if (includeState)
        {
            if (patchKind == SkeletonPatchKinds.Prefix)
                parameters.Add("out object? __state");
            else if (patchKind == SkeletonPatchKinds.Postfix)
                parameters.Add("object? __state");
        }

        if (isStateMachine)
        {
            if (method.Parameters.Count > 0)
                comments.Add("// Note: original method parameters are captured as fields on the state machine, not MoveNext() parameters.");
        }
        else
        {
            foreach (var p in selectedParams)
            {
                var pName = EscapeIdentifier(p.Name);
                if (p.ReferenceKind is ReferenceKind.Ref or ReferenceKind.Out)
                {
                    var elemType = p.Type is ByReferenceType br ? br.ElementType : p.Type;
                    var typeName = IsTypeAccessible(elemType) ? FormatCSharpType(elemType, genericMap) : "object";
                    parameters.Add(typeName == "object" ? $"object {pName}" : $"ref {typeName} {pName}");
                }
                else
                {
                    var rawType = p.Type is ByReferenceType br ? br.ElementType : p.Type;
                    var typeName = IsTypeAccessible(rawType) ? FormatCSharpType(rawType, genericMap) : "object";
                    parameters.Add($"{typeName} {pName}");
                }
            }
        }

        foreach (var field in privateFields)
        {
            var fieldParamName = $"___{field.Name}";
            var fieldType = IsTypeAccessible(field.Type) ? FormatCSharpType(field.Type) : "object";
            if (field.IsReadOnly || field.IsConst || fieldType == "object")
                parameters.Add($"{fieldType} {fieldParamName}");
            else
                parameters.Add($"ref {fieldType} {fieldParamName}");
        }

        var (attrName, returnType, methodName, bodyLines) = patchKind switch
        {
            SkeletonPatchKinds.Prefix => ("[HarmonyPrefix]", "bool", "Prefix",
                includeState
                    ? new[] { "__state = null;", "return true;" }
                    : new[] { "return true;" }),
            SkeletonPatchKinds.Postfix => ("[HarmonyPostfix]", "void", "Postfix", Array.Empty<string>()),
            SkeletonPatchKinds.Finalizer => ("[HarmonyFinalizer]", "Exception?", "Finalizer", new[] { "return __exception;" }),
            _ => throw new InvalidOperationException($"Unsupported patch kind '{patchKind}'.")
        };

        foreach (var comment in comments)
            sb.Append("    ").AppendLine(comment);

        sb.Append("    ").AppendLine(attrName);
        sb.Append("    public static ").Append(returnType).Append(' ').Append(methodName)
            .Append('(').Append(string.Join(", ", parameters)).AppendLine(")");
        sb.AppendLine("    {");
        foreach (var line in bodyLines)
            sb.Append("        ").AppendLine(line);
        sb.AppendLine("    }");
    }

    private static (IReadOnlyList<string> Attributes, string? TargetMethodCode) BuildTargeting(
        IMethod method,
        ResolvedTarget resolved,
        bool isIterator,
        bool isAsync,
        string? genericTypeArgs)
    {
        var declaringType = method.DeclaringTypeDefinition!;
        var declaringAccessible = IsTypeAccessible(declaringType);

        if (resolved.ExplicitStateMachineMoveNext && declaringAccessible)
        {
            var outerTypeName = FormatCSharpType(declaringType);
            var smMethodName = resolved.ExplicitStateMachineMethodName ?? method.Name;
            var code = $$"""
                    private static MethodBase TargetMethod()
                    {
                        var inner = AccessTools.FirstInner(typeof({{outerTypeName}}), t => t.Name.Contains("<{{smMethodName}}>"));
                        return AccessTools.Method(inner, "MoveNext");
                    }
                """;
            return (["[HarmonyPatch]"], code);
        }

        if (!declaringAccessible)
        {
            var reflectionName = declaringType.ReflectionName;
            string call;
            if (method.IsConstructor)
            {
                var paramArray = BuildTypeofArray(method.Parameters);
                call = $"AccessTools.Constructor(targetType, {paramArray})";
            }
            else if (method.Parameters.Count > 0 || HasOverloads(method))
            {
                var paramArray = BuildTypeofArray(method.Parameters);
                call = $"AccessTools.Method(targetType, \"{method.Name}\", {paramArray})";
            }
            else
            {
                call = $"AccessTools.Method(targetType, \"{method.Name}\")";
            }

            var code = $$"""
                    private static MethodBase TargetMethod()
                    {
                        var targetType = AccessTools.TypeByName("{{reflectionName}}");
                        return {{call}};
                    }
                """;
            return (["[HarmonyPatch]"], code);
        }

        var typeExpr = $"typeof({FormatCSharpType(declaringType)})";

        if (method.TypeParameters.Count > 0)
        {
            var parsedArgs = ParseGenericTypeArgs(genericTypeArgs, method.TypeParameters.Count, out var hasTodo);
            var genericsExpr = $"new[] {{ {string.Join(", ", parsedArgs.Select(a => $"typeof({a})"))} }}";
            var todoComment = hasTodo ? " // TODO: replace generic type argument(s)" : string.Empty;
            var code = $$"""
                    private static MethodBase TargetMethod()
                    {
                        return AccessTools.Method({{typeExpr}}, "{{method.Name}}", generics: {{genericsExpr}});{{todoComment}}
                    }
                """;
            return (["[HarmonyPatch]"], code);
        }

        if (isIterator)
        {
            var attrs = new List<string>
            {
                $"[HarmonyPatch({typeExpr}, \"{method.Name}\", MethodType.Enumerator)]"
            };
            if (HasOverloads(method))
                attrs.Add($"[HarmonyPatch({BuildTypeofArray(method.Parameters)})]");
            return (attrs, null);
        }

        if (isAsync)
        {
            var attrs = new List<string>
            {
                $"[HarmonyPatch({typeExpr}, \"{method.Name}\", MethodType.Async)]"
            };
            if (HasOverloads(method))
                attrs.Add($"[HarmonyPatch({BuildTypeofArray(method.Parameters)})]");
            return (attrs, null);
        }

        if (method.IsAccessor && method.AccessorOwner is IProperty prop)
        {
            var methodType = prop.Getter == method ? "MethodType.Getter" : "MethodType.Setter";
            var propRef = prop.Accessibility == Accessibility.Public
                ? $"nameof({FormatCSharpType(declaringType)}.{prop.Name})"
                : $"\"{prop.Name}\"";
            return ([$"[HarmonyPatch({typeExpr}, {propRef}, {methodType})]"], null);
        }

        if (method.IsConstructor)
        {
            if (method.IsStatic)
                return ([$"[HarmonyPatch({typeExpr}, MethodType.StaticConstructor)]"], null);

            if (method.Parameters.Count > 0 || HasOverloads(method))
            {
                var paramArray = BuildTypeofArray(method.Parameters);
                var argTypes = BuildArgumentTypesArray(method.Parameters);
                var attr = argTypes is not null
                    ? $"[HarmonyPatch({typeExpr}, MethodType.Constructor, {paramArray}, {argTypes})]"
                    : $"[HarmonyPatch({typeExpr}, MethodType.Constructor, {paramArray})]";
                return ([attr], null);
            }

            return ([$"[HarmonyPatch({typeExpr}, MethodType.Constructor)]"], null);
        }

        var methodRef = method.Accessibility == Accessibility.Public
            ? $"nameof({FormatCSharpType(declaringType)}.{method.Name})"
            : $"\"{method.Name}\"";

        if (HasOverloads(method))
        {
            var paramArray = BuildTypeofArray(method.Parameters);
            var argTypes = BuildArgumentTypesArray(method.Parameters);
            var attr = argTypes is not null
                ? $"[HarmonyPatch({typeExpr}, {methodRef}, {paramArray}, {argTypes})]"
                : $"[HarmonyPatch({typeExpr}, {methodRef}, {paramArray})]";
            return ([attr], null);
        }

        return ([$"[HarmonyPatch({typeExpr}, {methodRef})]"], null);
    }

    private static string BuildTypeofArray(IReadOnlyList<IParameter> parameters)
    {
        if (parameters.Count == 0)
            return "new Type[0]";

        var items = parameters.Select(p =>
        {
            var raw = p.Type is ByReferenceType br ? br.ElementType : p.Type;
            var formatted = IsTypeAccessible(raw) ? FormatCSharpType(raw) : "object";
            return $"typeof({formatted})";
        });
        return $"new[] {{ {string.Join(", ", items)} }}";
    }

    private static string? BuildArgumentTypesArray(IReadOnlyList<IParameter> parameters)
    {
        if (!parameters.Any(p => p.ReferenceKind != ReferenceKind.None))
            return null;

        var items = parameters.Select(p => p.ReferenceKind switch
        {
            ReferenceKind.Ref => "ArgumentType.Ref",
            ReferenceKind.Out => "ArgumentType.Out",
            ReferenceKind.In => "ArgumentType.Ref",
            _ => "ArgumentType.Normal"
        });
        return $"new[] {{ {string.Join(", ", items)} }}";
    }

    private static bool HasOverloads(IMethod method)
    {
        var declaring = method.DeclaringTypeDefinition;
        if (declaring is null)
            return false;

        if (method.IsConstructor)
            return declaring.Methods.Count(m => m.IsConstructor && !m.IsStatic) > 1;

        return declaring.Methods.Count(m => string.Equals(m.Name, method.Name, StringComparison.Ordinal)) > 1;
    }

    private static IReadOnlyList<string> ParseGenericTypeArgs(string? raw, int expectedCount, out bool usedPlaceholder)
    {
        usedPlaceholder = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            usedPlaceholder = true;
            return Enumerable.Repeat("object", expectedCount).ToList();
        }

        var parts = SplitTopLevelComma(raw);
        if (parts.Count == expectedCount)
            return parts.Select(p => p.Trim()).ToList();

        usedPlaceholder = true;
        var result = new List<string>(expectedCount);
        for (var i = 0; i < expectedCount; i++)
            result.Add(i < parts.Count ? parts[i].Trim() : "object");
        return result;
    }

    private static IReadOnlyList<IParameter> SelectParameters(
        IMethod method,
        IReadOnlyList<string>? requestedParams,
        out string? error)
    {
        error = null;
        if (requestedParams is { Count: > 0 })
        {
            var byName = method.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
            var selected = new List<IParameter>(requestedParams.Count);
            foreach (var name in requestedParams)
            {
                if (!byName.TryGetValue(name, out var param))
                {
                    var available = method.Parameters.Count == 0
                        ? "(none)"
                        : string.Join(", ", method.Parameters.Select(p => p.Name));
                    error = $"Parameter '{name}' does not exist on '{method.Name}'. Available parameters: {available}.";
                    return [];
                }
                selected.Add(param);
            }
            return selected;
        }

        return method.Parameters.Count <= 4 ? method.Parameters : [];
    }

    private static IReadOnlyList<IField> ResolvePrivateFields(
        ITypeDefinition? declaringType,
        IReadOnlyList<string>? requestedFields,
        out string? error)
    {
        error = null;
        if (requestedFields is null || requestedFields.Count == 0)
            return [];

        var result = new List<IField>(requestedFields.Count);
        foreach (var rawField in requestedFields)
        {
            var fieldName = rawField.Trim();
            var found = FindFieldInHierarchy(declaringType, fieldName);
            if (found is null)
            {
                error = $"Field '{fieldName}' was not found on '{declaringType?.FullName ?? "<unknown>"}' or its base types.";
                return [];
            }
            result.Add(found);
        }

        return result;
    }

    private static IField? FindFieldInHierarchy(ITypeDefinition? typeDef, string fieldName)
    {
        var current = typeDef;
        while (current is not null)
        {
            var match = current.Fields.FirstOrDefault(f => string.Equals(f.Name, fieldName, StringComparison.Ordinal));
            if (match is not null)
                return match;

            current = current.DirectBaseTypes.FirstOrDefault(t => t.Kind != TypeKind.Interface)?.GetDefinition();
        }
        return null;
    }

    private static void CollectOtherPatchingModsWarning(
        SourceIndexHandle handle,
        PatchSkeletonRequest request,
        IMethod method,
        List<string> warnings)
    {
        if (request.OtherPatchingMods is { Count: > 0 })
        {
            warnings.Add(
                $"Other mods patch this target ({string.Join(", ", request.OtherPatchingMods)}); check load order, priorities, and [HarmonyBefore]/[HarmonyAfter].");
            return;
        }

        if (string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) || !File.Exists(handle.ModsSymbolsDbPath))
            return;

        var typeFullName = method.DeclaringTypeDefinition?.FullName;
        var typeSimpleName = method.DeclaringTypeDefinition?.Name;
        if (string.IsNullOrWhiteSpace(typeFullName) || string.IsNullOrWhiteSpace(typeSimpleName))
            return;

        try
        {
            using var modsConn = SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true);
            using var cmd = modsConn.CreateCommand();
            cmd.CommandText = """
                SELECT DISTINCT COALESCE(a.mod_package_id, a.name) AS mod_id
                FROM attributes attr
                LEFT JOIN types t ON attr.target_kind = 'type' AND t.id = attr.target_id
                LEFT JOIN members m ON attr.target_kind = 'member' AND m.id = attr.target_id
                JOIN assemblies a ON a.name = COALESCE(t.assembly, m.assembly)
                WHERE attr.attribute_type_id = 'T:HarmonyLib.HarmonyPatch'
                  AND (attr.arguments_json LIKE $typeFullPat OR attr.arguments_json LIKE $typeNamePat)
                  AND attr.arguments_json LIKE $methodPat;
                """;
            cmd.Parameters.AddWithValue("$typeFullPat", $"%{typeFullName}%");
            cmd.Parameters.AddWithValue("$typeNamePat", $"%{typeSimpleName}%");
            cmd.Parameters.AddWithValue("$methodPat", $"%{method.Name}%");

            var mods = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                    mods.Add(reader.GetString(0));
            }

            if (mods.Count >= 2)
            {
                warnings.Add(
                    $"{mods.Count} other indexed mods appear to patch this target ({string.Join(", ", mods)}); check load order, priorities, and [HarmonyBefore]/[HarmonyAfter].");
            }
        }
        catch (SqliteException)
        {
            // Best-effort check against mods-symbols.db; ignore schema/read errors.
        }
    }

    private static string ResolveNamespace(string? requestedNs, string? modRoot)
    {
        if (!string.IsNullOrWhiteSpace(requestedNs))
            return requestedNs.Trim();

        if (!string.IsNullOrWhiteSpace(modRoot))
        {
            var sourceDir = Path.Combine(modRoot, "Source");
            if (Directory.Exists(sourceDir))
            {
                var csFiles = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories).Take(30);
                foreach (var file in csFiles)
                {
                    try
                    {
                        var content = File.ReadAllText(file);
                        if (!content.Contains("[HarmonyPatch", StringComparison.Ordinal))
                            continue;

                        var match = NamespaceRegex().Match(content);
                        if (match.Success)
                            return match.Groups[1].Value;
                    }
                    catch (IOException)
                    {
                        // Ignore unreadable files
                    }
                }
            }
        }

        return "ModPatches";
    }

    private static (ResolvedTarget? Target, PatchSkeletonResult? ErrorResult) ResolveTarget(
        IReadOnlyList<SqliteConnection> conns,
        string target,
        string buildKey,
        string patchKind)
    {
        // 1. Canonical M:... DocID
        if (target.StartsWith("M:", StringComparison.Ordinal))
        {
            var exact = QueryMembers(conns, "m.id = $id", ("$id", target));
            if (exact.Count == 1)
                return (new ResolvedTarget(exact[0], false, null), null);
            if (exact.Count > 1)
                return (null, AmbiguousResult(buildKey, target, patchKind, exact));

            return (null, Failure(buildKey, target, patchKind, $"Member '{target}' was not found in the symbol index."));
        }

        // 2. Explicit state machine MoveNext (e.g., Outer+<YieldNumbers>d__0.MoveNext or Outer.<YieldNumbers>d__0.MoveNext)
        var smMatch = StateMachineMoveNextRegex().Match(target);
        if (smMatch.Success)
        {
            var outerType = smMatch.Groups["outer"].Value.Replace('+', '.');
            var outerMethodName = smMatch.Groups["method"].Value;

            var smCandidates = QueryMembersByTypeAndName(conns, outerType, outerMethodName);
            if (smCandidates.Count == 1)
                return (new ResolvedTarget(smCandidates[0], true, outerMethodName), null);
            if (smCandidates.Count > 1)
                return (null, AmbiguousResult(buildKey, target, patchKind, smCandidates));

            return (null, Failure(buildKey, target, patchKind, $"Iterator method '{outerType}.{outerMethodName}' for state machine target '{target}' was not found."));
        }

        // 3. Type.Method(Params) or Type.Method or Type..ctor / Type..cctor / Type.Prop
        var (memberPath, paramFilter) = SplitSignatureParams(target);
        var (typePart, memberPart) = SplitTypeAndMember(memberPath);
        if (string.IsNullOrWhiteSpace(typePart) || string.IsNullOrWhiteSpace(memberPart))
        {
            return (null, Failure(buildKey, target, patchKind, $"Invalid target '{target}'. Expected 'Type.Method', 'Type.Method(Param1, Param2)', or a canonical 'M:...' DocID."));
        }

        var normalizedType = typePart.Replace('+', '.');
        var normalizedMember = memberPart == "#ctor" ? ".ctor" : memberPart == "#cctor" ? ".cctor" : memberPart;

        var matches = QueryMembersByTypeAndName(conns, normalizedType, normalizedMember);

        // If no direct method/ctor match, check if it's a property (Type.Prop)
        if (matches.Count == 0)
        {
            var propMatches = QueryMembersByTypeAndName(conns, normalizedType, normalizedMember, includeProperties: true);
            if (propMatches.Any(m => m.Kind == MemberKinds.Property))
            {
                var accessors = new List<MemberCandidate>();
                accessors.AddRange(QueryMembersByTypeAndName(conns, normalizedType, $"get_{normalizedMember}"));
                accessors.AddRange(QueryMembersByTypeAndName(conns, normalizedType, $"set_{normalizedMember}"));
                matches = accessors;
            }
        }

        if (paramFilter is not null && matches.Count > 0)
        {
            var filtered = matches.Where(m => SignatureMatchesParams(m.Signature, paramFilter)).ToList();
            matches = filtered;
        }

        if (matches.Count == 0)
        {
            return (null, Failure(buildKey, target, patchKind, $"Target '{target}' was not found in the symbol index."));
        }

        if (matches.Count > 1)
        {
            return (null, AmbiguousResult(buildKey, target, patchKind, matches));
        }

        return (new ResolvedTarget(matches[0], false, null), null);
    }

    private static List<MemberCandidate> QueryMembersByTypeAndName(
        IReadOnlyList<SqliteConnection> conns,
        string typePart,
        string memberName,
        bool includeProperties = false)
    {
        var kindFilter = includeProperties
            ? "m.kind IN ('method', 'constructor', 'property')"
            : "m.kind IN ('method', 'constructor')";

        // Prefer exact full_name match first, then simple name match
        var byFullName = QueryMembers(
            conns,
            $"{kindFilter} AND t.full_name = $type AND m.name = $name",
            ("$type", typePart),
            ("$name", memberName));

        if (byFullName.Count > 0)
            return byFullName;

        return QueryMembers(
            conns,
            $"{kindFilter} AND t.name = $type AND m.name = $name",
            ("$type", typePart),
            ("$name", memberName));
    }

    private static List<MemberCandidate> QueryMembers(
        IReadOnlyList<SqliteConnection> conns,
        string whereClause,
        params (string Name, object Value)[] parameters)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<MemberCandidate>();

        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT m.id, m.type_id, m.assembly, m.kind, m.name, m.signature, m.metadata_token,
                       t.full_name, t.name, a.path
                FROM members m
                JOIN types t ON t.id = m.type_id
                JOIN assemblies a ON a.name = m.assembly
                WHERE {whereClause}
                ORDER BY m.id;
                """;
            foreach (var (name, value) in parameters)
                cmd.Parameters.AddWithValue(name, value);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (!seen.Add(id))
                    continue;

                results.Add(new MemberCandidate(
                    Id: id,
                    TypeId: reader.GetString(1),
                    Assembly: reader.GetString(2),
                    Kind: reader.GetString(3),
                    Name: reader.GetString(4),
                    Signature: reader.GetString(5),
                    MetadataToken: reader.GetInt32(6),
                    TypeFullName: reader.GetString(7),
                    TypeSimpleName: reader.GetString(8),
                    AssemblyPath: reader.GetString(9)));
            }
        }

        return results;
    }

    private static IReadOnlyList<string> CollectAssemblySearchDirs(IReadOnlyList<SqliteConnection> conns)
    {
        var dirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var conn in conns)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT path FROM assemblies WHERE path IS NOT NULL;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var dir = Path.GetDirectoryName(reader.GetString(0));
                if (!string.IsNullOrWhiteSpace(dir))
                    dirs.Add(dir);
            }
        }
        return dirs.ToList();
    }

    private static (string Path, IReadOnlyList<string>? Params) SplitSignatureParams(string target)
    {
        if (!target.EndsWith(')'))
            return (target, null);

        var openIdx = target.LastIndexOf('(');
        if (openIdx <= 0)
            return (target, null);

        var inner = target[(openIdx + 1)..^1].Trim();
        var path = target[..openIdx].Trim();
        var parts = string.IsNullOrEmpty(inner)
            ? Array.Empty<string>()
            : SplitTopLevelComma(inner).Select(p => p.Trim()).ToArray();
        return (path, parts);
    }

    private static (string? TypePart, string? MemberPart) SplitTypeAndMember(string memberPath)
    {
        if (memberPath.EndsWith("..ctor", StringComparison.Ordinal))
            return (memberPath[..^6], ".ctor");
        if (memberPath.EndsWith("..cctor", StringComparison.Ordinal))
            return (memberPath[..^7], ".cctor");

        var lastDot = memberPath.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= memberPath.Length - 1)
            return (null, null);

        return (memberPath[..lastDot], memberPath[(lastDot + 1)..]);
    }

    private static bool SignatureMatchesParams(string signature, IReadOnlyList<string> requestedParams)
    {
        var openIdx = signature.IndexOf('(');
        var closeIdx = signature.LastIndexOf(')');
        if (openIdx < 0 || closeIdx < openIdx)
            return false;

        var inner = signature[(openIdx + 1)..closeIdx].Trim();
        var sigParams = string.IsNullOrEmpty(inner)
            ? []
            : SplitTopLevelComma(inner);

        if (sigParams.Count != requestedParams.Count)
            return false;

        for (var i = 0; i < sigParams.Count; i++)
        {
            var sigParam = NormalizeParamForComparison(sigParams[i]);
            var reqParam = NormalizeParamForComparison(requestedParams[i]);
            if (!string.Equals(sigParam, reqParam, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static string NormalizeParamForComparison(string raw)
    {
        var s = raw.Trim();
        // Strip parameter name if signature includes "int x" or "ref string label"
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var modifier = string.Empty;
        if (parts.Length >= 2 && parts[0] is "ref" or "out" or "in")
        {
            modifier = "ref ";
            s = parts[1];
        }
        else if (parts.Length >= 2)
        {
            s = parts[0];
        }

        if (s.EndsWith('@'))
        {
            modifier = "ref ";
            s = s[..^1];
        }

        s = s switch
        {
            "System.Int32" or "Int32" => "int",
            "System.Int64" or "Int64" => "long",
            "System.Int16" or "Int16" => "short",
            "System.Byte" or "Byte" => "byte",
            "System.SByte" or "SByte" => "sbyte",
            "System.UInt32" or "UInt32" => "uint",
            "System.UInt64" or "UInt64" => "ulong",
            "System.UInt16" or "UInt16" => "ushort",
            "System.Single" or "Single" => "float",
            "System.Double" or "Double" => "double",
            "System.Decimal" or "Decimal" => "decimal",
            "System.Boolean" or "Boolean" => "bool",
            "System.String" or "String" => "string",
            "System.Char" or "Char" => "char",
            "System.Object" or "Object" => "object",
            _ => s.Contains('.') ? s[(s.LastIndexOf('.') + 1)..] : s
        };

        return modifier + s;
    }

    private static List<string> SplitTopLevelComma(string input)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch is '<' or '(' or '[')
                depth++;
            else if (ch is '>' or ')' or ']')
                depth--;
            else if (ch == ',' && depth == 0)
            {
                result.Add(input[start..i]);
                start = i + 1;
            }
        }
        result.Add(input[start..]);
        return result;
    }

    private static bool IsHotMethod(string name) =>
        HotMethodFragments.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase));

    private static bool HasAttribute(IMethod method, string fullAttributeName) =>
        method.GetAttributes().Any(a => string.Equals(a.AttributeType.FullName, fullAttributeName, StringComparison.Ordinal));

    private static bool IsTypeAccessible(IType type)
    {
        if (type is ByReferenceType br)
            return IsTypeAccessible(br.ElementType);
        if (type is ArrayType at)
            return IsTypeAccessible(at.ElementType);
        if (type is PointerType pt)
            return IsTypeAccessible(pt.ElementType);
        if (type is ParameterizedType paramType)
            return IsTypeAccessible(paramType.GenericType) && paramType.TypeArguments.All(IsTypeAccessible);
        if (type is ITypeParameter)
            return true;

        var def = type.GetDefinition();
        if (def is null)
            return true;

        var current = def;
        while (current is not null)
        {
            if (current.Accessibility != Accessibility.Public)
                return false;
            current = current.DeclaringTypeDefinition;
        }
        return true;
    }

    private static IReadOnlyDictionary<string, string>? BuildGenericArgMap(IMethod method, string? genericTypeArgs)
    {
        if (method.TypeParameters.Count == 0)
            return null;

        var args = ParseGenericTypeArgs(genericTypeArgs, method.TypeParameters.Count, out _);
        var map = new Dictionary<string, string>(method.TypeParameters.Count, StringComparer.Ordinal);
        for (var i = 0; i < method.TypeParameters.Count; i++)
            map[method.TypeParameters[i].Name] = args[i];
        return map;
    }

    private static string FormatCSharpType(IType type, IReadOnlyDictionary<string, string>? genericMap = null)
    {
        if (type is ByReferenceType byRef)
            return FormatCSharpType(byRef.ElementType, genericMap);

        if (type is ArrayType arr)
        {
            var commas = arr.Dimensions <= 1 ? string.Empty : new string(',', arr.Dimensions - 1);
            return $"{FormatCSharpType(arr.ElementType, genericMap)}[{commas}]";
        }

        if (type is PointerType ptr)
            return $"{FormatCSharpType(ptr.ElementType, genericMap)}*";

        if (type is ITypeParameter tp)
            return genericMap is not null && genericMap.TryGetValue(tp.Name, out var mapped) ? mapped : tp.Name;

        if (type.IsKnownType(KnownTypeCode.NullableOfT) && type is ParameterizedType nullablePt && nullablePt.TypeArguments.Count == 1)
            return $"{FormatCSharpType(nullablePt.TypeArguments[0], genericMap)}?";

        if (type is ParameterizedType pt)
        {
            var baseName = FormatNamedType(pt.GenericType);
            var args = string.Join(", ", pt.TypeArguments.Select(a => FormatCSharpType(a, genericMap)));
            return $"{baseName}<{args}>";
        }

        var def = type.GetDefinition();
        if (def is not null)
        {
            var keyword = def.KnownTypeCode switch
            {
                KnownTypeCode.Void => "void",
                KnownTypeCode.Boolean => "bool",
                KnownTypeCode.Byte => "byte",
                KnownTypeCode.SByte => "sbyte",
                KnownTypeCode.Char => "char",
                KnownTypeCode.Decimal => "decimal",
                KnownTypeCode.Double => "double",
                KnownTypeCode.Single => "float",
                KnownTypeCode.Int32 => "int",
                KnownTypeCode.UInt32 => "uint",
                KnownTypeCode.Int64 => "long",
                KnownTypeCode.UInt64 => "ulong",
                KnownTypeCode.Int16 => "short",
                KnownTypeCode.UInt16 => "ushort",
                KnownTypeCode.Object => "object",
                KnownTypeCode.String => "string",
                _ => null
            };
            if (keyword is not null)
                return keyword;
        }

        return FormatNamedType(type);
    }

    private static string FormatNamedType(IType type)
    {
        var def = type.GetDefinition();
        if (def is null)
            return type.FullName;

        var parts = new Stack<string>();
        var current = def;
        while (current is not null)
        {
            parts.Push(current.Name);
            current = current.DeclaringTypeDefinition;
        }

        var nested = string.Join(".", parts);
        return string.IsNullOrEmpty(def.Namespace) ? nested : $"{def.Namespace}.{nested}";
    }

    private static string BuildDefaultClassName(string typeSimpleName, string methodName)
    {
        var cleanType = SanitizeIdentifier(typeSimpleName);
        var cleanMethod = methodName switch
        {
            ".ctor" => "Ctor",
            ".cctor" => "Cctor",
            _ when methodName.StartsWith("get_", StringComparison.Ordinal) => "Get" + Capitalize(methodName[4..]),
            _ when methodName.StartsWith("set_", StringComparison.Ordinal) => "Set" + Capitalize(methodName[4..]),
            _ => SanitizeIdentifier(methodName)
        };
        return $"{cleanType}_{cleanMethod}_Patch";
    }

    private static string Capitalize(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;
        return char.ToUpperInvariant(value[0]) + value[1..];
    }

    private static string SanitizeIdentifier(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        if (sb.Length == 0 || char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }

    private static string EscapeIdentifier(string name) =>
        CSharpKeywords.Contains(name) ? "@" + name : name;

    private static PatchSkeletonResult AmbiguousResult(
        string buildKey,
        string target,
        string patchKind,
        IReadOnlyList<MemberCandidate> matches)
    {
        var formatted = matches.Select(m => $"{m.Id} ({m.Signature})").ToList();
        return new PatchSkeletonResult(
            Ok: false,
            BuildKey: buildKey,
            Target: target,
            PatchKind: patchKind,
            ResolvedMemberId: null,
            ResolvedSignature: null,
            TargetAssembly: null,
            SuggestedFileName: null,
            Code: null,
            BootstrapSnippet: null,
            Warnings: [],
            Error: $"Target '{target}' matched {matches.Count} members. Specify a canonical DocID (M:...) or parameter types to disambiguate.",
            AmbiguousMatches: formatted);
    }

    private static PatchSkeletonResult Failure(
        string buildKey,
        string target,
        string patchKind,
        string error,
        string? resolvedMemberId = null,
        string? resolvedSignature = null,
        string? targetAssembly = null,
        IReadOnlyList<string>? warnings = null) =>
        new(
            Ok: false,
            BuildKey: buildKey,
            Target: target,
            PatchKind: patchKind,
            ResolvedMemberId: resolvedMemberId,
            ResolvedSignature: resolvedSignature,
            TargetAssembly: targetAssembly,
            SuggestedFileName: null,
            Code: null,
            BootstrapSnippet: null,
            Warnings: warnings ?? [],
            Error: error);

    [GeneratedRegex(@"^\s*namespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*(?:;|\{)", RegexOptions.Multiline)]
    private static partial Regex NamespaceRegex();

    [GeneratedRegex(@"^(?<outer>.+?)[.+]<(?<method>[^>]+)>d__\d+\.MoveNext$")]
    private static partial Regex StateMachineMoveNextRegex();
}
