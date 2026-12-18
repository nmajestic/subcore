namespace Subcore.Core.Diff;

public enum DefChangeKind
{
    Added,
    Removed,
    Modified
}

public sealed record DefDiffRequest(
    string? DefTypeFilter = null,
    string? DefNameFilter = null,
    bool IncludeDetails = false,
    int Limit = 50,
    bool Unbounded = false);

public sealed record DefFieldChange(
    string FieldPath,
    string? OldValue,
    string? NewValue,
    bool MovedBetweenParentAndChild,
    string? MoveNote);

public sealed record DefTypeDiffCount(
    string DefType,
    int Added,
    int Removed,
    int Modified,
    int ParentChanged,
    int HierarchyMoves);

public sealed record DefDiffItem(
    DefChangeKind Kind,
    string DefType,
    string DefName,
    bool IsAbstract,
    string? OldParentName,
    string? NewParentName,
    bool ParentChanged,
    IReadOnlyList<DefFieldChange> FieldChanges,
    IReadOnlyList<string> XPathImpactNotes);

public sealed record DefDiffResult(
    bool Ok,
    string OldBuildKey,
    string NewBuildKey,
    int TotalAdded,
    int TotalRemoved,
    int TotalModified,
    int TotalXPathImpacts,
    IReadOnlyList<DefTypeDiffCount> ByDefType,
    IReadOnlyList<DefDiffItem> Changes,
    int LeftOut,
    string? Hint,
    string? Error);
