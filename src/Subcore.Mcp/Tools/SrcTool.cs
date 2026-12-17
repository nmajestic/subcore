using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core.Index;
using Subcore.Core.Launch;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class SrcTool(ISourceIndexProvider indexProvider, BackgroundOperations ops)
{
    private const int MaxWarnings = 3;

    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "subcore_src", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("C# symbols: find, type, callers, callees, refs, overrides, subtypes, source.")]
    public async Task<string> Src(
        [Description("find|type|callers|callees|refs|overrides|subtypes|source")] string action,
        [Description("Target(s); CSV for find/type/refs.")] string target,
        [Description("find/refs filter.")] string? kind = null,
        [Description("NS prefix.")] string? namespace_filter = null,
        [Description("Depth 1-4.")] int? depth = null,
        [Description("Max 1-100.")] int? limit = null,
        [Description("Start line.")] int? start_line = null,
        [Description("End line.")] int? end_line = null,
        [Description("Whole type.")] bool whole_type = false,
        [Description("Build key.")] string? build = null,
        [Description("Include mods.")] bool include_mods = false,
        CancellationToken cancellationToken = default)
    {
        var normalizedAction = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!SourceQueryActions.All.Contains(normalizedAction))
        {
            return McpErrors.Fail(
                normalizedAction.Length == 0 ? "src" : normalizedAction,
                $"Unknown action '{action}'. Expected: {string.Join(", ", SourceQueryActions.All)}.",
                "source");
        }

        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail(normalizedAction, "target is required.", "source");

        try
        {
            var buildArg = string.IsNullOrWhiteSpace(build) ? null : build.Trim();
            if (!indexProvider.IsBuildIndexed(buildArg))
            {
                if (buildArg is not null)
                {
                    _ = indexProvider.EnsureReady(buildArg, include_mods, cancellationToken);
                }
                else
                {
                    var op = ops.StartIndex(null, include_mods);
                    var waited = await ops.WaitForOperationAsync(op.Id, waitSeconds: 3, cancellationToken);
                    if (waited is { State: OperationStates.Failed })
                        return McpErrors.Fail(normalizedAction, waited.Error ?? "Indexing failed.", "source");

                    if (waited is null || !OperationStates.IsTerminal(waited.State))
                    {
                        return McpJson.Serialize(new
                        {
                            Ok = true,
                            Action = normalizedAction,
                            OpId = op.Id,
                            Kind = "index",
                            State = waited?.State ?? OperationStates.Indexing,
                            Done = false,
                            Summary = waited?.Summary ?? op.Summary,
                            Hint = "Index is building in the background. Poll subcore_status(op_id, wait_seconds=15), then retry subcore_src.",
                        });
                    }
                }
            }

            var handle = indexProvider.EnsureReady(buildArg, include_mods, cancellationToken);
            var request = new SourceQueryRequest(
                Action: normalizedAction,
                Target: target.Trim(),
                Kind: kind,
                NamespaceFilter: namespace_filter,
                Depth: depth ?? 1,
                Limit: limit ?? SymbolQueryService.DefaultLimit,
                StartLine: start_line,
                EndLine: end_line,
                WholeType: whole_type,
                IncludeMods: include_mods);

            var result = SymbolQueryService.Query(handle, request);
            var indexWarnings = ShortWarnings(handle.Warnings);
            if (result.Batches is { Count: > 0 } batches)
            {
                return SerializeCompact(new
                {
                    result.Ok,
                    Action = normalizedAction,
                    result.BuildKey,
                    result.Total,
                    LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
                    Batches = batches.Select(FormatBatchItem),
                    Warnings = indexWarnings,
                    result.Hint,
                    Error = result.Ok ? null : McpErrors.OneLine(result.Error ?? "All batched queries failed."),
                });
            }

            if (!result.Ok)
            {
                return SerializeCompact(new
                {
                    Ok = false,
                    Action = normalizedAction,
                    Error = McpErrors.OneLine(result.Error ?? "Query failed."),
                    Warnings = indexWarnings,
                    Hint = result.Hint ?? "See the `source` skill.",
                });
            }

            if (result.Source is { } src)
            {
                return SerializeCompact(new
                {
                    Ok = true,
                    Action = normalizedAction,
                    result.BuildKey,
                    Target = src.TargetName,
                    Id = src.TargetId,
                    File = src.SourceFile,
                    src.StartLine,
                    src.EndLine,
                    src.TotalLines,
                    Truncated = src.Truncated ? true : (bool?)null,
                    src.Code,
                    Warnings = indexWarnings,
                    result.Hint,
                });
            }

            if (result.Outline is { } o)
            {
                return SerializeCompact(new
                {
                    Ok = true,
                    Action = normalizedAction,
                    result.BuildKey,
                    o.Id,
                    o.FullName,
                    o.Assembly,
                    o.Kind,
                    o.Accessibility,
                    o.BaseType,
                    Interfaces = o.Interfaces.Count > 0 ? o.Interfaces : null,
                    Attributes = o.Attributes.Count > 0 ? o.Attributes : null,
                    o.Location,
                    o.Members,
                    Total = o.TotalMembers,
                    LeftOut = o.LeftOut > 0 ? o.LeftOut : (int?)null,
                    Warnings = indexWarnings,
                    result.Hint,
                });
            }

            return SerializeCompact(new
            {
                Ok = true,
                Action = normalizedAction,
                result.BuildKey,
                result.ResolvedTarget,
                Ambiguous = result.Ambiguous ? true : (bool?)null,
                result.Results,
                result.Total,
                LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
                result.Breakdown,
                Warnings = indexWarnings,
                result.Hint,
            });
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalizedAction, e.Message, "source");
        }
    }

    private static object FormatBatchItem(SourceQueryResult batch)
    {
        if (!batch.Ok)
        {
            return new
            {
                Target = batch.Query,
                Ok = false,
                Error = McpErrors.OneLine(batch.Error ?? "Query failed."),
                batch.Hint,
            };
        }

        if (batch.Outline is { } o)
        {
            return new
            {
                Target = batch.Query,
                Ok = true,
                o.Id,
                o.FullName,
                o.Assembly,
                o.Kind,
                o.Accessibility,
                o.BaseType,
                Interfaces = o.Interfaces.Count > 0 ? o.Interfaces : null,
                Attributes = o.Attributes.Count > 0 ? o.Attributes : null,
                o.Location,
                o.Members,
                Total = o.TotalMembers,
                LeftOut = o.LeftOut > 0 ? o.LeftOut : (int?)null,
            };
        }

        return new
        {
            Target = batch.Query,
            Ok = true,
            batch.ResolvedTarget,
            Ambiguous = batch.Ambiguous ? true : (bool?)null,
            batch.Results,
            batch.Total,
            LeftOut = batch.LeftOut > 0 ? batch.LeftOut : (int?)null,
            batch.Breakdown,
        };
    }

    /// <summary>Warnings stay in the index until it is rebuilt, so each reply shows only the first few.</summary>
    private static IReadOnlyList<string>? ShortWarnings(IReadOnlyList<string>? warnings)
    {
        if (warnings is not { Count: > 0 })
            return null;

        return warnings.Count <= MaxWarnings
            ? warnings
            : [.. warnings.Take(MaxWarnings), $"{warnings.Count - MaxWarnings} more. Run `subcore index --json` to see all of them."];
    }

    private static string SerializeCompact(object value) => JsonSerializer.Serialize(value, CompactJson);
}
