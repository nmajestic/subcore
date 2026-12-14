using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using LudeonTK;
using RimWorld;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>Auto-discovered Link RPC handlers for live game actions (spawning, incidents, time, pawns, dev actions, save/reload).</summary>
internal sealed class ActionCommandModule : ILinkCommandModule
{
    private const double MultiTickFrameBudgetMs = 12.0;
    private const int TicksPerDay = 60000;
    private const int MaxListedDebugActions = 50;

    private static readonly Lazy<IReadOnlyList<DebugActionEntry>> CachedDebugActions = new(DiscoverDebugActions);

    public void Register(LinkCommandRegistry registry)
    {
        registry.Register(LinkMethods.ActSpawn, HandleSpawn, requiresPlaying: true);
        registry.Register(LinkMethods.ActIncident, HandleIncident, requiresPlaying: true);
        registry.RegisterMultiTick(LinkMethods.ActTime, ctx => new TimeOperation(ctx), requiresPlaying: true);
        registry.Register(LinkMethods.ActPawn, HandlePawn, requiresPlaying: true);
        registry.Register(LinkMethods.ActDevAction, HandleDevAction, requiresPlaying: true);
        registry.RegisterMultiTick(LinkMethods.ActSaveReload, ctx => new SaveReloadOperation(ctx), requiresPlaying: true);
    }

    private static object HandleSpawn(LinkCommandContext ctx)
    {
        var map = RequireCurrentMap();
        var defName = ctx.GetString("def");
        var kindName = ctx.GetString("kind");

        if (string.IsNullOrWhiteSpace(defName) && string.IsNullOrWhiteSpace(kindName))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'def' or 'kind' is required.");

        var count = Math.Clamp(ctx.GetInt("count", 1), 1, 100);
        var cell = ResolveSpawnCell(ctx, map);

        PawnKindDef? pawnKind = null;
        ThingDef? thingDef = null;

        if (!string.IsNullOrWhiteSpace(kindName))
        {
            pawnKind = DefDatabase<PawnKindDef>.GetNamedSilentFail(kindName)
                ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown PawnKindDef '{kindName}'.");
        }
        else
        {
            thingDef = DefDatabase<ThingDef>.GetNamedSilentFail(defName!);
            if (thingDef is null)
            {
                pawnKind = DefDatabase<PawnKindDef>.GetNamedSilentFail(defName!)
                    ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown ThingDef or PawnKindDef '{defName}'.");
            }
        }

        try
        {
            if (pawnKind is not null)
                return SpawnPawns(ctx, map, cell, pawnKind, count);

            return SpawnThings(ctx, map, cell, thingDef!, count);
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Failed to spawn '{kindName ?? defName}': {ex.Message}");
        }
    }

    private static object SpawnPawns(LinkCommandContext ctx, Map map, IntVec3 cell, PawnKindDef pawnKind, int count)
    {
        var faction = ResolveFaction(ctx.GetString("faction"), pawnKind);
        var spawnedIds = new List<int>(count);

        for (var i = 0; i < count; i++)
        {
            var spawnCell = i == 0 ? cell : FindNearbyStandableCell(map, cell);
            var pawn = PawnGenerator.GeneratePawn(pawnKind, faction);
            GenSpawn.Spawn(pawn, spawnCell, map, WipeMode.Vanish);
            spawnedIds.Add(pawn.thingIDNumber);
        }

        return new
        {
            ok = true,
            summary = $"Spawned {spawnedIds.Count}x {pawnKind.defName} at ({cell.x}, {cell.z})",
            spawned_ids = spawnedIds,
            count = spawnedIds.Count,
            position = new { x = cell.x, z = cell.z },
            def = pawnKind.defName,
        };
    }

    private static object SpawnThings(LinkCommandContext ctx, Map map, IntVec3 cell, ThingDef thingDef, int count)
    {
        var stuffName = ctx.GetString("stuff");
        ThingDef? stuffDef = null;

