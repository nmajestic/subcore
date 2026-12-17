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
