using System.Xml.Linq;

namespace Subcore.Core.Defs;

public enum DefResolutionMode
{
    /// <summary>Raw un-inherited XML exactly as written on disk.</summary>
    Raw,

    /// <summary>ParentName inheritance resolved with official Core/DLC patches only (no third-party mod patches).</summary>
    AsWritten,

    /// <summary>Full RimWorld load order: MayRequire filtering -> all active patches -> ParentName inheritance.</summary>
    AsLoaded,
}

public sealed record FieldProvenance(
    string FieldPath,
    string OriginKind,
    string SourceLabel,
    string? ValuePreview);

public sealed record ResolvedDef(
    string Key,
    string DefType,
    string? DefName,
    string? XmlName,
    string? ParentName,
    bool IsAbstract,
    string? ClassAttr,
    string ModPackageId,
    string ModName,
    string SourceFile,
    int StartLine,
    int EndLine,
    IReadOnlyList<string> InheritanceChain,
    XElement FinalXml,
    IReadOnlyList<FieldProvenance> Provenance,
    IReadOnlyList<string> Warnings);
