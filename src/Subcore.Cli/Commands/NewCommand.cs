using System.CommandLine;
using System.Text;
using Subcore.Core;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Commands;

public static class NewCommand
{
    public static Command Create()
    {
        var nameArg = new Argument<string>("name") { Description = "Human-readable name for the new mod." };
        var templateOpt = new Option<string>("--template")
        {
            Description = "Mod template: xml, csharp, or harmony.",
            DefaultValueFactory = _ => ModScaffoldRequestResolver.DefaultTemplateName,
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
            var defaultParentDir = TryDefaultParentDir(args);
            if (!ModScaffoldRequestResolver.TryResolve(
                    new ModScaffoldInput(
                        Name: args.GetValue(nameArg),
                        Template: args.GetValue(templateOpt),
                        Author: args.GetValue(authorOpt),
                        PackageId: args.GetValue(packageIdOpt),
                        Description: args.GetValue(descriptionOpt),
                        ExplicitDir: args.GetValue(dirOpt),
                        DefaultParentDir: defaultParentDir,
                        InitGit: true,
                        Overwrite: args.GetValue(forceOpt),
                        T3: args.GetValue(t3Opt),
                        GlobalModels: GlobalOptions.Config().Models),
                    out var request,
                    out var resolveError))
            {
                return reporter.Error(resolveError!);
            }

            var result = ModScaffoldGenerator.Generate(request!);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var text = result.Ok ? FormatText(result) : null;
            return reporter.Finish(text, BuildPayload(result), exitCode, result.Error);
        });

        return command;
    }

    private static string TryDefaultParentDir(ParseResult args)
    {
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