        if (!string.IsNullOrWhiteSpace(stuffName))
        {
            stuffDef = DefDatabase<ThingDef>.GetNamedSilentFail(stuffName)
                ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown stuff ThingDef '{stuffName}'.");
        }
        else if (thingDef.MadeFromStuff)
        {
            stuffDef = GenStuff.DefaultStuffFor(thingDef);
        }

        QualityCategory? quality = null;
        var qualityName = ctx.GetString("quality");
        if (!string.IsNullOrWhiteSpace(qualityName))
        {
            if (!Enum.TryParse<QualityCategory>(qualityName, ignoreCase: true, out var parsedQuality))
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid quality '{qualityName}'.");
            quality = parsedQuality;
        }

        var spawnedIds = new List<int>();
        var remaining = count;
        var maxStack = Math.Max(1, thingDef.stackLimit);

        while (remaining > 0)
        {
            var batchCount = Math.Min(remaining, maxStack);
            var thing = ThingMaker.MakeThing(thingDef, stuffDef);
            thing.stackCount = batchCount;

            if (quality is { } q && thing.TryGetComp<CompQuality>() is { } compQuality)
                compQuality.SetQuality(q, ArtGenerationContext.Colony);

            if (GenPlace.TryPlaceThing(thing, cell, map, ThingPlaceMode.Near, out var placedThing))
            {
                spawnedIds.Add(placedThing.thingIDNumber);
            }
            else
            {
                var spawned = GenSpawn.Spawn(thing, cell, map, WipeMode.Vanish);
                spawnedIds.Add(spawned.thingIDNumber);
            }

            remaining -= batchCount;
        }

        return new
        {
            ok = true,
            summary = $"Spawned {count}x {thingDef.defName} at ({cell.x}, {cell.z})",
            spawned_ids = spawnedIds,
            count,
            position = new { x = cell.x, z = cell.z },
            def = thingDef.defName,
        };
    }

    private static object HandleIncident(LinkCommandContext ctx)
    {
        var map = RequireCurrentMap();
        var defName = ctx.GetString("def");
        if (string.IsNullOrWhiteSpace(defName))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'def' is required.");

        var incidentDef = DefDatabase<IncidentDef>.GetNamedSilentFail(defName)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown IncidentDef '{defName}'.");

        var forced = ctx.GetBool("forced", defaultValue: true);
        var factionName = ctx.GetString("faction");

        try
        {
            var parms = StorytellerUtility.DefaultParmsNow(incidentDef.category, map);
            parms.forced = forced;

            if (TryGetDouble(ctx, "points", out var points))
                parms.points = (float)points;
            else if (parms.points <= 0f)
                parms.points = StorytellerUtility.DefaultThreatPointsNow(map);

            if (!string.IsNullOrWhiteSpace(factionName))
                parms.faction = ResolveFaction(factionName, null)
                    ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown Faction '{factionName}'.");

            var executed = incidentDef.Worker.TryExecute(parms);
            return new
            {
                ok = true,
                executed,
                def = incidentDef.defName,
                points = parms.points,
                summary = $"Triggered incident {incidentDef.defName} (points={parms.points:F0}): executed={executed}",
            };
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Failed to execute incident '{defName}': {ex.Message}");
        }
    }

    private static object HandlePawn(LinkCommandContext ctx)
    {
        var map = RequireCurrentMap();
        var action = ctx.GetString("action");
        var target = ctx.GetString("target");

        if (string.IsNullOrWhiteSpace(action))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'action' is required.");

        if (string.IsNullOrWhiteSpace(target))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'target' is required.");

        var pawn = FindTargetPawn(map, target)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Pawn '{target}' not found.");

        var normalizedAction = action.Trim().ToLowerInvariant();
        string actionSummary;

