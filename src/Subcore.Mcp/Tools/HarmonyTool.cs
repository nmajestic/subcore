using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.Patching;
using Subcore.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class HarmonyTool(HostEnvironment host, ISourceIndexProvider indexProvider, BackgroundOperations ops)
{
    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "il", "patch_new", "patch_check", "conflicts", "transpile_match",
    };

    [McpServerTool(Name = "subcore_harmony", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Harmony 3.0: il, patch_new, patch_check, conflicts, transpile_match.")]
    public async Task<string> Harmony(
        [Description("il|patch_new|patch_check|conflicts|transpile_match")] string action,
        [Description("il/patch_new/transpile_match: Type.Method/DocID.")] string? target = null,
        [Description("Not il: mod path/id or .dll.")] string? mod = null,
        [Description("il: IL search; transpile_match: IL pattern (omit for dry-run).")] string? pattern = null,
        [Description("patch_new: prefix|postfix|transpiler|finalizer (def: postfix).")] string? patch_kind = null,
        [Description("il: line:N, N, start:end (offset), or idx:start:end.")] string? range = null,
        [Description("il/transpile_match: context lines (def 5/3).")] int? context = null,
        [Description("il: max IL (def 80); conflicts: max (def 25).")] int? limit = null,
        [Description("conflicts: all installed/loaded mods.")] bool all = false,
        [Description("transpile_match: Type.Method/filter (def: Transpiler).")] string? transpiler = null,
        [Description("patch_new: CSV private fields.")] string? private_fields = null,
        [Description("il/transpile_match: follow MoveNext.")] bool follow_state_machine = false,
        [Description("conflicts: live Link patches vs static.")] bool runtime = false,
        [Description("conflicts(runtime): profile.")] string? profile = null,
        [Description("conflicts(runtime): IPC socket.")] string? socket = null,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "harmony" : normalized,
                $"Unknown action '{action}'. Expected: il, patch_new, patch_check, conflicts, transpile_match.",
                "harmony");
        }

        try
        {
            if (normalized == "conflicts" && runtime)
                return await RunRuntimeConflictsAsync(server, mod, all, limit, profile, socket, cancellationToken);

            var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
            string? resolvedPkg = null;
            string? resolvedRoot = null;
            var directDll = IsDirectDll(mod, out var directDllPath);

            if (!directDll)
            {
                if (normalized == "patch_check")
                {
                    (resolvedPkg, _, resolvedRoot) = await ModPathResolver.ResolveTargetModAsync(
                        host, config, new PathOverrides(), server, mod, cancellationToken).ConfigureAwait(false);
                    if (resolvedRoot is null)
                        return McpErrors.Fail("patch_check", $"Mod not found: {mod}", "harmony");
                }
                else if (normalized == "conflicts" && !all)
                {
                    (resolvedPkg, _, resolvedRoot) = await ModPathResolver.ResolveTargetModAsync(
                        host, config, new PathOverrides(), server, mod, cancellationToken).ConfigureAwait(false);
                    if (resolvedRoot is null)
                        return McpErrors.Fail("conflicts", $"Mod not found: {mod}", "harmony");
                }
                else if (normalized == "transpile_match" && string.IsNullOrWhiteSpace(pattern))
                {
                    if (string.IsNullOrWhiteSpace(mod) && string.IsNullOrWhiteSpace(transpiler))
                        return McpErrors.Fail("transpile_match", "Provide 'pattern' (with 'target') or 'mod' (with optional 'transpiler') for dry-run.", "harmony");

                    (resolvedPkg, _, resolvedRoot) = await ModPathResolver.ResolveTargetModAsync(
                        host, config, new PathOverrides(), server, mod, cancellationToken).ConfigureAwait(false);
                    if (resolvedRoot is null)
                        return McpErrors.Fail("transpile_match", $"Mod not found: {mod}", "harmony");
                }
            }

            var needsMods = normalized == "conflicts";
            if (!indexProvider.IsBuildIndexed(null))
            {
                var op = ops.StartIndex(null, includeMods: needsMods);
                var waited = await ops.WaitForOperationAsync(op.Id, waitSeconds: 3, cancellationToken);
                if (waited is { State: OperationStates.Failed })
                    return McpErrors.Fail(normalized, waited.Error ?? "Indexing failed.", "harmony");

                if (waited is null || !OperationStates.IsTerminal(waited.State))
                {
                    return McpJson.Serialize(new
                    {
                        Ok = true,
                        Action = normalized,
                        OpId = op.Id,
                        Kind = "index",
                        State = waited?.State ?? OperationStates.Indexing,
                        Done = false,
                        Summary = waited?.Summary ?? op.Summary,
                        Hint = "Poll subcore_status(op_id, wait_seconds=15), then retry subcore_harmony.",
                    });
                }
            }

            var handle = indexProvider.EnsureReady(null, includeMods: needsMods, cancellationToken);
            var gameDir = TryGameDir(config);
            var redirects = gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty;

            return normalized switch
            {
                "il" => RunIl(handle, target, pattern, range, context, limit, follow_state_machine, redirects),
                "patch_new" => await RunPatchNewAsync(server, handle, config, target, mod, patch_kind, private_fields, redirects, cancellationToken).ConfigureAwait(false),
                "patch_check" => RunPatchCheck(handle, gameDir, directDll ? directDllPath : null, resolvedPkg, resolvedRoot, redirects),
                "conflicts" => RunConflicts(handle, gameDir, directDll ? directDllPath : null, resolvedPkg, resolvedRoot, all, limit, redirects),
                "transpile_match" => RunTranspileMatch(handle, gameDir, target, directDll ? directDllPath : null, resolvedPkg, resolvedRoot, pattern, context, transpiler, follow_state_machine, redirects),
                _ => McpErrors.Fail(normalized, $"Unknown action '{action}'.", "harmony"),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, "harmony");
        }
    }

    private static string RunIl(
        SourceIndexHandle handle,
        string? target,
        string? pattern,
        string? range,
        int? context,
        int? limit,
        bool followStateMachine,
        AssemblyRedirects redirects)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("il", "target is required.", "harmony");

        if (!TryParseIlRange(range, out var startOffset, out var endOffset, out var startIndex, out var endIndex, out var csharpLine, out var rangeError))
            return McpErrors.Fail("il", rangeError!, "harmony");

        var res = CompactIlReader.Read(
            handle,
            new IlViewRequest(
                Target: target.Trim(),
                StartOffset: startOffset,
                EndOffset: endOffset,
                StartIndex: startIndex,
                EndIndex: endIndex,
                CSharpLine: csharpLine,
                Search: string.IsNullOrWhiteSpace(pattern) ? null : pattern.Trim(),
                Context: context ?? CompactIlReader.DefaultContext,
                Limit: limit ?? CompactIlReader.DefaultLimit,
                IncludeMods: false,
                FollowStateMachine: followStateMachine),
            redirects);

        if (!res.Ok)
        {
            return SerializeCompact(new
            {
                Ok = false,
                Action = "il",
                Error = McpErrors.OneLine(res.Error ?? "IL inspection failed."),
                AmbiguousMatches = res.AmbiguousMatches is { Count: > 0 } ? res.AmbiguousMatches : null,
                Hint = res.Hint ?? "See the `harmony` skill.",
            });
        }

        return SerializeCompact(new
        {
            Ok = true,
            Action = "il",
            res.BuildKey,
            res.MemberId,
            res.Signature,
            res.AssemblyName,
            res.SourceFile,
            res.StartLine,
            res.EndLine,
            res.StateMachineNote,
            res.Locals,
            res.TotalInstructions,
            LeftOut = res.LeftOut > 0 ? res.LeftOut : (int?)null,
            res.Hint,
            Text = CompactIlReader.FormatText(res),
            Matches = res.Matches?.Select(m => new
            {
                m.MatchIndex,
                m.StartOffset,
                m.EndOffset,
                m.CSharpLine,
            }),
        });
    }

    private async Task<string> RunPatchNewAsync(
        McpServer? server,
        SourceIndexHandle handle,
        SubcoreConfig config,
        string? target,
        string? mod,
        string? patchKind,
        string? privateFields,
        AssemblyRedirects redirects,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(target))
            return McpErrors.Fail("patch_new", "target is required.", "harmony");

        string? modRoot = null;
        if (!string.IsNullOrWhiteSpace(mod))
        {
            var (_, _, resolvedRoot) = await ModPathResolver.ResolveTargetModAsync(
                host, config, new PathOverrides(), server, mod, cancellationToken).ConfigureAwait(false);
            modRoot = resolvedRoot;
        }

        var fields = string.IsNullOrWhiteSpace(privateFields)
            ? null
            : privateFields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (handle.ModsSymbolsDbPath is null)
        {
            var modsDbPath = BuildCache.ModsSymbolsDbPath(host);
            if (File.Exists(modsDbPath))
                handle = handle with { ModsSymbolsDbPath = modsDbPath };
        }

        var res = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest(
                Target: target.Trim(),
                PatchKind: string.IsNullOrWhiteSpace(patchKind) ? SkeletonPatchKinds.Postfix : patchKind.Trim().ToLowerInvariant(),
                ModRoot: modRoot,
                PrivateFields: fields),
            redirects);

        if (!res.Ok)
        {
            return SerializeCompact(new
            {
                Ok = false,
                Action = "patch_new",
                Error = McpErrors.OneLine(res.Error ?? "Patch skeleton generation failed."),
                AmbiguousMatches = res.AmbiguousMatches is { Count: > 0 } ? res.AmbiguousMatches : null,
                Hint = "See the `harmony` skill.",
            });
        }

        return SerializeCompact(new
        {
            Ok = true,
            Action = "patch_new",
            res.BuildKey,
            res.PatchKind,
            res.ResolvedMemberId,
            res.ResolvedSignature,
            res.TargetAssembly,
            res.SuggestedFileName,
            res.Code,
            res.BootstrapSnippet,
            Warnings = res.Warnings.Count > 0 ? res.Warnings : null,
        });
    }

    private string RunPatchCheck(
        SourceIndexHandle handle,
        string? gameDir,
        string? directDllPath,
        string? pkg,
        string? root,
        AssemblyRedirects redirects)
    {
        PatchCheckReport report;
        if (directDllPath is not null)
        {
            report = HarmonyPatchChecker.CheckAssemblies(
                handle,
                [directDllPath],
                Path.GetFileNameWithoutExtension(directDllPath),
                gameDir,
                redirects: redirects);
        }
        else
        {
            report = HarmonyPatchChecker.CheckMod(handle, root!, gameDir, pkg, redirects);
        }

        return SerializeCompact(new
        {
            report.Ok,
            Action = "patch_check",
            report.BuildKey,
            report.TargetMod,
            report.TotalPatches,
            report.OkCount,
            report.ErrorCount,
            report.WarningCount,
            report.DynamicCount,
            Text = HarmonyPatchChecker.FormatReport(report),
            Items = report.Items.Select(i => new
            {
                Status = i.Status.ToString().ToLowerInvariant(),
                i.Patch.PatchClassFullName,
                i.Patch.PatchMethodName,
                Kind = i.Patch.Kind.ToString().ToLowerInvariant(),
                i.ResolvedTargetSignature,
                Errors = i.Errors.Count > 0 ? i.Errors : null,
                Warnings = i.Warnings.Count > 0 ? i.Warnings : null,
            }),
            ObsoleteApiCalls = report.ObsoleteApiCalls.Count > 0 ? report.ObsoleteApiCalls : null,
        });
    }

    private string RunConflicts(
        SourceIndexHandle handle,
        string? gameDir,
        string? directDllPath,
        string? pkg,
        string? root,
        bool all,
        int? limit,
        AssemblyRedirects redirects)
    {
        var effectiveLimit = limit ?? HarmonyConflictDetector.DefaultLimit;
        HarmonyConflictReport report;

        if (all)
        {
            report = HarmonyConflictDetector.AnalyzeAll(handle, gameDir, redirects, effectiveLimit);
        }
        else if (directDllPath is not null)
        {
            report = HarmonyConflictDetector.DetectForAssemblies(
                handle,
                [directDllPath],
                Path.GetFileNameWithoutExtension(directDllPath),
                gameDir: gameDir,
                redirects: redirects,
                limit: effectiveLimit);
        }
        else
        {
            report = HarmonyConflictDetector.DetectForMod(handle, root!, gameDir, pkg, redirects, effectiveLimit);
        }

        return SerializeCompact(new
        {
            report.Ok,
            Action = "conflicts",
            report.BuildKey,
            report.AllMode,
            report.TargetMod,
            report.InstalledModsScanned,
            report.ConflictingMethodCount,
            report.HighRiskCount,
            LeftOut = report.LeftOut > 0 ? report.LeftOut : (int?)null,
            Text = HarmonyConflictDetector.FormatReport(report),
            Conflicts = report.Conflicts.Count > 0 ? report.Conflicts : null,
            HotMethods = report.HotMethods.Count > 0 ? report.HotMethods : null,
            Warnings = report.Warnings.Count > 0 ? report.Warnings : null,
            report.Hint,
        });
    }

    private async Task<string> RunRuntimeConflictsAsync(
        McpServer? server,
        string? mod,
        bool all,
        int? limit,
        string? profile,
        string? socket,
        CancellationToken ct)
    {
        var effectiveLimit = limit ?? HarmonyConflictDetector.DefaultLimit;
        string? targetPackageId = null;
        if (!all && !string.IsNullOrWhiteSpace(mod))
        {
            if (ModPathResolver.IsDefaultCurrentDirectory(mod))
            {
                var repo = await ModPathResolver.ResolveModAsync(host, server, mod, ct).ConfigureAwait(false);
                targetPackageId = repo.PackageId;
            }
            else
            {
                try
                {
                    var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                    var (pkg, _, _) = DefQueryService.ResolveTargetMod(host, config, new PathOverrides(), mod);
                    targetPackageId = pkg ?? mod.Trim();
                }
                catch (SubcoreException)
                {
                    targetPackageId = mod.Trim();
                }
            }
        }

        await using var client = await LinkReadTool.ConnectAsync(host, profile, socket, ct: ct);
        var raw = await client.CallAsync(LinkMethods.HarmonyPatches, new { limit = 500 }, ct: ct);
        var snapshot = RuntimeHarmonyConflicts.ParseSnapshot(raw);
        var report = RuntimeHarmonyConflicts.Analyze(snapshot, targetPackageId, allMode: all || targetPackageId is null, limit: effectiveLimit);

        return SerializeCompact(new
        {
            report.Ok,
            Action = "conflicts",
            Runtime = true,
            report.BuildKey,
            report.AllMode,
            report.TargetMod,
            report.InstalledModsScanned,
            report.ConflictingMethodCount,
            report.HighRiskCount,
            LeftOut = report.LeftOut > 0 ? report.LeftOut : (int?)null,
            Text = HarmonyConflictDetector.FormatReport(report),
            Conflicts = report.Conflicts.Count > 0 ? report.Conflicts : null,
            HotMethods = report.HotMethods.Count > 0 ? report.HotMethods : null,
            Warnings = report.Warnings.Count > 0 ? report.Warnings : null,
            report.Hint,
        });
    }

    private string RunTranspileMatch(
        SourceIndexHandle handle,
        string? gameDir,
        string? target,
        string? directDllPath,
        string? pkg,
        string? root,
        string? pattern,
        int? context,
        string? transpiler,
        bool followStateMachine,
        AssemblyRedirects redirects)
    {
        if (!string.IsNullOrWhiteSpace(pattern))
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpErrors.Fail("transpile_match", "target is required with pattern.", "harmony");

            var res = TranspilerMatchService.MatchPattern(
                handle,
                new TranspileMatchRequest(
                    Target: target.Trim(),
                    Pattern: pattern,
                    Context: context ?? 3,
                    IncludeMods: false,
                    FollowStateMachine: followStateMachine),
                redirects);

            return SerializeCompact(new
            {
                res.Ok,
                Action = "transpile_match",
                Status = res.Status.ToString().ToLowerInvariant(),
                res.MatchCount,
                res.MemberId,
                res.Signature,
                res.CodeMatcherSnippet,
                Text = TranspilerMatchService.FormatMatchResult(res),
                res.Hint,
                Error = res.Error is null ? null : McpErrors.OneLine(res.Error),
                AmbiguousMatches = res.AmbiguousMatches is { Count: > 0 } ? res.AmbiguousMatches : null,
            });
        }

        IReadOnlyList<string> assemblyPaths;
        string modLabel;
        if (directDllPath is not null)
        {
            assemblyPaths = [directDllPath];
            modLabel = Path.GetFileNameWithoutExtension(directDllPath);
        }
        else
        {
            assemblyPaths = ModAssemblyIndexer.ResolveActiveAssemblyPaths(root!);
            modLabel = pkg ?? Path.GetFileName(Path.GetFullPath(root!));
        }

        if (assemblyPaths.Count == 0)
            return McpErrors.Fail("transpile_match", "No active assemblies found for mod.", "harmony");

        var dryRunResults = new List<TranspilerDryRunResult>();
        if (!string.IsNullOrWhiteSpace(transpiler) && !string.IsNullOrWhiteSpace(target))
        {
            var (typeFullName, methodName) = SplitTranspilerName(transpiler.Trim());
            var asmPath = ResolveTranspilerAssembly(assemblyPaths, modLabel, typeFullName, gameDir, redirects) ?? assemblyPaths[0];
            dryRunResults.Add(TranspilerMatchService.DryRunTranspiler(
                handle,
                target.Trim(),
                asmPath,
                typeFullName,
                methodName,
                gameDir));
        }
        else
        {
            var searchDirs = gameDir is not null && Directory.Exists(gameDir) ? new[] { Path.GetFullPath(gameDir) } : null;
            foreach (var asmPath in assemblyPaths)
            {
                var scan = HarmonyPatchReader.ReadAssembly(asmPath, modLabel, redirects, searchDirs);
                foreach (var patch in scan.Patches.Where(p => p.Kind == HarmonyPatchKind.Transpiler))
                {
                    if (!string.IsNullOrWhiteSpace(transpiler)
                        && !patch.PatchClassFullName.Contains(transpiler.Trim(), StringComparison.OrdinalIgnoreCase)
                        && !$"{patch.PatchClassFullName}.{patch.PatchMethodName}".Contains(transpiler.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var patchTarget = !string.IsNullOrWhiteSpace(patch.TargetTypeFullName) && !string.IsNullOrWhiteSpace(patch.TargetMethodName)
                        ? $"{patch.TargetTypeFullName}.{patch.TargetMethodName}"
                        : target?.Trim();

                    if (string.IsNullOrWhiteSpace(patchTarget))
                        continue;

                    if (!string.IsNullOrWhiteSpace(target)
                        && !patchTarget.Contains(target.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    dryRunResults.Add(TranspilerMatchService.DryRunTranspiler(
                        handle,
                        patchTarget,
                        patch.AssemblyPath,
                        patch.PatchClassFullName,
                        patch.PatchMethodName,
                        gameDir));
                }
            }

            if (dryRunResults.Count == 0)
                return McpErrors.Fail("transpile_match", "No matching transpiler patches found in mod.", "harmony");
        }

        return SerializeCompact(new
        {
            Ok = dryRunResults.All(r => r.Ok),
            Action = "transpile_match",
            Mode = "dry_run",
            Results = dryRunResults,
            Text = string.Join("\n\n", dryRunResults.Select(TranspilerMatchService.FormatDryRunResult)),
        });
    }

    private static string? ResolveTranspilerAssembly(
        IReadOnlyList<string> assemblyPaths,
        string modLabel,
        string typeFullName,
        string? gameDir,
        AssemblyRedirects redirects)
    {
        if (assemblyPaths.Count == 1)
            return assemblyPaths[0];

        var searchDirs = gameDir is not null && Directory.Exists(gameDir) ? new[] { Path.GetFullPath(gameDir) } : null;
        foreach (var path in assemblyPaths)
        {
            var scan = HarmonyPatchReader.ReadAssembly(path, modLabel, redirects, searchDirs);
            if (scan.Patches.Any(p => string.Equals(p.PatchClassFullName, typeFullName, StringComparison.Ordinal)))
                return path;
        }

        return null;
    }

    private static (string TypeFullName, string MethodName) SplitTranspilerName(string raw)
    {
        var lastDot = raw.LastIndexOf('.');
        if (lastDot > 0 && lastDot < raw.Length - 1)
            return (raw[..lastDot], raw[(lastDot + 1)..]);

        return (raw, "Transpiler");
    }

    private static bool IsDirectDll(string? mod, out string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(mod))
        {
            var trimmed = mod.Trim();
            if (trimmed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
            {
                fullPath = Path.GetFullPath(trimmed);
                return true;
            }
        }

        fullPath = string.Empty;
        return false;
    }

    private string? TryGameDir(SubcoreConfig config)
    {
        try
        {
            return new PathResolver(host, config, new PathOverrides()).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static bool TryParseIlRange(
        string? range,
        out int? startOffset,
        out int? endOffset,
        out int? startIndex,
        out int? endIndex,
        out int? csharpLine,
        out string? error)
    {
        startOffset = null;
        endOffset = null;
        startIndex = null;
        endIndex = null;
        csharpLine = null;
        error = null;

        if (string.IsNullOrWhiteSpace(range))
            return true;

        var trimmed = range.Trim();
        if (trimmed.StartsWith("line:", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) && line > 0)
            {
                csharpLine = line;
                return true;
            }

            error = $"Invalid line range '{range}'. Expected 'line:N'.";
            return false;
        }

        if (trimmed.StartsWith("idx:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed[4..].Split(':');
            if (parts.Length == 2
                && TryParseOptionalInt(parts[0], out startIndex)
                && TryParseOptionalInt(parts[1], out endIndex))
            {
                return true;
            }

            error = $"Invalid index range '{range}'. Expected 'idx:start:end'.";
            return false;
        }

        if (trimmed.Contains(':', StringComparison.Ordinal))
        {
            var parts = trimmed.Split(':');
            if (parts.Length == 2
                && TryParseOptionalOffset(parts[0], out startOffset)
                && TryParseOptionalOffset(parts[1], out endOffset))
            {
                return true;
            }

            error = $"Invalid offset range '{range}'. Expected 'start:end'.";
            return false;
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var plainLine) && plainLine > 0)
        {
            csharpLine = plainLine;
            return true;
        }

        error = $"Invalid range '{range}'. Expected 'line:N', 'N', 'start:end', or 'idx:start:end'.";
        return false;
    }

    private static bool TryParseOptionalInt(string raw, out int? value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            return true;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryParseOptionalOffset(string raw, out int? value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            return true;
        }

        var s = raw.Trim();
        if (s.StartsWith("IL_", StringComparison.OrdinalIgnoreCase))
            s = s[3..];
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            s = s[2..];

        if ((raw.Trim().StartsWith("IL_", StringComparison.OrdinalIgnoreCase) || raw.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
        {
            value = hex;
            return true;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec) && dec >= 0)
        {
            value = dec;
            return true;
        }

        value = null;
        return false;
    }

    private static string SerializeCompact(object value) => JsonSerializer.Serialize(value, CompactJson);
}
