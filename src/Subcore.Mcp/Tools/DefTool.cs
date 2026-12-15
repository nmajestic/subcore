using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class DefTool(
    HostEnvironment host,
    ISourceIndexProvider indexProvider,
    IDefDatabaseProvider defProvider,
    IPatchApplicator patchApplicator)
{
    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "find", "show", "fields", "usage", "refs", "check",
    };

    [McpServerTool(Name = "subcore_def", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("XML defs: find, show, fields, usage, refs, check.")]
    public async Task<string> Def(
        [Description("find|show|fields|usage|refs|check")] string action,
        [Description("DefName, Type, or query.")] string? target = null,
        [Description("Def type.")] string? def_type = null,
        [Description("Mod path/ID/name.")] string? mod = null,
        [Description("loaded|written|raw")] string? mode = null,
        [Description("Field origins.")] bool provenance = false,
        [Description("NS prefix.")] string? namespace_filter = null,
        [Description("Max 1-100.")] int? limit = null,
        [Description("Include mods.")] bool include_mods = true,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "def" : normalized,
                $"Unknown action '{action}'. Expected: find, show, fields, usage, refs, check.",
                "defs");
        }

        try
        {
            var effectiveLimit = limit ?? DefQueryService.DefaultLimit;
            return normalized switch
            {
                "find" => RunFind(target, def_type, mod, effectiveLimit, include_mods),
                "show" => RunShow(target, def_type, mode, provenance, include_mods),
                "fields" => RunFields(target, namespace_filter, effectiveLimit, include_mods),
                "usage" => RunUsage(target, namespace_filter, effectiveLimit, include_mods),
                "refs" => RunRefs(target, def_type, effectiveLimit, include_mods),
                "check" => await RunCheckAsync(server, mod, include_mods, cancellationToken).ConfigureAwait(false),
                _ => McpErrors.Fail(normalized, $"Unknown action '{action}'.", "defs"),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, "defs");
        }
    }

    private string RunFind(string? target, string? defType, string? mod, int limit, bool includeMods)
    {
        var defHandle = defProvider.EnsureReady(includeMods: includeMods);
        var result = DefQueryService.FindDefs(defHandle, target, defType, mod, limit, includeMods);
        return SerializeCompact(new
        {
            Ok = true,
            Action = "find",
            UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
            result.BuildKey,
            result.Results,
            result.Total,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.Breakdown,
            result.Hint,
        });
    }

    private string RunShow(string? target, string? defType, string? mode, bool provenance, bool includeMods)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("show", "target is required.", "defs");

        var resolutionMode = mode?.Trim().ToLowerInvariant() switch
        {
            "written" or "as_written" => DefResolutionMode.AsWritten,
            "raw" => DefResolutionMode.Raw,
            _ => DefResolutionMode.AsLoaded,
        };

        var defHandle = defProvider.EnsureReady(includeMods: includeMods);
        var result = DefQueryService.ShowDef(
            defHandle,
            target,
            defType,
            resolutionMode,
            provenance,
            patchApplicator,
            includeMods);

        if (!result.Ok)
            return McpErrors.Fail("show", result.Error ?? "Def not found.", "defs");

        return SerializeCompact(new
        {
            Ok = true,
            Action = "show",
            UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
            result.BuildKey,
            result.Mode,
            result.DefType,
            result.DefName,
            result.XmlName,
            result.ParentName,
            IsAbstract = result.IsAbstract ? true : (bool?)null,
            result.ModPackageId,
            result.SourceFile,
            result.StartLine,
            result.InheritanceChain,
            result.Xml,
            result.Provenance,
            result.Warnings,
        });
    }

    private string RunFields(string? target, string? filter, int limit, bool includeMods)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("fields", "target (DefType) is required.", "defs");

        var sourceHandle = indexProvider.EnsureReady(includeMods: includeMods);
        var result = DefQueryService.ListFields(sourceHandle, target, filter, limit, includeMods);
        if (!result.Ok)
            return McpErrors.Fail("fields", result.Error ?? "Type not found.", "defs");

        return SerializeCompact(new
        {
            Ok = true,
            Action = "fields",
            result.BuildKey,
            result.ResolvedType,
            result.BaseType,
            HasCustomXmlLoader = result.HasCustomXmlLoader ? true : (bool?)null,
            result.Results,
            result.Total,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.Hint,
        });
    }

    private string RunUsage(string? target, string? namespaceFilter, int limit, bool includeMods)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("usage", "target (Type.field) is required.", "defs");

        var sourceHandle = indexProvider.EnsureReady(includeMods: includeMods);
        var result = DefFieldUsageService.FindUsage(sourceHandle, target, namespaceFilter, limit, includeMods);
        if (!result.Ok)
            return McpErrors.Fail("usage", result.Error ?? "Field usage query failed.", "defs");

        return SerializeCompact(new
        {
            Ok = true,
            Action = "usage",
            result.BuildKey,
            result.ResolvedFieldId,
            result.ResolvedFieldDisplay,
            result.FieldType,
            result.DirectCount,
            result.IndirectCount,
            result.Results,
            result.Total,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.Breakdown,
            result.Hint,
        });
    }

    private string RunRefs(string? target, string? defType, int limit, bool includeMods)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("refs", "target (defName) is required.", "defs");

        var defHandle = defProvider.EnsureReady(includeMods: includeMods);
        var result = DefQueryService.FindRefs(defHandle, target, defType, limit, includeMods);
        if (!result.Ok)
            return McpErrors.Fail("refs", result.Error ?? "Reference lookup failed.", "defs");

        return SerializeCompact(new
        {
            Ok = true,
            Action = "refs",
            UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
            result.BuildKey,
            result.Target,
            result.IncomingCount,
            result.OutgoingCount,
            result.Results,
            result.Total,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.Hint,
        });
    }

    private async Task<string> RunCheckAsync(
        McpServer? server,
        string? mod,
        bool includeMods,
        CancellationToken cancellationToken)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var (targetPkg, _, targetRoot) = await ModPathResolver.ResolveTargetModAsync(
            host,
            config,
            new PathOverrides(),
            server,
            mod,
            cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string>? extraPaths = targetRoot is not null ? [targetRoot] : null;

        var defHandle = defProvider.EnsureReady(includeMods: includeMods, extraModPaths: extraPaths);
        var sourceHandle = indexProvider.EnsureReady(includeMods: includeMods);
        var report = DefQueryService.CheckDefs(defHandle, sourceHandle, targetPkg, targetRoot, includeMods);

        return SerializeCompact(new
        {
            report.Ok,
            Action = "check",
            UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
            report.TargetMod,
            report.DefsChecked,
            report.ErrorCount,
            report.WarningCount,
            report.Files,
        });
    }

    private static string SerializeCompact(object value) => JsonSerializer.Serialize(value, CompactJson);
}
