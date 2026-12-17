using System.Collections;
using System.Reflection;
using Verse;

namespace Subcore.Link.Handlers;

// Reflection-only so Subcore.Link never takes a hard dependency on 0Harmony.dll.
internal sealed class HarmonyRuntimeCommandModule : ILinkCommandModule
{
    private static readonly (string PropertyName, string Kind)[] PatchListMappings =
    [
        ("Prefixes", "Prefix"),
        ("Postfixes", "Postfix"),
        ("Transpilers", "Transpiler"),
        ("Finalizers", "Finalizer"),
        ("InnerPrefixes", "InnerPrefix"),
        ("InnerPostfixes", "InnerPostfix"),
        ("InnerFinalizers", "InnerFinalizer"),
    ];

    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(LinkMethods.HarmonyPatches, HandleHarmonyPatches, requiresPlaying: false);
    }

    private static HarmonyRuntimePatchesResponse HandleHarmonyPatches(LinkCommandContext ctx)
    {
        var harmonyType = FindHarmonyType();
        if (harmonyType is null)
            return HarmonyRuntimeContracts.BuildUnavailableResponse("Harmony is not loaded in this game session.");

        var getAllPatchedMethods = harmonyType.GetMethod(
            "GetAllPatchedMethods",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        var getPatchInfo = harmonyType.GetMethod(
            "GetPatchInfo",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(MethodBase)],
            modifiers: null);

        if (getAllPatchedMethods is null || getPatchInfo is null)
            return HarmonyRuntimeContracts.BuildUnavailableResponse("Harmony runtime API (GetAllPatchedMethods/GetPatchInfo) is unavailable.");

        var req = HarmonyRuntimeContracts.ParseRequest(ctx.Params);

        var harmonyVersion = ReadHarmonyVersion(harmonyType);
        var assemblyToMod = BuildAssemblyToModMap();

        var methods = new List<HarmonyRuntimeMethodEntry>();

        if (getAllPatchedMethods.Invoke(null, null) is IEnumerable patchedMethods)
        {
            foreach (var item in patchedMethods)
            {
                if (item is not MethodBase method)
                    continue;

                var info = getPatchInfo.Invoke(null, [method]);
                if (info is null || !HasAnyOwners(info))
                    continue;

                var targetMethod = HarmonyRuntimeContracts.FormatTargetMethod(method);
                if (!string.IsNullOrEmpty(req.Target)
                    && !targetMethod.Contains(req.Target, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var patches = ExtractPatches(info, assemblyToMod, req.Mod);
                if (patches.Count == 0)
                    continue;

                methods.Add(new HarmonyRuntimeMethodEntry(
                    TargetMethod: targetMethod,
                    TargetAssembly: method.DeclaringType?.Assembly.GetName().Name,
                    Patches: patches));
            }
        }

        return HarmonyRuntimeContracts.BuildLoadedResponse(harmonyVersion, methods, req.Limit);
    }

    private static Type? FindHarmonyType()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType("HarmonyLib.Harmony", throwOnError: false);
            if (type is not null)
                return type;
        }

        return null;
    }

    private static string? ReadHarmonyVersion(Type harmonyType)
    {
        var versionInfo = harmonyType.GetMethod("VersionInfo", BindingFlags.Public | BindingFlags.Static);
        if (versionInfo is not null)
        {
            try
            {
                var args = new object?[] { null };
                versionInfo.Invoke(null, args);
                if (args[0] is not null)
                    return args[0]!.ToString();
            }
            catch
            {
                // Fall back to assembly version when VersionInfo signature differs.
            }
        }

        return harmonyType.Assembly.GetName().Version?.ToString();
    }

    private static Dictionary<Assembly, string> BuildAssemblyToModMap()
    {
        var map = new Dictionary<Assembly, string>();
        var runningMods = LoadedModManager.RunningModsListForReading;
        if (runningMods is null)
            return map;

        foreach (var mod in runningMods)
        {
            if (mod is null || string.IsNullOrWhiteSpace(mod.PackageId))
                continue;

            var loadedAssemblies = mod.assemblies?.loadedAssemblies;
            if (loadedAssemblies is null)
                continue;

            foreach (var asm in loadedAssemblies)
            {
                if (asm is not null && !map.ContainsKey(asm))
                    map[asm] = mod.PackageId;
            }
        }

        return map;
    }

    private static bool HasAnyOwners(object patchInfo)
    {
        var owners = GetMemberValue(patchInfo, "Owners");
        if (owners is ICollection collection)
            return collection.Count > 0;

        if (owners is IEnumerable enumerable)
        {
            foreach (var _ in enumerable)
                return true;
        }

        return false;
    }

    private static List<HarmonyRuntimePatchEntry> ExtractPatches(
        object patchInfo,
        Dictionary<Assembly, string> assemblyToMod,
        string? modFilter)
    {
        var result = new List<HarmonyRuntimePatchEntry>();

        foreach (var (propertyName, kind) in PatchListMappings)
        {
            if (GetMemberValue(patchInfo, propertyName) is not IEnumerable list)
                continue;

            var isInfix = kind.StartsWith("Inner", StringComparison.Ordinal);

            foreach (var patch in list)
            {
                if (patch is null)
                    continue;

                var owner = GetMemberValue(patch, "owner")?.ToString() ?? string.Empty;
                var patchMethod = GetMemberValue(patch, "PatchMethod") as MethodBase;
                var declaringType = patchMethod?.DeclaringType;
                var assembly = declaringType?.Assembly;

                var modPackageId = assembly is not null && assemblyToMod.TryGetValue(assembly, out var resolvedPkg)
                    ? resolvedPkg
                    : owner;
                var assemblyName = assembly?.GetName().Name ?? string.Empty;

                if (!HarmonyRuntimeContracts.MatchesModFilter(modFilter, modPackageId, owner, assemblyName))
                    continue;

                var patchClass = declaringType?.FullName ?? string.Empty;
                var patchMethodName = patchMethod?.Name ?? string.Empty;
                var priority = GetMemberValue(patch, "priority") is int p ? p : 400;
                var index = GetMemberValue(patch, "index") is int i ? i : 0;
                var before = ReadStringArray(GetMemberValue(patch, "before"));
                var after = ReadStringArray(GetMemberValue(patch, "after"));
                var uncheckedRef = IsUncheckedReferenceBinding(patch, patchMethod);
                var infixTarget = isInfix ? ExtractInfixTarget(patch) : null;

                result.Add(new HarmonyRuntimePatchEntry(
                    Kind: kind,
                    Owner: owner,
                    ModPackageId: modPackageId,
                    AssemblyName: assemblyName,
                    PatchClass: patchClass,
                    PatchMethod: patchMethodName,
                    Priority: priority,
                    Index: index,
                    Before: before,
                    After: after,
                    UncheckedReferenceBinding: uncheckedRef,
                    InfixTarget: infixTarget));
            }
        }

        return result;
    }

    private static bool IsUncheckedReferenceBinding(object patch, MethodBase? patchMethod)
    {
        if (GetMemberValue(patch, "uncheckedReferenceBinding") is true)
            return true;

        if (patchMethod is null)
            return false;

        try
        {
            foreach (var attr in patchMethod.GetCustomAttributesData())
            {
                var attrType = attr.AttributeType;
                if (string.Equals(attrType.FullName, "HarmonyLib.HarmonyUncheckedReferenceBinding", StringComparison.Ordinal)
                    || string.Equals(attrType.Name, "HarmonyUncheckedReferenceBinding", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore reflection attribute inspection failures on dynamic/collectible methods.
        }

        return false;
    }

    private static string? ExtractInfixTarget(object patch)
    {
        string? baseTarget = null;

        var innerMethodObj = GetMemberValue(patch, "innerMethod");
        if (innerMethodObj is not null && GetMemberValue(innerMethodObj, "Method") is MemberInfo methodMember)
        {
            baseTarget = HarmonyRuntimeContracts.FormatMember(methodMember);
        }
        else
        {
            var innerTargetObj = GetMemberValue(patch, "innerTarget");
            if (innerTargetObj is not null)
            {
                var kind = GetMemberValue(innerTargetObj, "Kind")?.ToString();
                var member = GetMemberValue(innerTargetObj, "Member") as MemberInfo;
                var constantValue = GetMemberValue(innerTargetObj, "ConstantValue");

                if (member is not null)
                {
                    baseTarget = !string.IsNullOrEmpty(kind)
                        ? $"{kind}:{HarmonyRuntimeContracts.FormatMember(member)}"
                        : HarmonyRuntimeContracts.FormatMember(member);
                }
                else if (constantValue is not null)
                {
                    baseTarget = !string.IsNullOrEmpty(kind)
                        ? $"{kind}:{constantValue}"
                        : constantValue.ToString();
                }
                else if (!string.IsNullOrEmpty(kind))
                {
                    baseTarget = kind;
                }
            }
        }

        if (string.IsNullOrEmpty(baseTarget))
            return null;

        var positions = ReadIntList(GetMemberValue(patch, "positions"));
        return positions.Count > 0
            ? $"{baseTarget} [positions: {string.Join(",", positions)}]"
            : baseTarget;
    }

    private static object? GetMemberValue(object instance, string name)
    {
        var type = instance.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (prop is not null)
            return prop.GetValue(instance);

        var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.GetValue(instance);
    }

    private static string[] ReadStringArray(object? value)
    {
        if (value is not IEnumerable enumerable || value is string)
            return [];

        var list = new List<string>();
        foreach (var item in enumerable)
        {
            if (item is string s && !string.IsNullOrEmpty(s))
                list.Add(s);
        }

        return [.. list];
    }

    private static List<int> ReadIntList(object? value)
    {
        var list = new List<int>();
        if (value is not IEnumerable enumerable)
            return list;

        foreach (var item in enumerable)
        {
            if (item is int i)
                list.Add(i);
        }

        return list;
    }
}
