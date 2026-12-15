using System.CommandLine;
using System.Globalization;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Cli.Commands;

internal static class SrcCommand
{
    private static readonly Argument<string> TargetArg = new("target")
    {
        Description = "Type, Type.Member, partial name, or DocID.",
    };

    private static readonly Option<string?> KindOption = new("--kind")
    {
        Description = "Filter kind: type|method|field|property|event (find), read|write|type_ref (refs).",
        HelpName = "kind",
    };

    private static readonly Option<string?> NamespaceOption = new("--namespace", "-n")
    {
        Description = "Namespace prefix filter (for example Verse or RimWorld).",
        HelpName = "prefix",
    };

    private static readonly Option<int> DepthOption = new("--depth")
    {
        Description = "Graph traversal depth (1-4).",
        DefaultValueFactory = _ => 1,
    };

    private static readonly Option<int> LimitOption = new("--limit")
    {
        Description = "Maximum results or members to return (1-100).",
        DefaultValueFactory = _ => SymbolQueryService.DefaultLimit,
    };

    private static readonly Option<string?> LinesOption = new("--lines")
    {
        Description = "1-based line range (for example 10:40).",
        HelpName = "start:end",
    };

    private static readonly Option<bool> WholeTypeOption = new("--whole-type")
    {
        Description = "Allow returning a full type source file.",
    };

    private static readonly Option<string?> BuildOption = new("--build")
    {
        Description = "Indexed build key (defaults to current RimWorld install).",
        HelpName = "build-key",
    };

    private static readonly Option<bool> ModsOption = new("--mods")
    {
        Description = "Include indexed mod assemblies.",
    };

