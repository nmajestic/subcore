using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Cli.Commands;

public static class LinkCommand
{
    private static readonly Option<string?> ProfileOption = new("--profile")
    {
        Description = "Test profile name of the running game.",
        HelpName = "name",
        Recursive = true,
    };

    private static readonly Option<string?> SocketOption = new("--socket")
    {
        Description = "Direct Unix socket path to connect to.",
        HelpName = "path",
        Recursive = true,
    };

    private static readonly Option<int> TimeoutOption = new("--timeout")
    {
        Description = "RPC timeout in seconds.",
        HelpName = "seconds",
        DefaultValueFactory = _ => 30,
        Recursive = true,
    };

    public static Command Create()
    {
        var command = new Command("link", "Query or act on a running RimWorld 1.7 test game through Subcore Link.");
        command.Options.Add(ProfileOption);
        command.Options.Add(SocketOption);
        command.Options.Add(TimeoutOption);

        command.Subcommands.Add(CreateSimple("ping", "Check connectivity and main-thread responsiveness.", LinkMethods.Ping));
        command.Subcommands.Add(CreateSimple("status", "Show high-level game and Link server status.", LinkMethods.Status));
        command.Subcommands.Add(CreateSimple("overview", "Summarize active map, pawns, wealth, and storyteller.", LinkMethods.StateOverview));
        command.Subcommands.Add(CreatePawns());
        command.Subcommands.Add(CreateThings());
        command.Subcommands.Add(CreateDef());
        command.Subcommands.Add(CreateSimple("storyteller", "Inspect storyteller, difficulty, queued, and recent incidents.", LinkMethods.StateStoryteller));
        command.Subcommands.Add(CreateMessages());
        command.Subcommands.Add(CreatePerf());
        command.Subcommands.Add(CreateUiTree());
        command.Subcommands.Add(CreateSpawn());
        command.Subcommands.Add(CreateIncident());
        command.Subcommands.Add(CreateTime());
        command.Subcommands.Add(CreatePawn());
        command.Subcommands.Add(CreateDevAction());
        command.Subcommands.Add(CreateSaveReload());
        command.Subcommands.Add(CreatePatches());
        command.Subcommands.Add(CreateReloadXml());
        command.Subcommands.Add(CreateReloadCSharp());
        command.Subcommands.Add(CreateSimple("capabilities", "Query runtime C# hot-reload capabilities and loaded assemblies.", LinkMethods.ReloadCapabilities));
        command.Subcommands.Add(CreateInspect());
        command.Subcommands.Add(CreateEval());
        command.Subcommands.Add(CreateTrace());

        return command;
    }

    private static Command CreateSimple(string name, string description, string method)
    {
        var sub = new Command(name, description);
        sub.SetAction((args, ct) => ExecuteAsync(args, method, _ => null, ct));
        return sub;
    }

