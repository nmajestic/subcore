namespace Subcore.Core.Mods;

/// <summary>The optional <c>subcore.json</c> in a mod repo's root.</summary>
public sealed record ModConfig
{
    public const string FileName = "subcore.json";

    /// <summary>The name of the deployed folder. The default is the mod's packageId.</summary>
    public string? Folder { get; init; }

    /// <summary>The solution or project to build, for a repo with more than one solution.</summary>
    public string? Solution { get; init; }

    /// <summary>Files and folders to ship on top of the standard ones.</summary>
    public IReadOnlyList<string> ExtraFiles { get; init; } = [];

    /// <summary>The URL slug for this mod's documentation site section.</summary>
    public string? DocsSlug { get; init; }

    /// <summary>The default test profile to use when running this mod.</summary>
    public string? TestProfile { get; init; }
}
