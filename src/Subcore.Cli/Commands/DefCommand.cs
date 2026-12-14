using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Cli.Commands;

internal static class DefCommand
{
    public static Command Create()
    {
        var command = new Command("def", "Query, inspect, and validate RimWorld XML defs.");
        command.Subcommands.Add(CreateFind());
        command.Subcommands.Add(CreateShow());
        command.Subcommands.Add(CreateFields());
        command.Subcommands.Add(CreateUsage());
        command.Subcommands.Add(CreateRefs());
        command.Subcommands.Add(CreateCheck());
        return command;
    }

    private static Command CreateFind()
    {
        var queryArg = new Argument<string?>("query")
        {
            Description = "Optional search text matching defName, Name, label, or DefType.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var typeOpt = new Option<string?>("--type") { Description = "Filter by DefType (e.g. ThingDef).", HelpName = "def-type" };
        var modOpt = new Option<string?>("--mod") { Description = "Filter by mod packageId or name.", HelpName = "mod" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum results to return (1-100).",
            DefaultValueFactory = _ => DefQueryService.DefaultLimit,
        };
        var noModsOpt = new Option<bool>("--no-mods") { Description = "Exclude non-official mods." };

        var sub = new Command("find", "Search RimWorld XML defs.")
        {
            queryArg, typeOpt, modOpt, limitOpt, noModsOpt,
        };

        sub.SetAction(args =>
        {
            var query = args.GetValue(queryArg);
            var defType = args.GetValue(typeOpt);
            var modFilter = args.GetValue(modOpt);
            var limit = args.GetValue(limitOpt);
            var includeMods = !args.GetValue(noModsOpt);

            var (host, config, overrides) = ReadEnv(args);
            var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(includeMods: includeMods);
            var result = DefQueryService.FindDefs(defHandle, query, defType, modFilter, limit, includeMods);

            var reporter = Reporter.For(args);
            return reporter.Finish(FormatFindText(result), BuildFindPayload(result));
        });

        return sub;
    }

    private static Command CreateShow()
    {
        var targetArg = new Argument<string>("target") { Description = "defName or Name attribute to inspect." };
        var typeOpt = new Option<string?>("--type") { Description = "Filter by DefType (e.g. ThingDef).", HelpName = "def-type" };
        var rawOpt = new Option<bool>("--raw") { Description = "Show raw XML before patches and inheritance." };
        var writtenOpt = new Option<bool>("--written") { Description = "Resolve inheritance with official Core/DLC patches only." };
        var provenanceOpt = new Option<bool>("--provenance") { Description = "Include field origin provenance." };
        var noModsOpt = new Option<bool>("--no-mods") { Description = "Exclude non-official mods." };

        var sub = new Command("show", "Show a resolved XML def.")
        {
            targetArg, typeOpt, rawOpt, writtenOpt, provenanceOpt, noModsOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg) ?? string.Empty;
            var defType = args.GetValue(typeOpt);
            var raw = args.GetValue(rawOpt);
            var written = args.GetValue(writtenOpt);
            var provenance = args.GetValue(provenanceOpt);
            var includeMods = !args.GetValue(noModsOpt);

            var mode = raw ? DefResolutionMode.Raw : written ? DefResolutionMode.AsWritten : DefResolutionMode.AsLoaded;
            var (host, config, overrides) = ReadEnv(args);
            var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(includeMods: includeMods);
            var result = DefQueryService.ShowDef(defHandle, target, defType, mode, provenance, new PatchEngine(), includeMods);

            var reporter = Reporter.For(args);
            if (!result.Ok)
                return reporter.Finish(result.Hint, BuildShowPayload(result), ExitCodes.Failure, result.Error);

            return reporter.Finish(FormatShowText(result), BuildShowPayload(result));
        });

