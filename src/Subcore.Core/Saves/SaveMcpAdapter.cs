using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Subcore.Core.Configuration;

namespace Subcore.Core.Saves;

/// <summary>
/// Compact MCP-ready adapter over <see cref="SaveInspector"/> and <see cref="SaveReplayService"/>
/// so MCP tool actions can delegate in a single call while staying strictly under the 4 KB summary budget.
/// </summary>
public static class SaveMcpAdapter
{
    public static JsonSerializerOptions CompactJsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>
    /// Streams and inspects a RimWorld <c>.rws</c> file, returning a compact (&lt; 4 KB) JSON string.
    /// </summary>
    public static string InspectJson(
        string savePath,
        string? mod = null,
        int? limit = null,
        string? gameDir = null)
    {
        var report = SaveInspector.Inspect(
            savePath,
            new SaveInspectOptions
            {
                ModFilter = string.IsNullOrWhiteSpace(mod) ? null : mod,
                Limit = limit is > 0 ? limit.Value : SaveInspectOptions.DefaultLimit,
                GameDir = string.IsNullOrWhiteSpace(gameDir) ? null : gameDir,
                // Reserve ~220 B for untrusted_data_notice envelope so total JSON stays < 4 KB.
                MaxJsonBytes = 3600,
            });

        return JsonSerializer.Serialize(
            new
            {
                report.Ok,
                UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
                report.SavePath,
                report.FileSizeBytes,
                report.GameVersion,
                report.TotalModCount,
                report.Mods,
                report.MissingLocalMods,
                report.MissingDefs,
                report.BrokenScribeRefs,
                report.OrphanedNodes,
                report.ModFilteredCount,
                report.ModFilter,
                report.Warnings,
                report.Truncated,
                report.LeftOut,
            },
            CompactJsonOptions);
    }

    /// <summary>
    /// Prepares and optionally executes an isolated <c>.rws</c> replay, returning a compact JSON string.
    /// </summary>
    public static async Task<string> ReplayJsonAsync(
        HostEnvironment host,
        PathResolver paths,
        string savePath,
        string? profile = null,
        int ticks = 0,
        int? timeoutSeconds = null,
        bool dryRun = false,
        ISaveReplayLauncher? launcher = null,
        CancellationToken ct = default)
    {
        var service = new SaveReplayService(host, paths, launcher);
        var report = await service.ReplayAsync(
            savePath,
            new SaveReplayOptions
            {
                Profile = string.IsNullOrWhiteSpace(profile) ? SaveReplayOptions.DefaultProfile : profile,
                Ticks = ticks,
                Timeout = timeoutSeconds is > 0 ? TimeSpan.FromSeconds(timeoutSeconds.Value) : TimeSpan.FromMinutes(3),
                DryRun = dryRun,
            },
            ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(
            new
            {
                report.Ok,
                UntrustedDataNotice = ProjectsBoundary.UntrustedDataNotice,
                report.SavePath,
                report.ProfileName,
                report.ProfileRoot,
                report.CopiedSavePath,
                report.SaveName,
                report.DryRun,
                report.ActiveMods,
                report.MissingLocalMods,
                report.LaunchArgs,
                report.TicksRequested,
                report.TicksAdvanced,
                report.RunState,
                report.ErrorCount,
                report.WarningCount,
                report.Errors,
                report.Warnings,
                report.LeftOutCount,
                report.ReplayWarnings,
                report.Error,
            },
            CompactJsonOptions);
    }
}