    public static Command Create()
    {
        var command = new Command("src", "Query the RimWorld symbol graph and decompiled C# source.");

        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Find,
            "Find types or members matching a name or DocID.",
            hasKind: true));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Type,
            "Show a compact type outline and member list."));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Callers,
            "Find callers of a method or property accessor.",
            hasDepth: true));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Callees,
            "Find callees of a method or property accessor.",
            hasDepth: true));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Refs,
            "Find reads, writes, or type references to a symbol.",
            hasKind: true));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Overrides,
            "Find overrides or interface implementations of a member."));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Subtypes,
            "Find subclasses or implementers of a type.",
            hasKind: true));
        command.Subcommands.Add(CreateSubcommand(
            SourceQueryActions.Source,
            "Show decompiled C# source for a member or explicit type range.",
            hasLimit: false,
            hasSourceRange: true));

        return command;
    }

    private static Command CreateSubcommand(
        string action,
        string description,
        bool hasKind = false,
        bool hasDepth = false,
        bool hasLimit = true,
        bool hasSourceRange = false)
    {
        var sub = new Command(action, description);
        sub.Arguments.Add(TargetArg);

        if (hasKind)
            sub.Options.Add(KindOption);

        sub.Options.Add(NamespaceOption);

        if (hasDepth)
            sub.Options.Add(DepthOption);

        if (hasLimit)
            sub.Options.Add(LimitOption);

        if (hasSourceRange)
        {
            sub.Options.Add(LinesOption);
            sub.Options.Add(WholeTypeOption);
        }

        sub.Options.Add(BuildOption);
        sub.Options.Add(ModsOption);

        sub.SetAction(args => Run(args, action, hasKind, hasDepth, hasLimit, hasSourceRange));
        return sub;
    }

    private static int Run(
        ParseResult args,
        string action,
        bool hasKind,
        bool hasDepth,
        bool hasLimit,
        bool hasSourceRange)
    {
        var target = args.GetValue(TargetArg) ?? string.Empty;
        var kind = hasKind ? args.GetValue(KindOption) : null;
        var ns = args.GetValue(NamespaceOption);
        var depth = hasDepth ? args.GetValue(DepthOption) : 1;
        var limit = hasLimit ? args.GetValue(LimitOption) : SymbolQueryService.DefaultLimit;
        var lines = hasSourceRange ? args.GetValue(LinesOption) : null;
        var wholeType = hasSourceRange && args.GetValue(WholeTypeOption);
        var buildKey = args.GetValue(BuildOption);
        var includeMods = args.GetValue(ModsOption);

        var (startLine, endLine) = ParseLines(lines);

        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));

        var manager = new IndexManager(host, config, overrides);
        var handle = manager.EnsureReady(buildKey, includeMods);

        var request = new SourceQueryRequest(
            Action: action,
            Target: target,
            Kind: kind,
            NamespaceFilter: ns,
            Depth: depth,
            Limit: limit,
            StartLine: startLine,
            EndLine: endLine,
            WholeType: wholeType,
            IncludeMods: includeMods);

        var result = SymbolQueryService.Query(handle, request);
        var reporter = Reporter.For(args);

        if (!result.Ok)
            return reporter.Finish(text: result.Hint, details: BuildJsonPayload(result), exitCode: ExitCodes.Failure, error: result.Error);

        return reporter.Finish(FormatHumanText(result), BuildJsonPayload(result));
    }

    private static (int? StartLine, int? EndLine) ParseLines(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (null, null);

        var trimmed = raw.Trim();
        var sepIndex = trimmed.IndexOfAny([':', '-']);
        if (sepIndex < 0)
        {
            if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var single) || single < 1)
                throw new SubcoreException("Invalid --lines range. Use start:end (for example 10:40).");
            return (single, single);
        }

        var startPart = trimmed[..sepIndex];
        var endPart = trimmed[(sepIndex + 1)..];
        if (!int.TryParse(startPart, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || !int.TryParse(endPart, NumberStyles.None, CultureInfo.InvariantCulture, out var end)
            || start < 1
            || end < start)
        {
            throw new SubcoreException("Invalid --lines range. Use start:end (for example 10:40).");
        }

        return (start, end);
    }

    private static string FormatHumanText(SourceQueryResult result)
    {
        if (result.Batches is { Count: > 0 } batches)
        {
            var blocks = new List<string>(batches.Count);
            foreach (var batch in batches)
            {
                var body = batch.Ok
                    ? FormatHumanText(batch)
                    : $"error: {batch.Error ?? "Query failed."}" + (batch.Hint is null ? string.Empty : $"\n{batch.Hint}");
                blocks.Add($"=== {batch.Query} ===\n{body}");
            }

            if (result.Hint is not null)
                blocks.Add(result.Hint);

            return string.Join("\n\n", blocks);
        }

        if (result.Source is { } src)
        {
            var header = $"// {src.SourceFile}:{src.StartLine}-{src.EndLine}";
            var body = $"{header}\n{src.Code}";
            return result.Hint is null ? body : $"{body}\n// {result.Hint}";
        }

        if (result.Outline is { } o)
        {
            var lines = new List<string>
            {
                $"{o.Accessibility} {o.Kind} {o.FullName} ({o.Assembly})" + (o.Location is not null ? $" — {o.Location}" : string.Empty),
            };
            if (!string.IsNullOrEmpty(o.BaseType))
                lines.Add($"base: {o.BaseType}");
            if (o.Interfaces.Count > 0)
                lines.Add($"interfaces: {string.Join(", ", o.Interfaces)}");
            if (o.Attributes.Count > 0)
                lines.Add($"attributes: {string.Join(", ", o.Attributes)}");

            lines.AddRange(o.Members);

            if (o.LeftOut > 0 && result.Hint is not null)
                lines.Add(result.Hint);

            return string.Join('\n', lines);
        }

        if (result.Results.Count == 0)
            return result.Hint is null ? "No matches." : $"No matches.\n{result.Hint}";

        var outputLines = new List<string>(result.Results);
        if (result.Breakdown is not null)
            outputLines.Add($"Breakdown: {result.Breakdown}");
        if (result.Hint is not null)
            outputLines.Add(result.Hint);

        return string.Join('\n', outputLines);
    }

    private static object BuildJsonPayload(SourceQueryResult result)
    {
        if (result.Batches is { Count: > 0 } batches)
        {
            return new
            {
                result.BuildKey,
                result.Action,
                result.Query,
                result.Total,
                result.LeftOut,
                result.Hint,
                Batches = batches.Select(BuildBatchJsonItem),
            };
        }

        return new
        {
            result.BuildKey,
            result.Action,
            result.Query,
            result.ResolvedTarget,
            result.Ambiguous,
            result.Results,
            result.Total,
            result.LeftOut,
            result.Breakdown,
            result.Hint,
            result.Outline,
            result.Source,
        };
    }

    private static object BuildBatchJsonItem(SourceQueryResult batch) => new
    {
        Target = batch.Query,
        batch.Ok,
        batch.Error,
        batch.ResolvedTarget,
        batch.Ambiguous,
        batch.Results,
        batch.Total,
        batch.LeftOut,
        batch.Breakdown,
        batch.Hint,
        batch.Outline,
    };
}