        return sub;
    }

    private static Command CreateFields()
    {
        var typeArg = new Argument<string>("def-type") { Description = "XML Def or class name (e.g. ThingDef)." };
        var filterOpt = new Option<string?>("--filter") { Description = "Substring filter on field name or alias.", HelpName = "text" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum fields to return (1-100).",
            DefaultValueFactory = _ => DefQueryService.DefaultLimit,
        };
        var modsOpt = new Option<bool>("--mods") { Description = "Include indexed mod assemblies." };

        var sub = new Command("fields", "List XML-mappable C# fields on a Def or class.")
        {
            typeArg, filterOpt, limitOpt, modsOpt,
        };

        sub.SetAction(args =>
        {
            var defType = args.GetValue(typeArg) ?? string.Empty;
            var filter = args.GetValue(filterOpt);
            var limit = args.GetValue(limitOpt);
            var includeMods = args.GetValue(modsOpt);

            var (host, config, overrides) = ReadEnv(args);
            var sourceHandle = new IndexManager(host, config, overrides).EnsureReady(includeMods: includeMods);
            var result = DefQueryService.ListFields(sourceHandle, defType, filter, limit, includeMods);

            var reporter = Reporter.For(args);
            if (!result.Ok)
                return reporter.Finish(result.Hint, BuildFieldsPayload(result), ExitCodes.Failure, result.Error);

            return reporter.Finish(FormatFieldsText(result), BuildFieldsPayload(result));
        });

        return sub;
    }

    private static Command CreateUsage()
    {
        var targetArg = new Argument<string>("type-field") { Description = "DefType.fieldName (e.g. ThingDef.tradeability)." };
        var nsOpt = new Option<string?>("--namespace", "-n") { Description = "Namespace prefix filter.", HelpName = "prefix" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum readers to return (1-100).",
            DefaultValueFactory = _ => DefFieldUsageService.DefaultLimit,
        };
        var modsOpt = new Option<bool>("--mods") { Description = "Include indexed mod assemblies." };

        var sub = new Command("usage", "Trace C# readers of a Def field.")
        {
            targetArg, nsOpt, limitOpt, modsOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg) ?? string.Empty;
            var ns = args.GetValue(nsOpt);
            var limit = args.GetValue(limitOpt);
            var includeMods = args.GetValue(modsOpt);

            var (host, config, overrides) = ReadEnv(args);
            var sourceHandle = new IndexManager(host, config, overrides).EnsureReady(includeMods: includeMods);
            var result = DefFieldUsageService.FindUsage(sourceHandle, target, ns, limit, includeMods);

            var reporter = Reporter.For(args);
            if (!result.Ok)
                return reporter.Finish(result.Hint, BuildUsagePayload(result), ExitCodes.Failure, result.Error);

            return reporter.Finish(FormatUsageText(result), BuildUsagePayload(result));
        });

        return sub;
    }

    private static Command CreateRefs()
    {
        var defNameArg = new Argument<string>("def-name") { Description = "defName or parent Name to trace." };
        var typeOpt = new Option<string?>("--type") { Description = "Optional DefType filter.", HelpName = "def-type" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum references to return (1-100).",
            DefaultValueFactory = _ => DefQueryService.DefaultLimit,
        };
        var noModsOpt = new Option<bool>("--no-mods") { Description = "Exclude non-official mods." };

        var sub = new Command("refs", "Find incoming and outgoing references for a def.")
        {
            defNameArg, typeOpt, limitOpt, noModsOpt,
        };

        sub.SetAction(args =>
        {
            var defName = args.GetValue(defNameArg) ?? string.Empty;
            var defType = args.GetValue(typeOpt);
            var limit = args.GetValue(limitOpt);
            var includeMods = !args.GetValue(noModsOpt);

            var (host, config, overrides) = ReadEnv(args);
            var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(includeMods: includeMods);
            var result = DefQueryService.FindRefs(defHandle, defName, defType, limit, includeMods);

            var reporter = Reporter.For(args);
            if (!result.Ok)
                return reporter.Finish(result.Hint, BuildRefsPayload(result), ExitCodes.Failure, result.Error);

            return reporter.Finish(FormatRefsText(result), BuildRefsPayload(result));
        });

        return sub;
    }

    private static Command CreateCheck()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "Mod folder, packageId, or name (defaults to current mod repo).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var noModsOpt = new Option<bool>("--no-mods") { Description = "Exclude non-official mods." };
        var allOpt = new Option<bool>("--all") { Description = "Validate all active defs instead of a single mod." };

        var sub = new Command("check", "Validate XML defs against RimWorld C# schemas and references.")
        {
            modArg, noModsOpt, allOpt,
        };

        sub.SetAction(args =>
        {
            var mod = args.GetValue(modArg);
            var includeMods = !args.GetValue(noModsOpt);
            var checkAll = args.GetValue(allOpt);

            var (host, config, overrides) = ReadEnv(args);
            string? targetPkg = null;
            string? targetRoot = null;
            if (!checkAll)
                (targetPkg, _, targetRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, mod);

            IReadOnlyList<string>? extraPaths = targetRoot is not null ? [targetRoot] : null;
            var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(
                includeMods: includeMods,
                extraModPaths: extraPaths);
            var sourceHandle = new IndexManager(host, config, overrides).EnsureReady(includeMods: includeMods);

            var report = DefQueryService.CheckDefs(defHandle, sourceHandle, targetPkg, targetRoot, includeMods);
            var reporter = Reporter.For(args);
            var exitCode = report.ErrorCount > 0 ? ExitCodes.Failure : ExitCodes.Success;
            return reporter.Finish(FormatCheckText(report), BuildCheckPayload(report), exitCode);
        });

        return sub;
    }

    private static (HostEnvironment Host, SubcoreConfig Config, PathOverrides Overrides) ReadEnv(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));
        return (host, config, overrides);
    }

    private static string FormatFindText(DefFindResult result)
    {
        if (result.Results.Count == 0)
            return result.Hint ?? "No matching defs found.";

        var lines = new List<string>(result.Results);
        if (result.Breakdown is not null)
            lines.Add($"Breakdown: {result.Breakdown}");
        if (result.Hint is not null)
            lines.Add(result.Hint);
        return string.Join('\n', lines);
    }

    private static string FormatShowText(DefShowResult result)
    {
        var lines = new List<string>
        {
            $"// {result.DefType} {result.DefName ?? result.XmlName} [{result.ModPackageId}] — {result.SourceFile}:{result.StartLine} (mode: {result.Mode})",
        };
        if (result.InheritanceChain is { Count: > 0 })
            lines.Add($"// chain: {string.Join(" -> ", result.InheritanceChain)}");
        if (result.Xml is not null)
            lines.Add(result.Xml);
        if (result.Provenance is { Count: > 0 })
        {
            lines.Add("// provenance:");
            lines.AddRange(result.Provenance.Select(p => $"//   {p}"));
        }
        if (result.Warnings is { Count: > 0 })
        {
            lines.Add("// warnings:");
            lines.AddRange(result.Warnings.Select(w => $"//   {w}"));
        }
        return string.Join('\n', lines);
    }

    private static string FormatFieldsText(DefFieldsResult result)
    {
        var lines = new List<string>
        {
            $"{result.ResolvedType}" + (result.BaseType is not null ? $" : {result.BaseType}" : string.Empty) +
            (result.HasCustomXmlLoader ? " [customXmlLoader]" : string.Empty),
        };
        lines.AddRange(result.Results);
        if (result.Hint is not null)
            lines.Add(result.Hint);
        return string.Join('\n', lines);
    }

    private static string FormatUsageText(DefFieldUsageResult result)
    {
        var lines = new List<string>
        {
            $"{result.ResolvedFieldDisplay} ({result.FieldType}) — {result.DirectCount} direct, {result.IndirectCount} indirect",
        };
        lines.AddRange(result.Results);
        if (result.Breakdown is not null)
            lines.Add($"Breakdown: {result.Breakdown}");
        if (result.Hint is not null)
            lines.Add(result.Hint);
        return string.Join('\n', lines);
    }

    private static string FormatRefsText(DefRefsResult result)
    {
        if (result.Results.Count == 0)
            return result.Hint ?? "No references found.";

        var lines = new List<string>
        {
            $"{result.Target}: {result.IncomingCount} incoming, {result.OutgoingCount} outgoing",
        };
        lines.AddRange(result.Results);
        if (result.Hint is not null)
            lines.Add(result.Hint);
        return string.Join('\n', lines);
    }

    private static string FormatCheckText(DefValidationReport report)
    {
        var lines = new List<string>
        {
            $"{(report.Ok ? "PASS" : "FAIL")} def check {report.TargetMod}: {report.DefsChecked} defs checked, {report.ErrorCount} errors, {report.WarningCount} warnings",
        };
        foreach (var file in report.Files)
        {
            foreach (var err in file.Errors)
                lines.Add($"ERROR [{err.Code}] {err.File}:{err.Line} ({err.DefName ?? "-"}): {err.Message}" + (err.Fix is not null ? $" Fix: {err.Fix}" : string.Empty));
            foreach (var warn in file.Warnings)
                lines.Add($"WARN  [{warn.Code}] {warn.File}:{warn.Line} ({warn.DefName ?? "-"}): {warn.Message}" + (warn.Fix is not null ? $" Fix: {warn.Fix}" : string.Empty));
        }
        return string.Join('\n', lines);
    }

    private static object BuildFindPayload(DefFindResult r) => new
    {
        r.BuildKey,
        r.Query,
        r.DefType,
        r.ModFilter,
        r.Results,
        r.Total,
        r.LeftOut,
        r.Breakdown,
        r.Hint,
    };

    private static object BuildShowPayload(DefShowResult r) => new
    {
        r.BuildKey,
        r.Target,
        r.Mode,
        r.DefType,
        r.DefName,
        r.XmlName,
        r.ParentName,
        r.IsAbstract,
        r.ModPackageId,
        r.SourceFile,
        r.StartLine,
        r.InheritanceChain,
        r.Xml,
        r.Provenance,
        r.Warnings,
        r.Hint,
    };

    private static object BuildFieldsPayload(DefFieldsResult r) => new
    {
        r.BuildKey,
        r.XmlTypeName,
        r.ResolvedType,
        r.BaseType,
        r.HasCustomXmlLoader,
        r.Results,
        r.Total,
        r.LeftOut,
        r.Hint,
    };

    private static object BuildUsagePayload(DefFieldUsageResult r) => new
    {
        r.BuildKey,
        r.Query,
        r.ResolvedFieldId,
        r.ResolvedFieldDisplay,
        r.FieldType,
        r.Results,
        r.DirectCount,
        r.IndirectCount,
        r.Total,
        r.LeftOut,
        r.Breakdown,
        r.Hint,
    };

    private static object BuildRefsPayload(DefRefsResult r) => new
    {
        r.BuildKey,
        r.Target,
        r.Results,
        r.IncomingCount,
        r.OutgoingCount,
        r.Total,
        r.LeftOut,
        r.Hint,
    };

    private static object BuildCheckPayload(DefValidationReport r) => new
    {
        r.TargetMod,
        r.DefsChecked,
        r.ErrorCount,
        r.WarningCount,
        r.Files,
    };
}
