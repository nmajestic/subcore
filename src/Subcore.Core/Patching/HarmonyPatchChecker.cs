using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

/// <summary>
/// Validates discovered Harmony 3.0 patches offline against an indexed game build's symbol graph and PE metadata.
/// </summary>
public static class HarmonyPatchChecker
{
    private const int InlineInstructionThreshold = 12;
    private const string JitPatchableAssembly = "Assembly-CSharp";

    private sealed class TargetAssemblyCache : IDisposable
    {
        private readonly Dictionary<string, (PEFile Pe, DecompilerTypeSystem Ts, IndexAssemblyResolver Resolver)> _loaded =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly AssemblyRedirects _redirects;
        private readonly IReadOnlyList<string> _searchDirs;

        public TargetAssemblyCache(AssemblyRedirects redirects, IReadOnlyList<string> searchDirs)
        {
            _redirects = redirects;
            _searchDirs = searchDirs;
        }

        public (PEFile Pe, DecompilerTypeSystem Ts)? GetOrOpen(string? assemblyPath)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                return null;

            var full = Path.GetFullPath(assemblyPath);
            if (_loaded.TryGetValue(full, out var existing))
                return (existing.Pe, existing.Ts);

            var pe = new PEFile(full);
            var resolver = new IndexAssemblyResolver(full, _redirects, _searchDirs);
            var ts = new DecompilerTypeSystem(pe, resolver);
            _loaded[full] = (pe, ts, resolver);
            return (pe, ts);
        }

