using System.Globalization;
using System.Text.Json;

namespace Subcore.Link;

public sealed record SpawnRequest(
    string? Def = null,
    string? Kind = null,
    int Count = 1,
    int? X = null,
    int? Z = null,
    string? Faction = null,
    string? Stuff = null,
    string? Quality = null);

public sealed record SpawnResult(
    bool Ok,
    string Summary,
    IReadOnlyList<int> SpawnedIds,
    int Count,
    LinkGridPoint Position,
    string Def);

public readonly record struct SpawnTargetResolution<TThingDef, TPawnKindDef>(
    TThingDef? ThingDef,
    TPawnKindDef? PawnKindDef)
    where TThingDef : class
    where TPawnKindDef : class;

public sealed record IncidentRequest(
    string Def,
    bool Forced = true,
    double? Points = null,
    string? Faction = null);

public sealed record IncidentResult(
    bool Ok,
    bool Executed,
    string Def,
    float Points,
    string Summary,
    bool Allowed = true,
    string? Reason = null);

public sealed record ActTimeRequest(
    int? Ticks = null,
    double? Days = null,
    string? Speed = null,
    bool? Paused = null);

public sealed record ParsedActTimeRequest(
    int Ticks,
    double Days,
    int TargetTicks,
    bool InstantOnly,
    int? SpeedValue,
    bool? Paused);

public sealed record TimeInstantResult(
    bool Ok,
    string Summary,
    int TicksGame,
    string TimeSpeed,
    bool Paused);

public sealed record TimeAdvanceResult(
    bool Ok,
    string Summary,
    int TicksAdvanced,
    int TicksGame,
    double DaysPassed,
    long ElapsedMs);

public sealed record PawnActionRequest(
    string Action,
    string Target,
    double? Amount = null,
    string? DamageDef = null,
    string? Hediff = null,
    double? Severity = null);

public sealed record PawnActionResult(
    bool Ok,
    string Summary,
    int PawnId,
    string PawnName,
    bool Dead,
    bool Downed,
    float HealthPct);

public sealed record DevActionRequest(
    bool List = false,
    string? Name = null);

public sealed record DevActionListResult(
    bool Ok,
    string Summary,
    IReadOnlyList<string> Actions,
    int Count);

public sealed record DevActionExecResult(
    bool Ok,
    string Summary,
    string ActionName,
    string Category);

public sealed record SaveReloadRequest(
    string SaveName = ActionContracts.DefaultSaveName);

public sealed record SaveReloadResult(
    bool Ok,
    string Summary,
    string SaveName,
    int TicksGame,
    int Colonists);

public static class ActionContracts
{
    public const int TicksPerDay = 60000;
    public const int MinSpawnCount = 1;
    public const int MaxSpawnCount = 100;
    public const int MaxListedDebugActions = 50;
    public const string DefaultSaveName = "subcore_roundtrip";
    public const double DefaultPawnDamageAmount = 10.0;
    public const string DefaultPawnDamageDef = "Blunt";

    private static readonly string[] ValidTimeSpeedNames =
    [
        "Paused",
        "Normal",
        "Fast",
        "Superfast",
        "Ultrafast",
    ];

    public static SpawnRequest ParseSpawn(JsonElement? parameters)
    {
        var defName = LinkJsonParams.GetString(parameters, "def");
        var kindName = LinkJsonParams.GetString(parameters, "kind");

        if (string.IsNullOrWhiteSpace(defName) && string.IsNullOrWhiteSpace(kindName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'def' or 'kind' is required.");

        var count = Math.Clamp(LinkJsonParams.GetInt(parameters, "count", 1), MinSpawnCount, MaxSpawnCount);

        var hasX = LinkJsonParams.TryGetInt(parameters, "x", out var x);
        var hasZ = LinkJsonParams.TryGetInt(parameters, "z", out var z);
        if (hasX != hasZ)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                "Both 'x' and 'z' must be provided when specifying coordinates.");
        }

        return new SpawnRequest(
            Def: defName,
            Kind: kindName,
            Count: count,
            X: hasX ? x : null,
            Z: hasZ ? z : null,
            Faction: LinkJsonParams.GetString(parameters, "faction"),
            Stuff: LinkJsonParams.GetString(parameters, "stuff"),
            Quality: LinkJsonParams.GetString(parameters, "quality"));
    }

