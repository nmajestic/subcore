namespace Subcore.Core.Mods;

public sealed record ModConfig
{
    public const string FileName = "subcore.json";

    public string? Folder { get; init; }

    public string? Solution { get; init; }

    public IReadOnlyList<string> ExtraFiles { get; init; } = [];

    public string? DocsSlug { get; init; }

    public string? TestProfile { get; init; }
}