        try
        {
            switch (normalizedAction)
            {
                case "damage":
                    {
                        var amount = (float)ctx.GetDouble("amount", 10.0);
                        var dmgName = ctx.GetString("damage_def") ?? "Blunt";
                        var dmgDef = DefDatabase<DamageDef>.GetNamedSilentFail(dmgName)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown DamageDef '{dmgName}'.");

                        pawn.TakeDamage(new DamageInfo(dmgDef, amount));
                        actionSummary = $"Applied {amount:F1} {dmgDef.defName} damage to {pawn.LabelShortCap}";
                        break;
                    }
                case "heal":
                    {
                        HealthUtility.HealNonPermanentInjuriesAndRestoreLegs(pawn);
                        actionSummary = $"Healed {pawn.LabelShortCap}";
                        break;
                    }
                case "kill":
                    {
                        if (!pawn.Dead)
                            pawn.Kill(null);
                        actionSummary = $"Killed {pawn.LabelShortCap}";
                        break;
                    }
                case "add_hediff":
                    {
                        var hediffName = ctx.GetString("hediff");
                        if (string.IsNullOrWhiteSpace(hediffName))
                            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'hediff' is required for 'add_hediff'.");

                        var hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(hediffName)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown HediffDef '{hediffName}'.");

                        pawn.health.AddHediff(hediffDef);
                        actionSummary = $"Added hediff {hediffDef.defName} to {pawn.LabelShortCap}";
                        break;
                    }
                case "remove_hediff":
                    {
                        var hediffName = ctx.GetString("hediff");
                        if (string.IsNullOrWhiteSpace(hediffName))
                            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'hediff' is required for 'remove_hediff'.");

                        var hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(hediffName)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown HediffDef '{hediffName}'.");

                        var existing = pawn.health.hediffSet.GetFirstHediffOfDef(hediffDef);
                        if (existing is not null)
                        {
                            pawn.health.RemoveHediff(existing);
                            actionSummary = $"Removed hediff {hediffDef.defName} from {pawn.LabelShortCap}";
                        }
                        else
                        {
                            actionSummary = $"Hediff {hediffDef.defName} was not present on {pawn.LabelShortCap}";
                        }

                        break;
                    }
                default:
                    throw new LinkCommandException(
                        LinkErrorCodes.InvalidParams,
                        $"Unknown pawn action '{action}'. Expected damage, heal, kill, add_hediff, or remove_hediff.");
            }
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Pawn action '{action}' failed: {ex.Message}");
        }

        return new
        {
            ok = true,
            summary = actionSummary,
            pawn_id = pawn.thingIDNumber,
            pawn_name = pawn.LabelShortCap,
            dead = pawn.Dead,
            downed = pawn.Downed,
            health_pct = pawn.health?.summaryHealth?.SummaryHealthPercent ?? 0f,
        };
    }

    private static object HandleDevAction(LinkCommandContext ctx)
    {
        var listOnly = ctx.GetBool("list", defaultValue: false);
        var query = ctx.GetString("name");

        var allActions = CachedDebugActions.Value;

        if (listOnly)
        {
            var matches = string.IsNullOrWhiteSpace(query)
                ? allActions.Take(MaxListedDebugActions).ToList()
                : allActions.Where(a => a.MatchesSubstring(query)).Take(MaxListedDebugActions).ToList();

            return new
            {
                ok = true,
                summary = $"Listed {matches.Count} debug action(s)" + (string.IsNullOrWhiteSpace(query) ? string.Empty : $" matching '{query}'"),
                actions = matches.Select(a => a.FullName).ToArray(),
                count = matches.Count,
            };
        }

        if (string.IsNullOrWhiteSpace(query))
            throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'name' is required.");

        var entry = FindDebugAction(allActions, query)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"No parameterless [DebugAction] matching '{query}' was found.");

        try
        {
            entry.Method.Invoke(null, null);
        }
        catch (TargetInvocationException ex)
        {
            var inner = ex.InnerException ?? ex;
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Debug action '{entry.FullName}' threw: {inner.Message}");
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Failed to invoke debug action '{entry.FullName}': {ex.Message}");
        }

