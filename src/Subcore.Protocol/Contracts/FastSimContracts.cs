using System.Globalization;
using System.Text.Json;

namespace Subcore.Link;

public sealed record SimSetupRequest(
    string? Seed = null,
    string? Storyteller = null,
    string? Difficulty = null,
    bool ClearWeather = true,
    bool MuteAudio = true);

public sealed record SimSetupResponse(
    bool Ok,
    string Seed,
    int SeedHash,
    string? Storyteller,
    string? Difficulty,
    int TicksGame,
    LinkGridPoint? MapSize,
    string Summary);

public sealed record SimAdvanceRequest(
    int? Ticks = null,
    double? Days = null,
    string? Seed = null,
    bool StorytellerOnly = false,
    bool ExecuteIncidents = false,
    int SliceMs = FastSimContracts.DefaultSliceMs,
    int MaxWallSeconds = FastSimContracts.DefaultMaxWallSeconds);

public sealed record ParsedSimAdvanceRequest(
    int TicksRequested,
    string? Seed,
    bool StorytellerOnly,
    bool ExecuteIncidents,
    int SliceMs,
    int MaxWallSeconds);

public sealed record SimAdvanceResponse(
    bool Ok,
    string Mode,
    string? Seed,
    int TicksRequested,
    int TicksAdvanced,
    double DaysAdvanced,
    int TicksGame,
    double WallSeconds,
    double MeanTps,
    double MinTps,
    bool TimedOut,
    IReadOnlyDictionary<string, int> IncidentCounts,
    int TotalIncidents,
    string Summary);

public static class FastSimContracts
{
    public const int TicksPerDay = 60000;
    public const int DefaultSliceMs = 25;
    public const int MinSliceMs = 5;
    public const int MaxSliceMs = 80;
    public const int DefaultMaxWallSeconds = 180;

    public static SimSetupRequest ParseSetup(JsonElement? parameters) =>
        new(
            Seed: LinkJsonParams.GetString(parameters, "seed"),
            Storyteller: LinkJsonParams.GetString(parameters, "storyteller"),
            Difficulty: LinkJsonParams.GetString(parameters, "difficulty"),
            ClearWeather: LinkJsonParams.GetBool(parameters, "clear_weather", defaultValue: true),
            MuteAudio: LinkJsonParams.GetBool(parameters, "mute_audio", defaultValue: true));

    public static SimSetupResponse BuildSetupResponse(
        string seed,
        int seedHash,
        string? storyteller,
        string? difficulty,
        int ticksGame,
        LinkGridPoint? mapSize,
        bool clearWeather,
        bool muteAudio) =>
        new(
            Ok: true,
            Seed: seed,
            SeedHash: seedHash,
            Storyteller: storyteller,
            Difficulty: difficulty,
            TicksGame: ticksGame,
            MapSize: mapSize,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Setup seed='{0}' (hash={1}), storyteller={2}, difficulty={3}, clear_weather={4}, mute_audio={5}.",
                seed,
                seedHash,
                storyteller ?? "none",
                difficulty ?? "none",
                clearWeather,
                muteAudio));

    public static ParsedSimAdvanceRequest ParseAdvance(JsonElement? parameters)
    {
        var ticks = LinkJsonParams.GetInt(parameters, "ticks", 0);
        var days = LinkJsonParams.GetDouble(parameters, "days", 0);
        if (ticks <= 0 && days > 0)
        {
            var computed = Math.Round(days * TicksPerDay);
            if (computed > int.MaxValue)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Requested days ({days}) exceeds maximum supported ticks.");
            }

            ticks = (int)computed;
        }

        if (ticks <= 0)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                "Either 'ticks' (> 0) or 'days' (> 0) must be greater than zero.");
        }

        var storytellerOnly = LinkJsonParams.GetBool(parameters, "storyteller_only", defaultValue: false);
        var executeIncidents = LinkJsonParams.GetBool(parameters, "execute_incidents", defaultValue: false);
        var sliceMs = Math.Clamp(LinkJsonParams.GetInt(parameters, "slice_ms", DefaultSliceMs), MinSliceMs, MaxSliceMs);
        var maxWallSeconds = Math.Max(1, LinkJsonParams.GetInt(parameters, "max_wall_seconds", DefaultMaxWallSeconds));

        var rawSeed = LinkJsonParams.GetString(parameters, "seed");
        var seed = string.IsNullOrWhiteSpace(rawSeed) ? null : rawSeed;

        return new ParsedSimAdvanceRequest(ticks, seed, storytellerOnly, executeIncidents, sliceMs, maxWallSeconds);
    }

    public static SimAdvanceResponse BuildAdvanceResponse(
        bool storytellerOnly,
        string? seed,
        int ticksRequested,
        int ticksAdvanced,
        int ticksGame,
        double rawWallSeconds,
        double? observedMinTps,
        bool timedOut,
        IReadOnlyDictionary<string, int> incidentCounts)
    {
        var wallSeconds = Math.Max(rawWallSeconds, 0.0001);
        var meanTps = ticksAdvanced / wallSeconds;
        var minTps = observedMinTps ?? meanTps;
        var totalIncidents = 0;
        foreach (var count in incidentCounts.Values)
            totalIncidents += count;

        var daysAdvanced = (double)ticksAdvanced / TicksPerDay;
        var mode = storytellerOnly ? "storyteller_only" : "full";

        return new SimAdvanceResponse(
            Ok: true,
            Mode: mode,
            Seed: seed,
            TicksRequested: ticksRequested,
            TicksAdvanced: ticksAdvanced,
            DaysAdvanced: Math.Round(daysAdvanced, 4),
            TicksGame: ticksGame,
            WallSeconds: Math.Round(wallSeconds, 4),
            MeanTps: Math.Round(meanTps, 2),
            MinTps: Math.Round(minTps, 2),
            TimedOut: timedOut,
            IncidentCounts: incidentCounts,
            TotalIncidents: totalIncidents,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Advanced {0} ticks ({1:F2} days) in {2:F2}s ({3}, mean {4:F0} TPS, {5} incidents{6}).",
                ticksAdvanced,
                daysAdvanced,
                wallSeconds,
                mode,
                meanTps,
                totalIncidents,
                timedOut ? ", TIMED OUT" : string.Empty));
    }
}
