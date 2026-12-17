using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Subcore.Link;

public sealed record HarmonyPatchesRequest(
    string? Mod = null,
    string? Target = null,
    int Limit = HarmonyRuntimeContracts.DefaultLimit);

public sealed record HarmonyRuntimePatchEntry(
    string Kind,
    string Owner,
    string ModPackageId,
    string AssemblyName,
    string PatchClass,
    string PatchMethod,
    int Priority,
    int Index,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    bool UncheckedReferenceBinding,
    string? InfixTarget);

public sealed record HarmonyRuntimeMethodEntry(
    string TargetMethod,
    string? TargetAssembly,
    IReadOnlyList<HarmonyRuntimePatchEntry> Patches);

public sealed record HarmonyRuntimePatchesResponse(
    bool HarmonyLoaded,
    int TotalMethods,
    IReadOnlyList<HarmonyRuntimeMethodEntry> Methods,
    string? HarmonyVersion = null,
    int? TotalPatches = null,
    int? LeftOut = null,
    string? Note = null);

public static class HarmonyRuntimeContracts
{
    public const int DefaultLimit = 100;
    public const int MaxLimit = 500;

    public static HarmonyPatchesRequest ParseRequest(JsonElement? parameters)
    {
        var mod = LinkJsonParams.GetString(parameters, "mod")?.Trim();
        if (string.IsNullOrEmpty(mod))
            mod = null;

        var target = LinkJsonParams.GetString(parameters, "target")?.Trim();
        if (string.IsNullOrEmpty(target))
            target = null;

        var limit = Math.Clamp(LinkJsonParams.GetInt(parameters, "limit", DefaultLimit), 1, MaxLimit);
        return new HarmonyPatchesRequest(mod, target, limit);
    }

    public static HarmonyRuntimePatchesResponse BuildUnavailableResponse(string note) =>
        new(
            HarmonyLoaded: false,
            TotalMethods: 0,
            Methods: [],
            Note: note);

    public static HarmonyRuntimePatchesResponse BuildLoadedResponse(
        string? harmonyVersion,
        IReadOnlyList<HarmonyRuntimeMethodEntry> allMethods,
        int limit)
    {
        var clampedLimit = Math.Clamp(limit, 1, MaxLimit);
        var totalMethods = allMethods.Count;
        var totalPatches = 0;
        for (var i = 0; i < allMethods.Count; i++)
            totalPatches += allMethods[i].Patches.Count;

        IReadOnlyList<HarmonyRuntimeMethodEntry> capped = totalMethods > clampedLimit
            ? allMethods.Take(clampedLimit).ToList()
            : allMethods;
        var leftOut = Math.Max(0, totalMethods - capped.Count);

        return new HarmonyRuntimePatchesResponse(
            HarmonyLoaded: true,
            TotalMethods: totalMethods,
            Methods: capped,
            HarmonyVersion: harmonyVersion,
            TotalPatches: totalPatches,
            LeftOut: leftOut);
    }

    public static bool MatchesModFilter(string? modFilter, string modPackageId, string owner, string assemblyName)
    {
        if (string.IsNullOrEmpty(modFilter))
            return true;

        return string.Equals(modPackageId, modFilter, StringComparison.OrdinalIgnoreCase)
            || string.Equals(owner, modFilter, StringComparison.OrdinalIgnoreCase)
            || string.Equals(assemblyName, modFilter, StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatTargetMethod(MethodBase method)
    {
        var sb = new StringBuilder();
        if (method.DeclaringType is not null)
        {
            sb.Append(FormatTypeName(method.DeclaringType));
            sb.Append('.');
        }

        sb.Append(method.Name);
        sb.Append('(');

        var parameters = method.GetParameters();
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
                sb.Append(", ");

            sb.Append(FormatTypeName(parameters[i].ParameterType));
        }

        sb.Append(')');
        return sb.ToString();
    }

    public static string FormatMember(MemberInfo member)
    {
        if (member is MethodBase method)
            return FormatTargetMethod(method);

        return member.DeclaringType is not null
            ? $"{FormatTypeName(member.DeclaringType)}.{member.Name}"
            : member.Name;
    }

    public static string FormatTypeName(Type type)
    {
        var name = type.FullName ?? type.Name;
        return name.Replace('+', '.');
    }
}
