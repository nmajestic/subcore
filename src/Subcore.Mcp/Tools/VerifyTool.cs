using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class VerifyTool(
    HostEnvironment host,
    IDefDatabaseProvider defProvider,
    IPatchApplicator patchApplicator)
{
    private const int MaxSnippetChars = 400;

    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "subcore_verify", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Dry-run RimWorld XML patches against loaded defs (patch_test).")]
    public string Verify(
        [Description("Action: patch_test.")] string action,
        [Description("Mod path, packageId, or name.")] string? mod = null,
        [Description("Single patch XML file path.")] string? patch_file = null,
        [Description("Include active mods (default true).")] bool include_mods = true)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized is not ("patch_test" or "patch"))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "patch_test" : normalized,
                $"Unknown action '{action}'. Expected: patch_test.",
                "patches");
        }

        try
        {
            var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
            var (targetPkg, targetName, targetRoot) = DefQueryService.ResolveTargetMod(
                host,
                config,
                new PathOverrides(),
                mod);

            IReadOnlyList<string>? extraPaths = targetRoot is not null ? [targetRoot] : null;
            var defHandle = defProvider.EnsureReady(includeMods: include_mods, extraModPaths: extraPaths);
            var engine = patchApplicator as PatchEngine ?? new PatchEngine();

            var report = DefQueryService.TestPatches(
                defHandle,
                engine,
                targetPkg,
                targetName,
                targetRoot,
                string.IsNullOrWhiteSpace(patch_file) ? null : patch_file.Trim(),
                include_mods);

            return JsonSerializer.Serialize(new
            {
                report.Ok,
                Action = "patch_test",
                report.TargetMod,
                report.FilesTested,
                report.TotalOperations,
                Succeeded = report.SucceededOperations,
                Failed = report.FailedOperations,
                Skipped = report.SkippedOperations,
                Unsupported = report.UnsupportedOperations,
                Files = report.Files.Select(f => new
                {
                    f.SourceFile,
                    f.Ok,
                    Succeeded = f.SucceededCount,
                    Failed = f.FailedCount,
                    Skipped = f.SkippedCount,
                    Unsupported = f.UnsupportedCount,
                    Warnings = f.Warnings.Count > 0 ? f.Warnings : null,
                    Operations = f.Operations.Select(o => new
                    {
                        o.OperationIndex,
                        o.OperationType,
                        o.XPath,
                        Status = o.Status.ToString().ToLowerInvariant(),
                        o.MatchedCount,
                        BeforeSnippet = Cap(o.BeforeSnippet),
                        AfterSnippet = Cap(o.AfterSnippet),
                        Warnings = o.Warnings.Count > 0 ? o.Warnings : null,
                    }),
                }),
            }, CompactJson);
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail("patch_test", e.Message, "patches");
        }
    }

    private static string? Cap(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= MaxSnippetChars)
            return text;
        return text[..MaxSnippetChars] + "...";
    }
}
