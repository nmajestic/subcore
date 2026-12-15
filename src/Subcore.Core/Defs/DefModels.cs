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
    string SourceKind,
    string RootPath,
    int LoadOrder,
    string ContentHash,
    DateTimeOffset IndexedAt);

public sealed record RawDefRow(
    string Key,
    string DefType,
    string? DefName,
    string? XmlName,
    string? ParentName,
    bool IsAbstract,
    string? ClassAttr,
    string? MayRequire,
    string? MayRequireAnyOf,
    string? Label,
    string ModPackageId,
    string ModName,
    string SourceFile,
    string FullFilePath,
    int StartLine,
    int EndLine,
    string RawXml);

public sealed record DefPatchFileRow(
    string Key,
    string ModPackageId,
    string ModName,
    string SourceFile,
    string FullFilePath,
    string RawXml);

public sealed record DefRefRow(
    string SourceId,
    string SourceMod,
    string TargetDefName,
    string? TargetDefType,
    string Kind,
    string? FieldPath);

public sealed record LanguageKeyRow(
    string ModPackageId,
    string Language,
    string Kind,
    string? DefType,
    string KeyName,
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
        return Path.Combine(host.SubcoreCacheDir, "mods-defs.db");
    }

    public static string ModsDefsLockPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.SubcoreCacheDir, "mods-defs.lock");
    }
}