    public static SpawnTargetResolution<TThingDef, TPawnKindDef> ResolveSpawnTarget<TThingDef, TPawnKindDef>(
        SpawnRequest req,
        Func<string, TThingDef?> findThingDef,
        Func<TThingDef, bool> isRaceThingDef,
        Func<string, TPawnKindDef?> findPawnKindDef,
        Func<TPawnKindDef, TThingDef?> getPawnKindRace,
        Func<IEnumerable<TPawnKindDef>> getAllPawnKindDefs)
        where TThingDef : class
        where TPawnKindDef : class
    {
        if (!string.IsNullOrWhiteSpace(req.Kind))
        {
            var explicitKind = findPawnKindDef(req.Kind)
                ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unknown PawnKindDef '{req.Kind}'.");
            return new SpawnTargetResolution<TThingDef, TPawnKindDef>(null, explicitKind);
        }

        var defName = req.Def;
        if (string.IsNullOrWhiteSpace(defName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'def' or 'kind' is required.");

        var thingDef = findThingDef(defName);
        if (thingDef is not null)
        {
            if (isRaceThingDef(thingDef))
            {
                var sameNameKind = findPawnKindDef(defName);
                if (sameNameKind is not null
                    && EqualityComparer<TThingDef>.Default.Equals(getPawnKindRace(sameNameKind), thingDef))
                {
                    return new SpawnTargetResolution<TThingDef, TPawnKindDef>(null, sameNameKind);
                }

                var matchingRaceKind = getAllPawnKindDefs()
                    .FirstOrDefault(k => EqualityComparer<TThingDef>.Default.Equals(getPawnKindRace(k), thingDef));
                if (matchingRaceKind is not null)
                    return new SpawnTargetResolution<TThingDef, TPawnKindDef>(null, matchingRaceKind);

                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"ThingDef '{defName}' is a race, but no PawnKindDef with that race was found.");
            }

            return new SpawnTargetResolution<TThingDef, TPawnKindDef>(thingDef, null);
        }

        var pawnKind = findPawnKindDef(defName)
            ?? throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Unknown ThingDef or PawnKindDef '{defName}'.");
        return new SpawnTargetResolution<TThingDef, TPawnKindDef>(null, pawnKind);
    }

    public static SpawnResult BuildSpawnResult(
        string defName,
        int count,
        IReadOnlyList<int> spawnedIds,
        int x,
        int z) =>
        new(
            Ok: true,
            Summary: string.Format(CultureInfo.InvariantCulture, "Spawned {0}x {1} at ({2}, {3})", count, defName, x, z),
            SpawnedIds: spawnedIds,
            Count: count,
            Position: new LinkGridPoint(x, z),
            Def: defName);

    public static IncidentRequest ParseIncident(JsonElement? parameters)
    {
        var defName = LinkJsonParams.GetString(parameters, "def");
        if (string.IsNullOrWhiteSpace(defName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'def' is required.");

        var forced = LinkJsonParams.GetBool(parameters, "forced", defaultValue: true);
        double? points = LinkJsonParams.TryGetDouble(parameters, "points", out var parsedPoints)
            ? parsedPoints
            : null;
        var faction = LinkJsonParams.GetString(parameters, "faction");

        return new IncidentRequest(defName, forced, points, faction);
    }

    public static IncidentResult ExecuteIncident(
        IncidentRequest req,
        string resolvedDefName,
        float resolvedPoints,
        Func<bool> canFireNow,
        Func<bool> tryExecute)
    {
        if (!req.Forced && !canFireNow())
            return BuildIncidentNotAllowedResult(resolvedDefName, resolvedPoints);

        var executed = tryExecute();
        return BuildIncidentResult(resolvedDefName, executed, resolvedPoints);
    }

    public static IncidentResult BuildIncidentNotAllowedResult(string defName, float points)
    {
        const string reason = "Normal incident conditions were not met (CanFireNow returned false).";
        return new IncidentResult(
            Ok: true,
            Executed: false,
            Def: defName,
            Points: points,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Incident {0} is not allowed under current conditions (points={1:F0}); not executed.",
                defName,
                points),
            Allowed: false,
            Reason: reason);
    }

    public static IncidentResult BuildIncidentResult(
        string defName,
        bool executed,
        float points,
        bool allowed = true,
        string? reason = null) =>
        new(
            Ok: true,
            Executed: executed,
            Def: defName,
            Points: points,
            Summary: executed
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "Triggered incident {0} (points={1:F0}): executed=True",
                    defName,
                    points)
                : string.Format(
                    CultureInfo.InvariantCulture,
                    "Incident {0} did not execute (points={1:F0}): executed=False",
                    defName,
                    points),
            Allowed: allowed,
            Reason: reason);

    public static ParsedActTimeRequest ParseTime(JsonElement? parameters)
    {
        var ticks = LinkJsonParams.GetInt(parameters, "ticks", 0);
        var days = LinkJsonParams.GetDouble(parameters, "days", 0.0);

        if (ticks < 0 || days < 0)
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameters 'ticks' and 'days' must be non-negative.");

        var targetTicks = ticks + (int)Math.Round(days * TicksPerDay);
        var instantOnly = targetTicks <= 0;

        int? speedValue = null;
        if (instantOnly && TryParseSpeed(parameters, out var parsedSpeed))
            speedValue = parsedSpeed;

        bool? paused = LinkJsonParams.TryGetBool(parameters, "paused", out var parsedPaused)
            ? parsedPaused
            : null;

        return new ParsedActTimeRequest(ticks, days, targetTicks, instantOnly, speedValue, paused);
    }

    public static bool TryParseSpeed(JsonElement? parameters, out int speed)
    {
        speed = 1;
        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("speed", out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Null)
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var numSpeed))
        {
            if (numSpeed is < 0 or > 4)
                throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid numeric time speed '{numSpeed}' (expected 0..4).");

            speed = numSpeed;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString()?.Trim();
            if (int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedNum))
            {
                if (parsedNum is < 0 or > 4)
                    throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid time speed '{str}' (expected 0..4).");

                speed = parsedNum;
                return true;
            }

