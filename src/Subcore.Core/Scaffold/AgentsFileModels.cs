using Subcore.Core.Configuration;

namespace Subcore.Core.Scaffold;

public enum AgentsToolMode
{
    Mcp,
    Cli,
    Both,
}

public enum AgentsHostShim
{
    Claude,
    Gemini,
    Cursor,
}

public enum AgentsCheckStatus
{
    UpToDate,
    Drifted,
    Missing,
}

public enum AgentsShimStatus
{
    UpToDate,
    Created,
    Updated,
    Missing,
    CustomPreserved,
}

public sealed record AgentsRequest(
    string TargetDir,
    AgentsToolMode Mode = AgentsToolMode.Mcp,
    IReadOnlyList<AgentsHostShim>? Shims = null,
    bool Workspace = false,
    bool Overwrite = false,
    IReadOnlyList<string>? IgnoreProjects = null,
    bool T3 = false,
    ModelsConfig? GlobalModels = null);

public sealed record AgentsShimResult(
    AgentsHostShim Shim,
    string RelativePath,
    AgentsShimStatus Status,
    string? Note = null);

public sealed record ModRepoProfile(
    string Root,
    string FolderName,
    string PackageId,
    string Name,
    string? Author,
    IReadOnlyList<string> SupportedVersions,
    IReadOnlyList<string> Dependencies,
    ModTemplateKind Kind,
    bool HasLoadFolders,
    IReadOnlyList<string> LoadFoldersV17,
    IReadOnlyList<string> CsprojPaths,
    IReadOnlyList<string> AssemblyNames,
    bool HasDefs,
    bool HasPatches,
    bool HasScenarios,
    bool HasDocs,
    bool HasTests,
    bool HasSubcoreJson,
    string? DocsSlug,
    string? TestProfile,
    ModModelsConfig? ModModels = null);

public sealed record WorkspaceProfile(
    string Root,
    string Name,
    IReadOnlyList<ModRepoProfile> Mods,
    IReadOnlyList<string> IgnoredFolders);

public sealed record AgentsActionResult(
    bool Ok,
    string Operation,
    string TargetDir,
    bool Workspace,
    AgentsToolMode Mode,
    AgentsCheckStatus Status,
    bool Changed,
    string AgentsPath,
    int ManagedByteCount,
    int TotalByteCount,
    string? PackageId,
    string? Kind,
    IReadOnlyList<AgentsShimResult> Shims,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    string? DiffSummary = null,
    string? Error = null);

public sealed record AllAgentsResult(
    bool Ok,
    string Operation,
    string ProjectsDir,
    int ModsProcessed,
    int ModsChanged,
    int ModsFailed,
    IReadOnlyList<AgentsActionResult> Mods,
    AgentsActionResult? WorkspaceResult = null,
    string? Error = null);
