using System.Collections;
using System.Reflection;
using System.Text.Json;
using RimWorld;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>
/// Auto-discovered Subcore Link command module exposing live RimWorld 1.7 state queries and TPS profiling.
/// </summary>
internal sealed class StateCommandModule : ILinkCommandModule
{
    private const int DefaultLimit = 30;
    private const int DefaultMessagesLimit = 20;
    private const int MaxLimit = 100;

    private static readonly FieldInfo? MessagesListField =
        typeof(Messages).GetField("messages", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

    private static readonly FieldInfo? LastFireTicksField =
        typeof(StoryState).GetField("lastFireTicks", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    public void Register(LinkCommandRegistry registry)
    {
        registry.Register(LinkMethods.StateOverview, HandleOverview, requiresPlaying: true);
        registry.Register(LinkMethods.StatePawns, HandlePawns, requiresPlaying: true);
        registry.Register(LinkMethods.StateThings, HandleThings, requiresPlaying: true);
        registry.Register(LinkMethods.StateDef, HandleDef, requiresPlaying: false);
        registry.Register(LinkMethods.StateStoryteller, HandleStoryteller, requiresPlaying: true);
        registry.Register(LinkMethods.StateMessages, HandleMessages, requiresPlaying: false);
        registry.RegisterMultiTick(LinkMethods.StatePerf, TpsProfiler.CreateOperation, requiresPlaying: true);
    }

    private static object HandleOverview(LinkCommandContext ctx)
    {
        var map = RequireActiveMap();
        var tickManager = Find.TickManager;
        var storyteller = Find.Storyteller;

        var hostileCount = 0;
        foreach (var pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.HostileTo(Faction.OfPlayer) && !pawn.Dead && !pawn.Downed)
                hostileCount++;
        }

        var animalCount = map.mapPawns.SpawnedColonyAnimals.Count;

        return new
        {
            TicksGame = tickManager.TicksGame,
            DaysPassed = GenDate.DaysPassed,
            DateString = GenDate.DateFullStringAt(tickManager.TicksAbs, Find.WorldGrid.LongLatOf(map.Tile)),
            TimeSpeed = tickManager.CurTimeSpeed.ToString(),
            Paused = tickManager.Paused,
            MapCount = Find.Maps.Count,
            MapSize = new { x = map.Size.x, z = map.Size.z },
            Biome = map.Biome?.defName,
            ColonistCount = map.mapPawns.FreeColonistsCount,
            PrisonerCount = map.mapPawns.PrisonersOfColonyCount,
            AnimalCount = animalCount,
            HostileCount = hostileCount,
            WealthTotal = map.wealthWatcher.WealthTotal,
            WealthItems = map.wealthWatcher.WealthItems,
            WealthBuildings = map.wealthWatcher.WealthBuildings,
            WealthPawns = map.wealthWatcher.WealthPawns,
            Storyteller = storyteller?.def is { } stDef
                ? new { stDef.defName, stDef.label }
                : null,
            Difficulty = storyteller?.difficultyDef is { } diffDef
                ? new { diffDef.defName, diffDef.label }
                : null,
            ThreatPoints = StorytellerUtility.DefaultThreatPointsNow(map),
        };
    }

    private static object HandlePawns(LinkCommandContext ctx)
    {
        var map = RequireActiveMap();

        if (TryGetStringOrIntParam(ctx.Params, "id", out var idText, out var idNumber))
        {
            var pawn = FindPawnByIdOrName(map, idText, idNumber)
                ?? throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Pawn '{idText ?? idNumber?.ToString()}' not found.");

            return BuildPawnDetail(pawn);
        }

        var filter = (ctx.GetString("filter") ?? "colonists").Trim().ToLowerInvariant();
        var kindFilter = ctx.GetString("kind");
        var limit = ClampLimit(ctx.GetInt("limit", DefaultLimit), DefaultLimit);

        IEnumerable<Pawn> source = filter switch
        {
            "colonists" => map.mapPawns.FreeColonists,
            "prisoners" => map.mapPawns.PrisonersOfColony,
            "animals" => map.mapPawns.SpawnedColonyAnimals,
            "hostiles" => map.mapPawns.AllPawnsSpawned.Where(p => p.HostileTo(Faction.OfPlayer)),
            "all" => map.mapPawns.AllPawns,
            _ => throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                $"Invalid pawn filter '{filter}'. Expected: colonists, prisoners, animals, hostiles, or all."),
        };

        if (!string.IsNullOrWhiteSpace(kindFilter))
            source = source.Where(p => string.Equals(p.kindDef?.defName, kindFilter, StringComparison.OrdinalIgnoreCase));

        return CapList(source, limit, BuildPawnSummary);
    }