            for (var i = 0; i < ValidTimeSpeedNames.Length; i++)
            {
                if (string.Equals(ValidTimeSpeedNames[i], str, StringComparison.OrdinalIgnoreCase))
                {
                    speed = i;
                    return true;
                }
            }

            throw new LinkTransportException(LinkErrorCodes.InvalidParams, $"Invalid time speed '{str}'.");
        }

        throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'speed' must be a string or integer 0..4.");
    }

    public static TimeInstantResult BuildTimeInstantResult(int ticksGame, string timeSpeed, bool paused) =>
        new(
            Ok: true,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Time speed={0}, paused={1}, ticks_game={2}",
                timeSpeed,
                paused,
                ticksGame),
            TicksGame: ticksGame,
            TimeSpeed: timeSpeed,
            Paused: paused);

    public static TimeAdvanceResult BuildTimeAdvanceResult(int ticksAdvanced, int ticksGame, long elapsedMs)
    {
        var daysPassed = ticksAdvanced / (double)TicksPerDay;
        return new TimeAdvanceResult(
            Ok: true,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Advanced {0} tick(s) ({1:F2}d) to tick {2} in {3}ms",
                ticksAdvanced,
                daysPassed,
                ticksGame,
                elapsedMs),
            TicksAdvanced: ticksAdvanced,
            TicksGame: ticksGame,
            DaysPassed: daysPassed,
            ElapsedMs: elapsedMs);
    }

    public static PawnActionRequest ParsePawn(JsonElement? parameters)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } obj)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Null)
                    continue;

                if (prop.Name is not ("action" or "target" or "amount" or "damage_def" or "hediff" or "severity"))
                {
                    throw new LinkTransportException(
                        LinkErrorCodes.InvalidParams,
                        $"Unknown pawn parameter '{prop.Name}'.");
                }
            }
        }

        var action = LinkJsonParams.GetString(parameters, "action");
        var target = LinkJsonParams.GetString(parameters, "target");
        var hediff = LinkJsonParams.GetString(parameters, "hediff");
        var damageDef = LinkJsonParams.GetString(parameters, "damage_def");

        double? amount = null;
        if (TryGetNonNullProperty(parameters, "amount", out var amountProp))
        {
            if (amountProp.ValueKind != JsonValueKind.Number || !amountProp.TryGetDouble(out var parsedAmount))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    "Parameter 'amount' must be a finite number greater than 0.");
            }

            amount = parsedAmount;
        }

        double? severity = null;
        if (TryGetNonNullProperty(parameters, "severity", out var severityProp))
        {
            if (severityProp.ValueKind != JsonValueKind.Number || !severityProp.TryGetDouble(out var parsedSeverity))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    "Parameter 'severity' must be a finite number greater than 0.");
            }

            severity = parsedSeverity;
        }

        return ValidatePawnAction(action, target, amount, damageDef, hediff, severity);
    }

    public static PawnActionRequest ValidatePawnAction(
        string? action,
        string? target,
        double? amount = null,
        string? damageDef = null,
        string? hediff = null,
        double? severity = null)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'target' is required.");

        if (string.IsNullOrWhiteSpace(action))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'action' is required.");

        var normalizedAction = action.Trim().ToLowerInvariant();
        if (normalizedAction is not ("damage" or "heal" or "kill" or "add_hediff" or "remove_hediff" or "draft" or "undraft"))
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Unknown pawn action '{action}'. Expected damage, heal, kill, add_hediff, remove_hediff, draft, or undraft.");
        }

        if (normalizedAction is "add_hediff" or "remove_hediff")
        {
            if (string.IsNullOrWhiteSpace(hediff))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Parameter 'hediff' is required for '{normalizedAction}'.");
            }
        }
        else if (hediff is not null)
        {
            throw new LinkTransportException(
                LinkErrorCodes.InvalidParams,
                $"Parameter 'hediff' is only valid for 'add_hediff' or 'remove_hediff', not '{normalizedAction}'.");
        }

        if (severity.HasValue)
        {
            if (normalizedAction != "add_hediff")
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Parameter 'severity' is only valid for 'add_hediff', not '{normalizedAction}'.");
            }

            if (!double.IsFinite(severity.Value) || severity.Value <= 0.0 || !float.IsFinite((float)severity.Value))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    "Parameter 'severity' must be a finite number greater than 0.");
            }
        }

        if (normalizedAction != "damage")
        {
            if (amount.HasValue)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Parameter 'amount' is only valid for 'damage', not '{normalizedAction}'.");
            }

            if (damageDef is not null)
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    $"Parameter 'damage_def' is only valid for 'damage', not '{normalizedAction}'.");
            }
        }
        else
        {
            if (amount.HasValue && (!double.IsFinite(amount.Value) || amount.Value <= 0.0 || !float.IsFinite((float)amount.Value)))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    "Parameter 'amount' must be a finite number greater than 0.");
            }

            if (damageDef is not null && string.IsNullOrWhiteSpace(damageDef))
            {
                throw new LinkTransportException(
                    LinkErrorCodes.InvalidParams,
                    "Parameter 'damage_def' cannot be empty.");
            }
        }

        return new PawnActionRequest(
            Action: normalizedAction,
            Target: target.Trim(),
            Amount: normalizedAction == "damage" ? (amount ?? DefaultPawnDamageAmount) : null,
            DamageDef: normalizedAction == "damage" ? (damageDef?.Trim() ?? DefaultPawnDamageDef) : null,
            Hediff: hediff?.Trim(),
            Severity: severity);
    }

    private static bool TryGetNonNullProperty(JsonElement? parameters, string name, out JsonElement value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(name, out value)
            && value.ValueKind != JsonValueKind.Null)
        {
            return true;
        }

        value = default;
        return false;
    }

    public static PawnActionResult BuildPawnResult(
        string summary,
        int pawnId,
        string pawnName,
        bool dead,
        bool downed,
        float healthPct) =>
        new(
            Ok: true,
            Summary: summary,
            PawnId: pawnId,
            PawnName: pawnName,
            Dead: dead,
            Downed: downed,
            HealthPct: healthPct);

    public static DevActionRequest ParseDevAction(JsonElement? parameters)
    {
        var listOnly = LinkJsonParams.GetBool(parameters, "list", defaultValue: false);
        var name = LinkJsonParams.GetString(parameters, "name");

        if (!listOnly && string.IsNullOrWhiteSpace(name))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'name' is required.");

        return new DevActionRequest(listOnly, name);
    }

    public static DevActionListResult BuildDevActionListResult(IReadOnlyList<string> actions, string? query) =>
        new(
            Ok: true,
            Summary: $"Listed {actions.Count} debug action(s)" + (string.IsNullOrWhiteSpace(query) ? string.Empty : $" matching '{query}'"),
            Actions: actions,
            Count: actions.Count);

    public static DevActionExecResult BuildDevActionExecResult(string fullName, string actionName, string category) =>
        new(
            Ok: true,
            Summary: $"Executed debug action '{fullName}'",
            ActionName: actionName,
            Category: category);

    public static SaveReloadRequest ParseSaveReload(JsonElement? parameters)
    {
        var saveName = LinkJsonParams.GetString(parameters, "save_name") ?? DefaultSaveName;
        if (string.IsNullOrWhiteSpace(saveName))
            throw new LinkTransportException(LinkErrorCodes.InvalidParams, "Parameter 'save_name' cannot be empty.");

        return new SaveReloadRequest(saveName);
    }

    public static SaveReloadResult BuildSaveReloadResult(string saveName, int ticksGame, int colonists) =>
        new(
            Ok: true,
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "Saved and reloaded '{0}' (ticks={1}, colonists={2})",
                saveName,
                ticksGame,
                colonists),
            SaveName: saveName,
            TicksGame: ticksGame,
            Colonists: colonists);
}
