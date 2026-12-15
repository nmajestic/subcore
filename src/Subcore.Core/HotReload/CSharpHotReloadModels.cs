using Microsoft.CodeAnalysis.CSharp;

namespace Subcore.Core.HotReload;

/// <summary>Captured baseline DLL/PDB metadata for an active mod assembly.</summary>
public sealed record CSharpBaselineInfo(
    string ProjectPath,
    string AssemblyName,
    string BaselineDllPath,
    string BaselinePdbPath,
    Guid Mvid,
    string BaselineDir);

/// <summary>Result of compiling a C# Edit-and-Continue delta against the active baseline.</summary>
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

/// <summary>Compiler inputs extracted from MSBuild <c>CscCommandLineArgs</c> or constructed directly.</summary>
public sealed record CSharpCompilerInputs(
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<string> ReferencePaths,
    CSharpParseOptions ParseOptions,
    CSharpCompilationOptions CompilationOptions);

/// <summary>Compact result of applying a C# hot reload delta against a running RimWorld Link session.</summary>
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

/// <summary>One loaded mod assembly entry returned by <c>reload.capabilities</c>.</summary>
public sealed record LoadedAssemblyCapability(
    string ModPackageId,
    string Name,
    string Mvid);

/// <summary>Runtime C# hot-reload capabilities returned by <c>reload.capabilities</c>.</summary>
public sealed record ReloadCapabilitiesResult(
    bool IsSupported,
    IReadOnlyList<string> Capabilities,
    bool HarmonyRegenerateAvailable,
    IReadOnlyList<LoadedAssemblyCapability> LoadedAssemblies);

/// <summary>RPC response returned by <c>reload.csharp</c>.</summary>
public sealed record CSharpReloadRpcResponse(
    bool Ok,
    bool Applied,
    bool RestartRequired,
    int RegeneratedPatches,
    double ElapsedMs,
    string Summary,
    string? RestartReason);

/// <summary>Options controlling <see cref="SmartSyncService.SmartSyncAsync"/>.</summary>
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

/// <summary>Outcome of a smart delta sync (<c>subcore deploy --hot</c> or <c>subcore_dev(action="sync")</c>).</summary>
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
