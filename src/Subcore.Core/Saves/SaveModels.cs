namespace Subcore.Core.Saves;

public sealed record SaveModEntry(
    string PackageId,
    string Name,
    int LoadOrderIndex,
    string? SteamId = null);

public sealed record MissingDefEntry(
    string DefName,
    int Occurrences,
    string? ContextPath = null,
    string? ExpectedMod = null);

public sealed record BrokenScribeRefEntry(
    string RefId,
    string Kind,
    int Occurrences,
    string? ContextPath = null);

public sealed record OrphanedNodeEntry(
    string ClassName,
    string Category,
    int Occurrences,
    string? ContextPath = null,
    string? SuspectedMod = null);

public sealed record SaveLeftOutCounts(
    int Mods,
    int MissingLocalMods,
    int MissingDefs,
    int BrokenScribeRefs,
    int OrphanedNodes,
    int Warnings)
{
    public static SaveLeftOutCounts Zero { get; } = new(0, 0, 0, 0, 0, 0);

    public int Total => Mods + MissingLocalMods + MissingDefs + BrokenScribeRefs + OrphanedNodes + Warnings;
}

public sealed record SaveMetadata(
    string SavePath,
    long FileSizeBytes,
    string? GameVersion,
    IReadOnlyList<SaveModEntry> Mods);

public sealed record SaveInspectOptions
{
    public const int DefaultLimit = 25;

    // Leaves headroom below 4,096 B so CLI/MCP JSON envelopes stay strictly under 4 KB.
    public const int DefaultMaxJsonBytes = 3800;

    public string? ModFilter { get; init; }

    public int Limit { get; init; } = DefaultLimit;

    public string? GameDir { get; init; }

    public IReadOnlySet<string>? KnownDefs { get; init; }

    public IReadOnlySet<string>? InstalledMods { get; init; }

    public IReadOnlySet<string>? KnownClasses { get; init; }

    public IReadOnlyDictionary<string, string>? DefOwners { get; init; }

    public int? MaxJsonBytes { get; init; } = DefaultMaxJsonBytes;
}

public sealed record SaveInspectionReport(
    bool Ok,
    string SavePath,
    long FileSizeBytes,
    string? GameVersion,
    int TotalModCount,
    IReadOnlyList<SaveModEntry> Mods,
    IReadOnlyList<string> MissingLocalMods,
    IReadOnlyList<MissingDefEntry> MissingDefs,
    IReadOnlyList<BrokenScribeRefEntry> BrokenScribeRefs,
    IReadOnlyList<OrphanedNodeEntry> OrphanedNodes,
    int ModFilteredCount,
    IReadOnlyList<string> Warnings,
    bool Truncated,
    SaveLeftOutCounts LeftOut,
    string? ModFilter = null);

public sealed record SaveReplayOptions
{
    public const string DefaultProfile = "save-replay";

    public string Profile { get; init; } = DefaultProfile;

    public int Ticks { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);

    public bool DryRun { get; init; }

    public bool ShowWindow { get; init; }

    public bool KeepOpen { get; init; }

    public int Limit { get; init; } = SaveInspectOptions.DefaultLimit;
}

public sealed record SaveReplayLogEntry(
    int Number,
    int Count,
    string Severity,
    bool RootCause,
    string? Mod,
    string Message);

public sealed record SaveReplayReport(
    bool Ok,
    string SavePath,
    string ProfileName,
    string ProfileRoot,
    string CopiedSavePath,
    string SaveName,
    bool DryRun,
    IReadOnlyList<string> ActiveMods,
    IReadOnlyList<string> MissingLocalMods,
    IReadOnlyList<string> LaunchArgs,
    int TicksRequested,
    int TicksAdvanced,
    string? RunState,
    int ErrorCount,
    int WarningCount,
    IReadOnlyList<SaveReplayLogEntry> Errors,
    IReadOnlyList<SaveReplayLogEntry> Warnings,
    int LeftOutCount,
    IReadOnlyList<string> ReplayWarnings,
    string? Error = null);
