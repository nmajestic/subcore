using System.Text.Json;

namespace Subcore.Link;

public sealed record StateOverviewResult(
    int TicksGame,
    int DaysPassed,
    string DateString,
    string TimeSpeed,
    bool Paused,
    int MapCount,
    LinkGridPoint MapSize,
    string? Biome,
    int ColonistCount,
    int PrisonerCount,
    int AnimalCount,
    int HostileCount,
    float WealthTotal,
    float WealthItems,
    float WealthBuildings,
    float WealthPawns,
    DefLabelSummary? Storyteller,
    DefLabelSummary? Difficulty,
    float ThreatPoints,
    string? ProgramState = null);

public sealed record StatePawnsRequest(
    string? IdText,
    int? IdNumber,
    string Filter,
    string? Kind,
    int Limit);

public sealed record PawnSummaryResult(
    int Id,
    string? Name,
    string? Kind,
    string? Faction,
    LinkGridPoint? Position,
    bool Dead,
    bool Downed,
    float? HealthPct,
    string? CurrentJob,
    float? MoodPct,
    float? FoodPct,
    float? RestPct);

public sealed record PawnSkillInfo(
    string Name,
    int Level,
    string Passion);

public sealed record PawnHediffInfo(
    string? Def,
    string? Part,
    float Severity,
    string? Label);

public sealed record PawnNeedInfo(
    string Def,
    float Level);

public sealed record PawnDetailResult(
    int Id,
    string? Name,
    string? Kind,
    string? Faction,
    LinkGridPoint? Position,
    bool Dead,
    bool Downed,
    float? HealthPct,
    string? CurrentJob,
    float? MoodPct,
    float? FoodPct,
    float? RestPct,
    IReadOnlyList<PawnSkillInfo> Skills,
    CappedListResult<PawnHediffInfo> Hediffs,
    IReadOnlyList<PawnNeedInfo> Needs,
    IReadOnlyList<string?> Equipment,
    IReadOnlyList<string?> Apparel);

public sealed record StateThingsRequest(
    int? Id,
    string? Def,
    int? X,
    int? Z,
    int Radius,
    int Limit);

public sealed record ThingSummaryResult(
    int Id,
    string? Def,
    string? Label,
    int StackCount,
    string? Stuff,
    string? Quality,
    int Hp,
    int MaxHp,
    LinkGridPoint? Position,
    string? Faction);

public sealed record StateThingsListResult(
    int Total,
    long TotalStackCount,
    int LeftOut,
    IReadOnlyList<ThingSummaryResult> Items);

public sealed record StateDefRequest(
    string DefName,
    string? DefType = null,
    string? Field = null);

public sealed record StateDefFieldResult(
    string DefType,
    string DefName,
    string Field,
    object? Value,
    string? ValueType);

public sealed record StateDefSummaryResult(
    string DefType,
    string DefName,
    string? Label,
    string? Description,
    string? ModPackageId,
    ushort ShortHash,
    IReadOnlyDictionary<string, object?> Fields);

public sealed record QueuedIncidentInfo(
    string? Def,
    int FireTick,
    int TicksUntilFire,
    string? Target,
    float? Points);

public sealed record LastFireTickInfo(
    string DefName,
    int LastFireTick,
    int TicksAgo);

public sealed record RecentIncidentInfo(
    string Kind,
    string? DefName,
    string? Label,
    int TicksAgo);

public sealed record StorytellerIncidentCounts(
    int Queued,
    int TrackedIncidentDefs,
    int ArchivedLetters,
    int NumRaidsEnemy,
    int NumThreatBigs);

public sealed record StateStorytellerResult(
    string? StorytellerDef,
    string? StorytellerLabel,
    string? DifficultyDef,
    string? DifficultyLabel,
    float ThreatPoints,
    int TicksGame,
    int DaysPassed,
    CappedListResult<QueuedIncidentInfo> QueuedIncidents,
    CappedListResult<LastFireTickInfo> LastFireTicks,
    CappedListResult<RecentIncidentInfo> RecentIncidents,
    StorytellerIncidentCounts IncidentCounts);

public sealed record StateMessagesRequest(int Limit);

public sealed record GameMessageInfo(
    string Kind,
    string? Label,
    string? Text,
    int? TicksAgo,
    string? DefName);

public static class StateContracts
{
    public const int DefaultLimit = 30;
    public const int DefaultMessagesLimit = 20;
    public const int MaxLimit = 100;

    public static int ClampLimit(int requested, int fallback) =>
        requested <= 0 ? fallback : Math.Min(requested, MaxLimit);

    public static StatePawnsRequest ParsePawns(JsonElement? parameters)
    {
        if (LinkJsonParams.TryGetStringOrInt(parameters, "id", out var idText, out var idNumber))
            return new StatePawnsRequest(idText, idNumber, "colonists", Kind: null, DefaultLimit);

        var filter = (LinkJsonParams.GetString(parameters, "filter") ?? "colonists").Trim().ToLowerInvariant();
        if (filter is not ("colonists" or "prisoners" or "animals" or "hostiles" or "all"))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Invalid pawn filter '{filter}'. Expected: colonists, prisoners, animals, hostiles, or all.");
        }

        var kind = LinkJsonParams.GetString(parameters, "kind");
        var limit = ClampLimit(LinkJsonParams.GetInt(parameters, "limit", DefaultLimit), DefaultLimit);
        return new StatePawnsRequest(IdText: null, IdNumber: null, filter, kind, limit);
    }

    public static StateThingsRequest ParseThings(JsonElement? parameters)
    {
        if (LinkJsonParams.TryGetInt(parameters, "id", out var idNumber))
            return new StateThingsRequest(idNumber, Def: null, X: null, Z: null, Radius: 0, Limit: DefaultLimit);

        var hasX = LinkJsonParams.TryGetInt(parameters, "x", out var x);
        var hasZ = LinkJsonParams.TryGetInt(parameters, "z", out var z);
        if (hasX != hasZ)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                "Both 'x' and 'z' must be provided together.");
        }

        var defName = LinkJsonParams.GetString(parameters, "def");
        var radius = Math.Max(0, LinkJsonParams.GetInt(parameters, "radius", 0));
        var limit = ClampLimit(LinkJsonParams.GetInt(parameters, "limit", DefaultLimit), DefaultLimit);

        return new StateThingsRequest(
            Id: null,
            Def: defName,
            X: hasX ? x : null,
            Z: hasZ ? z : null,
            Radius: radius,
            Limit: limit);
    }

    public static StateDefRequest ParseDef(JsonElement? parameters)
    {
        var defName = LinkJsonParams.GetString(parameters, "def_name");
        if (string.IsNullOrWhiteSpace(defName))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                "Parameter 'def_name' is required.");
        }

        return new StateDefRequest(
            DefName: defName,
            DefType: LinkJsonParams.GetString(parameters, "def_type"),
            Field: LinkJsonParams.GetString(parameters, "field"));
    }

    public static StateMessagesRequest ParseMessages(JsonElement? parameters) =>
        new(ClampLimit(LinkJsonParams.GetInt(parameters, "limit", DefaultMessagesLimit), DefaultMessagesLimit));
}
