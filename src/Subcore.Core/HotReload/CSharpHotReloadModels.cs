using Microsoft.CodeAnalysis.CSharp;

namespace Subcore.Core.HotReload;

public sealed record CSharpBaselineInfo(
    string ProjectPath,
    string AssemblyName,
    string BaselineDllPath,
    string BaselinePdbPath,
    Guid Mvid,
    string BaselineDir);

public sealed record CSharpDeltaResult(
    bool Ok,
    bool RestartRequired,
    string AssemblyName,
    Guid ExpectedMvid,
    byte[]? MetadataDelta,
    byte[]? IlDelta,
    byte[]? PdbDelta,
    IReadOnlyList<int> UpdatedMethodTokens,
    IReadOnlyList<string> RudeEdits,
    double CompileSeconds,
    string? Error);

public sealed record CSharpCompilerInputs(
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<string> ReferencePaths,
    CSharpParseOptions ParseOptions,
    CSharpCompilationOptions CompilationOptions);

public sealed record CSharpHotReloadResult(
    bool Ok,
    bool Reloaded,
    bool RestartRequired,
    int UpdatedMethodsCount,
    IReadOnlyList<string> RudeEdits,
    double ElapsedSeconds,
    string? Error,
    string? AssemblyName = null,
    int RegeneratedPatches = 0,
    string? Summary = null);

public sealed record LoadedAssemblyCapability(
    string ModPackageId,
    string Name,
    string Mvid);

public sealed record ReloadCapabilitiesResult(
    bool IsSupported,
    IReadOnlyList<string> Capabilities,
    bool HarmonyRegenerateAvailable,
    IReadOnlyList<LoadedAssemblyCapability> LoadedAssemblies);

public sealed record CSharpReloadRpcResponse(
    bool Ok,
    bool Applied,
    bool RestartRequired,
    int RegeneratedPatches,
    double ElapsedMs,
    string Summary,
    string? RestartReason);

public sealed record SmartSyncOptions(
    string? Profile = null,
    string? SocketPath = null,
    bool NoRestart = false,
    bool NoTest = false,
    bool NoBuild = false,
    bool Takeover = false,
    bool GameRefs = false,
    bool NoMap = false,
    bool Strict = false,
    bool ShowWindow = false,
    int TimeoutSeconds = 120);

public sealed record SmartSyncResult(
    bool Ok,
    string Mode,
    bool HotReloaded,
    bool RestartRequired,
    bool Restarted,
    int ChangedXmlCount,
    int ChangedTextureCount,
    int ChangedCSharpCount,
    int UpdatedMethodsCount,
    IReadOnlyList<string> RudeEdits,
    IReadOnlyList<string> RestartReasons,
    double ElapsedSeconds,
    string Summary,
    string? Error = null,
    int? Pid = null);
