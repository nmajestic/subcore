using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Lint;
using Subcore.Core.Mods;
using Subcore.Core.Publish;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for preparing a RimWorld 1.7 mod release and Workshop bundle.</summary>
public static class PublishCommand
{
    public static Command Create()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "The mod's folder (defaults to the current folder).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var bumpOpt = new Option<string>("--bump")
        {
            Description = "Version bump kind: patch, minor, major, or none.",
            DefaultValueFactory = _ => "none",
            HelpName = "kind",
        };
        var versionOpt = new Option<string?>("--version") { Description = "Explicit semantic version (x.y.z).", HelpName = "x.y.z" };
        var dryRunOpt = new Option<bool>("--dry-run") { Description = "Run validation and show planned release actions without writing files." };
        var skipLintOpt = new Option<bool>("--skip-lint") { Description = "Skip the static lint gate." };
        var skipBuildOpt = new Option<bool>("--skip-build") { Description = "Skip building and testing C# assemblies." };
        var skipTestsOpt = new Option<bool>("--skip-tests") { Description = "Skip running C# tests while still building." };
        var outOpt = new Option<string?>("--out") { Description = "Output directory for the staged release folder and zip.", HelpName = "folder" };

        var command = new Command("publish", "Validate, bump version, stage, and package a RimWorld mod for release.")
        {
            modArg, bumpOpt, versionOpt, dryRunOpt, skipLintOpt, skipBuildOpt, skipTestsOpt, outOpt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            var modRoot = Path.GetFullPath(args.GetValue(modArg) ?? ".");
            var bumpRaw = args.GetValue(bumpOpt) ?? "none";
            if (!TryParseBump(bumpRaw, out var bump))
                return reporter.Error($"Unknown --bump value '{bumpRaw}'. Expected patch, minor, major, or none.");

            var explicitVersion = args.GetValue(versionOpt);
            var dryRun = args.GetValue(dryRunOpt);
            var skipLint = args.GetValue(skipLintOpt);
            var skipBuild = args.GetValue(skipBuildOpt);
            var skipTests = args.GetValue(skipTestsOpt);
            var outDir = args.GetValue(outOpt);

            var gameDir = TryResolveGameDir(args);

            Func<string, (bool Ok, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)>? lintGate = skipLint
                ? null
                : root =>
                {
                    var lint = ModLinter.Lint(root, new ModLintOptions(GameDir: gameDir));
                    var errors = lint.Issues
                        .Where(i => i.Severity == LintSeverity.Error)
                        .Select(i => $"{i.Code}: {i.Message}")
                        .ToList();
                    var warnings = lint.Issues
                        .Where(i => i.Severity == LintSeverity.Warning)
                        .Select(i => $"{i.Code}: {i.Message}")
                        .ToList();
                    return (lint.Ok, errors, warnings);
                };

            var effectiveSkipBuild = skipBuild;
            if (!dryRun && !skipBuild && skipTests)
            {
                var mod = ModRepo.Open(modRoot);
                if (mod.BuildTargets().Count > 0)
                {
                    var tasks = new ModTasks(mod, new ToolRunner(capture: true));
                    var buildStep = tasks.Build();
                    if (buildStep.Failed)
                    {
                        var buildErr = string.IsNullOrWhiteSpace(buildStep.Output)
                            ? "Build failed."
                            : $"Build failed:\n{buildStep.Output}";
                        return reporter.Error(buildErr, ExitCodes.BuildFailed);
                    }
                }

                effectiveSkipBuild = true;
            }

            var request = new PublishPrepRequest(
                ModRoot: modRoot,
                Bump: bump,
                ExplicitVersion: explicitVersion,
                OutputDir: outDir,
                DryRun: dryRun,
                SkipBuild: effectiveSkipBuild,
                LintGate: lintGate);

            var result = PublishPrepService.Prepare(request);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var error = result.Ok ? null : string.Join("; ", result.Errors);
            return reporter.Finish(PublishPrepService.FormatReport(result), BuildPayload(result), exitCode, error);
        });

        return command;
    }

    private static bool TryParseBump(string raw, out VersionBumpKind bump)
    {
        switch (raw.Trim().ToLowerInvariant())
        {
            case "none":
                bump = VersionBumpKind.None;
                return true;
            case "patch":
                bump = VersionBumpKind.Patch;
                return true;
            case "minor":
                bump = VersionBumpKind.Minor;
                return true;
            case "major":
                bump = VersionBumpKind.Major;
                return true;
            default:
                bump = default;
                return false;
        }
    }

    private static string? TryResolveGameDir(ParseResult args)
    {
        try
        {
            return GlobalOptions.Paths(args).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return args.GetValue<string?>("--game-dir");
        }
    }

    private static object BuildPayload(PublishPrepResult r) => new
    {
        r.ModRoot,
        r.PackageId,
        r.OldVersion,
        r.NewVersion,
        r.PreservedPublishedFileId,
        r.PublishedFileId,
        r.ReleaseFolder,
        r.ZipPath,
        r.FileCount,
        r.UpdatedFiles,
        r.Errors,
        r.Warnings,
        r.Checklist,
    };
}
