using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Core.Defs;

public static class DefRefKinds
{
    public const string XmlRef = "xml_ref";
    public const string Parent = "parent";
    public const string DefOf = "def_of";
}

public static class LanguageKeyKinds
{
    public const string Keyed = "keyed";
    public const string DefInjected = "def_injected";
}

public sealed record DefSourceRow(
    string ModPackageId,
    string ModName,
    string SourceKind, // "core", "dlc", "local", "workshop", "project"
    string RootPath,
    int LoadOrder,
    string ContentHash,
    DateTimeOffset IndexedAt);

public sealed record RawDefRow(
    string Key,             // deterministic unique key: "{ModPackageId}|{RelativeFile}|{StartLine}|{DefType}|{DefName ?? XmlName ?? idx}"
    string DefType,         // XML element name, e.g. "ThingDef"
    string? DefName,        // <defName> text, null for abstract-only defs
    string? XmlName,        // Name="..." attribute
    string? ParentName,     // ParentName="..." attribute
    bool IsAbstract,        // Abstract="True" (case-insensitive)
    string? ClassAttr,      // Class="..." attribute on the def root element
    string? MayRequire,     // MayRequire="..." attribute
    string? MayRequireAnyOf,// MayRequireAnyOf="..." attribute
    string? Label,          // <label> text when directly present
    string ModPackageId,
    string ModName,
    string SourceFile,      // path relative to mod root using POSIX '/'
    string FullFilePath,
    int StartLine,
    int EndLine,
    string RawXml);

public sealed record DefPatchFileRow(
    string Key,             // "{ModPackageId}|{RelativeFile}"
    string ModPackageId,
    string ModName,
    string SourceFile,      // path relative to mod root using POSIX '/'
    string FullFilePath,
    string RawXml);

public sealed record DefRefRow(
    string SourceId,        // RawDefRow.Key or C# "[DefOf]" member DocID (e.g. "F:RimWorld.ThingDefOf.Steel")
    string SourceMod,       // ModPackageId or assembly name
    string TargetDefName,   // referenced defName or parent Name
    string? TargetDefType,  // optional target def type (from DefOf field type or parent def type)
    string Kind,            // DefRefKinds.XmlRef | Parent | DefOf
    string? FieldPath);     // XML element path (e.g. "costList/Steel") or C# member signature

public sealed record LanguageKeyRow(
    string ModPackageId,
    string Language,        // e.g. "English"
    string Kind,            // LanguageKeyKinds.Keyed | DefInjected
    string? DefType,        // null for Keyed, e.g. "ThingDef" for DefInjected/ThingDef/...
    string KeyName,         // e.g. "Steel.label" or keyed element name
    string Value,
    string SourceFile,
    int Line);

public sealed record DefDatabaseHandle(
    string BuildKey,
    string GameDefsDbPath,
    string? ModsDefsDbPath,
    IReadOnlyList<DefSourceRow> ActiveSources);

public sealed record DefLoadSummary(
    string BuildKey,
    int GameSources,
    int GameDefs,
    int GamePatches,
    int GameLanguageKeys,
    int ModSourcesIndexed,
    int ModSourcesSkipped,
    int ModSourcesRemoved,
    int ModDefs,
    int ModPatches,
    int DefRefs,
    double Seconds);

/// <summary>Shared patch applicator hook implemented by ENG-961 and consumed by ENG-959.</summary>
public interface IPatchApplicator
{
    XDocument ApplyPatches(
        XDocument rawDefsDocument,
        IReadOnlyList<DefPatchFileRow> patchFiles,
        IReadOnlySet<string> activePackageIds,
        IReadOnlySet<string> activeModNames,
        out IReadOnlyList<AppliedPatchNote> appliedNotes);
}

public sealed record AppliedPatchNote(
    string ModPackageId,
    string ModName,
    string SourceFile,
    int OperationIndex,
    string OperationType,
    string? XPath,
    IReadOnlyList<string> AffectedDefKeys);

public interface IDefDatabaseProvider
{
    DefDatabaseHandle EnsureReady(
        string? buildKey = null,
        bool includeMods = true,
        IReadOnlyList<string>? extraModPaths = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Cache file and lock paths for per-build game defs and shared mod defs databases.</summary>
public static class DefCachePaths
{
    public static string GameDefsDbPath(HostEnvironment host, string buildKey)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildKey);
        return Path.Combine(BuildCache.ForBuild(host, buildKey).Root, "defs.db");
    }

    public static string GameDefsLockPath(HostEnvironment host, string buildKey)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildKey);
        return Path.Combine(BuildCache.ForBuild(host, buildKey).Root, "defs.lock");
    }

    public static string ModsDefsDbPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.CacheHome, "subcore", "mods-defs.db");
    }

    public static string ModsDefsLockPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.CacheHome, "subcore", "mods-defs.lock");
    }
}