    private static object HandleThings(LinkCommandContext ctx)
    {
        var map = RequireActiveMap();

        if (TryGetIntParam(ctx.Params, "id", out var idNumber))
        {
            var found = map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == idNumber)
                ?? throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Thing with id '{idNumber}' not found.");

            return BuildThingSummary(found);
        }

        var defName = ctx.GetString("def");
        ThingDef? thingDef = null;
        if (!string.IsNullOrWhiteSpace(defName))
        {
            thingDef = DefDatabase<ThingDef>.GetNamedSilentFail(defName)
                ?? throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown ThingDef '{defName}'.");
        }

        var hasX = TryGetIntParam(ctx.Params, "x", out var x);
        var hasZ = TryGetIntParam(ctx.Params, "z", out var z);
        if (hasX != hasZ)
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                "Both 'x' and 'z' must be provided together.");
        }

        var limit = ClampLimit(ctx.GetInt("limit", DefaultLimit), DefaultLimit);
        IEnumerable<Thing> source;

        if (hasX && hasZ)
        {
            var radius = Math.Max(0, ctx.GetInt("radius", 0));
            var center = new IntVec3(x, 0, z);
            if (!center.InBounds(map) && radius == 0)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Coordinates ({x}, {z}) are out of bounds for map size ({map.Size.x}, {map.Size.z}).");
            }

            var thingsInArea = new List<Thing>();
            if (radius == 0)
            {
                foreach (var t in map.thingGrid.ThingsListAtFast(center))
                {
                    if (thingDef is null || t.def == thingDef)
                        thingsInArea.Add(t);
                }
            }
            else
            {
                var rect = CellRect.CenteredOn(center, radius).ClipInsideMap(map);
                foreach (var cell in rect)
                {
                    foreach (var t in map.thingGrid.ThingsListAtFast(cell))
                    {
                        if (thingDef is null || t.def == thingDef)
                            thingsInArea.Add(t);
                    }
                }
            }

            source = thingsInArea;
        }
        else if (thingDef is not null)
        {
            source = map.listerThings.ThingsOfDef(thingDef);
        }
        else
        {
            source = map.listerThings.AllThings;
        }

        var total = 0;
        var totalStackCount = 0L;
        var items = new List<object>(limit);

        foreach (var thing in source)
        {
            total++;
            totalStackCount += thing.stackCount;
            if (items.Count < limit)
                items.Add(BuildThingSummary(thing));
        }

        return new
        {
            Total = total,
            TotalStackCount = totalStackCount,
            LeftOut = Math.Max(0, total - items.Count),
            Items = items,
        };
    }

    private static object HandleDef(LinkCommandContext ctx)
    {
        var defName = ctx.GetString("def_name");
        if (string.IsNullOrWhiteSpace(defName))
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                "Parameter 'def_name' is required.");
        }

        var defTypeName = ctx.GetString("def_type");
        var fieldPath = ctx.GetString("field");

        Def? resolvedDef = null;
        Type? resolvedType = null;

        if (!string.IsNullOrWhiteSpace(defTypeName))
        {
            resolvedType = GenDefDatabase.AllDefTypesWithDatabases()
                .FirstOrDefault(t => string.Equals(t.Name, defTypeName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.FullName, defTypeName, StringComparison.OrdinalIgnoreCase));

            if (resolvedType is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Unknown def_type '{defTypeName}'.");
            }

            resolvedDef = GenDefDatabase.GetDef(resolvedType, defName, errorOnFail: false);
        }
        else
        {
            foreach (var type in GenDefDatabase.AllDefTypesWithDatabases())
            {
                var candidate = GenDefDatabase.GetDef(type, defName, errorOnFail: false);
                if (candidate is not null)
                {
                    resolvedDef = candidate;
                    resolvedType = type;
                    break;
                }
            }
        }

        if (resolvedDef is null || resolvedType is null)
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                defTypeName is null
                    ? $"Def '{defName}' not found in any loaded DefDatabase."
                    : $"Def '{defName}' of type '{defTypeName}' not found.");
        }

        if (!string.IsNullOrWhiteSpace(fieldPath))
        {
            var value = ResolveMemberPath(resolvedDef, fieldPath, out var valueType);
            return new
            {
                DefType = resolvedType.Name,
                DefName = resolvedDef.defName,
                Field = fieldPath,
                Value = ConvertForJson(value, depth: 0),
                ValueType = valueType?.Name,
            };
        }

        return BuildDefSummary(resolvedDef, resolvedType);
    }

    private static object HandleStoryteller(LinkCommandContext ctx)
    {
        var map = RequireActiveMap();
        var storyteller = Find.Storyteller;
        var ticksGame = Find.TickManager.TicksGame;

        var queuedList = new List<object>();
        if (storyteller?.incidentQueue is not null)
        {
            foreach (var item in storyteller.incidentQueue)
            {
                if (item is not QueuedIncident qi)
                    continue;

                queuedList.Add(new
                {
                    Def = qi.FiringIncident?.def?.defName,
                    FireTick = qi.FireTick,
                    TicksUntilFire = qi.FireTick - ticksGame,
                    Target = qi.FiringIncident?.parms?.target?.ToString(),
                    Points = qi.FiringIncident?.parms?.points,
                });
            }
        }

        var lastFireEntries = new List<(string DefName, int Tick)>();
        CollectLastFireTicks(map.storyState, lastFireEntries);
        CollectLastFireTicks(Find.World?.storyState, lastFireEntries);

        lastFireEntries.Sort((a, b) => b.Tick.CompareTo(a.Tick));

        var recentArchivables = new List<object>();
        if (Find.Archive?.ArchivablesListForReading is { } archivables)
        {
            for (var i = archivables.Count - 1; i >= 0; i--)
            {
                var arch = archivables[i];
                if (arch is Letter letter)
                {
                    recentArchivables.Add(new
                    {
                        Kind = "letter",
                        DefName = letter.def?.defName,
                        Label = letter.Label.RawText?.StripTags(),
                        TicksAgo = ticksGame - letter.arrivalTick,
                    });
                }
            }
        }

        return new
        {
            StorytellerDef = storyteller?.def?.defName,
            StorytellerLabel = storyteller?.def?.label,
            DifficultyDef = storyteller?.difficultyDef?.defName,
            DifficultyLabel = storyteller?.difficultyDef?.label,
            ThreatPoints = StorytellerUtility.DefaultThreatPointsNow(map),
            TicksGame = ticksGame,
            DaysPassed = GenDate.DaysPassed,
            QueuedIncidents = CapList(queuedList, DefaultLimit, x => x),
            LastFireTicks = CapList(
                lastFireEntries,
                DefaultLimit,
                e => new { DefName = e.DefName, LastFireTick = e.Tick, TicksAgo = ticksGame - e.Tick }),
            RecentIncidents = CapList(recentArchivables, DefaultLimit, x => x),
            IncidentCounts = new
            {
                Queued = queuedList.Count,
                TrackedIncidentDefs = lastFireEntries.Count,
                ArchivedLetters = recentArchivables.Count,
                NumRaidsEnemy = Find.StoryWatcher?.statsRecord?.numRaidsEnemy ?? 0,
                NumThreatBigs = Find.StoryWatcher?.statsRecord?.numThreatBigs ?? 0,
            },
        };
    }

    private static object HandleMessages(LinkCommandContext ctx)
    {
        var limit = ClampLimit(ctx.GetInt("limit", DefaultMessagesLimit), DefaultMessagesLimit);
        var ticksGame = Find.TickManager?.TicksGame ?? 0;
        var items = new List<object>();

        if (MessagesListField?.GetValue(null) is IList liveMessages)
        {
            for (var i = liveMessages.Count - 1; i >= 0; i--)
            {
                if (liveMessages[i] is not Message msg)
                    continue;

                items.Add(new
                {
                    Kind = "message",
                    Label = msg.def?.defName ?? "Message",
                    Text = msg.text?.StripTags(),
                    TicksAgo = ticksGame > 0 ? ticksGame - msg.startingTick : (int?)null,
                    DefName = msg.def?.defName,
                });
            }
        }

        if (Find.LetterStack?.LettersListForReading is { } letters)
        {
            for (var i = letters.Count - 1; i >= 0; i--)
            {
                var letter = letters[i];
                var text = letter is ChoiceLetter choice
                    ? choice.Text.RawText?.StripTags()
                    : (letter as IArchivable)?.ArchivedTooltip?.StripTags();

                items.Add(new
                {
                    Kind = "letter",
                    Label = letter.Label.RawText?.StripTags(),
                    Text = text,
                    TicksAgo = ticksGame > 0 ? ticksGame - letter.arrivalTick : (int?)null,
                    DefName = letter.def?.defName,
                });
            }
        }
        else if (Find.Archive?.ArchivablesListForReading is { } archivables)
        {
            for (var i = archivables.Count - 1; i >= 0; i--)
            {
                var arch = archivables[i];
                items.Add(new
                {
                    Kind = "archive",
                    Label = arch.ArchivedLabel?.StripTags(),
                    Text = arch.ArchivedTooltip?.StripTags(),
                    TicksAgo = ticksGame > 0 ? ticksGame - arch.CreatedTicksGame : (int?)null,
                    DefName = (arch as Letter)?.def?.defName,
                });
            }
        }

        return CapList(items, limit, x => x);
    }

    private static Map RequireActiveMap() =>
        Find.CurrentMap ?? Find.AnyPlayerHomeMap
            ?? throw new LinkCommandException(LinkErrorCodes.NotPlaying, "No active map is currently loaded.");

    private static int ClampLimit(int requested, int fallback)
    {
        if (requested <= 0)
            return fallback;
        return Math.Min(requested, MaxLimit);
    }

    private static object CapList<T>(IEnumerable<T> source, int limit, Func<T, object> selector)
    {
        var total = 0;
        var items = new List<object>(limit);

        foreach (var item in source)
        {
            total++;
            if (items.Count < limit)
                items.Add(selector(item));
        }

        return new
        {
            Total = total,
            LeftOut = Math.Max(0, total - items.Count),
            Items = items,
        };
    }

    private static Pawn? FindPawnByIdOrName(Map currentMap, string? idText, int? idNumber)
    {
        foreach (var pawn in EnumerateAllMapsPawns(currentMap))
        {
            if (idNumber.HasValue && pawn.thingIDNumber == idNumber.Value)
                return pawn;

            if (!string.IsNullOrWhiteSpace(idText))
            {
                var shortName = pawn.NameShortColored.RawText?.StripTags() ?? pawn.LabelShort;
                if (string.Equals(shortName, idText, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pawn.LabelShort, idText, StringComparison.OrdinalIgnoreCase))
                {
                    return pawn;
                }
            }
        }

        return null;
    }

    private static IEnumerable<Pawn> EnumerateAllMapsPawns(Map currentMap)
    {
        foreach (var pawn in currentMap.mapPawns.AllPawns)
            yield return pawn;

        foreach (var map in Find.Maps)
        {
            if (map == currentMap)
                continue;

            foreach (var pawn in map.mapPawns.AllPawns)
                yield return pawn;
        }
    }

    private static object BuildPawnSummary(Pawn pawn) => new
    {
        Id = pawn.thingIDNumber,
        Name = pawn.NameShortColored.RawText?.StripTags() ?? pawn.LabelShort,
        Kind = pawn.kindDef?.defName,
        Faction = pawn.Faction?.Name,
        Position = pawn.Spawned ? new { x = pawn.Position.x, z = pawn.Position.z } : null,
        Dead = pawn.Dead,
        Downed = pawn.Downed,
        HealthPct = pawn.health?.summaryHealth?.SummaryHealthPercent,
        CurrentJob = pawn.CurJobDef?.defName,
        MoodPct = pawn.needs?.mood?.CurLevelPercentage,
        FoodPct = pawn.needs?.food?.CurLevelPercentage,
        RestPct = pawn.needs?.rest?.CurLevelPercentage,
    };

    private static object BuildPawnDetail(Pawn pawn)
    {
        var skills = pawn.skills?.skills?
            .Select(s => (object)new
            {
                Name = s.def.defName,
                Level = s.Level,
                Passion = s.passion.ToString(),
            })
            .ToArray() ?? Array.Empty<object>();

        var hediffs = CapList(
            pawn.health?.hediffSet?.hediffs ?? Enumerable.Empty<Hediff>(),
            DefaultLimit,
            h => new
            {
                Def = h.def?.defName,
                Part = h.Part?.LabelCap,
                Severity = h.Severity,
                Label = h.LabelCap,
            });

        var needs = pawn.needs?.AllNeeds?
            .Select(n => (object)new
            {
                Def = n.def.defName,
                Level = n.CurLevelPercentage,
            })
            .ToArray() ?? Array.Empty<object>();

        var equipment = pawn.equipment?.AllEquipmentListForReading?
            .Select(e => e.def?.defName)
            .Where(d => d is not null)
            .ToArray() ?? Array.Empty<string?>();

        var apparel = pawn.apparel?.WornApparel?
            .Select(a => a.def?.defName)
            .Where(d => d is not null)
            .ToArray() ?? Array.Empty<string?>();

        return new
        {
            Id = pawn.thingIDNumber,
            Name = pawn.NameShortColored.RawText?.StripTags() ?? pawn.LabelShort,
            Kind = pawn.kindDef?.defName,
            Faction = pawn.Faction?.Name,
            Position = pawn.Spawned ? new { x = pawn.Position.x, z = pawn.Position.z } : null,
            Dead = pawn.Dead,
            Downed = pawn.Downed,
            HealthPct = pawn.health?.summaryHealth?.SummaryHealthPercent,
            CurrentJob = pawn.CurJobDef?.defName,
            MoodPct = pawn.needs?.mood?.CurLevelPercentage,
            FoodPct = pawn.needs?.food?.CurLevelPercentage,
            RestPct = pawn.needs?.rest?.CurLevelPercentage,
            Skills = skills,
            Hediffs = hediffs,
            Needs = needs,
            Equipment = equipment,
            Apparel = apparel,
        };
    }

    private static object BuildThingSummary(Thing thing)
    {
        string? quality = thing.TryGetQuality(out var qc) ? qc.ToString() : null;

        return new
        {
            Id = thing.thingIDNumber,
            Def = thing.def?.defName,
            Label = thing.LabelNoCount,
            StackCount = thing.stackCount,
            Stuff = thing.Stuff?.defName,
            Quality = quality,
            Hp = thing.HitPoints,
            MaxHp = thing.MaxHitPoints,
            Position = thing.Spawned ? new { x = thing.Position.x, z = thing.Position.z } : null,
            Faction = thing.Faction?.Name,
        };
    }

    private static object BuildDefSummary(Def def, Type defType)
    {
        var extraFields = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (def is BuildableDef buildable && buildable.statBases is { Count: > 0 } statBases)
        {
            var stats = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var mod in statBases)
            {
                if (mod?.stat?.defName is not null)
                    stats[mod.stat.defName] = mod.value;
            }

            extraFields["stat_bases"] = stats;
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
        foreach (var field in defType.GetFields(flags))
        {
            if (extraFields.Count >= DefaultLimit)
                break;

            if (field.Name is nameof(Def.defName) or nameof(Def.label) or nameof(Def.description)
                or nameof(Def.shortHash) or nameof(Def.modContentPack))
            {
                continue;
            }

            var val = field.GetValue(def);
            if (val is null)
                continue;

            if (IsScalarOrDef(val))
                extraFields[field.Name] = ConvertForJson(val, depth: 0);
        }

        return new
        {
            DefType = defType.Name,
            DefName = def.defName,
            Label = def.label,
            Description = def.description,
            ModPackageId = def.modContentPack?.PackageId,
            ShortHash = def.shortHash,
            Fields = extraFields,
        };
    }

    private static object? ResolveMemberPath(object root, string path, out Type? memberType)
    {
        object? current = root;
        memberType = root.GetType();
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            if (current is null)
            {
                memberType = null;
                return null;
            }

            if (current is IList<StatModifier> statModifiers)
            {
                var match = statModifiers.FirstOrDefault(s =>
                    string.Equals(s.stat?.defName, segment, StringComparison.OrdinalIgnoreCase));

                if (match is null)
                {
                    throw new LinkCommandException(
                        LinkErrorCodes.InvalidParams,
                        $"Stat '{segment}' not found in statBases.");
                }

                current = match.value;
                memberType = typeof(float);
                continue;
            }

            if (current is IList list)
            {
                if (int.TryParse(segment, out var index))
                {
                    if (index < 0 || index >= list.Count)
                    {
                        throw new LinkCommandException(
                            LinkErrorCodes.InvalidParams,
                            $"Index '{index}' out of range (count: {list.Count}).");
                    }

                    current = list[index];
                    memberType = current?.GetType();
                    continue;
                }

                object? matchedElement = null;
                foreach (var element in list)
                {
                    if (element is Def d && string.Equals(d.defName, segment, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedElement = element;
                        break;
                    }
                }

                if (matchedElement is not null)
                {
                    current = matchedElement;
                    memberType = matchedElement.GetType();
                    continue;
                }
            }

            var type = current.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase;

            var prop = type.GetProperty(segment, flags);
            if (prop is not null && prop.GetIndexParameters().Length == 0)
            {
                current = prop.GetValue(current);
                memberType = current?.GetType() ?? prop.PropertyType;
                continue;
            }

            var field = type.GetField(segment, flags);
            if (field is not null)
            {
                current = field.GetValue(current);
                memberType = current?.GetType() ?? field.FieldType;
                continue;
            }

            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                $"Member '{segment}' not found on type '{type.Name}' while resolving '{path}'.");
        }

        return current;
    }

    private static bool IsScalarOrDef(object val) =>
        val is string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
            || val.GetType().IsEnum
            || val is Def;

    private static object? ConvertForJson(object? value, int depth)
    {
        if (value is null)
            return null;

        if (value is string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal)
            return value;

        if (value is Enum e)
            return e.ToString();

        if (value is Def def)
            return def.defName;

        if (value is StatModifier statMod)
            return new { Stat = statMod.stat?.defName, Value = statMod.value };

        if (depth >= 2)
            return value.ToString();

        if (value is IDictionary dict)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            var count = 0;
            foreach (DictionaryEntry entry in dict)
            {
                if (count >= DefaultLimit)
                    break;

                var key = entry.Key is Def keyDef ? keyDef.defName : entry.Key?.ToString() ?? "";
                result[key] = ConvertForJson(entry.Value, depth + 1);
                count++;
            }

            return result;
        }

        if (value is IEnumerable enumerable)
        {
            var list = new List<object?>();
            var total = 0;
            foreach (var item in enumerable)
            {
                total++;
                if (list.Count < DefaultLimit)
                    list.Add(ConvertForJson(item, depth + 1));
            }

            return new
            {
                Total = total,
                LeftOut = Math.Max(0, total - list.Count),
                Items = list,
            };
        }

        return value.ToString();
    }

    private static void CollectLastFireTicks(StoryState? state, List<(string DefName, int Tick)> output)
    {
        if (state is null || LastFireTicksField?.GetValue(state) is not IDictionary dict)
            return;

        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key is IncidentDef def && entry.Value is int tick)
                output.Add((def.defName, tick));
        }
    }

    private static bool TryGetIntParam(JsonElement? parameters, string name, out int value)
    {
        value = 0;
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return false;

        return obj.TryGetProperty(name, out var prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt32(out value);
    }

    private static bool TryGetStringOrIntParam(
        JsonElement? parameters,
        string name,
        out string? stringValue,
        out int? intValue)
    {
        stringValue = null;
        intValue = null;

        if (parameters is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var num))
        {
            intValue = num;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String)
        {
            var text = prop.GetString();
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (int.TryParse(text, out var parsedNum))
                intValue = parsedNum;
            stringValue = text;
            return true;
        }

        return false;
    }
}
