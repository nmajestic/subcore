using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Text.Json;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>
/// Auto-discovered Subcore Link command module for C# Edit-and-Continue hot reload.
/// Uses reflection for Harmony and Waylith.Injection hooks so Subcore.Link ships with zero extra DLLs.
/// </summary>
internal sealed class CSharpHotReloadCommandModule : ILinkCommandModule
{
    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register(LinkMethods.ReloadCapabilities, HandleCapabilities, requiresPlaying: false);
        registry.Register(LinkMethods.ReloadCSharp, HandleReloadCSharp, requiresPlaying: false);
    }

    private static object HandleCapabilities(LinkCommandContext context)
    {
        var isSupported = MetadataUpdater.IsSupported;
        var capabilities = GetMetadataCapabilities();
        var regenerateDelegate = FindHarmonyRegenerateDelegate();

        var loadedAssemblies = new List<object>();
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

                    loadedAssemblies.Add(new
                    {
                        ModPackageId = mod!.PackageId,
                        Name = assembly.GetName().Name ?? string.Empty,
                        Mvid = assembly.ManifestModule.ModuleVersionId.ToString("D"),
                    });
                }
            }
        }

        return new
        {
            IsSupported = isSupported,
            Capabilities = capabilities,
            HarmonyRegenerateAvailable = regenerateDelegate is not null,
            LoadedAssemblies = loadedAssemblies,
        };
    }

    private static object HandleReloadCSharp(LinkCommandContext context)
    {
        var sw = Stopwatch.StartNew();

        var assemblyName = context.GetString("assembly_name");
        if (string.IsNullOrWhiteSpace(assemblyName))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Missing required parameter 'assembly_name'.");

        var expectedMvidStr = context.GetString("expected_mvid");
        if (string.IsNullOrWhiteSpace(expectedMvidStr) || !Guid.TryParse(expectedMvidStr, out var expectedMvid))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Missing or invalid GUID parameter 'expected_mvid'.");

        var metadataBase64 = context.GetString("metadata_delta_base64");
        var ilBase64 = context.GetString("il_delta_base64");
        var pdbBase64 = context.GetString("pdb_delta_base64");
        if (metadataBase64 is null || ilBase64 is null || pdbBase64 is null)
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                "Missing required delta parameters ('metadata_delta_base64', 'il_delta_base64', 'pdb_delta_base64').");
        }

        byte[] metadataDelta;
        byte[] ilDelta;
        byte[] pdbDelta;
        try
        {
            metadataDelta = Convert.FromBase64String(metadataBase64);
            ilDelta = Convert.FromBase64String(ilBase64);
            pdbDelta = Convert.FromBase64String(pdbBase64);
        }
        catch (FormatException ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid base64 delta payload: {ex.Message}");
        }

        var updatedMethodTokens = ReadIntArray(context.Params, "updated_method_tokens");

        // Step 1: Locate loaded assembly and verify MVID.
        var assembly = FindLoadedAssembly(assemblyName);
        if (assembly is null || assembly.ManifestModule.ModuleVersionId != expectedMvid)
        {
            sw.Stop();
            const string mvidReason = "Assembly MVID mismatch (running game loaded a different build); restart required.";
            return new
            {
                Ok = false,
                Applied = false,
                RestartRequired = true,
                RegeneratedPatches = 0,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Summary = mvidReason,
                RestartReason = mvidReason,
            };
        }

        // Step 2: Apply delta on main thread via MetadataUpdater.ApplyUpdate.
        if (!MetadataUpdater.IsSupported)
        {
            sw.Stop();
            const string unsupportedReason = "MetadataUpdater.IsSupported is false in this runtime; restart required.";
            return new
            {
                Ok = false,
                Applied = false,
                RestartRequired = true,
                RegeneratedPatches = 0,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Summary = unsupportedReason,
                RestartReason = unsupportedReason,
            };
        }

        try
        {
            MetadataUpdater.ApplyUpdate(assembly, metadataDelta, ilDelta, pdbDelta);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var applyReason = $"MetadataUpdater.ApplyUpdate failed ({ex.GetType().Name}: {ex.Message}); restart required.";
            return new
            {
                Ok = false,
                Applied = false,
                RestartRequired = true,
                RegeneratedPatches = 0,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
                Summary = applyReason,
                RestartReason = applyReason,
            };
        }

        // Step 3: Clear Verse.GenTypes caches (including private typeCache).
        ClearGenTypesCaches();

        // Step 4: Re-attach Harmony patches in the same frame.
        var (regeneratedPatches, restartRequired, restartReason) =
            RegenerateHarmonyPatches(assembly, updatedMethodTokens);

        sw.Stop();
        var summary = restartRequired
            ? restartReason ?? "C# delta applied, but Harmony patch regeneration requires a restart."
            : $"Applied C# delta to '{assemblyName}' ({regeneratedPatches} Harmony patch(es) regenerated) in {sw.Elapsed.TotalMilliseconds:F1} ms.";

        return new
        {
            Ok = !restartRequired,
            Applied = true,
            RestartRequired = restartRequired,
            RegeneratedPatches = regeneratedPatches,
            ElapsedMs = sw.Elapsed.TotalMilliseconds,
            Summary = summary,
            RestartReason = restartReason,
        };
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

    private static int[] ReadIntArray(JsonElement? parameters, string propertyName)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return [];

        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<int>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var token))
                list.Add(token);
        }

        return [.. list];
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
