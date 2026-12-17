using System.Globalization;
using System.Text.Json;
using Subcore.Link;

namespace Subcore.Core.HotReload;

public sealed record LoadedAssemblyCapability(
    string ModPackageId,
    string Name,
    string Mvid);

public sealed record ReloadCapabilitiesResult(
    bool IsSupported,
    IReadOnlyList<string> Capabilities,
    bool HarmonyRegenerateAvailable,
    IReadOnlyList<LoadedAssemblyCapability> LoadedAssemblies);

public sealed record CSharpReloadRequest(
    string AssemblyName,
    string ExpectedMvid,
    string MetadataDeltaBase64,
    string IlDeltaBase64,
    string PdbDeltaBase64,
    IReadOnlyList<int> UpdatedMethodTokens);

public sealed record ParsedCSharpReloadRequest(
    string AssemblyName,
    Guid ExpectedMvid,
    byte[] MetadataDelta,
    byte[] IlDelta,
    byte[] PdbDelta,
    int[] UpdatedMethodTokens);

public sealed record CSharpReloadRpcResponse(
    bool Ok,
    bool Applied,
    bool RestartRequired,
    int RegeneratedPatches,
    double ElapsedMs,
    string Summary,
    string? RestartReason);

public static class CSharpHotReloadContracts
{
    public const string MvidMismatchReason =
        "Assembly MVID mismatch (running game loaded a different build); restart required.";

    public const string UnsupportedRuntimeReason =
        "MetadataUpdater.IsSupported is false in this runtime; restart required.";

    public static ParsedCSharpReloadRequest ParseReloadRequest(JsonElement? parameters)
    {
        var assemblyName = LinkJsonParams.GetString(parameters, "assembly_name");
        if (string.IsNullOrWhiteSpace(assemblyName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Missing required parameter 'assembly_name'.");

        var expectedMvidStr = LinkJsonParams.GetString(parameters, "expected_mvid");
        if (string.IsNullOrWhiteSpace(expectedMvidStr) || !Guid.TryParse(expectedMvidStr, out var expectedMvid))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Missing or invalid GUID parameter 'expected_mvid'.");

        var metadataBase64 = LinkJsonParams.GetString(parameters, "metadata_delta_base64");
        var ilBase64 = LinkJsonParams.GetString(parameters, "il_delta_base64");
        var pdbBase64 = LinkJsonParams.GetString(parameters, "pdb_delta_base64");
        if (metadataBase64 is null || ilBase64 is null || pdbBase64 is null)
        {
            throw new LinkTransportException(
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
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid base64 delta payload: {ex.Message}");
        }

        var updatedMethodTokens = LinkJsonParams.ReadIntArray(parameters, "updated_method_tokens");

        return new ParsedCSharpReloadRequest(
            assemblyName,
            expectedMvid,
            metadataDelta,
            ilDelta,
            pdbDelta,
            updatedMethodTokens);
    }

    public static CSharpReloadRpcResponse BuildMvidMismatchResponse(double elapsedMs) =>
        new(
            Ok: false,
            Applied: false,
            RestartRequired: true,
            RegeneratedPatches: 0,
            ElapsedMs: elapsedMs,
            Summary: MvidMismatchReason,
            RestartReason: MvidMismatchReason);

    public static CSharpReloadRpcResponse BuildUnsupportedResponse(double elapsedMs) =>
        new(
            Ok: false,
            Applied: false,
            RestartRequired: true,
            RegeneratedPatches: 0,
            ElapsedMs: elapsedMs,
            Summary: UnsupportedRuntimeReason,
            RestartReason: UnsupportedRuntimeReason);

    public static CSharpReloadRpcResponse BuildApplyFailedResponse(string exceptionTypeName, string message, double elapsedMs)
    {
        var applyReason = $"MetadataUpdater.ApplyUpdate failed ({exceptionTypeName}: {message}); restart required.";
        return new CSharpReloadRpcResponse(
            Ok: false,
            Applied: false,
            RestartRequired: true,
            RegeneratedPatches: 0,
            ElapsedMs: elapsedMs,
            Summary: applyReason,
            RestartReason: applyReason);
    }

    public static CSharpReloadRpcResponse BuildAppliedResponse(
        string assemblyName,
        int regeneratedPatches,
        bool restartRequired,
        string? restartReason,
        double elapsedMs)
    {
        var summary = restartRequired
            ? restartReason ?? "C# delta applied, but Harmony patch regeneration requires a restart."
            : string.Format(
                CultureInfo.InvariantCulture,
                "Applied C# delta to '{0}' ({1} Harmony patch(es) regenerated) in {2:F1} ms.",
                assemblyName,
                regeneratedPatches,
                elapsedMs);

        return new CSharpReloadRpcResponse(
            Ok: !restartRequired,
            Applied: true,
            RestartRequired: restartRequired,
            RegeneratedPatches: regeneratedPatches,
            ElapsedMs: elapsedMs,
            Summary: summary,
            RestartReason: restartReason);
    }
}
