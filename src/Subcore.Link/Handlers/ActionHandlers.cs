using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using LudeonTK;
using RimWorld;
using Verse;

namespace Subcore.Link.Handlers;

internal sealed class ActionCommandModule : ILinkCommandModule
{
    private const double MultiTickFrameBudgetMs = 12.0;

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
        var req = ActionContracts.ParseSpawn(ctx.Params);
        var cell = ResolveSpawnCell(req, map);

        var target = ActionContracts.ResolveSpawnTarget(
            req,
            DefDatabase<ThingDef>.GetNamedSilentFail,
            static td => td.race is not null,
            DefDatabase<PawnKindDef>.GetNamedSilentFail,
            static pk => pk.race,
            // Colonist first, so that "Human" does not become whichever raider happens to load first.
            static () => DefDatabase<PawnKindDef>.AllDefsListForReading.Prepend(PawnKindDefOf.Colonist));

        try
        {
            if (target.PawnKindDef is not null)
                return SpawnPawns(req, map, cell, target.PawnKindDef);

            return SpawnThings(req, map, cell, target.ThingDef!);
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Failed to spawn '{req.Kind ?? req.Def}': {ex.Message}");
        }
    }

    private static SpawnResult SpawnPawns(SpawnRequest req, Map map, IntVec3 cell, PawnKindDef pawnKind)
    {
        var faction = ResolveFaction(req.Faction, pawnKind);
        var spawnedIds = new List<int>(req.Count);

        for (var i = 0; i < req.Count; i++)
        {
            var spawnCell = i == 0 ? cell : FindNearbyStandableCell(map, cell);
            var pawn = PawnGenerator.GeneratePawn(pawnKind, faction);
            GenSpawn.Spawn(pawn, spawnCell, map, WipeMode.Vanish);
            spawnedIds.Add(pawn.thingIDNumber);
        }

        return ActionContracts.BuildSpawnResult(pawnKind.defName, spawnedIds.Count, spawnedIds, cell.x, cell.z);
    }

    private static SpawnResult SpawnThings(SpawnRequest req, Map map, IntVec3 cell, ThingDef thingDef)
    {
        var stuffName = req.Stuff;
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
        var qualityName = req.Quality;
        if (!string.IsNullOrWhiteSpace(qualityName))
        {
            if (!Enum.TryParse<QualityCategory>(qualityName, ignoreCase: true, out var parsedQuality))
                throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Invalid quality '{qualityName}'.");
            quality = parsedQuality;
        }

        var spawnedIds = new List<int>();
        var remaining = req.Count;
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

        return ActionContracts.BuildSpawnResult(thingDef.defName, req.Count, spawnedIds, cell.x, cell.z);
    }

    private static IncidentResult HandleIncident(LinkCommandContext ctx)
    {
        var map = RequireCurrentMap();
        var req = ActionContracts.ParseIncident(ctx.Params);

        var incidentDef = DefDatabase<IncidentDef>.GetNamedSilentFail(req.Def)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown IncidentDef '{req.Def}'.");

        try
        {
            var parms = StorytellerUtility.DefaultParmsNow(incidentDef.category, map);
            parms.forced = req.Forced;

            if (req.Points is { } points)
                parms.points = (float)points;
            else if (parms.points <= 0f)
                parms.points = StorytellerUtility.DefaultThreatPointsNow(map);

            if (!string.IsNullOrWhiteSpace(req.Faction))
                parms.faction = ResolveFaction(req.Faction, null)
                    ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown Faction '{req.Faction}'.");

            return ActionContracts.ExecuteIncident(
                req,
                incidentDef.defName,
                parms.points,
                () => incidentDef.Worker.CanFireNow(parms),
                () => incidentDef.Worker.TryExecute(parms));
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Failed to execute incident '{req.Def}': {ex.Message}");
        }
    }

    private static PawnActionResult HandlePawn(LinkCommandContext ctx)
    {
        var map = RequireCurrentMap();
        var req = ActionContracts.ParsePawn(ctx.Params);

        var pawn = FindTargetPawn(map, req.Target)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Pawn '{req.Target}' not found.");

        string actionSummary;

        try
        {
            switch (req.Action)
            {
                case "damage":
                    {
                        var amount = (float)(req.Amount ?? ActionContracts.DefaultPawnDamageAmount);
                        var damageDefName = req.DamageDef ?? ActionContracts.DefaultPawnDamageDef;
                        var dmgDef = DefDatabase<DamageDef>.GetNamedSilentFail(damageDefName)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown DamageDef '{damageDefName}'.");

                        pawn.TakeDamage(new DamageInfo(dmgDef, amount));
                        actionSummary = string.Format(
                            CultureInfo.InvariantCulture,
                            "Applied {0:F1} {1} damage to {2}",
                            amount,
                            dmgDef.defName,
                            pawn.LabelShortCap);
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
                        var hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(req.Hediff!)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown HediffDef '{req.Hediff}'.");

                        var hediff = HediffMaker.MakeHediff(hediffDef, pawn);
                        if (req.Severity is { } severity)
                            hediff.Severity = (float)severity;

                        pawn.health.AddHediff(hediff);
                        actionSummary = req.Severity.HasValue
                            ? string.Format(
                                CultureInfo.InvariantCulture,
                                "Added hediff {0} (severity {1:0.###}) to {2}",
                                hediffDef.defName,
                                hediff.Severity,
                                pawn.LabelShortCap)
                            : $"Added hediff {hediffDef.defName} to {pawn.LabelShortCap}";
                        break;
                    }
                case "remove_hediff":
                    {
                        var hediffDef = DefDatabase<HediffDef>.GetNamedSilentFail(req.Hediff!)
                            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Unknown HediffDef '{req.Hediff}'.");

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
                case "draft":
                case "undraft":
                    {
                        var draft = req.Action == "draft";
                        var verb = draft ? "drafted" : "undrafted";

                        if (pawn.Dead)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be {verb} because it is dead.");
                        }

                        if (pawn.drafter is null)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be {verb} because it has no draft controller.");
                        }

                        if (!pawn.IsColonistPlayerControlled && !pawn.IsColonyMech && !pawn.IsColonySubhumanPlayerControlled)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be {verb} because it is not a player-controlled colonist.");
                        }

                        if (draft && !pawn.drafter.ShowDraftGizmo)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be drafted right now.");
                        }

                        if (draft && pawn.Downed)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be drafted because it is downed.");
                        }

                        if (draft && pawn.Deathresting)
                        {
                            throw new LinkCommandException(
                                LinkErrorCodes.InvalidParams,
                                $"Pawn '{pawn.LabelShortCap}' cannot be drafted because it is deathresting.");
                        }

                        if (draft && ModsConfig.BiotechActive && pawn.IsColonyMech)
                        {
                            var report = MechanitorUtility.CanDraftMech(pawn);
                            if (!report.Accepted)
                            {
                                throw new LinkCommandException(
                                    LinkErrorCodes.InvalidParams,
                                    $"Pawn '{pawn.LabelShortCap}' cannot be drafted: {report.Reason}");
                            }
                        }

                        pawn.drafter.Drafted = draft;
                        actionSummary = draft
                            ? $"Drafted {pawn.LabelShortCap}"
                            : $"Undrafted {pawn.LabelShortCap}";
                        break;
                    }
                default:
                    throw new LinkCommandException(
                        LinkErrorCodes.InvalidParams,
                        $"Unknown pawn action '{req.Action}'. Expected damage, heal, kill, add_hediff, remove_hediff, draft, or undraft.");
            }
        }
        catch (LinkCommandException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new LinkCommandException(LinkErrorCodes.InternalError, $"Pawn action '{req.Action}' failed: {ex.Message}");
        }

        return ActionContracts.BuildPawnResult(
            actionSummary,
            pawn.thingIDNumber,
            pawn.LabelShortCap,
            pawn.Dead,
            pawn.Downed,
            pawn.health?.summaryHealth?.SummaryHealthPercent ?? 0f);
    }

    private static object HandleDevAction(LinkCommandContext ctx)
    {
        var req = ActionContracts.ParseDevAction(ctx.Params);
        var allActions = CachedDebugActions.Value;

        if (req.List)
        {
            var matches = string.IsNullOrWhiteSpace(req.Name)
                ? allActions.Take(ActionContracts.MaxListedDebugActions).ToList()
                : allActions.Where(a => a.MatchesSubstring(req.Name)).Take(ActionContracts.MaxListedDebugActions).ToList();

            return ActionContracts.BuildDevActionListResult(matches.Select(a => a.FullName).ToArray(), req.Name);
        }

        var entry = FindDebugAction(allActions, req.Name!)
            ?? throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"No parameterless [DebugAction] matching '{req.Name}' was found.");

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

        return ActionContracts.BuildDevActionExecResult(entry.FullName, entry.Name, entry.Category);
    }

    private sealed class TimeOperation : ILinkMultiTickOperation
    {
        private readonly LinkCommandContext _ctx;
        private readonly ParsedActTimeRequest _request;
        private readonly Stopwatch _totalElapsed = Stopwatch.StartNew();
        private int _ticksAdvanced;

        public TimeOperation(LinkCommandContext ctx)
        {
            _ctx = ctx;
            _request = ActionContracts.ParseTime(ctx.Params);
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            var tickManager = RequireTickManager();

            if (_request.InstantOnly)
            {
                ApplySpeedAndPause(tickManager);
                result = ActionContracts.BuildTimeInstantResult(
                    tickManager.TicksGame,
                    tickManager.CurTimeSpeed.ToString(),
                    tickManager.Paused);
                return true;
            }

            try
            {
                while (_ticksAdvanced < _request.TargetTicks)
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

            if (_ticksAdvanced < _request.TargetTicks)
            {
                result = null;
                return false;
            }

            result = ActionContracts.BuildTimeAdvanceResult(
                _ticksAdvanced,
                tickManager.TicksGame,
                _totalElapsed.ElapsedMilliseconds);
            return true;
        }

        private void ApplySpeedAndPause(TickManager tickManager)
        {
            if (_request.SpeedValue is { } speedVal)
                tickManager.CurTimeSpeed = (TimeSpeed)speedVal;

            if (_request.Paused is { } paused)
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
            _saveName = ActionContracts.ParseSaveReload(ctx.Params).SaveName;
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
                        result = ActionContracts.BuildSaveReloadResult(_saveName, ticksGame, colonists);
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

    private static IntVec3 ResolveSpawnCell(SpawnRequest req, Map map)
    {
        if (req.X is { } x && req.Z is { } z)
        {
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
}