        public void Dispose()
        {
            foreach (var entry in _loaded.Values)
            {
                entry.Pe.Dispose();
                entry.Resolver.Dispose();
            }

            _loaded.Clear();
        }
    }

    private sealed record TypeRowInfo(string Id, string Assembly, string FullName, string? BaseTypeId, int MetadataToken);

    private sealed record MemberRowInfo(string Id, string Assembly, string Kind, string Name, string Signature, int MetadataToken);

    public static PatchCheckReport CheckMod(
        SourceIndexHandle handle,
        string modRoot,
        string? gameDir = null,
        string? modPackageId = null,
        AssemblyRedirects? redirects = null,
        string targetVersion = "1.7")
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);

        var effectiveRedirects = redirects ?? (gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty);
        var searchDirs = gameDir is not null ? new[] { gameDir } : null;
        var scans = HarmonyPatchReader.ReadMod(modRoot, modPackageId, effectiveRedirects, searchDirs, targetVersion);
        var label = modPackageId ?? scans.FirstOrDefault()?.ModPackageId ?? Path.GetFileName(Path.GetFullPath(modRoot));
        return ValidateScans(handle, scans, label, gameDir, effectiveRedirects);
    }

    public static PatchCheckReport CheckAssemblies(
        SourceIndexHandle handle,
        IReadOnlyList<string> assemblyPaths,
        string targetModLabel,
        string? gameDir = null,
        string? modPackageId = null,
        AssemblyRedirects? redirects = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetModLabel);

        var effectiveRedirects = redirects ?? (gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty);
        var searchDirs = gameDir is not null ? new[] { gameDir } : null;
        var scans = new List<AssemblyPatchScan>(assemblyPaths.Count);

        foreach (var path in assemblyPaths)
        {
            scans.Add(HarmonyPatchReader.ReadAssembly(path, modPackageId, effectiveRedirects, searchDirs));
        }

        return ValidateScans(handle, scans, targetModLabel, gameDir, effectiveRedirects);
    }

    public static string FormatReport(PatchCheckReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        foreach (var item in report.Items)
        {
            sb.AppendLine(item.SummaryLine);
        }

        foreach (var obs in report.ObsoleteApiCalls)
        {
            sb.AppendLine($"[OBSOLETE] {obs.CallerMethodId}: {obs.CalledApi} - {obs.Recommendation}");
        }

        foreach (var warn in report.ScanWarnings)
        {
            sb.AppendLine($"[SCAN_WARNING] {warn}");
        }

        return sb.ToString().TrimEnd();
    }

    private static PatchCheckReport ValidateScans(
        SourceIndexHandle handle,
        IReadOnlyList<AssemblyPatchScan> scans,
        string targetModLabel,
        string? gameDir,
        AssemblyRedirects redirects)
    {
        using var conn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true);
        var assemblyPathsByName = LoadAssemblyPaths(conn);

        var searchDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            searchDirs.Add(Path.GetFullPath(gameDir));
        foreach (var path in assemblyPathsByName.Values)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && !searchDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                searchDirs.Add(dir);
        }

        using var cache = new TargetAssemblyCache(redirects, searchDirs);

        var items = new List<PatchCheckItem>();
        var obsoleteCalls = new List<ObsoleteHarmonyApiCall>();
        var scanWarnings = new List<string>();

        foreach (var scan in scans)
        {
            obsoleteCalls.AddRange(scan.ObsoleteApiCalls);
            scanWarnings.AddRange(scan.Warnings);

            foreach (var patch in scan.Patches)
            {
                items.Add(CheckSinglePatch(conn, assemblyPathsByName, cache, patch));
            }
        }

        items.Sort(CompareItems);

        var okCount = items.Count(i => i.Status == PatchCheckStatus.Ok);
        var errorCount = items.Count(i => i.Status is PatchCheckStatus.NotFound or PatchCheckStatus.SignatureMismatch or PatchCheckStatus.Ambiguous);
        var warningCount = items.Count(i => i.Status == PatchCheckStatus.Warning);
        var dynamicCount = items.Count(i => i.Status == PatchCheckStatus.DynamicTarget);

        return new PatchCheckReport(
            Ok: errorCount == 0,
            BuildKey: handle.BuildKey,
            TargetMod: targetModLabel,
            TotalPatches: items.Count,
            OkCount: okCount,
            ErrorCount: errorCount,
            WarningCount: warningCount,
            DynamicCount: dynamicCount,
            Items: items,
            ObsoleteApiCalls: obsoleteCalls,
            ScanWarnings: scanWarnings);
    }

    private static PatchCheckItem CheckSinglePatch(
        SqliteConnection conn,
        Dictionary<string, string> assemblyPathsByName,
        TargetAssemblyCache cache,
        DiscoveredHarmonyPatch patch)
    {
        if (patch.HasDynamicTargetMethod &&
            (patch.TargetTypeFullName is null ||
             (patch.TargetMethodName is null &&
              patch.TargetMethodKind is HarmonyMethodKind.Normal or HarmonyMethodKind.Getter or HarmonyMethodKind.Setter or HarmonyMethodKind.Enumerator or HarmonyMethodKind.Async)))
        {
            const string dynMsg = "Dynamic target (TargetMethod/manual Patch) could not be statically resolved.";
            return BuildItem(patch, PatchCheckStatus.DynamicTarget, null, null, null, [], [dynMsg]);
        }

        if (string.IsNullOrWhiteSpace(patch.TargetTypeFullName))
        {
            const string missingTypeMsg = "Patch has no target declaring type.";
            return BuildItem(patch, PatchCheckStatus.NotFound, null, null, null, [missingTypeMsg], []);
        }

        var typeInfo = ResolveType(conn, patch.TargetTypeFullName);
        if (typeInfo is null)
        {
            var msg = $"Target type '{patch.TargetTypeFullName}' not found in current build.";
            return BuildItem(patch, PatchCheckStatus.NotFound, null, null, null, [msg], []);
        }

        var lookupName = ResolveTargetMemberName(patch);
        if (string.IsNullOrWhiteSpace(lookupName))
        {
            var msg = $"Target method name is missing for '{patch.TargetTypeFullName}'.";
            return BuildItem(patch, PatchCheckStatus.NotFound, null, null, typeInfo.Assembly, [msg], []);
        }

        var candidates = QueryCandidateMembers(conn, typeInfo.Id, lookupName, patch.TargetMethodKind);
        if (candidates.Count == 0)
        {
            var msg = $"Target method '{patch.TargetTypeFullName}.{lookupName}' not found (renamed, removed, or overload signature changed).";
            return BuildItem(patch, PatchCheckStatus.NotFound, null, null, typeInfo.Assembly, [msg], []);
        }

        assemblyPathsByName.TryGetValue(typeInfo.Assembly, out var targetAsmPath);
        var loadedAsm = cache.GetOrOpen(targetAsmPath);

        List<(MemberRowInfo Row, IMethod? Method)> matched;
        if (patch.TargetArgumentTypes is not null && loadedAsm is not null)
        {
            matched = [];
            foreach (var c in candidates)
            {
                var m = TryResolveMethod(loadedAsm.Value.Ts, c.MetadataToken);
                if (m is not null && MatchesArgumentTypes(m, patch.TargetArgumentTypes))
                    matched.Add((c, m));
            }
        }
        else
        {
            matched = candidates
                .Select(c => (c, loadedAsm is not null ? TryResolveMethod(loadedAsm.Value.Ts, c.MetadataToken) : null))
                .ToList();
        }

        if (matched.Count == 0)
        {
            var msg = $"Target method '{patch.TargetTypeFullName}.{lookupName}' not found (renamed, removed, or overload signature changed).";
            return BuildItem(patch, PatchCheckStatus.NotFound, null, null, typeInfo.Assembly, [msg], []);
        }

        if (matched.Count > 1)
        {
            var msg = $"Ambiguous overload for '{patch.TargetTypeFullName}.{lookupName}' ({matched.Count} overloads exist; specify argument types).";
            return BuildItem(patch, PatchCheckStatus.Ambiguous, null, null, typeInfo.Assembly, [msg], []);
        }

        var (targetRow, targetMethod) = matched[0];
        var errors = new List<string>();
        var warnings = new List<string>();

        if (!string.Equals(targetRow.Assembly, JitPatchableAssembly, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"Target lives in '{targetRow.Assembly}', outside WaylithClr.JitPatchableAssemblies ({JitPatchableAssembly}); patching engine/stub assemblies is unsupported or may behave differently.");
        }

        if (patch.TargetMethodKind == HarmonyMethodKind.StaticConstructor || targetRow.Name == ".cctor")
        {
            warnings.Add("Patching a static constructor can run prematurely under detour fallback.");
        }

        if (patch.IsUncheckedReferenceBinding)
        {
            warnings.Add("Patch uses [HarmonyUncheckedReferenceBinding], disabling Harmony 3.0 type checks.");
        }

        if (loadedAsm is not null && targetMethod is not null)
        {
            var bodyMethodHandle = ResolveBodyMethodHandle(targetMethod, patch.TargetMethodKind);
            ValidateTargetBody(loadedAsm.Value.Pe, bodyMethodHandle, patch.Kind, errors, warnings);
            ValidatePatchParameters(loadedAsm.Value.Ts, targetMethod, targetRow.Signature, patch, errors);
        }

        var status = errors.Count > 0
            ? PatchCheckStatus.SignatureMismatch
            : warnings.Count > 0
                ? PatchCheckStatus.Warning
                : PatchCheckStatus.Ok;

        var resolvedSignature = QualifyTargetSignature(typeInfo.FullName, targetRow.Signature);
        return BuildItem(patch, status, targetRow.Id, resolvedSignature, targetRow.Assembly, errors, warnings);
    }

    private static MethodDefinitionHandle ResolveBodyMethodHandle(IMethod targetMethod, HarmonyMethodKind methodKind)
    {
        if (methodKind is HarmonyMethodKind.Enumerator or HarmonyMethodKind.Async)
        {
            var attrName = methodKind == HarmonyMethodKind.Enumerator
                ? "System.Runtime.CompilerServices.IteratorStateMachineAttribute"
                : "System.Runtime.CompilerServices.AsyncStateMachineAttribute";

            var attr = targetMethod.GetAttributes().FirstOrDefault(a => a.AttributeType.FullName == attrName);
            if (attr is not null && attr.FixedArguments.Length > 0 && attr.FixedArguments[0].Value is IType smType)
            {
                var moveNext = smType.GetMethods(m => m.Name == "MoveNext").FirstOrDefault();
                if (moveNext is not null && !moveNext.MetadataToken.IsNil)
                    return (MethodDefinitionHandle)moveNext.MetadataToken;
            }
        }

        return targetMethod.MetadataToken.IsNil
            ? default
            : (MethodDefinitionHandle)targetMethod.MetadataToken;
    }

    private static void ValidateTargetBody(
        PEFile peFile,
        MethodDefinitionHandle methodHandle,
        HarmonyPatchKind patchKind,
        List<string> errors,
        List<string> warnings)
    {
        if (methodHandle.IsNil)
            return;

        if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out _, out var instructions, out _))
        {
            if (patchKind is HarmonyPatchKind.Prefix or HarmonyPatchKind.Postfix or HarmonyPatchKind.Finalizer
                or HarmonyPatchKind.InnerPrefix or HarmonyPatchKind.InnerPostfix or HarmonyPatchKind.InnerFinalizer)
            {
                errors.Add("Target method has no IL body (abstract/extern) and cannot be patched with a Prefix/Postfix/Finalizer.");
            }

            return;
        }

        var nonNopCount = 0;
        foreach (var instr in instructions)
        {
            if (instr.OpCode != ILOpCode.Nop)
                nonNopCount++;
        }

        if (nonNopCount <= InlineInstructionThreshold)
        {
            warnings.Add($"Target has only {nonNopCount} IL instructions and may be inlined by the JIT; consider patching callers or using [HarmonyInfix].");
        }
    }

    private static void ValidatePatchParameters(
        DecompilerTypeSystem targetTs,
        IMethod targetMethod,
        string targetSig,
        DiscoveredHarmonyPatch patch,
        List<string> errors)
    {
        if (patch.Kind == HarmonyPatchKind.Transpiler)
        {
            foreach (var p in patch.Parameters)
            {
                if (p.IsByRef && IsTranspilerSpecialType(p.TypeFullName))
                {
                    errors.Add($"Harmony 3 rejects 'ref' on transpiler parameter '{p.Name}' of type '{p.TypeFullName}'.");
                }
            }

            return;
        }

        if (patch.Kind == HarmonyPatchKind.ReversePatch)
            return;

        foreach (var p in patch.Parameters)
        {
            if (p.IsOuterInfixParam)
                continue;

            switch (p.Name)
            {
                case "__instance":
                    ValidateInstanceParam(targetMethod, targetSig, p, errors);
                    break;

                case "__result":
                case "__resultRef":
                    ValidateResultParam(targetTs, targetMethod, targetSig, p, errors);
                    break;

                case "__originalMethod":
                case "__args":
                case "__runOriginal":
                    if (p.IsByRef)
                        errors.Add($"Harmony 3 rejects 'ref' on value-only injection '{p.Name}'.");
                    break;

                case "__state":
                    break;

                case "__exception":
                    if (patch.Kind is not HarmonyPatchKind.Finalizer and not HarmonyPatchKind.InnerFinalizer)
                        errors.Add("__exception can only be injected in a Finalizer.");
                    break;

                default:
                    if (p.Name.StartsWith("___", StringComparison.Ordinal))
                    {
                        var fieldName = p.Name[3..];
                        ValidateFieldInjection(targetTs, targetMethod, fieldName, p, errors);
                    }
                    else if (p.Name.StartsWith("__", StringComparison.Ordinal) &&
                             p.Name.Length > 2 &&
                             int.TryParse(p.Name.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var posIndex))
                    {
                        ValidatePositionalParam(targetTs, targetMethod, targetSig, p, posIndex, errors);
                    }
                    else
                    {
                        ValidateNamedOriginalParam(targetTs, targetMethod, targetSig, p, errors);
                    }
                    break;
            }
        }
    }

    private static bool IsTranspilerSpecialType(string typeFullName)
    {
        var norm = NormalizeTypeName(typeFullName);
        return norm is "System.Reflection.MethodBase"
            or "System.Reflection.Emit.ILGenerator"
            || norm.StartsWith("System.Collections.Generic.IEnumerable<", StringComparison.Ordinal);
    }

    private static void ValidateInstanceParam(
        IMethod targetMethod,
        string targetSig,
        PatchParamInfo param,
        List<string> errors)
    {
        if (targetMethod.IsStatic)
        {
            errors.Add($"__instance cannot be injected on static method '{targetSig}'.");
            return;
        }

        var declType = targetMethod.DeclaringType;
        if (declType is null)
            return;

        var isStruct = declType.IsReferenceType == false;
        if (param.IsByRef && !isStruct)
        {
            errors.Add("ref __instance is only valid when the declaring type is a struct.");
        }

        if (!param.IsObject && !IsTypeAssignableTo(declType, param.TypeFullName))
        {
            errors.Add($"__instance type '{param.TypeFullName}' is incompatible with target declaring type '{HarmonyPatchReader.FormatTypeName(declType)}'.");
        }
    }

    private static void ValidateResultParam(
        DecompilerTypeSystem targetTs,
        IMethod targetMethod,
        string targetSig,
        PatchParamInfo param,
        List<string> errors)
    {
        var retType = targetMethod.ReturnType;
        if (retType.IsKnownType(KnownTypeCode.Void))
        {
            errors.Add($"__result cannot be injected on void method '{targetSig}'.");
            return;
        }

        if (param.IsObject)
            return;

        var retTypeName = HarmonyPatchReader.FormatTypeName(retType);
        var retIsValueType = retType.IsReferenceType == false;

        if (retIsValueType && param.IsInterface)
        {
            errors.Add($"Harmony 3 rejects interface __result '{param.TypeFullName}' for value-type return '{retTypeName}'.");
            return;
        }

        if (param.IsByRef)
        {
            if (!AreTypesCompatible(targetTs, retType, param, requireExactOrAssignableRef: true))
            {
                errors.Add($"ref __result type '{param.TypeFullName}' does not match target return type '{retTypeName}'.");
            }

            return;
        }

        if (!AreTypesCompatible(targetTs, retType, param, requireExactOrAssignableRef: false))
        {
            errors.Add($"__result type '{param.TypeFullName}' is incompatible with target return type '{retTypeName}'.");
        }
    }

    private static void ValidateFieldInjection(
        DecompilerTypeSystem targetTs,
        IMethod targetMethod,
        string fieldName,
        PatchParamInfo param,
        List<string> errors)
    {
        IField? found = null;

        if (!targetMethod.IsStatic && targetMethod.DeclaringType is not null)
        {
            found = FindFieldInHierarchy(targetMethod.DeclaringType, fieldName, staticOnly: false);
        }
        else if (targetMethod.IsStatic)
        {
            if (targetMethod.DeclaringType is not null)
                found = FindFieldInHierarchy(targetMethod.DeclaringType, fieldName, staticOnly: true);

            if (found is null && targetMethod.Parameters.Count > 0)
                found = FindFieldInHierarchy(targetMethod.Parameters[0].Type, fieldName, staticOnly: false);
        }

        if (found is null)
        {
            var declName = targetMethod.DeclaringType is not null
                ? HarmonyPatchReader.FormatTypeName(targetMethod.DeclaringType)
                : "<unknown>";
            errors.Add($"Injected field '___" + fieldName + $"' does not exist on '{declName}' (or base types).");
            return;
        }

        if (!AreTypesCompatible(targetTs, found.Type, param, requireExactOrAssignableRef: false))
        {
            var fieldTypeName = HarmonyPatchReader.FormatTypeName(found.Type);
            errors.Add($"Injected field '___" + fieldName + $"' type '{param.TypeFullName}' is incompatible with field type '{fieldTypeName}'.");
        }
    }

    private static void ValidatePositionalParam(
        DecompilerTypeSystem targetTs,
        IMethod targetMethod,
        string targetSig,
        PatchParamInfo param,
        int index,
        List<string> errors)
    {
        if (index < 0 || index >= targetMethod.Parameters.Count)
        {
            errors.Add($"Positional parameter '{param.Name}' index {index} is out of range for '{targetSig}' ({targetMethod.Parameters.Count} parameters).");
            return;
        }

        var targetParam = targetMethod.Parameters[index];
        var targetParamType = targetParam.Type is ByReferenceType byRef ? byRef.ElementType : targetParam.Type;
        if (!AreTypesCompatible(targetTs, targetParamType, param, requireExactOrAssignableRef: false))
        {
            errors.Add($"Parameter '{param.Name}' type '{param.TypeFullName}' is incompatible with target parameter type '{HarmonyPatchReader.FormatTypeName(targetParamType)}'.");
        }
    }

    private static void ValidateNamedOriginalParam(
        DecompilerTypeSystem targetTs,
        IMethod targetMethod,
        string targetSig,
        PatchParamInfo param,
        List<string> errors)
    {
        var targetParam = targetMethod.Parameters.FirstOrDefault(p => p.Name == param.Name);
        if (targetParam is null)
        {
            var available = targetMethod.Parameters.Count == 0
                ? "<none>"
                : string.Join(", ", targetMethod.Parameters.Select(p => p.Name));
            errors.Add($"Parameter '{param.Name}' does not match any parameter of '{targetSig}' (available: {available}).");
            return;
        }

        var targetParamType = targetParam.Type is ByReferenceType byRef ? byRef.ElementType : targetParam.Type;
        if (!AreTypesCompatible(targetTs, targetParamType, param, requireExactOrAssignableRef: false))
        {
            errors.Add($"Parameter '{param.Name}' type '{param.TypeFullName}' is incompatible with target parameter type '{HarmonyPatchReader.FormatTypeName(targetParamType)}'.");
        }
    }

    private static IField? FindFieldInHierarchy(IType type, string fieldName, bool staticOnly)
    {
        foreach (var baseType in type.GetAllBaseTypes())
        {
            foreach (var f in baseType.GetFields(f => f.Name == fieldName && (!staticOnly || f.IsStatic), GetMemberOptions.IgnoreInheritedMembers))
            {
                return f;
            }
        }

        return null;
    }

    private static bool AreTypesCompatible(
        DecompilerTypeSystem targetTs,
        IType targetType,
        PatchParamInfo param,
        bool requireExactOrAssignableRef)
    {
        if (param.IsObject)
            return true;

        var normTarget = NormalizeTypeName(HarmonyPatchReader.FormatTypeName(targetType));
        var normParam = NormalizeTypeName(param.TypeFullName);
        if (string.Equals(normTarget, normParam, StringComparison.Ordinal))
            return true;

        if (requireExactOrAssignableRef)
        {
            if (targetType.IsReferenceType == false || param.IsValueType)
                return false;

            return IsTypeAssignableTo(targetType, param.TypeFullName);
        }

        var targetIsValue = targetType.IsReferenceType == false;
        if (targetIsValue && param.IsValueType)
        {
            return normParam is "System.ValueType" or "System.Enum";
        }

        if (targetIsValue && !param.IsValueType)
        {
            return normParam is "System.ValueType" or "System.Enum" or "System.Object";
        }

        if (!targetIsValue && param.IsValueType)
        {
            return normTarget is "System.Object" or "System.ValueType" or "System.Enum";
        }

        if (IsTypeAssignableTo(targetType, param.TypeFullName))
            return true;

        var resolvedParamType = TryFindTypeByName(targetTs, param.TypeFullName);
        if (resolvedParamType is not null)
            return IsTypeAssignableTo(resolvedParamType, HarmonyPatchReader.FormatTypeName(targetType));

        var def = targetType.GetDefinition();
        if (def is not null && def.IsSealed)
            return false;

        return true;
    }

    private static bool IsTypeAssignableTo(IType sourceType, string targetTypeName)
    {
        var normTarget = NormalizeTypeName(targetTypeName);
        foreach (var baseType in sourceType.GetAllBaseTypes())
        {
            if (string.Equals(NormalizeTypeName(HarmonyPatchReader.FormatTypeName(baseType)), normTarget, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static IType? TryFindTypeByName(DecompilerTypeSystem ts, string fullName)
    {
        var norm = NormalizeTypeName(fullName);
        foreach (var module in ts.Modules)
        {
            foreach (var td in module.TypeDefinitions)
            {
                if (string.Equals(NormalizeTypeName(HarmonyPatchReader.FormatTypeName(td)), norm, StringComparison.Ordinal))
                    return td;
            }
        }

        return null;
    }

    private static bool MatchesArgumentTypes(IMethod method, IReadOnlyList<string> expectedArgs)
    {
        if (method.Parameters.Count != expectedArgs.Count)
            return false;

        for (var i = 0; i < expectedArgs.Count; i++)
        {
            var actual = NormalizeTypeName(HarmonyPatchReader.FormatTypeName(method.Parameters[i].Type));
            var expected = NormalizeTypeName(expectedArgs[i]);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static string NormalizeTypeName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var s = raw.Trim().Replace('+', '.').Replace('/', '.').Replace('@', '&');
        if (s.StartsWith("global::", StringComparison.Ordinal))
            s = s[8..];

        var suffix = string.Empty;
        while (s.EndsWith('&') || s.EndsWith('*') || s.EndsWith("[]", StringComparison.Ordinal))
        {
            if (s.EndsWith("[]", StringComparison.Ordinal))
            {
                suffix = "[]" + suffix;
                s = s[..^2];
            }
            else
            {
                suffix = s[^1] + suffix;
                s = s[..^1];
            }
        }

        if (s.EndsWith('?') && !s.Contains('<'))
        {
            s = $"System.Nullable<{NormalizeTypeName(s[..^1])}>";
        }

        var ltIdx = s.IndexOf('<');
        if (ltIdx > 0 && s.EndsWith('>'))
        {
            var outer = s[..ltIdx];
            var inner = s[(ltIdx + 1)..^1];
            var parts = SplitTopLevelGenericArgs(inner).Select(NormalizeTypeName);
            return $"{MapBuiltinAlias(outer)}<{string.Join(", ", parts)}>{suffix}";
        }

        return MapBuiltinAlias(s) + suffix;
    }

    private static string MapBuiltinAlias(string s) =>
        s switch
        {
            "int" => "System.Int32",
            "uint" => "System.UInt32",
            "long" => "System.Int64",
            "ulong" => "System.UInt64",
            "short" => "System.Int16",
            "ushort" => "System.UInt16",
            "byte" => "System.Byte",
            "sbyte" => "System.SByte",
            "bool" => "System.Boolean",
            "float" => "System.Single",
            "double" => "System.Double",
            "decimal" => "System.Decimal",
            "char" => "System.Char",
            "string" => "System.String",
            "object" => "System.Object",
            "void" => "System.Void",
            _ => s
        };

    private static IEnumerable<string> SplitTopLevelGenericArgs(string inner)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == '<')
                depth++;
            else if (c == '>')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return inner[start..i].Trim();
                start = i + 1;
            }
        }

        if (start <= inner.Length)
            yield return inner[start..].Trim();
    }

    private static Dictionary<string, string> LoadAssemblyPaths(SqliteConnection conn)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, path FROM assemblies;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1);
        }

        return map;
    }

    private static TypeRowInfo? ResolveType(SqliteConnection conn, string rawFullName)
    {
        var normalizedDot = rawFullName.Trim().Replace('+', '.').Replace('/', '.');
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, full_name, base_type_id, metadata_token
            FROM types
            WHERE full_name = $exact OR full_name = $dot
            ORDER BY CASE WHEN assembly = 'Assembly-CSharp' THEN 0 ELSE 1 END, id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$exact", rawFullName.Trim());
        cmd.Parameters.AddWithValue("$dot", normalizedDot);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        return new TypeRowInfo(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetInt32(4));
    }

    private static string? ResolveTargetMemberName(DiscoveredHarmonyPatch patch) =>
        patch.TargetMethodKind switch
        {
            HarmonyMethodKind.Getter => patch.TargetMethodName is not null ? "get_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Setter => patch.TargetMethodName is not null ? "set_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Constructor => ".ctor",
            HarmonyMethodKind.StaticConstructor => ".cctor",
            _ => patch.TargetMethodName
        };

    private static List<MemberRowInfo> QueryCandidateMembers(
        SqliteConnection conn,
        string typeId,
        string memberName,
        HarmonyMethodKind methodKind)
    {
        var results = new List<MemberRowInfo>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, kind, name, signature, metadata_token
            FROM members
            WHERE type_id = $typeId
              AND name = $name
              AND ($isCtor = 1 OR kind = 'method');
            """;
        cmd.Parameters.AddWithValue("$typeId", typeId);
        cmd.Parameters.AddWithValue("$name", memberName);
        cmd.Parameters.AddWithValue("$isCtor", methodKind is HarmonyMethodKind.Constructor or HarmonyMethodKind.StaticConstructor ? 1 : 0);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new MemberRowInfo(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5)));
        }

        return results;
    }

    private static IMethod? TryResolveMethod(DecompilerTypeSystem ts, int metadataToken)
    {
        try
        {
            var handle = MetadataTokens.MethodDefinitionHandle(metadataToken);
            return ts.MainModule.ResolveEntity(handle) as IMethod;
        }
        catch
        {
            return null;
        }
    }

    private static string QualifyTargetSignature(string typeFullName, string signature)
    {
        if (string.IsNullOrWhiteSpace(typeFullName) || signature.StartsWith(typeFullName + ".", StringComparison.Ordinal))
            return signature;

        return $"{typeFullName}.{signature}";
    }

    private static PatchCheckItem BuildItem(
        DiscoveredHarmonyPatch patch,
        PatchCheckStatus status,
        string? resolvedTargetId,
        string? resolvedTargetSignature,
        string? targetAssembly,
        IReadOnlyList<string> errors,
        IReadOnlyList<string> warnings)
    {
        var tag = status switch
        {
            PatchCheckStatus.Ok => "OK",
            PatchCheckStatus.NotFound => "NOT_FOUND",
            PatchCheckStatus.Ambiguous => "AMBIGUOUS",
            PatchCheckStatus.SignatureMismatch => "SIGNATURE_MISMATCH",
            PatchCheckStatus.Warning => "WARNING",
            PatchCheckStatus.DynamicTarget => "DYNAMIC_TARGET",
            _ => "UNKNOWN"
        };

        var targetDesc = resolvedTargetSignature
            ?? (patch.TargetTypeFullName is not null
                ? $"{patch.TargetTypeFullName}.{ResolveTargetMemberName(patch) ?? "?"}"
                : "<dynamic>");

        var detail = errors.FirstOrDefault() ?? warnings.FirstOrDefault();
        var summaryLine = detail is not null
            ? $"[{tag}] {patch.PatchClassFullName}.{patch.PatchMethodName} ({patch.Kind}) -> {targetDesc}: {detail}"
            : $"[{tag}] {patch.PatchClassFullName}.{patch.PatchMethodName} ({patch.Kind}) -> {targetDesc}";

        return new PatchCheckItem(
            patch,
            status,
            resolvedTargetId,
            resolvedTargetSignature,
            targetAssembly,
            errors,
            warnings,
            summaryLine);
    }

    private static int CompareItems(PatchCheckItem a, PatchCheckItem b)
    {
        var rankCmp = StatusOrder(a.Status).CompareTo(StatusOrder(b.Status));
        if (rankCmp != 0)
            return rankCmp;

        var classCmp = string.CompareOrdinal(a.Patch.PatchClassFullName, b.Patch.PatchClassFullName);
        if (classCmp != 0)
            return classCmp;

        return string.CompareOrdinal(a.Patch.PatchMethodName, b.Patch.PatchMethodName);
    }

    private static int StatusOrder(PatchCheckStatus status) =>
        status switch
        {
            PatchCheckStatus.NotFound => 0,
            PatchCheckStatus.SignatureMismatch => 1,
            PatchCheckStatus.Ambiguous => 2,
            PatchCheckStatus.Warning => 3,
            PatchCheckStatus.DynamicTarget => 4,
            PatchCheckStatus.Ok => 5,
            _ => 6
        };
}