    private static Command CreatePawns()
    {
        var filterOpt = new Option<string?>("--filter") { Description = "Pawn group: colonists, prisoners, animals, hostiles, or all.", HelpName = "group" };
        var kindOpt = new Option<string?>("--kind") { Description = "Filter by PawnKindDef defName.", HelpName = "pawnKind" };
        var idOpt = new Option<string?>("--id") { Description = "Inspect a specific pawn by thingIDNumber or name.", HelpName = "idOrName" };
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum number of pawns to return.", HelpName = "n" };

        var sub = new Command("pawns", "List or inspect pawns on the active map.")
        {
            filterOpt,
            kindOpt,
            idOpt,
            limitOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StatePawns, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "filter", a.GetValue(filterOpt));
            AddIfNotNull(p, "kind", a.GetValue(kindOpt));
            AddIfNotNull(p, "id", a.GetValue(idOpt));
            AddIfHasValue(p, "limit", a.GetValue(limitOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreateThings()
    {
        var defOpt = new Option<string?>("--def") { Description = "Filter by ThingDef defName.", HelpName = "defName" };
        var idOpt = new Option<int?>("--id") { Description = "Inspect a specific thing by thingIDNumber.", HelpName = "id" };
        var xOpt = new Option<int?>("--x") { Description = "Map X coordinate.", HelpName = "x" };
        var zOpt = new Option<int?>("--z") { Description = "Map Z coordinate.", HelpName = "z" };
        var radiusOpt = new Option<int?>("--radius") { Description = "Search radius around (x, z).", HelpName = "r" };
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum number of things to return.", HelpName = "n" };

        var sub = new Command("things", "Query things on the active map.")
        {
            defOpt,
            idOpt,
            xOpt,
            zOpt,
            radiusOpt,
            limitOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateThings, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "def", a.GetValue(defOpt));
            AddIfHasValue(p, "id", a.GetValue(idOpt));
            AddIfHasValue(p, "x", a.GetValue(xOpt));
            AddIfHasValue(p, "z", a.GetValue(zOpt));
            AddIfHasValue(p, "radius", a.GetValue(radiusOpt));
            AddIfHasValue(p, "limit", a.GetValue(limitOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreateDef()
    {
        var defNameArg = new Argument<string>("defName") { Description = "The defName to inspect." };
        var typeOpt = new Option<string?>("--type") { Description = "Def type name (e.g. ThingDef, HediffDef).", HelpName = "defType" };
        var fieldOpt = new Option<string?>("--field") { Description = "Dot-separated field or stat path to read.", HelpName = "fieldPath" };

        var sub = new Command("def", "Inspect a loaded Def or a specific field path on it.")
        {
            defNameArg,
            typeOpt,
            fieldOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateDef, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["def_name"] = a.GetValue(defNameArg),
            };
            AddIfNotNull(p, "def_type", a.GetValue(typeOpt));
            AddIfNotNull(p, "field", a.GetValue(fieldOpt));
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateMessages()
    {
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum number of messages/letters to return.", HelpName = "n" };
        var sub = new Command("messages", "Read recent in-game messages, letters, and archived notifications.")
        {
            limitOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateMessages, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfHasValue(p, "limit", a.GetValue(limitOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreatePerf()
    {
        var ticksOpt = new Option<int>("--ticks")
        {
            Description = "Number of ticks to sample.",
            HelpName = "n",
            DefaultValueFactory = _ => 60,
        };
        var profileMethodsOpt = new Option<bool>("--profile-methods")
        {
            Description = "Profile active mod tick and Harmony patch methods during the sample window.",
        };
        var topOpt = new Option<int?>("--top")
        {
            Description = "Maximum ranked methods to return (1-25, default 10).",
            HelpName = "n",
        };

        var sub = new Command("perf", "Sample live TPS, tick-list counts, memory usage, and optional per-method timings.")
        {
            ticksOpt,
            profileMethodsOpt,
            topOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StatePerf, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["sample_ticks"] = a.GetValue(ticksOpt),
            };
            if (a.GetValue(profileMethodsOpt))
                p["profile_methods"] = true;
            if (a.GetValue(topOpt) is { } top)
                p["top"] = MethodProfileAggregator.ClampTopN(top);
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateUiTree()
    {
        var windowOpt = new Option<string?>("--window")
        {
            Description = "Filter open windows by type name, class name, or title substring.",
            HelpName = "name",
        };
        var limitOpt = new Option<int?>("--limit")
        {
            Description = "Maximum number of windows to return (default 20).",
            HelpName = "n",
        };

        var sub = new Command("ui-tree", "Inspect live IMGUI windows, widget bounds, and layout warnings.")
        {
            windowOpt,
            limitOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateUiTree, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "window", a.GetValue(windowOpt));
            AddIfHasValue(p, "limit", a.GetValue(limitOpt));
            return p.Count > 0 ? p : null;
        }, ct, formatHuman: FormatUiTreeHuman));

        return sub;
    }

    private static Command CreateSpawn()
    {
        var defArg = new Argument<string>("defOrKind") { Description = "ThingDef or PawnKindDef defName to spawn." };
        var countOpt = new Option<int?>("--count") { Description = "Number to spawn.", HelpName = "n" };
        var xOpt = new Option<int?>("--x") { Description = "Map X coordinate.", HelpName = "x" };
        var zOpt = new Option<int?>("--z") { Description = "Map Z coordinate.", HelpName = "z" };
        var stuffOpt = new Option<string?>("--stuff") { Description = "Stuff ThingDef defName.", HelpName = "def" };
        var qualityOpt = new Option<string?>("--quality") { Description = "QualityCategory (e.g. Masterwork).", HelpName = "q" };
        var factionOpt = new Option<string?>("--faction") { Description = "Faction (player, mechanoid, hostile, or FactionDef).", HelpName = "f" };

        var sub = new Command("spawn", "Spawn a thing or pawn on the active map.")
        {
            defArg,
            countOpt,
            xOpt,
            zOpt,
            stuffOpt,
            qualityOpt,
            factionOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActSpawn, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["def"] = a.GetValue(defArg),
            };
            AddIfHasValue(p, "count", a.GetValue(countOpt));
            AddIfHasValue(p, "x", a.GetValue(xOpt));
            AddIfHasValue(p, "z", a.GetValue(zOpt));
            AddIfNotNull(p, "stuff", a.GetValue(stuffOpt));
            AddIfNotNull(p, "quality", a.GetValue(qualityOpt));
            AddIfNotNull(p, "faction", a.GetValue(factionOpt));
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateIncident()
    {
        var defArg = new Argument<string>("defName") { Description = "IncidentDef defName to trigger." };
        var pointsOpt = new Option<double?>("--points") { Description = "Threat points for the incident.", HelpName = "n" };
        var noForceOpt = new Option<bool>("--no-force")
        {
            Description = "Run the incident only if its normal conditions allow it (incidents are forced by default).",
        };
        var forceOpt = new Option<bool>("--force")
        {
            Description = "Force incident execution (default).",
            Hidden = true,
        };

        var sub = new Command("incident", "Trigger an IncidentDef on the active map (forced by default).")
        {
            defArg,
            pointsOpt,
            noForceOpt,
            forceOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActIncident, a =>
        {
            var force = a.GetValue(forceOpt);
            var noForce = a.GetValue(noForceOpt);
            if (force && noForce)
                throw new SubcoreException("Cannot specify both --force and --no-force.");

            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["def"] = a.GetValue(defArg),
                ["forced"] = !noForce,
            };
            AddIfHasValue(p, "points", a.GetValue(pointsOpt));
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateTime()
    {
        var speedOpt = new Option<string?>("--speed") { Description = "Time speed: 0-4, paused, normal, fast, superfast, or ultrafast.", HelpName = "speed" };
        var pauseOpt = new Option<bool>("--pause") { Description = "Pause the game." };
        var unpauseOpt = new Option<bool>("--unpause") { Description = "Unpause the game." };
        var ticksOpt = new Option<int?>("--ticks") { Description = "Advance simulation by N ticks.", HelpName = "n" };
        var daysOpt = new Option<double?>("--days") { Description = "Advance simulation by D days.", HelpName = "d" };

        var sub = new Command("time", "Control game speed/pause or advance simulation ticks.")
        {
            speedOpt,
            pauseOpt,
            unpauseOpt,
            ticksOpt,
            daysOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActTime, a =>
        {
            var pause = a.GetValue(pauseOpt);
            var unpause = a.GetValue(unpauseOpt);
            if (pause && unpause)
                throw new SubcoreException("Cannot specify both --pause and --unpause.");

            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "speed", a.GetValue(speedOpt));
            if (pause)
                p["paused"] = true;
            else if (unpause)
                p["paused"] = false;
            AddIfHasValue(p, "ticks", a.GetValue(ticksOpt));
            AddIfHasValue(p, "days", a.GetValue(daysOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreatePawn()
    {
        var targetArg = new Argument<string>("idOrName") { Description = "Target pawn thingIDNumber, name, or colonist index." };
        var actionOpt = new Option<string?>("--action") { Description = "Pawn action (damage, heal, kill, add_hediff, remove_hediff, draft, undraft).", HelpName = "op" };
        var hediffOpt = new Option<string?>("--hediff") { Description = "HediffDef defName (for add_hediff or remove_hediff).", HelpName = "def" };
        var severityOpt = new Option<double?>("--severity") { Description = "Initial hediff severity > 0 (for add_hediff).", HelpName = "f" };
        var damageOpt = new Option<string?>("--damage") { Description = "DamageDef defName (for damage).", HelpName = "def" };
        var amountOpt = new Option<double?>("--amount") { Description = "Damage amount > 0 (for damage).", HelpName = "f" };
        var draftOpt = new Option<bool>("--draft") { Description = "Draft the pawn (shorthand for --action draft)." };
        var undraftOpt = new Option<bool>("--undraft") { Description = "Undraft the pawn (shorthand for --action undraft)." };

        var sub = new Command("pawn", "Perform an action on a pawn.")
        {
            targetArg,
            actionOpt,
            hediffOpt,
            severityOpt,
            damageOpt,
            amountOpt,
            draftOpt,
            undraftOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActPawn, a =>
        {
            var draft = a.GetValue(draftOpt);
            var undraft = a.GetValue(undraftOpt);
            if (draft && undraft)
                throw new SubcoreException("Cannot specify both --draft and --undraft.");

            var rawAction = a.GetValue(actionOpt);
            string? action;
            if (!string.IsNullOrWhiteSpace(rawAction))
            {
                var trimmedAction = rawAction.Trim();
                if (draft && !string.Equals(trimmedAction, "draft", StringComparison.OrdinalIgnoreCase))
                    throw new SubcoreException($"Cannot combine --draft with --action '{trimmedAction}'.");
                if (undraft && !string.Equals(trimmedAction, "undraft", StringComparison.OrdinalIgnoreCase))
                    throw new SubcoreException($"Cannot combine --undraft with --action '{trimmedAction}'.");
                action = trimmedAction;
            }
            else if (draft)
            {
                action = "draft";
            }
            else if (undraft)
            {
                action = "undraft";
            }
            else
            {
                action = null;
            }

            var damageDef = a.GetValue(damageOpt);
            var amount = a.GetValue(amountOpt);
            PawnActionRequest validated;
            try
            {
                validated = ActionContracts.ValidatePawnAction(
                    action: action,
                    target: a.GetValue(targetArg),
                    amount: amount,
                    damageDef: damageDef,
                    hediff: a.GetValue(hediffOpt),
                    severity: a.GetValue(severityOpt));
            }
            catch (LinkTransportException ex)
            {
                throw new SubcoreException(ex.Message);
            }

            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["target"] = validated.Target,
                ["action"] = validated.Action,
            };
            AddIfNotNull(p, "hediff", validated.Hediff);
            AddIfHasValue(p, "severity", validated.Severity);
            if (damageDef is not null)
                AddIfNotNull(p, "damage_def", validated.DamageDef);
            if (amount.HasValue)
                AddIfHasValue(p, "amount", validated.Amount);
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateDevAction()
    {
        var nameArg = new Argument<string?>("name")
        {
            Description = "DebugAction name or Category/Name.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var listOpt = new Option<bool>("--list") { Description = "List available parameterless [DebugAction] entries." };
        var searchOpt = new Option<string?>("--search") { Description = "Filter listed debug actions by substring.", HelpName = "q" };
        var xOpt = new Option<int?>("--x") { Description = "Map X coordinate.", HelpName = "x" };
        var zOpt = new Option<int?>("--z") { Description = "Map Z coordinate.", HelpName = "z" };

        var sub = new Command("dev-action", "List or invoke a parameterless RimWorld [DebugAction].")
        {
            nameArg,
            listOpt,
            searchOpt,
            xOpt,
            zOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActDevAction, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            var name = a.GetValue(nameArg) ?? a.GetValue(searchOpt);
            AddIfNotNull(p, "name", name);
            if (a.GetValue(listOpt))
                p["list"] = true;
            AddIfHasValue(p, "x", a.GetValue(xOpt));
            AddIfHasValue(p, "z", a.GetValue(zOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreateSaveReload()
    {
        var saveNameOpt = new Option<string?>("--save-name") { Description = "Save file name to write and reload.", HelpName = "name" };
        var sub = new Command("save-reload", "Save the current game and reload it to verify round-trip serialization.")
        {
            saveNameOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ActSaveReload, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "save_name", a.GetValue(saveNameOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreatePatches()
    {
        var modOpt = new Option<string?>("--mod") { Description = "Filter by mod packageId, Harmony owner, or assembly name.", HelpName = "packageId" };
        var targetOpt = new Option<string?>("--target") { Description = "Filter by target method substring.", HelpName = "query" };
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum number of patched methods to return.", HelpName = "n" };

        var sub = new Command("patches", "Inspect active Harmony patches in the running game.")
        {
            modOpt,
            targetOpt,
            limitOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.HarmonyPatches, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "mod", a.GetValue(modOpt));
            AddIfNotNull(p, "target", a.GetValue(targetOpt));
            AddIfHasValue(p, "limit", a.GetValue(limitOpt));
            return p.Count > 0 ? p : null;
        }, ct));

        return sub;
    }

    private static Command CreateReloadXml()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "Optional mod packageId to scope XML validation and reload.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var fileOpt = new Option<string[]>("--file")
        {
            Description = "Changed XML file path (repeatable).",
            HelpName = "path",
        };
        var noDefsOpt = new Option<bool>("--no-defs") { Description = "Disallow hot registration of newly added defs." };
        var noTexturesOpt = new Option<bool>("--no-textures") { Description = "Skip texture replacement during reload." };

        var sub = new Command("reload-xml", "Hot-reload XML defs and textures in the running game.")
        {
            modArg,
            fileOpt,
            noDefsOpt,
            noTexturesOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.ReloadXml, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal);
            AddIfNotNull(p, "mod_package_id", a.GetValue(modArg));

            var files = a.GetValue(fileOpt);
            if (files is { Length: > 0 })
            {
                var xmlFiles = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
                if (xmlFiles.Length > 0)
                    p["changed_xml_files"] = xmlFiles;
            }

            if (a.GetValue(noDefsOpt))
                p["allow_new_defs"] = false;

            if (a.GetValue(noTexturesOpt))
                p["changed_textures"] = Array.Empty<object>();

            return p.Count > 0 ? p : null;
        }, ct, defaultTimeoutSeconds: 120));

        return sub;
    }

    private static Command CreateReloadCSharp()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "Optional mod folder or packageId to hot-reload. Defaults to the active game's mod or current directory.",
            Arity = ArgumentArity.ZeroOrOne,
        };

        var sub = new Command("reload-csharp", "Emit a Roslyn Edit-and-Continue C# delta and apply it to the running game.")
        {
            modArg,
        };

        sub.SetAction((args, ct) => ExecuteReloadCSharpAsync(args, modArg, ct));
        return sub;
    }

    private static async Task<int> ExecuteReloadCSharpAsync(ParseResult args, Argument<string?> modArg, CancellationToken ct)
    {
        var wantsJson = WantsJson(args);
        try
        {
            var timeoutResult = args.GetResult(TimeoutOption);
            var timeoutSeconds = timeoutResult is { Implicit: false }
                ? args.GetValue(TimeoutOption)
                : 30;
            var timeout = timeoutSeconds > 0 ? TimeSpan.FromSeconds(timeoutSeconds) : TimeSpan.FromSeconds(30);
            var socketPath = args.GetValue(SocketOption);
            var profile = args.GetValue(ProfileOption);
            var modValue = args.GetValue(modArg);

            var mod = CSharpHotReloadCoordinator.ResolveMod(
                HostEnvironment.Current,
                modValue,
                profile,
                GlobalOptions.Paths(args));

            var result = await CSharpHotReloadCoordinator.Shared
                .ReloadCSharpAsync(HostEnvironment.Current, mod, profile, socketPath, timeout, ct)
                .ConfigureAwait(false);

            if (wantsJson)
            {
                Console.WriteLine(JsonSerializer.Serialize(result, LinkProtocol.JsonOptions));
            }
            else if (result.Ok)
            {
                Console.WriteLine(result.Summary ?? "ok");
            }
            else
            {
                Console.Error.WriteLine(result.Summary ?? $"error: {result.Error}");
            }

            return result.Ok ? ExitCodes.Success : ExitCodes.Failure;
        }
        catch (Exception ex) when (ex is LinkRemoteException or SubcoreException or IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            if (wantsJson)
            {
                var err = new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = ex.Message,
                };
                if (ex is LinkRemoteException remote)
                    err["code"] = remote.Code;
                Console.WriteLine(err.ToJsonString());
            }
            else
            {
                Console.Error.WriteLine($"error: {ex.Message}");
            }

            return ExitCodes.Failure;
        }
    }

    private static Command CreateInspect()
    {
        var pathArg = new Argument<string>("path") { Description = "Reflection path (game, map, pawn:<id>, thing:<id>, def:<name>, static:<Type>, comp:<Type>)." };
        var depthOpt = new Option<int?>("--depth") { Description = "Maximum traversal depth (default 2, max 5).", HelpName = "n" };
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum items/members per container (default 20, max 50).", HelpName = "n" };
        var maxBytesOpt = new Option<int?>("--max-bytes") { Description = "Maximum response payload size in UTF-8 bytes (default 4096).", HelpName = "n" };

        var sub = new Command("inspect", "Inspect a live C# object graph path with strict depth, item, cycle, and byte caps.")
        {
            pathArg,
            depthOpt,
            limitOpt,
            maxBytesOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateInspect, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["path"] = a.GetValue(pathArg),
            };
            AddIfHasValue(p, "max_depth", a.GetValue(depthOpt));
            AddIfHasValue(p, "max_items", a.GetValue(limitOpt));
            AddIfHasValue(p, "max_bytes", a.GetValue(maxBytesOpt));
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateEval()
    {
        var exprArg = new Argument<string>("expr") { Description = "Read-only expression (member chains, Count/Where/First/Select, parameterless getters)." };
        var maxBytesOpt = new Option<int?>("--max-bytes") { Description = "Maximum response payload size in UTF-8 bytes (default 4096).", HelpName = "n" };

        var sub = new Command("eval", "Evaluate a safe read-only C# expression on the RimWorld main thread.")
        {
            exprArg,
            maxBytesOpt,
        };

        sub.SetAction((args, ct) => ExecuteAsync(args, LinkMethods.StateEval, a =>
        {
            var p = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["expr"] = a.GetValue(exprArg),
            };
            AddIfHasValue(p, "max_bytes", a.GetValue(maxBytesOpt));
            return p;
        }, ct));

        return sub;
    }

    private static Command CreateTrace()
    {
        var targetArg = new Argument<string>("target") { Description = "Target method to trace (Namespace.Type.Method or Namespace.Type.Method(Args))." };
        var limitOpt = new Option<int?>("--limit") { Description = "Maximum call records to capture before auto-unpatching (default 20, max 50).", HelpName = "n" };
        var timeoutMsOpt = new Option<int?>("--timeout-ms") { Description = "Trace capture duration cap in milliseconds before auto-unpatching (default 5000).", HelpName = "n" };

        var sub = new Command("trace", "Attach a temporary auto-unpatching Harmony tracepoint to a target method.")
        {
            targetArg,
            limitOpt,
            timeoutMsOpt,
        };

        sub.SetAction((args, ct) =>
        {
            var timeoutMs = args.GetValue(timeoutMsOpt) ?? LiveTraceEngine.DefaultTimeoutMs;
            var rpcTimeoutSec = Math.Max(30, (Math.Clamp(timeoutMs, 100, LiveTraceEngine.HardMaxTimeoutMs) / 1000) + 10);
            return ExecuteAsync(args, LinkMethods.StateTrace, a =>
            {
                var p = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["target"] = a.GetValue(targetArg),
                };
                AddIfHasValue(p, "limit", a.GetValue(limitOpt));
                AddIfHasValue(p, "timeout_ms", a.GetValue(timeoutMsOpt));
                return p;
            }, ct, defaultTimeoutSeconds: rpcTimeoutSec);
        });

        return sub;
    }

    private static async Task<int> ExecuteAsync(
        ParseResult args,
        string method,
        Func<ParseResult, object?> buildParams,
        CancellationToken ct,
        int defaultTimeoutSeconds = 30,
        Func<JsonElement, string>? formatHuman = null)
    {
        var wantsJson = WantsJson(args);
        try
        {
            var parameters = buildParams(args);
            var timeoutResult = args.GetResult(TimeoutOption);
            var timeoutSeconds = timeoutResult is { Implicit: false }
                ? args.GetValue(TimeoutOption)
                : defaultTimeoutSeconds;
            var timeout = timeoutSeconds > 0 ? TimeSpan.FromSeconds(timeoutSeconds) : TimeSpan.FromSeconds(defaultTimeoutSeconds);
            var socketPath = args.GetValue(SocketOption);
            var profile = args.GetValue(ProfileOption);

            await using var client = !string.IsNullOrWhiteSpace(socketPath)
                ? await LinkClient.ConnectAsync(socketPath, timeout, ct).ConfigureAwait(false)
                : await LinkClient.ConnectActiveAsync(HostEnvironment.Current, profile, timeout, ct).ConfigureAwait(false);

            var result = await client.CallAsync(method, parameters, timeout, ct).ConfigureAwait(false);

            if (wantsJson)
            {
                Console.WriteLine(result.ValueKind == JsonValueKind.Undefined ? "{}" : result.GetRawText());
            }
            else
            {
                var text = formatHuman is not null
                    ? formatHuman(result)
                    : FormatHumanReadable(result);
                Console.WriteLine(text);
            }

            return ExitCodes.Success;
        }
        catch (Exception ex) when (ex is LinkRemoteException or SubcoreException or IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            if (wantsJson)
            {
                var err = new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = ex.Message,
                };
                if (ex is LinkRemoteException remote)
                    err["code"] = remote.Code;
                Console.WriteLine(err.ToJsonString());
            }
            else
            {
                Console.Error.WriteLine($"error: {ex.Message}");
            }

            return ExitCodes.Failure;
        }
    }

    private static bool WantsJson(ParseResult args)
    {
        if (GlobalOptions.WantsJson(args))
            return true;

        try
        {
            return args.GetValue<bool>("--json");
        }
        catch
        {
            return false;
        }
    }

    private static string FormatUiTreeHuman(JsonElement result)
    {
        if (UiLayoutAnalyzer.TryDeserializeReport(result) is { } report)
            return UiLayoutAnalyzer.FormatHumanSummary(report);

        return FormatHumanReadable(result);
    }

    private static string FormatHumanReadable(JsonElement result)
    {
        if (result.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return "ok";

        if (result.ValueKind != JsonValueKind.Object)
            return result.ToString();

        if (result.TryGetProperty("summary", out var summaryProp)
            && summaryProp.ValueKind == JsonValueKind.String)
        {
            var summary = summaryProp.GetString();
            if (!string.IsNullOrWhiteSpace(summary))
                return summary;
        }

        if (MethodProfileFormatter.TryParseFromPerfJson(result) is { } methodProfile)
            return FormatPerfWithMethodProfile(result, methodProfile);

        var sb = new StringBuilder();
        foreach (var prop in result.EnumerateObject())
        {
            if (sb.Length > 0)
                sb.AppendLine();

            var valueText = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                JsonValueKind.Number => prop.Value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => "null",
                JsonValueKind.Array => string.Format(CultureInfo.InvariantCulture, "[{0} item(s)]", prop.Value.GetArrayLength()),
                JsonValueKind.Object => prop.Value.GetRawText(),
                _ => prop.Value.GetRawText(),
            };

            sb.Append(prop.Name).Append(": ").Append(valueText);
        }

        return sb.Length > 0 ? sb.ToString() : "ok";
    }

    private static string FormatPerfWithMethodProfile(JsonElement result, MethodProfileResult methodProfile)
    {
        var sb = new StringBuilder();

        var currentTps = ReadDoubleOrDefault(result, "current_tps");
        var meanTps = ReadDoubleOrDefault(result, "mean_tps");
        var minTps = ReadDoubleOrDefault(result, "min_tps");
        var targetTps = ReadDoubleOrDefault(result, "target_tps");
        var ticksSampled = ReadIntOrDefault(result, "ticks_sampled", methodProfile.TicksSampled);
        var elapsedMs = ReadDoubleOrDefault(result, "elapsed_ms", methodProfile.SampledElapsedMs);
        var timeSpeed = result.TryGetProperty("time_speed", out var speedProp) && speedProp.ValueKind == JsonValueKind.String
            ? speedProp.GetString()
            : null;

        sb.Append(CultureInfo.InvariantCulture,
            $"TPS: current={currentTps:F1} mean={meanTps:F1} min={minTps:F1} target={targetTps:F1} ({ticksSampled} ticks in {elapsedMs:F1} ms");
        if (!string.IsNullOrWhiteSpace(timeSpeed))
            sb.Append(", speed=").Append(timeSpeed);
        sb.Append(')');

        if (result.TryGetProperty("memory", out var memProp) && memProp.ValueKind == JsonValueKind.Object)
        {
            var managedMb = ReadDoubleOrDefault(memProp, "managed_mb");
            var workingSetMb = ReadDoubleOrDefault(memProp, "working_set_mb");
            var gen0 = ReadIntOrDefault(memProp, "gc_gen0");
            var gen1 = ReadIntOrDefault(memProp, "gc_gen1");
            var gen2 = ReadIntOrDefault(memProp, "gc_gen2");
            sb.AppendLine();
            sb.Append(CultureInfo.InvariantCulture,
                $"Memory: managed={managedMb:F1} MB, working_set={workingSetMb:F1} MB, GC={gen0}/{gen1}/{gen2}");
        }

        sb.AppendLine();
        sb.AppendLine();
        sb.Append(MethodProfileFormatter.FormatCompactTable(methodProfile));
        return sb.ToString();
    }

    private static double ReadDoubleOrDefault(JsonElement obj, string name, double fallback = 0) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var v)
            ? v
            : fallback;

    private static int ReadIntOrDefault(JsonElement obj, string name, int fallback = 0) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var v)
            ? v
            : fallback;

    private static void AddIfNotNull(Dictionary<string, object?> dict, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            dict[key] = value;
    }

    private static void AddIfHasValue<T>(Dictionary<string, object?> dict, string key, T? value)
        where T : struct
    {
        if (value.HasValue)
            dict[key] = value.Value;
    }
}
