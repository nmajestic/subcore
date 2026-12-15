namespace Subcore.Core.Saves;

/// <summary>A mod recorded in a RimWorld <c>.rws</c> save header.</summary>
public sealed record SaveModEntry(
    string PackageId,
    string Name,
    int LoadOrderIndex,
    string? SteamId = null);

/// <summary>A defName referenced in a save that was not found in the active/installed def catalog.</summary>
public sealed record MissingDefEntry(
    string DefName,
    int Occurrences,
    string? ContextPath = null,
    string? ExpectedMod = null);

/// <summary>A broken, null, or dangling Scribe cross-reference discovered while streaming a save.</summary>
public sealed record BrokenScribeRefEntry(
    string RefId,
    string Kind,
    int Occurrences,
    string? ContextPath = null);

/// <summary>An orphaned polymorphic node (comp, hediff, map/game/world component) left in a save.</summary>
public sealed record OrphanedNodeEntry(
    string ClassName,
    string Category,
    int Occurrences,
    string? ContextPath = null,
    string? SuspectedMod = null);

/// <summary>Counts of entries omitted from the compact report due to limit or byte-budget capping.</summary>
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

/// <summary>Header metadata extracted from <c>&lt;savegame&gt;&lt;meta&gt;</c> via streaming XML.</summary>
public sealed record SaveMetadata(
    string SavePath,
    long FileSizeBytes,
    string? GameVersion,
    IReadOnlyList<SaveModEntry> Mods);

/// <summary>Options controlling streaming <c>.rws</c> forensic inspection.</summary>
public sealed record SaveInspectOptions
{
    public const int DefaultLimit = 25;

    /// <summary>
    /// Leaves headroom below 4,096 B so CLI/MCP JSON envelopes stay strictly under 4 KB.
    /// </summary>
    public const int DefaultMaxJsonBytes = 3800;

    /// <summary>Optional packageId filter (case-insensitive) to focus on one mod's footprint.</summary>
    public string? ModFilter { get; init; }

    /// <summary>Maximum entries per issue list before capping (default 25).</summary>
    public int Limit { get; init; } = DefaultLimit;

    /// <summary>Optional RimWorld install directory for checking missing local mods and known defs.</summary>
    public string? GameDir { get; init; }

    /// <summary>Optional pre-supplied known defNames (overrides scanning <see cref="GameDir"/>).</summary>
    public IReadOnlySet<string>? KnownDefs { get; init; }

    /// <summary>Optional pre-supplied installed mod packageIds (overrides <see cref="GameDir"/> catalog).</summary>
    public IReadOnlySet<string>? InstalledMods { get; init; }

    /// <summary>Optional pre-supplied known comp/hediff/component C# class names.</summary>
    public IReadOnlySet<string>? KnownClasses { get; init; }

    /// <summary>Optional mapping of defName to owning mod packageId for attribution and filtering.</summary>
    public IReadOnlyDictionary<string, string>? DefOwners { get; init; }

    /// <summary>
    /// Hard UTF-8 byte budget for the serialized compact summary (default 3,800 B).
    /// Set to null to disable byte-budget trimming.
    /// </summary>
    public int? MaxJsonBytes { get; init; } = DefaultMaxJsonBytes;
}

/// <summary>Compact, bounded forensic report produced by streaming a RimWorld <c>.rws</c> save file.</summary>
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

/// <summary>Options controlling isolated <c>.rws</c> save replay.</summary>
public sealed record SaveReplayOptions
{
    public const string DefaultProfile = "save-replay";

    /// <summary>Isolated <c>TestProfile</c> name (never touches the user's real RimWorld config/saves).</summary>
    public string Profile { get; init; } = DefaultProfile;

    /// <summary>Optional simulation ticks to advance via Subcore Link after the save loads.</summary>
    public int Ticks { get; init; }

    /// <summary>Maximum time to wait for save load and optional tick advance.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>When true, prepare the isolated profile and copy the save without starting RimWorld.</summary>
    public bool DryRun { get; init; }

    /// <summary>Show the RimWorld window instead of launching with <c>-NoWindow</c>.</summary>
    public bool ShowWindow { get; init; }

    /// <summary>Leave the replayed game running instead of stopping it after log collection.</summary>
    public bool KeepOpen { get; init; }

    /// <summary>Maximum log errors/warnings to include in the compact report.</summary>
    public int Limit { get; init; } = SaveInspectOptions.DefaultLimit;
}

/// <summary>Scrubbed log entry returned from a save replay run.</summary>
public sealed record SaveReplayLogEntry(
    int Number,
    int Count,
    string Severity,
    bool RootCause,
    string? Mod,
    string Message);

/// <summary>Compact result of preparing and optionally executing an isolated <c>.rws</c> save replay.</summary>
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
