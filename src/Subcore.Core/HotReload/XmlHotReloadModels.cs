namespace Subcore.Core.HotReload;

public sealed record DefKey(string DefType, string DefName);

public sealed record XmlChangePlan(
    bool CanHotReload,
    bool RestartRequired,
    IReadOnlyList<string> ParseErrors,
    IReadOnlyList<DefKey> AddedDefs,
    IReadOnlyList<DefKey> RemovedDefs,
    IReadOnlyList<string> ChangedXmlFiles,
    IReadOnlyList<string> ChangedTextureFiles,
    IReadOnlyList<string> RestartReasons);

public sealed record XmlHotReloadResult(
    bool Ok,
    bool Reloaded,
    bool RestartRequired,
    double ElapsedSeconds,
    int TexturesReplaced,
    int NewDefsRegistered,
    IReadOnlyList<string> RestartReasons,
    IReadOnlyList<string> Errors,
    string Summary);
