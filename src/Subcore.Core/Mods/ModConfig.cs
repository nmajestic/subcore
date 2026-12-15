using Subcore.Core.Configuration;

namespace Subcore.Core.Mods;

public sealed record ModConfig : IValidatableConfig
{
    public const string FileName = "subcore.json";

    public string? Folder { get; init; }

    public string? Solution { get; init; }

    public IReadOnlyList<string> ExtraFiles { get; init => field = value ?? field; } = [];

    public string? DocsSlug { get; init; }

    public string? TestProfile { get; init; }

    public ModModelsConfig? Models { get; init; }

    public void Validate(string? path = null) => ModelRoutingValidator.ValidateMod(this, path);

    public static ModConfig Load(string path) => ConfigFile.Load<ModConfig>(path);

    public void Save(string path) => ConfigFile.Save(path, this);
}
