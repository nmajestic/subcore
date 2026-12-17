using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using Subcore.Core.HotReload;
using Verse;

namespace Subcore.Link.Handlers;

// Uses reflection for Harmony and Waylith.Injection hooks so Subcore.Link ships with zero extra DLLs.
internal sealed class CSharpHotReloadCommandModule : ILinkCommandModule
{
    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(LinkMethods.ReloadCapabilities, HandleCapabilities, requiresPlaying: false);
        registry.Register(LinkMethods.ReloadCSharp, HandleReloadCSharp, requiresPlaying: false);
    }

    private static ReloadCapabilitiesResult HandleCapabilities(LinkCommandContext context)
    {
        var isSupported = MetadataUpdater.IsSupported;
        var capabilities = GetMetadataCapabilities();
        var regenerateDelegate = FindHarmonyRegenerateDelegate();

        var loadedAssemblies = new List<LoadedAssemblyCapability>();
        var mods = LoadedModManager.RunningModsListForReading;
        if (mods is not null)
        {
            foreach (var mod in mods)
            {
                var assemblies = mod?.assemblies?.loadedAssemblies;
                if (assemblies is null)
                    continue;

                foreach (var assembly in assemblies)
                {
                    if (assembly is null)
                        continue;

                    loadedAssemblies.Add(new LoadedAssemblyCapability(
                        ModPackageId: mod!.PackageId,
                        Name: assembly.GetName().Name ?? string.Empty,
                        Mvid: assembly.ManifestModule.ModuleVersionId.ToString("D")));
                }
            }
        }

        return new ReloadCapabilitiesResult(
            IsSupported: isSupported,
            Capabilities: capabilities,
            HarmonyRegenerateAvailable: regenerateDelegate is not null,
            LoadedAssemblies: loadedAssemblies);
    }

    private static CSharpReloadRpcResponse HandleReloadCSharp(LinkCommandContext context)
    {
        var sw = Stopwatch.StartNew();
        var req = CSharpHotReloadContracts.ParseReloadRequest(context.Params);

        var assembly = FindLoadedAssembly(req.AssemblyName);
        if (assembly is null || assembly.ManifestModule.ModuleVersionId != req.ExpectedMvid)
        {
            sw.Stop();
            return CSharpHotReloadContracts.BuildMvidMismatchResponse(sw.Elapsed.TotalMilliseconds);
        }

        if (!MetadataUpdater.IsSupported)
        {
            sw.Stop();
            return CSharpHotReloadContracts.BuildUnsupportedResponse(sw.Elapsed.TotalMilliseconds);
        }

        try
        {
            MetadataUpdater.ApplyUpdate(assembly, req.MetadataDelta, req.IlDelta, req.PdbDelta);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return CSharpHotReloadContracts.BuildApplyFailedResponse(
                ex.GetType().Name,
                ex.Message,
                sw.Elapsed.TotalMilliseconds);
        }

        ClearGenTypesCaches();

        var (regeneratedPatches, restartRequired, restartReason) =
            RegenerateHarmonyPatches(assembly, req.UpdatedMethodTokens);

        sw.Stop();
        return CSharpHotReloadContracts.BuildAppliedResponse(
            req.AssemblyName,
            regeneratedPatches,
            restartRequired,
            restartReason,
            sw.Elapsed.TotalMilliseconds);
    }

    private static IReadOnlyList<string> GetMetadataCapabilities()
    {
        try
        {
            var method = typeof(MetadataUpdater).GetMethod(
                "GetCapabilities",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            if (method is null)
                return [];

            var raw = method.Invoke(null, null);
            if (raw is string str)
                return str.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (raw is IEnumerable<string> seq)
                return seq.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        }
        catch
        {
            // Ignore reflection failures on non-standard runtimes.
        }

        return [];
    }

    private static Assembly? FindLoadedAssembly(string assemblyName)
    {
        foreach (var candidate in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = candidate.GetName().Name;
            if (string.Equals(name, assemblyName, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    private static void ClearGenTypesCaches()
    {
        GenTypes.ClearCache();

        var fields = typeof(GenTypes).GetFields(BindingFlags.NonPublic | BindingFlags.Static);
        foreach (var field in fields)
        {
            if (!field.Name.Contains("typeCache", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = field.GetValue(null);
            if (value is IDictionary dict)
            {
                dict.Clear();
                continue;
            }

            var clearMethod = value?.GetType().GetMethod("Clear", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            clearMethod?.Invoke(value, null);
        }
    }

    private static (int RegeneratedPatches, bool RestartRequired, string? RestartReason) RegenerateHarmonyPatches(
        Assembly assembly,
        int[] updatedMethodTokens)
    {
        var harmonyType = FindTypeAcrossAppDomain("HarmonyLib.Harmony");
        if (harmonyType is null)
            return (0, false, null);

        var getPatchInfoMethod = harmonyType.GetMethod(
            "GetPatchInfo",
            BindingFlags.Public | BindingFlags.Static,
            [typeof(MethodBase)]);
        if (getPatchInfoMethod is null)
            return (0, false, null);

        var targetMethods = ResolveTargetMethods(assembly, updatedMethodTokens, harmonyType);
        if (targetMethods.Count == 0)
            return (0, false, null);

        var regenerateDelegate = FindHarmonyRegenerateDelegate();
        var regeneratedCount = 0;
        var failures = new List<string>();

        foreach (var method in targetMethods)
        {
            var patchInfo = getPatchInfoMethod.Invoke(null, [method]);
            if (!HasActiveHarmonyPatches(patchInfo))
                continue;

            if (regenerateDelegate is null)
            {
                failures.Add($"Harmony patches on {FormatMethod(method)} detached (HarmonyRegenerate unavailable or returned false); restart required.");
                continue;
            }

            bool regenerated;
            try
            {
                var result = regenerateDelegate.DynamicInvoke(method);
                regenerated = result is bool b && b;
            }
            catch
            {
                regenerated = false;
            }

            if (!regenerated)
            {
                failures.Add($"Harmony patches on {FormatMethod(method)} detached (HarmonyRegenerate unavailable or returned false); restart required.");
                continue;
            }

            regeneratedCount++;
        }

        if (failures.Count > 0)
            return (regeneratedCount, true, string.Join(" ", failures));

        return (regeneratedCount, false, null);
    }

    private static List<MethodBase> ResolveTargetMethods(Assembly assembly, int[] updatedMethodTokens, Type harmonyType)
    {
        var methods = new List<MethodBase>();
        var seen = new HashSet<MethodBase>();

        if (updatedMethodTokens.Length > 0)
        {
            var module = assembly.ManifestModule;
            foreach (var token in updatedMethodTokens)
            {
                try
                {
                    var resolved = module.ResolveMethod(token);
                    if (resolved is not null && seen.Add(resolved))
                        methods.Add(resolved);
                }
                catch
                {
                    // Ignore unresolvable tokens (e.g. generic/non-method tokens).
                }
            }

            return methods;
        }

        var getAllPatchedMethod = harmonyType.GetMethod(
            "GetAllPatchedMethods",
            BindingFlags.Public | BindingFlags.Static,
            Type.EmptyTypes);
        if (getAllPatchedMethod?.Invoke(null, null) is IEnumerable<MethodBase> allPatched)
        {
            foreach (var method in allPatched)
            {
                if (method?.Module.Assembly == assembly && seen.Add(method))
                    methods.Add(method);
            }
        }

        return methods;
    }

    private static bool HasActiveHarmonyPatches(object? patchInfo)
    {
        if (patchInfo is null)
            return false;

        var ownersProp = patchInfo.GetType().GetProperty("Owners", BindingFlags.Public | BindingFlags.Instance);
        if (ownersProp?.GetValue(patchInfo) is ICollection owners)
            return owners.Count > 0;

        return false;
    }

    private static Delegate? FindHarmonyRegenerateDelegate()
    {
        var injectionType = FindTypeAcrossAppDomain("Waylith.Injection.Injection");
        if (injectionType is null)
            return null;

        var prop = injectionType.GetProperty("HarmonyRegenerate", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (prop?.GetValue(null) is Delegate propDelegate)
            return propDelegate;

        var field = injectionType.GetField("HarmonyRegenerate", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        return field?.GetValue(null) as Delegate;
    }

    private static Type? FindTypeAcrossAppDomain(string fullTypeName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType(fullTypeName, throwOnError: false);
            if (type is not null)
                return type;
        }

        return null;
    }

    private static string FormatMethod(MethodBase method)
    {
        var declaring = method.DeclaringType?.FullName ?? "<global>";
        return $"{declaring}.{method.Name}";
    }
}