        return new
        {
            ok = true,
            summary = $"Executed debug action '{entry.FullName}'",
            action_name = entry.Name,
            category = entry.Category,
        };
    }

    private sealed class TimeOperation : ILinkMultiTickOperation
    {
        private readonly LinkCommandContext _ctx;
        private readonly int _targetTicks;
        private readonly bool _instantOnly;
        private readonly Stopwatch _totalElapsed = Stopwatch.StartNew();
        private int _ticksAdvanced;

        public TimeOperation(LinkCommandContext ctx)
        {
            _ctx = ctx;
            var ticks = ctx.GetInt("ticks", 0);
            var days = ctx.GetDouble("days", 0.0);

            if (ticks < 0 || days < 0)
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameters 'ticks' and 'days' must be non-negative.");

            _targetTicks = ticks + (int)Math.Round(days * TicksPerDay);
            _instantOnly = _targetTicks <= 0;
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            var tickManager = RequireTickManager();

            if (_instantOnly)
            {
                ApplySpeedAndPause(tickManager);
                result = new
                {
                    ok = true,
                    summary = $"Time speed={tickManager.CurTimeSpeed}, paused={tickManager.Paused}, ticks_game={tickManager.TicksGame}",
                    ticks_game = tickManager.TicksGame,
                    time_speed = tickManager.CurTimeSpeed.ToString(),
                    paused = tickManager.Paused,
                };
                return true;
            }

            try
            {
                while (_ticksAdvanced < _targetTicks)
                {
                    _ctx.CancellationToken.ThrowIfCancellationRequested();
                    tickManager.DoSingleTick();
                    _ticksAdvanced++;

                    if (frameBudget.Elapsed.TotalMilliseconds >= MultiTickFrameBudgetMs)
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new LinkCommandException(LinkErrorCodes.InternalError, $"Tick advance failed at tick {_ticksAdvanced}: {ex.Message}");
            }

            if (_ticksAdvanced < _targetTicks)
            {
                result = null;
                return false;
            }

            var daysPassed = _ticksAdvanced / (double)TicksPerDay;
            result = new
            {
                ok = true,
                summary = $"Advanced {_ticksAdvanced} tick(s) ({daysPassed:F2}d) to tick {tickManager.TicksGame} in {_totalElapsed.ElapsedMilliseconds}ms",
                ticks_advanced = _ticksAdvanced,
                ticks_game = tickManager.TicksGame,
                days_passed = daysPassed,
                elapsed_ms = _totalElapsed.ElapsedMilliseconds,
            };
            return true;
        }

        private void ApplySpeedAndPause(TickManager tickManager)
        {
            if (TryGetSpeed(_ctx, out var speed))
                tickManager.CurTimeSpeed = speed;

            if (TryGetBool(_ctx, "paused", out var paused))
            {
                if (paused && !tickManager.Paused)
                    tickManager.TogglePaused();
                else if (!paused && tickManager.Paused)
                    tickManager.TogglePaused();
            }
        }
    }

    private sealed class SaveReloadOperation : ILinkMultiTickOperation
    {
        private enum Phase
        {
            StartSave,
            WaitingForSave,
            WaitingForLoad,
        }

        private readonly string _saveName;
        private Phase _phase = Phase.StartSave;

        public SaveReloadOperation(LinkCommandContext ctx)
        {
            _saveName = ctx.GetString("save_name") ?? "subcore_roundtrip";
            if (string.IsNullOrWhiteSpace(_saveName))
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'save_name' cannot be empty.");
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            result = null;

            try
            {
                switch (_phase)
                {
                    case Phase.StartSave:
                        GameDataSaveLoader.SaveGame(_saveName);
                        _phase = Phase.WaitingForSave;
                        return false;

                    case Phase.WaitingForSave:
                        if (LongEventHandler.AnyEventNowOrWaiting)
                            return false;

                        GameDataSaveLoader.LoadGame(_saveName);
                        _phase = Phase.WaitingForLoad;
                        return false;

                    case Phase.WaitingForLoad:
                        if (Current.ProgramState != ProgramState.Playing
                            || LongEventHandler.AnyEventNowOrWaiting
                            || Find.CurrentMap is not { } map)
                        {
                            return false;
                        }

                        var ticksGame = Find.TickManager?.TicksGame ?? 0;
                        var colonists = map.mapPawns.FreeColonistsCount;
                        result = new
                        {
                            ok = true,
                            summary = $"Saved and reloaded '{_saveName}' (ticks={ticksGame}, colonists={colonists})",
                            save_name = _saveName,
                            ticks_game = ticksGame,
                            colonists,
                        };
                        return true;

                    default:
                        return true;
                }
            }
            catch (LinkCommandException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new LinkCommandException(LinkErrorCodes.InternalError, $"Save/reload '{_saveName}' failed: {ex.Message}");
            }
        }
    }

    private sealed record DebugActionEntry(string Category, string Name, MethodInfo Method)
    {
        public string FullName => string.IsNullOrWhiteSpace(Category) ? Name : $"{Category}/{Name}";

        public bool MatchesExact(string query) =>
            string.Equals(FullName, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Name, query, StringComparison.OrdinalIgnoreCase);

        public bool MatchesSubstring(string query) =>
            FullName.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<DebugActionEntry> DiscoverDebugActions()
    {
        var list = new List<DebugActionEntry>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                }
                catch
                {
                    continue;
                }

                foreach (var method in methods)
                {
                    DebugActionAttribute? attr;
                    try
                    {
                        if (method.GetParameters().Length != 0)
                            continue;

                        attr = method.GetCustomAttribute<DebugActionAttribute>(inherit: false);
                    }
                    catch
                    {
                        continue;
                    }

                    if (attr is null)
                        continue;

                    var category = attr.category ?? string.Empty;
                    var name = string.IsNullOrWhiteSpace(attr.name) ? method.Name : attr.name;
                    list.Add(new DebugActionEntry(category, name, method));
                }
            }
        }

        list.Sort((a, b) => string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static DebugActionEntry? FindDebugAction(IReadOnlyList<DebugActionEntry> actions, string query)
    {
        var trimmed = query.Trim();
        return actions.FirstOrDefault(a => a.MatchesExact(trimmed))
            ?? actions.FirstOrDefault(a => a.MatchesSubstring(trimmed));
    }

    private static Map RequireCurrentMap() =>
        Find.CurrentMap ?? throw new LinkCommandException(LinkErrorCodes.NotPlaying, "No active current map.");

    private static TickManager RequireTickManager() =>
        Find.TickManager ?? throw new LinkCommandException(LinkErrorCodes.NotPlaying, "TickManager is not available.");

    private static IntVec3 ResolveSpawnCell(LinkCommandContext ctx, Map map)
    {
        var hasX = TryGetInt(ctx, "x", out var x);
        var hasZ = TryGetInt(ctx, "z", out var z);

        if (hasX || hasZ)
        {
            if (!hasX || !hasZ)
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Both 'x' and 'z' must be provided when specifying coordinates.");

            var cell = new IntVec3(x, 0, z);
            if (!cell.InBounds(map))
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Coordinates ({x}, {z}) are out of bounds for map {map.Size.x}x{map.Size.z}.");
            }

            return cell;
        }

        return FindNearbyStandableCell(map, map.Center);
    }

    private static IntVec3 FindNearbyStandableCell(Map map, IntVec3 root)
    {
        if (CellFinder.TryFindRandomCellNear(root, map, 25, c => c.Standable(map) && !c.Fogged(map), out var cell))
            return cell;

        if (CellFinder.TryFindRandomCellNear(root, map, Math.Max(map.Size.x, map.Size.z) / 2, c => c.Standable(map), out cell))
            return cell;

        return root;
    }

    private static Faction? ResolveFaction(string? factionParam, PawnKindDef? pawnKind)
    {
        if (string.IsNullOrWhiteSpace(factionParam))
            return pawnKind?.defaultFactionDef is { } def ? Find.FactionManager.FirstFactionOfDef(def) : null;

        switch (factionParam.Trim().ToLowerInvariant())
        {
            case "player":
                return Faction.OfPlayer;
            case "mechanoid":
                return Faction.OfMechanoids;
            case "hostile":
                return Find.FactionManager.AllFactionsListForReading
                    .FirstOrDefault(f => f.HostileTo(Faction.OfPlayer) && !f.Hidden)
                    ?? Find.FactionManager.AllFactionsListForReading
                        .FirstOrDefault(f => f.HostileTo(Faction.OfPlayer));
            default:
                {
                    var factionDef = DefDatabase<FactionDef>.GetNamedSilentFail(factionParam)
                        ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown FactionDef '{factionParam}'.");

                    return Find.FactionManager.FirstFactionOfDef(factionDef)
                        ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"No active faction found for FactionDef '{factionParam}'.");
                }
        }
    }

    private static Pawn? FindTargetPawn(Map map, string target)
    {
        var allPawns = map.mapPawns.AllPawns;

        if (int.TryParse(target, out var numericTarget))
        {
            var byId = allPawns.FirstOrDefault(p => p.thingIDNumber == numericTarget)
                ?? Find.WorldPawns?.AllPawnsAliveOrDead
                    .FirstOrDefault(p => p.thingIDNumber == numericTarget);

            if (byId is not null)
                return byId;
        }

        var trimmed = target.Trim();
        var byName = allPawns.FirstOrDefault(p =>
            string.Equals(p.Name?.ToStringShort, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.LabelShort, trimmed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.Name?.ToStringFull, trimmed, StringComparison.OrdinalIgnoreCase));

        if (byName is not null)
            return byName;

        if (int.TryParse(trimmed, out var colonistIndex))
        {
            var colonists = map.mapPawns.FreeColonists;
            if (colonistIndex >= 0 && colonistIndex < colonists.Count)
                return colonists[colonistIndex];
        }

        return null;
    }

    private static bool TryGetSpeed(LinkCommandContext ctx, out TimeSpeed speed)
    {
        speed = TimeSpeed.Normal;
        if (ctx.Params is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("speed", out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var numSpeed))
        {
            if (numSpeed is < 0 or > 4)
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid numeric time speed '{numSpeed}' (expected 0..4).");

            speed = (TimeSpeed)numSpeed;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString()?.Trim();
            if (int.TryParse(str, out var parsedNum))
            {
                if (parsedNum is < 0 or > 4)
                    throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid time speed '{str}' (expected 0..4).");

                speed = (TimeSpeed)parsedNum;
                return true;
            }

            if (Enum.TryParse<TimeSpeed>(str, ignoreCase: true, out var parsedEnum))
            {
                speed = parsedEnum;
                return true;
            }

            throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid time speed '{str}'.");
        }

        throw new LinkCommandException(LinkErrorCodes.InvalidParams, "Parameter 'speed' must be a string or integer 0..4.");
    }

    private static bool TryGetInt(LinkCommandContext ctx, string name, out int value)
    {
        value = 0;
        if (ctx.Params is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
            return true;

        return false;
    }

    private static bool TryGetDouble(LinkCommandContext ctx, string name, out double value)
    {
        value = 0;
        if (ctx.Params is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
            return true;

        return false;
    }

    private static bool TryGetBool(LinkCommandContext ctx, string name, out bool value)
    {
        value = false;
        if (ctx.Params is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }

        return false;
    }
}
