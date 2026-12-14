using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Xml;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Subcore.Core.Index;
using Subcore.Core.Mods;

namespace Subcore.Core.Patching;

/// <summary>
/// Extracts Harmony 3.0 patches and obsolete API usages statically from compiled mod assemblies.
/// </summary>
public static class HarmonyPatchReader
{
    private const int DefaultPriority = 400;

    public static IReadOnlyList<AssemblyPatchScan> ReadMod(
        string modRoot,
        string? modPackageId = null,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null,
        string targetVersion = "1.7")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);

        var resolvedPackageId = modPackageId ?? TryReadModPackageId(modRoot);
        var assemblyPaths = ModAssemblyIndexer.ResolveActiveAssemblyPaths(modRoot, targetVersion);
        var results = new List<AssemblyPatchScan>(assemblyPaths.Count);

        foreach (var path in assemblyPaths)
        {
            results.Add(ReadAssembly(path, resolvedPackageId, redirects, additionalSearchDirs));
        }

        return results;
    }

    public static AssemblyPatchScan ReadAssembly(
        string assemblyPath,
        string? modPackageId = null,
        AssemblyRedirects? redirects = null,
        IEnumerable<string>? additionalSearchDirs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);

        var fullPath = Path.GetFullPath(assemblyPath);
        var effectiveSearchDirs = BuildEffectiveSearchDirs(additionalSearchDirs);
        using var peFile = new PEFile(fullPath);
        using var resolver = new IndexAssemblyResolver(fullPath, redirects, effectiveSearchDirs);
        var typeSystem = new DecompilerTypeSystem(peFile, resolver);
        var mainModule = typeSystem.MainModule;
        var assemblyName = peFile.Name;
        var packageId = string.IsNullOrWhiteSpace(modPackageId) ? assemblyName : modPackageId;

        var patches = new List<DiscoveredHarmonyPatch>();
        var obsoleteCalls = new List<ObsoleteHarmonyApiCall>();
        var warnings = new List<string>();
        var methodByClassAndName = new Dictionary<(string ClassFullName, string MethodName), List<IMethod>>();

        foreach (var typeDef in mainModule.TypeDefinitions)
        {
            if (IsCompilerGenerated(typeDef))
                continue;

            var classFullName = FormatTypeName(typeDef);
            foreach (var method in typeDef.Methods)
            {
                if (IsCompilerGenerated(method))
                    continue;

                var key = (classFullName, method.Name);
                if (!methodByClassAndName.TryGetValue(key, out var list))
                {
                    list = [];
                    methodByClassAndName[key] = list;
                }

                list.Add(method);
            }

            ExtractAttributePatches(
                peFile,
                mainModule,
                typeDef,
                packageId,
                assemblyName,
                fullPath,
                patches);
        }

        // Scan IL of all methods for obsolete Harmony 3 API calls and manual harmony.Patch(...) calls.
        foreach (var typeDef in mainModule.TypeDefinitions)
        {
            if (IsCompilerGenerated(typeDef))
                continue;

            foreach (var method in typeDef.Methods)
            {
                if (method.MetadataToken.IsNil)
                    continue;

                var handle = (MethodDefinitionHandle)method.MetadataToken;
                if (!IlBodyHasher.TryDecodeBody(peFile, handle, out _, out var instructions, out _))
                    continue;

                ScanMethodIl(
                    peFile,
                    mainModule,
                    method,
                    instructions,
                    packageId,
                    assemblyName,
                    fullPath,
                    methodByClassAndName,
                    patches,
                    obsoleteCalls);
            }
        }

        return new AssemblyPatchScan(packageId, assemblyName, fullPath, patches, obsoleteCalls, warnings);
    }

    private static void ExtractAttributePatches(
        PEFile peFile,
        MetadataModule mainModule,
        ITypeDefinition typeDef,
        string packageId,
        string assemblyName,
        string assemblyPath,
        List<DiscoveredHarmonyPatch> patches)
    {
        var classAttrs = typeDef.GetAttributes().ToList();
        var classSpec = ParseHarmonyAttributes(classAttrs);

        var hasClassMarker = classSpec.HasPatchAttribute
            || classSpec.IsReversePatch
            || classSpec.Category is not null
            || classSpec.TargetTypeFullName is not null;

        var hasPrepare = typeDef.Methods.Any(m =>
            !m.IsConstructor &&
            (m.Name == "Prepare" || HasAttribute(m, "HarmonyLib.HarmonyPrepare")));

        var targetMethodResolver = typeDef.Methods.FirstOrDefault(m =>
            !m.IsConstructor &&
            (m.Name == "TargetMethod" || HasAttribute(m, "HarmonyLib.HarmonyTargetMethod")));

        var targetMethodsResolver = typeDef.Methods.FirstOrDefault(m =>
            !m.IsConstructor &&
            (m.Name == "TargetMethods" || HasAttribute(m, "HarmonyLib.HarmonyTargetMethods")));

        var hasDynamicResolverMethod = targetMethodResolver is not null || targetMethodsResolver is not null;
        StaticTargetInfo? extractedFromResolver = null;
        if (hasDynamicResolverMethod && classSpec.TargetTypeFullName is null && classSpec.TargetMethodName is null)
        {
            var resolverMethod = targetMethodResolver ?? targetMethodsResolver;
            if (resolverMethod is not null && !resolverMethod.MetadataToken.IsNil)
            {
                extractedFromResolver = TryExtractStaticTargetFromMethod(
                    peFile,
                    mainModule,
                    (MethodDefinitionHandle)resolverMethod.MetadataToken);
            }
        }

        foreach (var method in typeDef.Methods)
        {
            if (method.IsConstructor || IsCompilerGenerated(method))
                continue;

            var methodAttrs = method.GetAttributes().ToList();
            var methodSpec = ParseHarmonyAttributes(methodAttrs);
            var kind = DeterminePatchKind(method, methodAttrs, hasClassMarker);
            if (kind == HarmonyPatchKind.Unknown &&
                classSpec.IsReversePatch &&
                method.IsStatic &&
                method.Name is not ("Prepare" or "TargetMethod" or "TargetMethods"))
            {
                kind = HarmonyPatchKind.ReversePatch;
            }

            if (kind == HarmonyPatchKind.Unknown)
                continue;

            var merged = MergeSpecs(classSpec, methodSpec);

            var targetType = merged.TargetTypeFullName ?? extractedFromResolver?.TargetTypeFullName;
            var targetMethod = merged.TargetMethodName ?? extractedFromResolver?.TargetMethodName;
            var targetKind = merged.TargetMethodKindSpecified
                ? merged.TargetMethodKind
                : extractedFromResolver?.TargetMethodKind ?? HarmonyMethodKind.Normal;
            var targetArgs = merged.TargetArgumentTypes ?? extractedFromResolver?.TargetArgumentTypes;

            var hasDynamicTarget = hasDynamicResolverMethod &&
                                   (targetType is null ||
                                    (targetMethod is null && targetKind is HarmonyMethodKind.Normal or HarmonyMethodKind.Getter or HarmonyMethodKind.Setter or HarmonyMethodKind.Enumerator or HarmonyMethodKind.Async));

            bool? canSkip = null;
            if (kind is HarmonyPatchKind.Prefix or HarmonyPatchKind.InnerPrefix &&
                method.ReturnType.IsKnownType(KnownTypeCode.Boolean) &&
                !method.MetadataToken.IsNil)
            {
                canSkip = CanBoolPrefixSkipOriginal(peFile, (MethodDefinitionHandle)method.MetadataToken);
            }

            patches.Add(new DiscoveredHarmonyPatch(
                ModPackageId: packageId,
                AssemblyName: assemblyName,
                AssemblyPath: assemblyPath,
                PatchClassFullName: FormatTypeName(typeDef),
                PatchMethodName: method.Name,
                PatchMethodId: SymbolId.ForEntity(method),
                Kind: kind,
                TargetTypeFullName: targetType,
                TargetMethodName: targetMethod,
                TargetMethodKind: targetKind,
                TargetArgumentTypes: targetArgs,
                Priority: merged.Priority ?? DefaultPriority,
                Before: merged.Before,
                After: merged.After,
                Category: merged.Category,
                IsUncheckedReferenceBinding: merged.IsUncheckedReferenceBinding,
                HasPrepare: hasPrepare,
                HasDynamicTargetMethod: hasDynamicTarget,
                CanPrefixSkipOriginal: canSkip,
                IsManualPatch: false,
                ManualPatchCallerId: null,
                InfixTargetDescription: merged.InfixDescription,
                PatchReturnTypeFullName: FormatTypeName(method.ReturnType),
                Parameters: BuildParamInfos(method)));
        }
    }

    private static HarmonyPatchKind DeterminePatchKind(
        IMethod method,
        IReadOnlyList<IAttribute> methodAttrs,
        bool hasClassMarker)
    {
        var hasInfix = HasAttribute(methodAttrs, "HarmonyLib.HarmonyInfix");
        var hasPrefix = HasAttribute(methodAttrs, "HarmonyLib.HarmonyPrefix");
        var hasPostfix = HasAttribute(methodAttrs, "HarmonyLib.HarmonyPostfix");
        var hasTranspiler = HasAttribute(methodAttrs, "HarmonyLib.HarmonyTranspiler");
        var hasFinalizer = HasAttribute(methodAttrs, "HarmonyLib.HarmonyFinalizer");
        var hasReverse = HasAttribute(methodAttrs, "HarmonyLib.HarmonyReversePatch");
        var hasPatchAttr = HasAttribute(methodAttrs, "HarmonyLib.HarmonyPatch");

        if (hasInfix)
        {
            if (hasPrefix || method.Name == "Prefix")
                return HarmonyPatchKind.InnerPrefix;
            if (hasPostfix || method.Name == "Postfix")
                return HarmonyPatchKind.InnerPostfix;
            if (hasFinalizer || method.Name == "Finalizer")
                return HarmonyPatchKind.InnerFinalizer;
            return HarmonyPatchKind.Unknown;
        }

        if (hasReverse)
            return HarmonyPatchKind.ReversePatch;
        if (hasPrefix)
            return HarmonyPatchKind.Prefix;
        if (hasPostfix)
            return HarmonyPatchKind.Postfix;
        if (hasTranspiler)
            return HarmonyPatchKind.Transpiler;
        if (hasFinalizer)
            return HarmonyPatchKind.Finalizer;

        if (hasClassMarker || hasPatchAttr)
        {
            return method.Name switch
            {
                "Prefix" => HarmonyPatchKind.Prefix,
                "Postfix" => HarmonyPatchKind.Postfix,
                "Transpiler" => HarmonyPatchKind.Transpiler,
                "Finalizer" => HarmonyPatchKind.Finalizer,
                _ => HarmonyPatchKind.Unknown
            };
        }

        return HarmonyPatchKind.Unknown;
    }

    private sealed class HarmonyAttrSpec
    {
        public bool HasPatchAttribute { get; set; }
        public bool IsReversePatch { get; set; }
        public string? TargetTypeFullName { get; set; }
        public string? TargetMethodName { get; set; }
        public HarmonyMethodKind TargetMethodKind { get; set; } = HarmonyMethodKind.Normal;
        public bool TargetMethodKindSpecified { get; set; }
        public IReadOnlyList<string>? TargetArgumentTypes { get; set; }
        public int? Priority { get; set; }
        public List<string> Before { get; } = [];
        public List<string> After { get; } = [];
        public string? Category { get; set; }
        public bool IsUncheckedReferenceBinding { get; set; }
        public string? InfixDescription { get; set; }
    }

    private static HarmonyAttrSpec MergeSpecs(HarmonyAttrSpec parent, HarmonyAttrSpec child)
    {
        var result = new HarmonyAttrSpec
        {
            HasPatchAttribute = parent.HasPatchAttribute || child.HasPatchAttribute,
            IsReversePatch = parent.IsReversePatch || child.IsReversePatch,
            TargetTypeFullName = child.TargetTypeFullName ?? parent.TargetTypeFullName,
            TargetMethodName = child.TargetMethodName ?? parent.TargetMethodName,
            TargetMethodKind = child.TargetMethodKindSpecified ? child.TargetMethodKind : parent.TargetMethodKind,
            TargetMethodKindSpecified = child.TargetMethodKindSpecified || parent.TargetMethodKindSpecified,
            TargetArgumentTypes = child.TargetArgumentTypes ?? parent.TargetArgumentTypes,
            Priority = child.Priority ?? parent.Priority,
            Category = child.Category ?? parent.Category,
            IsUncheckedReferenceBinding = parent.IsUncheckedReferenceBinding || child.IsUncheckedReferenceBinding,
            InfixDescription = child.InfixDescription ?? parent.InfixDescription
        };

        result.Before.AddRange(parent.Before);
        foreach (var b in child.Before)
        {
            if (!result.Before.Contains(b, StringComparer.Ordinal))
                result.Before.Add(b);
        }

        result.After.AddRange(parent.After);
        foreach (var a in child.After)
        {
            if (!result.After.Contains(a, StringComparer.Ordinal))
                result.After.Add(a);
        }

        return result;
    }

    private static HarmonyAttrSpec ParseHarmonyAttributes(IReadOnlyList<IAttribute> attrs)
    {
        var spec = new HarmonyAttrSpec();

        foreach (var attr in attrs)
        {
            var attrName = attr.AttributeType.FullName;
            switch (attrName)
            {
                case "HarmonyLib.HarmonyPatch":
                    spec.HasPatchAttribute = true;
                    ApplyHarmonyPatchAttribute(attr, spec);
                    break;

                case "HarmonyLib.HarmonyTargetType":
                    if (attr.FixedArguments.Length > 0)
                    {
                        if (attr.FixedArguments[0].Value is IType tt)
                            spec.TargetTypeFullName = FormatTypeName(tt);
                        else if (attr.FixedArguments[0].Value is string ts)
                            spec.TargetTypeFullName = ts;
                    }
                    break;

                case "HarmonyLib.HarmonyPatchCategory":
                    if (attr.FixedArguments.Length > 0 && attr.FixedArguments[0].Value is string cat)
                        spec.Category = cat;
                    break;

                case "HarmonyLib.HarmonyPriority":
                    if (attr.FixedArguments.Length > 0 && attr.FixedArguments[0].Value is int prio)
                        spec.Priority = prio;
                    break;

                case "HarmonyLib.HarmonyBefore":
                    AddStringArrayArg(attr, spec.Before);
                    break;

                case "HarmonyLib.HarmonyAfter":
                    AddStringArrayArg(attr, spec.After);
                    break;

                case "HarmonyLib.HarmonyReversePatch":
                    spec.IsReversePatch = true;
                    break;

                case "HarmonyLib.HarmonyUncheckedReferenceBinding":
                    spec.IsUncheckedReferenceBinding = true;
                    break;

                case "HarmonyLib.HarmonyInfix":
                    spec.InfixDescription = FormatInfixDescription(attr);
                    break;
            }
        }

        return spec;
    }

    private static void ApplyHarmonyPatchAttribute(IAttribute attr, HarmonyAttrSpec spec)
    {
        var pos = attr.FixedArguments;
        if (pos.Length == 1)
        {
            var a0 = pos[0];
            if (a0.Value is IType t)
                spec.TargetTypeFullName = FormatTypeName(t);
            else if (a0.Value is string s)
                spec.TargetMethodName = s;
            else if (IsMethodTypeArg(a0, out var mt))
            {
                spec.TargetMethodKind = mt;
                spec.TargetMethodKindSpecified = true;
            }
        }
        else if (pos.Length == 2)
        {
            var a0 = pos[0];
            var a1 = pos[1];
            if (a0.Value is IType t)
            {
                spec.TargetTypeFullName = FormatTypeName(t);
                if (a1.Value is string s)
                    spec.TargetMethodName = s;
                else if (IsMethodTypeArg(a1, out var mt))
                {
                    spec.TargetMethodKind = mt;
                    spec.TargetMethodKindSpecified = true;
                }
                else if (TryReadTypeArray(a1, out var argTypes))
                    spec.TargetArgumentTypes = argTypes;
            }
            else if (a0.Value is string s0)
            {
                if (a1.Value is string s1)
                {
                    spec.TargetTypeFullName = s0;
                    spec.TargetMethodName = s1;
                }
                else if (IsMethodTypeArg(a1, out var mt))
                {
                    spec.TargetMethodName = s0;
                    spec.TargetMethodKind = mt;
                    spec.TargetMethodKindSpecified = true;
                }
                else if (TryReadTypeArray(a1, out var argTypes))
                {
                    spec.TargetMethodName = s0;
                    spec.TargetArgumentTypes = argTypes;
                }
            }
            else if (IsMethodTypeArg(a0, out var mt0) && TryReadTypeArray(a1, out var mtArgs))
            {
                spec.TargetMethodKind = mt0;
                spec.TargetMethodKindSpecified = true;
                spec.TargetArgumentTypes = mtArgs;
            }
        }
        else if (pos.Length >= 3)
        {
            var a0 = pos[0];
            var a1 = pos[1];
            var a2 = pos[2];

            if (a0.Value is IType t)
                spec.TargetTypeFullName = FormatTypeName(t);
            else if (a0.Value is string s0)
                spec.TargetTypeFullName = s0;

            if (a1.Value is string mName)
                spec.TargetMethodName = mName;
            else if (IsMethodTypeArg(a1, out var mt1))
            {
                spec.TargetMethodKind = mt1;
                spec.TargetMethodKindSpecified = true;
            }

            if (IsMethodTypeArg(a2, out var mt2))
            {
                spec.TargetMethodKind = mt2;
                spec.TargetMethodKindSpecified = true;
            }
            else if (TryReadTypeArray(a2, out var argTypes))
            {
                spec.TargetArgumentTypes = argTypes;
            }
        }

        foreach (var named in attr.NamedArguments)
        {
            if (string.Equals(named.Name, "declaringType", StringComparison.OrdinalIgnoreCase) && named.Value is IType nt)
                spec.TargetTypeFullName = FormatTypeName(nt);
            else if (string.Equals(named.Name, "methodName", StringComparison.OrdinalIgnoreCase) && named.Value is string nm)
                spec.TargetMethodName = nm;
            else if (string.Equals(named.Name, "methodType", StringComparison.OrdinalIgnoreCase) && IsMethodTypeArg(named, out var nmt))
            {
                spec.TargetMethodKind = nmt;
                spec.TargetMethodKindSpecified = true;
            }
            else if (string.Equals(named.Name, "argumentTypes", StringComparison.OrdinalIgnoreCase) && TryReadTypeArray(named, out var nArgs))
                spec.TargetArgumentTypes = nArgs;
        }
    }

    private static List<string> BuildEffectiveSearchDirs(IEnumerable<string>? additionalSearchDirs)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;

            var full = Path.GetFullPath(dir);
            if (seen.Add(full))
                dirs.Add(full);
        }

        if (additionalSearchDirs is not null)
        {
            foreach (var dir in additionalSearchDirs)
                AddDir(dir);
        }

        AddDir(AppContext.BaseDirectory);

        var harmonyLocation = typeof(HarmonyLib.Harmony).Assembly.Location;
        if (!string.IsNullOrEmpty(harmonyLocation))
            AddDir(Path.GetDirectoryName(harmonyLocation));

        return dirs;
    }

    private static bool IsMethodTypeArg(CustomAttributeNamedArgument<IType> arg, out HarmonyMethodKind kind) =>
        TryConvertMethodType(arg.Type, arg.Value, out kind);

    private static bool IsMethodTypeArg(CustomAttributeTypedArgument<IType> arg, out HarmonyMethodKind kind) =>
        TryConvertMethodType(arg.Type, arg.Value, out kind);

    private static bool TryConvertMethodType(IType type, object? value, out HarmonyMethodKind kind)
    {
        if (type.FullName == "HarmonyLib.MethodType" &&
            value is sbyte or byte or short or ushort or int or uint or long or ulong)
        {
            kind = MapMethodType(Convert.ToInt32(value, CultureInfo.InvariantCulture));
            return true;
        }

        kind = HarmonyMethodKind.Normal;
        return false;
    }

    private static HarmonyMethodKind MapMethodType(int raw) =>
        raw switch
        {
            0 => HarmonyMethodKind.Normal,
            1 => HarmonyMethodKind.Getter,
            2 => HarmonyMethodKind.Setter,
            3 => HarmonyMethodKind.Constructor,
            4 => HarmonyMethodKind.StaticConstructor,
            5 => HarmonyMethodKind.Enumerator,
            6 => HarmonyMethodKind.Async,
            _ => HarmonyMethodKind.Other
        };

    private static bool TryReadTypeArray(CustomAttributeTypedArgument<IType> arg, out IReadOnlyList<string> types)
    {
        if (arg.Value is ImmutableArray<CustomAttributeTypedArgument<IType>> arr)
        {
            var list = new List<string>(arr.Length);
            foreach (var elem in arr)
            {
                if (elem.Value is IType t)
                    list.Add(FormatTypeName(t));
            }

            types = list;
            return true;
        }

        types = [];
        return false;
    }

    private static bool TryReadTypeArray(CustomAttributeNamedArgument<IType> arg, out IReadOnlyList<string> types)
    {
        if (arg.Value is ImmutableArray<CustomAttributeTypedArgument<IType>> arr)
        {
            var list = new List<string>(arr.Length);
            foreach (var elem in arr)
            {
                if (elem.Value is IType t)
                    list.Add(FormatTypeName(t));
            }

            types = list;
            return true;
        }

        types = [];
        return false;
    }

    private static void AddStringArrayArg(IAttribute attr, List<string> dest)
    {
        if (attr.FixedArguments.Length == 0)
            return;

        if (attr.FixedArguments[0].Value is ImmutableArray<CustomAttributeTypedArgument<IType>> arr)
        {
            foreach (var elem in arr)
            {
                if (elem.Value is string s && !dest.Contains(s, StringComparer.Ordinal))
                    dest.Add(s);
            }
        }
        else if (attr.FixedArguments[0].Value is string single && !dest.Contains(single, StringComparer.Ordinal))
        {
            dest.Add(single);
        }
    }

    private static string FormatInfixDescription(IAttribute attr)
    {
        if (attr.FixedArguments.Length == 0)
            return "Infix";

        var parts = new List<string>(attr.FixedArguments.Length);
        foreach (var arg in attr.FixedArguments)
        {
            if (arg.Value is IType t)
                parts.Add(FormatTypeName(t));
            else if (arg.Value is string s)
                parts.Add(s);
            else if (arg.Value is not null)
                parts.Add(arg.Value.ToString() ?? string.Empty);
        }

        return string.Join(", ", parts);
    }

    private static bool HasAttribute(IEntity entity, string fullName) =>
        entity.GetAttributes().Any(a => a.AttributeType.FullName == fullName);

    private static bool HasAttribute(IReadOnlyList<IAttribute> attrs, string fullName) =>
        attrs.Any(a => a.AttributeType.FullName == fullName);

    private static bool IsCompilerGenerated(IEntity entity) =>
        entity.Name.StartsWith('<') ||
        HasAttribute(entity, "System.Runtime.CompilerServices.CompilerGeneratedAttribute");

    private static IReadOnlyList<PatchParamInfo> BuildParamInfos(IMethod method)
    {
        var result = new List<PatchParamInfo>(method.Parameters.Count);
        foreach (var p in method.Parameters)
        {
            var isByRef = p.Type is ByReferenceType;
            var elementType = p.Type is ByReferenceType byRef ? byRef.ElementType : p.Type;
            var fullName = FormatTypeName(elementType);
            var shortName = elementType.Name;
            var isValueType = elementType.IsReferenceType == false;
            var isInterface = elementType.Kind == TypeKind.Interface;
            var isObject = elementType.IsKnownType(KnownTypeCode.Object);
            var isOuter = p.GetAttributes().Any(a => a.AttributeType.FullName == "HarmonyLib.HarmonyOuter");

            result.Add(new PatchParamInfo(
                Name: p.Name,
                TypeFullName: fullName,
                TypeShortName: shortName,
                IsByRef: isByRef,
                IsOut: p.ReferenceKind == ReferenceKind.Out,
                IsIn: p.ReferenceKind == ReferenceKind.In,
                IsValueType: isValueType,
                IsInterface: isInterface,
                IsObject: isObject,
                IsOuterInfixParam: isOuter));
        }

        return result;
    }

    private static bool CanBoolPrefixSkipOriginal(PEFile peFile, MethodDefinitionHandle methodHandle)
    {
        if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out var body, out var instructions, out _) ||
            body is null ||
            instructions.Count == 0)
        {
            return true;
        }

        var branchTargets = CollectBranchTargets(body, instructions);
        var retCount = 0;

        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode != ILOpCode.Ret)
                continue;

            retCount++;
            var retInstr = instructions[i];
            if (branchTargets.Contains(retInstr.ByteOffset))
                return true;

            var prevIndex = i - 1;
            while (prevIndex >= 0 && instructions[prevIndex].OpCode == ILOpCode.Nop)
                prevIndex--;

            if (prevIndex < 0)
                return true;

            var prevInstr = instructions[prevIndex];
            if (branchTargets.Contains(prevInstr.ByteOffset))
                return true;

            var isConstTrue = prevInstr.OpCode == ILOpCode.Ldc_i4_1 ||
                              (prevInstr.OpCode is ILOpCode.Ldc_i4 or ILOpCode.Ldc_i4_s && prevInstr.IntOperand != 0);
            if (!isConstTrue)
                return true;
        }

        return retCount == 0;
    }

    private static HashSet<int> CollectBranchTargets(
        MethodBodyBlock body,
        IReadOnlyList<IlBodyHasher.DecodedInstruction> instructions)
    {
        var targets = new HashSet<int>();

        foreach (var region in body.ExceptionRegions)
        {
            targets.Add(region.TryOffset);
            targets.Add(region.HandlerOffset);
            if (region.Kind == ExceptionRegionKind.Filter)
                targets.Add(region.FilterOffset);
        }

        foreach (var instr in instructions)
        {
            if (instr.OperandKind is IlBodyHasher.OperandKind.ShortInlineBrTarget or IlBodyHasher.OperandKind.InlineBrTarget)
            {
                targets.Add(instr.NextByteOffset + (int)instr.IntOperand);
            }
            else if (instr.OperandKind == IlBodyHasher.OperandKind.InlineSwitch && instr.SwitchTargets is not null)
            {
                foreach (var delta in instr.SwitchTargets)
                    targets.Add(instr.NextByteOffset + delta);
            }
        }

        return targets;
    }

    private sealed record StaticTargetInfo(
        string? TargetTypeFullName,
        string? TargetMethodName,
        HarmonyMethodKind TargetMethodKind,
        IReadOnlyList<string>? TargetArgumentTypes);

    private abstract record StackVal
    {
        public sealed record Unknown : StackVal;
        public sealed record Null : StackVal;
        public sealed record Int(long Value) : StackVal;
        public sealed record Str(string Value) : StackVal;
        public sealed record TypeRef(IType Type) : StackVal;
        public sealed record TypeArr(IType?[] Elements) : StackVal;
        public sealed record MethodTarget(StaticTargetInfo Info) : StackVal;
        public sealed record HarmonyMethodRef(string? PatchClassFullName, string? PatchMethodName) : StackVal;
    }

    private static StaticTargetInfo? TryExtractStaticTargetFromMethod(
        PEFile peFile,
        MetadataModule mainModule,
        MethodDefinitionHandle methodHandle)
    {
        if (!IlBodyHasher.TryDecodeBody(peFile, methodHandle, out _, out var instructions, out _))
            return null;

        StaticTargetInfo? found = null;
        SimulateIl(peFile, mainModule, instructions, (_, _, callee, args) =>
        {
            var info = TryInterpretTargetFactoryCall(callee, args);
            if (info is not null)
                found ??= info;
        });

        return found;
    }

    private static void ScanMethodIl(
        PEFile peFile,
        MetadataModule mainModule,
        IMethod caller,
        IReadOnlyList<IlBodyHasher.DecodedInstruction> instructions,
        string packageId,
        string assemblyName,
        string assemblyPath,
        Dictionary<(string ClassFullName, string MethodName), List<IMethod>> methodByClassAndName,
        List<DiscoveredHarmonyPatch> patches,
        List<ObsoleteHarmonyApiCall> obsoleteCalls)
    {
        var callerId = SymbolId.ForEntity(caller);

        SimulateIl(peFile, mainModule, instructions, (opCode, _, callee, args) =>
        {
            if (callee is null)
                return;

            var declName = callee.DeclaringType?.FullName;
            if (declName == "HarmonyLib.Harmony")
            {
                switch (callee.Name)
                {
                    case "PatchAll" when callee.Parameters.Count == 0:
                        obsoleteCalls.Add(new ObsoleteHarmonyApiCall(
                            assemblyName,
                            callerId,
                            "Harmony.PatchAll()",
                            "Pass an explicit Assembly: harmony.PatchAll(typeof(ModEntry).Assembly)"));
                        break;

                    case "PatchAllUncategorized" when callee.Parameters.Count == 0:
                        obsoleteCalls.Add(new ObsoleteHarmonyApiCall(
                            assemblyName,
                            callerId,
                            "Harmony.PatchAllUncategorized()",
                            "Pass an explicit Assembly: harmony.PatchAllUncategorized(typeof(ModEntry).Assembly)"));
                        break;

                    case "PatchCategory" when callee.Parameters.Count == 1:
                        obsoleteCalls.Add(new ObsoleteHarmonyApiCall(
                            assemblyName,
                            callerId,
                            "Harmony.PatchCategory(string)",
                            "Pass an explicit Assembly: harmony.PatchCategory(typeof(ModEntry).Assembly, category)"));
                        break;

                    case "UnpatchCategory" when callee.Parameters.Count == 1:
                        obsoleteCalls.Add(new ObsoleteHarmonyApiCall(
                            assemblyName,
                            callerId,
                            "Harmony.UnpatchCategory(string)",
                            "Pass an explicit Assembly: harmony.UnpatchCategory(typeof(ModEntry).Assembly, category)"));
                        break;

                    case "Patch" when opCode != ILOpCode.Newobj:
                        RecordManualPatchCall(
                            args,
                            caller,
                            callerId,
                            packageId,
                            assemblyName,
                            assemblyPath,
                            methodByClassAndName,
                            patches);
                        break;
                }
            }
            else if (declName == "HarmonyLib.PatchProcessor" && callee.Name == "Patch" && opCode != ILOpCode.Newobj)
            {
                RecordManualPatchCall(
                    args,
                    caller,
                    callerId,
                    packageId,
                    assemblyName,
                    assemblyPath,
                    methodByClassAndName,
                    patches);
            }
        });
    }

    private static void RecordManualPatchCall(
        IReadOnlyList<StackVal> args,
        IMethod caller,
        string callerId,
        string packageId,
        string assemblyName,
        string assemblyPath,
        Dictionary<(string ClassFullName, string MethodName), List<IMethod>> methodByClassAndName,
        List<DiscoveredHarmonyPatch> patches)
    {
        const int offset = 1;
        var originalVal = args.Count > offset ? args[offset] : new StackVal.Unknown();
        var targetInfo = originalVal is StackVal.MethodTarget mt ? mt.Info : null;
        var hasDynamicTarget = targetInfo is null ||
                               targetInfo.TargetTypeFullName is null ||
                               (targetInfo.TargetMethodName is null &&
                                targetInfo.TargetMethodKind is HarmonyMethodKind.Normal or HarmonyMethodKind.Getter or HarmonyMethodKind.Setter);

        var roles = new (int Index, HarmonyPatchKind Kind)[]
        {
            (offset + 1, HarmonyPatchKind.Prefix),
            (offset + 2, HarmonyPatchKind.Postfix),
            (offset + 3, HarmonyPatchKind.Transpiler),
            (offset + 4, HarmonyPatchKind.Finalizer)
        };

        var emittedAny = false;
        foreach (var (idx, kind) in roles)
        {
            if (idx >= args.Count)
                continue;

            if (args[idx] is StackVal.Null)
                continue;

            if (args[idx] is StackVal.HarmonyMethodRef hmRef &&
                hmRef.PatchClassFullName is not null &&
                hmRef.PatchMethodName is not null)
            {
                emittedAny = true;
                IMethod? resolvedPatchMethod = null;
                if (methodByClassAndName.TryGetValue((hmRef.PatchClassFullName, hmRef.PatchMethodName), out var candidates) &&
                    candidates.Count == 1)
                {
                    resolvedPatchMethod = candidates[0];
                }

                patches.Add(new DiscoveredHarmonyPatch(
                    ModPackageId: packageId,
                    AssemblyName: assemblyName,
                    AssemblyPath: assemblyPath,
                    PatchClassFullName: hmRef.PatchClassFullName,
                    PatchMethodName: hmRef.PatchMethodName,
                    PatchMethodId: resolvedPatchMethod is not null ? SymbolId.ForEntity(resolvedPatchMethod) : $"{hmRef.PatchClassFullName}.{hmRef.PatchMethodName}",
                    Kind: kind,
                    TargetTypeFullName: targetInfo?.TargetTypeFullName,
                    TargetMethodName: targetInfo?.TargetMethodName,
                    TargetMethodKind: targetInfo?.TargetMethodKind ?? HarmonyMethodKind.Normal,
                    TargetArgumentTypes: targetInfo?.TargetArgumentTypes,
                    Priority: DefaultPriority,
                    Before: [],
                    After: [],
                    Category: null,
                    IsUncheckedReferenceBinding: false,
                    HasPrepare: false,
                    HasDynamicTargetMethod: hasDynamicTarget,
                    CanPrefixSkipOriginal: null,
                    IsManualPatch: true,
                    ManualPatchCallerId: callerId,
                    InfixTargetDescription: null,
                    PatchReturnTypeFullName: resolvedPatchMethod is not null ? FormatTypeName(resolvedPatchMethod.ReturnType) : "System.Void",
                    Parameters: resolvedPatchMethod is not null ? BuildParamInfos(resolvedPatchMethod) : []));
            }
        }

        if (!emittedAny)
        {
            patches.Add(new DiscoveredHarmonyPatch(
                ModPackageId: packageId,
                AssemblyName: assemblyName,
                AssemblyPath: assemblyPath,
                PatchClassFullName: caller.DeclaringType is not null ? FormatTypeName(caller.DeclaringType) : caller.Name,
                PatchMethodName: caller.Name,
                PatchMethodId: callerId,
                Kind: HarmonyPatchKind.Unknown,
                TargetTypeFullName: targetInfo?.TargetTypeFullName,
                TargetMethodName: targetInfo?.TargetMethodName,
                TargetMethodKind: targetInfo?.TargetMethodKind ?? HarmonyMethodKind.Normal,
                TargetArgumentTypes: targetInfo?.TargetArgumentTypes,
                Priority: DefaultPriority,
                Before: [],
                After: [],
                Category: null,
                IsUncheckedReferenceBinding: false,
                HasPrepare: false,
                HasDynamicTargetMethod: true,
                CanPrefixSkipOriginal: null,
                IsManualPatch: true,
                ManualPatchCallerId: callerId,
                InfixTargetDescription: null,
                PatchReturnTypeFullName: "System.Void",
                Parameters: []));
        }
    }

    private static void SimulateIl(
        PEFile peFile,
        MetadataModule mainModule,
        IReadOnlyList<IlBodyHasher.DecodedInstruction> instructions,
        Action<ILOpCode, IlBodyHasher.DecodedInstruction, IMethod?, IReadOnlyList<StackVal>> onCall)
    {
        var stack = new List<StackVal>();
        var locals = new Dictionary<int, StackVal>();

        StackVal Pop()
        {
            if (stack.Count == 0)
                return new StackVal.Unknown();
            var val = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            return val;
        }

        void Push(StackVal val) => stack.Add(val);

        for (var i = 0; i < instructions.Count; i++)
        {
            var instr = instructions[i];
            switch (instr.OpCode)
            {
                case ILOpCode.Nop:
                case ILOpCode.Break:
                    break;

                case ILOpCode.Dup:
                    Push(stack.Count > 0 ? stack[^1] : new StackVal.Unknown());
                    break;

                case ILOpCode.Pop:
                    Pop();
                    break;

                case ILOpCode.Ldnull:
                    Push(new StackVal.Null());
                    break;

                case ILOpCode.Ldc_i4_m1:
                    Push(new StackVal.Int(-1));
                    break;
                case ILOpCode.Ldc_i4_0:
                    Push(new StackVal.Int(0));
                    break;
                case ILOpCode.Ldc_i4_1:
                    Push(new StackVal.Int(1));
                    break;
                case ILOpCode.Ldc_i4_2:
                    Push(new StackVal.Int(2));
                    break;
                case ILOpCode.Ldc_i4_3:
                    Push(new StackVal.Int(3));
                    break;
                case ILOpCode.Ldc_i4_4:
                    Push(new StackVal.Int(4));
                    break;
                case ILOpCode.Ldc_i4_5:
                    Push(new StackVal.Int(5));
                    break;
                case ILOpCode.Ldc_i4_6:
                    Push(new StackVal.Int(6));
                    break;
                case ILOpCode.Ldc_i4_7:
                    Push(new StackVal.Int(7));
                    break;
                case ILOpCode.Ldc_i4_8:
                    Push(new StackVal.Int(8));
                    break;
                case ILOpCode.Ldc_i4_s:
                case ILOpCode.Ldc_i4:
                case ILOpCode.Ldc_i8:
                    Push(new StackVal.Int(instr.IntOperand));
                    break;

                case ILOpCode.Ldstr:
                    Push(new StackVal.Str(ReadUserString(peFile.Metadata, instr.TokenOperand)));
                    break;

                case ILOpCode.Ldtoken:
                    {
                        var type = TryResolveTypeToken(mainModule, instr.TokenOperand);
                        Push(type is not null ? new StackVal.TypeRef(type) : new StackVal.Unknown());
                        break;
                    }

                case ILOpCode.Newarr:
                    {
                        var lenVal = Pop();
                        var elemType = TryResolveTypeToken(mainModule, instr.TokenOperand);
                        if (elemType?.FullName == "System.Type" && lenVal is StackVal.Int len && len.Value is >= 0 and <= 64)
                            Push(new StackVal.TypeArr(new IType?[len.Value]));
                        else
                            Push(new StackVal.Unknown());
                        break;
                    }

                case ILOpCode.Stelem_ref:
                    {
                        var val = Pop();
                        var idx = Pop();
                        var arr = Pop();
                        if (arr is StackVal.TypeArr ta && idx is StackVal.Int idxInt &&
                            idxInt.Value >= 0 && idxInt.Value < ta.Elements.Length &&
                            val is StackVal.TypeRef tr)
                        {
                            ta.Elements[idxInt.Value] = tr.Type;
                        }
                        break;
                    }

                case ILOpCode.Stloc_0:
                    locals[0] = Pop();
                    break;
                case ILOpCode.Stloc_1:
                    locals[1] = Pop();
                    break;
                case ILOpCode.Stloc_2:
                    locals[2] = Pop();
                    break;
                case ILOpCode.Stloc_3:
                    locals[3] = Pop();
                    break;
                case ILOpCode.Stloc_s:
                case ILOpCode.Stloc:
                    locals[(int)instr.IntOperand] = Pop();
                    break;

                case ILOpCode.Ldloc_0:
                    Push(locals.GetValueOrDefault(0, new StackVal.Unknown()));
                    break;
                case ILOpCode.Ldloc_1:
                    Push(locals.GetValueOrDefault(1, new StackVal.Unknown()));
                    break;
                case ILOpCode.Ldloc_2:
                    Push(locals.GetValueOrDefault(2, new StackVal.Unknown()));
                    break;
                case ILOpCode.Ldloc_3:
                    Push(locals.GetValueOrDefault(3, new StackVal.Unknown()));
                    break;
                case ILOpCode.Ldloc_s:
                case ILOpCode.Ldloc:
                    Push(locals.GetValueOrDefault((int)instr.IntOperand, new StackVal.Unknown()));
                    break;

                case ILOpCode.Ldarg_0:
                case ILOpCode.Ldarg_1:
                case ILOpCode.Ldarg_2:
                case ILOpCode.Ldarg_3:
                case ILOpCode.Ldarg_s:
                case ILOpCode.Ldarg:
                case ILOpCode.Ldsfld:
                case ILOpCode.Ldftn:
                case ILOpCode.Ldc_r4:
                case ILOpCode.Ldc_r8:
                    Push(new StackVal.Unknown());
                    break;

                case ILOpCode.Ldfld:
                    Pop();
                    Push(new StackVal.Unknown());
                    break;

                case ILOpCode.Stfld:
                    Pop();
                    Pop();
                    break;

                case ILOpCode.Stsfld:
                    Pop();
                    break;

                case ILOpCode.Call:
                case ILOpCode.Callvirt:
                case ILOpCode.Newobj:
                    {
                        var callee = TryResolveMethodToken(mainModule, instr.TokenOperand);
                        if (callee is null)
                        {
                            stack.Clear();
                            break;
                        }

                        var argCount = callee.Parameters.Count + (instr.OpCode != ILOpCode.Newobj && !callee.IsStatic ? 1 : 0);
                        var args = new StackVal[argCount];
                        for (var a = argCount - 1; a >= 0; a--)
                            args[a] = Pop();

                        onCall(instr.OpCode, instr, callee, args);

                        var returnVal = ComputeCallReturnVal(instr.OpCode, callee, args);
                        if (instr.OpCode == ILOpCode.Newobj || !callee.ReturnType.IsKnownType(KnownTypeCode.Void))
                            Push(returnVal);
                        break;
                    }

                case ILOpCode.Br:
                case ILOpCode.Br_s:
                    break;

                case ILOpCode.Brtrue:
                case ILOpCode.Brtrue_s:
                case ILOpCode.Brfalse:
                case ILOpCode.Brfalse_s:
                    Pop();
                    break;

                case ILOpCode.Beq:
                case ILOpCode.Beq_s:
                case ILOpCode.Bne_un:
                case ILOpCode.Bne_un_s:
                case ILOpCode.Blt:
                case ILOpCode.Blt_s:
                case ILOpCode.Bgt:
                case ILOpCode.Bgt_s:
                case ILOpCode.Ble:
                case ILOpCode.Ble_s:
                case ILOpCode.Bge:
                case ILOpCode.Bge_s:
                    Pop();
                    Pop();
                    break;

                case ILOpCode.Ret:
                    if (stack.Count > 0)
                        Pop();
                    break;
            }
        }
    }

    private static StackVal ComputeCallReturnVal(ILOpCode opCode, IMethod callee, IReadOnlyList<StackVal> args)
    {
        if (callee.DeclaringType?.FullName == "System.Type" &&
            callee.Name == "GetTypeFromHandle" &&
            args.Count == 1 &&
            args[0] is StackVal.TypeRef tr)
        {
            return tr;
        }

        if (opCode == ILOpCode.Newobj && callee.DeclaringType?.FullName == "HarmonyLib.HarmonyMethod")
        {
            if (args.Count >= 2 && args[0] is StackVal.TypeRef patchType && args[1] is StackVal.Str patchMethod)
                return new StackVal.HarmonyMethodRef(FormatTypeName(patchType.Type), patchMethod.Value);

            if (args.Count == 1 && args[0] is StackVal.MethodTarget mt &&
                mt.Info.TargetTypeFullName is not null && mt.Info.TargetMethodName is not null)
            {
                return new StackVal.HarmonyMethodRef(mt.Info.TargetTypeFullName, mt.Info.TargetMethodName);
            }
        }

        var targetInfo = TryInterpretTargetFactoryCall(callee, args);
        if (targetInfo is not null)
            return new StackVal.MethodTarget(targetInfo);

        return new StackVal.Unknown();
    }

    private static StaticTargetInfo? TryInterpretTargetFactoryCall(IMethod? callee, IReadOnlyList<StackVal> args)
    {
        if (callee is null)
            return null;

        var decl = callee.DeclaringType?.FullName;
        if (decl == "HarmonyLib.AccessTools")
        {
            switch (callee.Name)
            {
                case "Method" when args.Count >= 2 && args[0] is StackVal.TypeRef t && args[1] is StackVal.Str m:
                    return new StaticTargetInfo(
                        FormatTypeName(t.Type),
                        m.Value,
                        HarmonyMethodKind.Normal,
                        args.Count >= 3 ? ExtractTypeArgList(args[2]) : null);

                case "PropertyGetter" when args.Count >= 2 && args[0] is StackVal.TypeRef t && args[1] is StackVal.Str p:
                    return new StaticTargetInfo(FormatTypeName(t.Type), p.Value, HarmonyMethodKind.Getter, null);

                case "PropertySetter" when args.Count >= 2 && args[0] is StackVal.TypeRef t && args[1] is StackVal.Str p:
                    return new StaticTargetInfo(FormatTypeName(t.Type), p.Value, HarmonyMethodKind.Setter, null);

                case "Constructor" when args.Count >= 1 && args[0] is StackVal.TypeRef t:
                    var isStatic = args.Count >= 3 && args[2] is StackVal.Int iv && iv.Value != 0;
                    return new StaticTargetInfo(
                        FormatTypeName(t.Type),
                        isStatic ? ".cctor" : ".ctor",
                        isStatic ? HarmonyMethodKind.StaticConstructor : HarmonyMethodKind.Constructor,
                        args.Count >= 2 ? ExtractTypeArgList(args[1]) : null);
            }
        }
        else if (decl == "System.Type" && callee.Name == "GetMethod" && args.Count >= 2 &&
                 args[0] is StackVal.TypeRef t && args[1] is StackVal.Str m)
        {
            IReadOnlyList<string>? argTypes = null;
            for (var i = 2; i < args.Count; i++)
            {
                var extracted = ExtractTypeArgList(args[i]);
                if (extracted is not null)
                {
                    argTypes = extracted;
                    break;
                }
            }

            return new StaticTargetInfo(FormatTypeName(t.Type), m.Value, HarmonyMethodKind.Normal, argTypes);
        }

        return null;
    }

    private static IReadOnlyList<string>? ExtractTypeArgList(StackVal val)
    {
        if (val is not StackVal.TypeArr arr)
            return null;

        var list = new List<string>(arr.Elements.Length);
        foreach (var elem in arr.Elements)
        {
            if (elem is null)
                return null;
            list.Add(FormatTypeName(elem));
        }

        return list;
    }

    private static IType? TryResolveTypeToken(MetadataModule module, int token)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            if (handle.IsNil)
                return null;
            return module.ResolveType(handle, default(GenericContext));
        }
        catch
        {
            return null;
        }
    }

    private static IMethod? TryResolveMethodToken(MetadataModule module, int token)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(token);
            if (handle.IsNil)
                return null;
            return module.ResolveMethod(handle, default(GenericContext));
        }
        catch
        {
            return null;
        }
    }

    private static string ReadUserString(MetadataReader metadata, int token)
    {
        try
        {
            var handle = MetadataTokens.UserStringHandle(token);
            return handle.IsNil ? string.Empty : metadata.GetUserString(handle);
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static string FormatTypeName(IType type)
    {
        return type switch
        {
            ByReferenceType byRef => FormatTypeName(byRef.ElementType) + "&",
            ArrayType arr => FormatTypeName(arr.ElementType) + (arr.Dimensions <= 1 ? "[]" : $"[{new string(',', arr.Dimensions - 1)}]"),
            PointerType ptr => FormatTypeName(ptr.ElementType) + "*",
            ParameterizedType pt => $"{pt.GenericType.FullName}<{string.Join(", ", pt.TypeArguments.Select(FormatTypeName))}>",
            _ => type.FullName
        };
    }

    private static string TryReadModPackageId(string modRoot)
    {
        var aboutPath = Path.Combine(modRoot, "About", "About.xml");
        if (File.Exists(aboutPath))
        {
            try
            {
                var doc = ModRepo.ReadXml(aboutPath);
                var pkgId = doc.Element("packageId")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(pkgId))
                    return pkgId;
            }
            catch (Exception ex) when (ex is SubcoreException or XmlException or IOException)
            {
            }
        }

        return Path.GetFileName(Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }
}
