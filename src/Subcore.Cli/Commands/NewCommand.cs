using System.CommandLine;
using System.Text;
using Subcore.Core;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for scaffolding a new RimWorld 1.7 mod repository.</summary>
public static class NewCommand
{
    public static Command Create()
    {
        var nameArg = new Argument<string>("name") { Description = "Human-readable name for the new mod." };
        var templateOpt = new Option<string>("--template")
        {
            Description = "Mod template: xml, csharp, or harmony.",
            DefaultValueFactory = _ => "xml",
            HelpName = "kind",
        };
        var authorOpt = new Option<string?>("--author") { Description = "Mod author name (defaults to current user).", HelpName = "author" };
        var packageIdOpt = new Option<string?>("--package-id") { Description = "Package ID (defaults to <author>.<name>).", HelpName = "id" };
        var descriptionOpt = new Option<string?>("--description") { Description = "Short mod description.", HelpName = "text" };
        var dirOpt = new Option<string?>("--dir") { Description = "Parent directory for the new mod folder (defaults to projects-dir or '.').", HelpName = "folder" };
        var forceOpt = new Option<bool>("--force", "--overwrite") { Description = "Overwrite files if the target directory is not empty." };
        var t3Opt = new Option<bool>("--t3") { Description = "Generate an opt-in t3.json preset for T3 Code." };

        var command = new Command("new", "Scaffold a new RimWorld 1.7 mod repository.")
        {
            nameArg, templateOpt, authorOpt, packageIdOpt, descriptionOpt, dirOpt, forceOpt, t3Opt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            var name = args.GetValue(nameArg) ?? string.Empty;
            var templateRaw = args.GetValue(templateOpt) ?? "xml";
            if (!TryParseTemplate(templateRaw, out var template))
                return reporter.Error($"Unknown template '{templateRaw}'. Expected xml, csharp, or harmony.");

            var author = args.GetValue(authorOpt);
            if (string.IsNullOrWhiteSpace(author))
                author = string.IsNullOrWhiteSpace(Environment.UserName) ? "Author" : Environment.UserName;

            var packageId = args.GetValue(packageIdOpt);
            if (string.IsNullOrWhiteSpace(packageId))
                packageId = ModScaffoldGenerator.SuggestPackageId(author, name);

            var description = args.GetValue(descriptionOpt);
            var parentDir = ResolveParentDir(args, args.GetValue(dirOpt));
            var folderName = ModScaffoldGenerator.SanitizeIdentifier(name);
            var outputDir = Path.Combine(parentDir, folderName);
            var overwrite = args.GetValue(forceOpt);
            var t3 = args.GetValue(t3Opt);

            var request = new ModScaffoldRequest(
                OutputDir: outputDir,
                Name: name,
                Author: author,
                PackageId: packageId,
                Template: template,
                Description: description,
                Overwrite: overwrite,
                T3: t3);

            var result = ModScaffoldGenerator.Generate(request);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var text = result.Ok ? FormatText(result) : null;
            return reporter.Finish(text, BuildPayload(result), exitCode, result.Error);
        });

        return command;
    }

    private static bool TryParseTemplate(string raw, out ModTemplateKind template)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "xml":
                template = ModTemplateKind.Xml;
                return true;
            case "csharp":
            case "c#":
                template = ModTemplateKind.CSharp;
                return true;
            case "harmony":
                template = ModTemplateKind.Harmony;
                return true;
            default:
                template = default;
                return false;
        }
    }

    private static string ResolveParentDir(ParseResult args, string? explicitDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir))
            return Path.GetFullPath(explicitDir);

        try
        {
            return GlobalOptions.Paths(args).ProjectsDir().Path;
        }
        catch (SubcoreException)
        {
            return Path.GetFullPath(".");
        }
    }

    private static string FormatText(ModScaffoldResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Created {result.Template.ToString().ToLowerInvariant()} mod '{result.PackageId}' at {result.ModRoot}");
        sb.AppendLine($"Files created ({result.CreatedFiles.Count}):");
        foreach (var file in result.CreatedFiles)
            sb.AppendLine($"  {file}");
        if (result.GitInitialized)
            sb.AppendLine("Git repository initialized.");
        foreach (var warning in result.Warnings)
            sb.AppendLine($"warning: {warning}");
        return sb.ToString().TrimEnd();
    }

    private static object BuildPayload(ModScaffoldResult r) => new
    {
        r.ModRoot,
        r.PackageId,
        Template = r.Template.ToString().ToLowerInvariant(),
        r.CreatedFiles,
        r.GitInitialized,
        r.Warnings,
    };
}
