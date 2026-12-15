using Subcore.Core.Configuration;

namespace Subcore.Core.Scaffold;

public enum ModTemplateKind
{
    Xml,
    CSharp,
    Harmony,
}

public sealed record ModScaffoldRequest(
    string OutputDir,
    string Name,
    string Author,
    string PackageId,
    ModTemplateKind Template = ModTemplateKind.CSharp,
    string? Description = null,
    string RimWorldRefVersion = "1.7.5028",
    string HarmonyRefVersion = "3.0.0-rc.11",
    bool InitGit = true,
    bool Overwrite = false,
    bool T3 = false,
    ModelsConfig? GlobalModels = null);

public sealed record ModScaffoldResult(
    bool Ok,
    string ModRoot,
    string PackageId,
    ModTemplateKind Template,
    IReadOnlyList<string> CreatedFiles,
    bool GitInitialized,
    IReadOnlyList<string> Warnings,
    string? Error);
