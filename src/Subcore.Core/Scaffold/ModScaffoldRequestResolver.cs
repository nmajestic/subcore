using Subcore.Core.Configuration;

namespace Subcore.Core.Scaffold;

public sealed record ModScaffoldInput(
    string? Name,
    string? Template = null,
    string? Author = null,
    string? PackageId = null,
    string? Description = null,
    string? ExplicitDir = null,
    string? DefaultParentDir = null,
    bool InitGit = true,
    bool Overwrite = false,
    bool T3 = false,
    ModelsConfig? GlobalModels = null);

public static class ModScaffoldRequestResolver
{
    public const ModTemplateKind DefaultTemplate = ModTemplateKind.Xml;
    public const string DefaultTemplateName = "xml";

    public static bool TryParseTemplate(string? raw, out ModTemplateKind template, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            template = DefaultTemplate;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "xml":
                template = ModTemplateKind.Xml;
                return true;
            case "csharp":
            case "cs":
            case "c#":
                template = ModTemplateKind.CSharp;
                return true;
            case "harmony":
                template = ModTemplateKind.Harmony;
                return true;
            default:
                template = DefaultTemplate;
                error = $"Unknown template '{raw}'. Expected: xml, csharp, harmony.";
                return false;
        }
    }

    public static string ResolveAuthor(string? author, string? fallbackUserName = null)
    {
        if (!string.IsNullOrWhiteSpace(author))
            return author.Trim();

        var user = fallbackUserName ?? Environment.UserName;
        return string.IsNullOrWhiteSpace(user) ? "Author" : user.Trim();
    }

    public static string ResolvePackageId(string? packageId, string author, string name) =>
        string.IsNullOrWhiteSpace(packageId)
            ? ModScaffoldGenerator.SuggestPackageId(author, name)
            : packageId.Trim();

    public static string ResolveFolderName(string name) =>
        ModScaffoldGenerator.SanitizeIdentifier(name);

    public static bool TryResolve(
        ModScaffoldInput input,
        out ModScaffoldRequest? request,
        out string? error,
        Func<string, string>? resolvePath = null,
        string? fallbackUserName = null)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (string.IsNullOrWhiteSpace(input.Name))
        {
            request = null;
            error = "name is required for action 'new'.";
            return false;
        }

        if (!TryParseTemplate(input.Template, out var template, out error))
        {
            request = null;
            return false;
        }

        var trimmedName = input.Name.Trim();
        var author = ResolveAuthor(input.Author, fallbackUserName);
        var packageId = ResolvePackageId(input.PackageId, author, trimmedName);
        var folderName = ResolveFolderName(trimmedName);

        string parentDir;
        if (!string.IsNullOrWhiteSpace(input.ExplicitDir))
        {
            var trimmedDir = input.ExplicitDir.Trim();
            parentDir = resolvePath is not null
                ? resolvePath(trimmedDir)
                : Path.GetFullPath(trimmedDir);
        }
        else if (!string.IsNullOrWhiteSpace(input.DefaultParentDir))
        {
            parentDir = input.DefaultParentDir;
        }
        else
        {
            parentDir = Path.GetFullPath(".");
        }

        var outputDir = Path.Combine(parentDir, folderName);
        request = new ModScaffoldRequest(
            OutputDir: outputDir,
            Name: trimmedName,
            Author: author,
            PackageId: packageId,
            Template: template,
            Description: input.Description,
            InitGit: input.InitGit,
            Overwrite: input.Overwrite,
            T3: input.T3,
            GlobalModels: input.GlobalModels);
        error = null;
        return true;
    }
}
