using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using UnityEngine;
using Verse;

namespace Subcore.Link.Handlers;

/// <summary>Auto-discovered Link RPC module providing <c>reload.xml</c> for XML and texture hot reload.</summary>
internal sealed class XmlHotReloadCommandModule : ILinkCommandModule
{
    private readonly record struct DefKey(string DefType, string DefName);

    private readonly record struct TextureReplacement(string TexPath, string FilePath);

    private sealed record ReloadResponse(
        bool Ok,
        bool Reloaded,
        bool RestartRequired,
        double ElapsedSeconds,
        int TexturesReplaced,
        int NewDefsRegistered,
        IReadOnlyList<string> RestartReasons,
        IReadOnlyList<string> Errors,
        string Summary);

    private static bool s_harmonyPatched;
    private static bool s_hotReloadNewDefsActive;
    private static int s_newDefsRegisteredCount;

    public void Register(LinkCommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.RegisterMultiTick(LinkMethods.ReloadXml, ctx => new XmlHotReloadOperation(ctx), requiresPlaying: false);
    }

    private sealed class XmlHotReloadOperation : ILinkMultiTickOperation
    {
        private readonly string? _modPackageId;
        private readonly IReadOnlyList<string> _changedXmlFiles;
        private readonly IReadOnlyList<TextureReplacement> _changedTextures;
        private readonly bool _allowNewDefs;

        private Stopwatch? _elapsed;
        private bool _started;
        private bool _hotReloadFinished;
        private int _texturesReplaced;

        public XmlHotReloadOperation(LinkCommandContext context)
        {
            _modPackageId = context.GetString("mod_package_id") ?? context.GetString("mod_id");
            _changedXmlFiles = ReadStringArray(context.Params, "changed_xml_files", "changed_files");
            _changedTextures = ReadTextureReplacements(context.Params, "changed_textures");
            _allowNewDefs = context.GetBool("allow_new_defs", defaultValue: true);
        }

        public bool Step(Stopwatch frameBudget, out object? result)
        {
            if (!_started)
            {
                _elapsed = Stopwatch.StartNew();

                var targetMod = ResolveTargetMod(_modPackageId);

                // Step 1: Pre-parse check BEFORE calling PlayDataLoader.HotReloadDefs().
                ValidateXmlFilesBeforeReload(targetMod, _changedXmlFiles);

                // Step 2: Detect removed and new defs against live loaded defs.
                if (targetMod is not null)
                {
                    var liveDefs = CollectLiveModDefs(targetMod);
                    var diskDefs = CollectDiskModDefs(targetMod);

                    var removedDefs = liveDefs.Where(d => !diskDefs.Contains(d)).OrderBy(d => d.DefName, StringComparer.Ordinal).ToList();
                    if (removedDefs.Count > 0)
                    {
                        var names = string.Join(", ", removedDefs.Select(d => d.DefName));
                        var reason = $"Removed def(s): {names}";
                        _elapsed.Stop();
                        result = new ReloadResponse(
                            Ok: true,
                            Reloaded: false,
                            RestartRequired: true,
                            ElapsedSeconds: _elapsed.Elapsed.TotalSeconds,
                            TexturesReplaced: 0,
                            NewDefsRegistered: 0,
                            RestartReasons: [reason],
                            Errors: [],
                            Summary: $"Restart required: removed def(s) {names}");
                        return true;
                    }

                    var newDefs = diskDefs.Where(d => !liveDefs.Contains(d)).OrderBy(d => d.DefName, StringComparer.Ordinal).ToList();
                    if (newDefs.Count > 0)
                    {
                        var names = string.Join(", ", newDefs.Select(d => d.DefName));
                        if (!_allowNewDefs || !IsHarmonyLoaded())
                        {
                            var reason = _allowNewDefs
                                ? $"New def(s) require Harmony runtime mod for hot registration: {names}"
                                : $"New def(s) are disallowed by allow_new_defs=false: {names}";
                            _elapsed.Stop();
                            result = new ReloadResponse(
                                Ok: true,
                                Reloaded: false,
                                RestartRequired: true,
                                ElapsedSeconds: _elapsed.Elapsed.TotalSeconds,
                                TexturesReplaced: 0,
                                NewDefsRegistered: 0,
                                RestartReasons: [reason],
                                Errors: [],
                                Summary: $"Restart required: {reason}");
                            return true;
                        }

                        // Step 3: Reflection-only Harmony postfix for registering new defs during HotReloadDefs().
                        EnsureHarmonyNewDefPostfix();
                        s_newDefsRegisteredCount = 0;
                        s_hotReloadNewDefsActive = true;
                    }
                    else
                    {
                        s_hotReloadNewDefsActive = false;
                        s_newDefsRegisteredCount = 0;
                    }
                }
                else
                {
                    s_hotReloadNewDefsActive = false;
                    s_newDefsRegisteredCount = 0;
                }

                // Step 4: Replace changed textures in ModContentPack.GetContentHolder<Texture2D>().contentList.
                _texturesReplaced = ReplaceChangedTextures(targetMod, _changedTextures);

                // Step 5: Trigger RimWorld's own def hot reload and wait across Update() frames.
                _hotReloadFinished = false;
                PlayDataLoader.HotReloadDefs();
                LongEventHandler.ExecuteWhenFinished(() => _hotReloadFinished = true);
                _started = true;
                result = null;
                return false;
            }

            if (!_hotReloadFinished && LongEventHandler.AnyEventNowOrWaiting)
            {
                result = null;
                return false;
            }

            s_hotReloadNewDefsActive = false;
            var newDefsRegistered = s_newDefsRegisteredCount;
            s_newDefsRegisteredCount = 0;

            _elapsed ??= Stopwatch.StartNew();
            _elapsed.Stop();
            var seconds = _elapsed.Elapsed.TotalSeconds;

            result = new ReloadResponse(
                Ok: true,
                Reloaded: true,
                RestartRequired: false,
                ElapsedSeconds: seconds,
                TexturesReplaced: _texturesReplaced,
                NewDefsRegistered: newDefsRegistered,
                RestartReasons: [],
                Errors: [],
                Summary: $"XML hot reload completed in {seconds:F2}s ({_texturesReplaced} texture(s) replaced, {newDefsRegistered} new def(s) registered).");
            return true;
        }
    }

    private static ModContentPack? ResolveTargetMod(string? packageId)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return null;

        var trimmed = packageId.Trim();
        foreach (var mod in LoadedModManager.RunningModsListForReading)
        {
            if (string.Equals(mod.PackageId, trimmed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(mod.PackageIdPlayerFacing, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return mod;
            }
        }

        throw new LinkCommandException(LinkErrorCodes.InvalidParams, $"Active mod '{trimmed}' was not found.");
    }

    private static void ValidateXmlFilesBeforeReload(ModContentPack? targetMod, IReadOnlyList<string> changedXmlFiles)
    {
        var parseErrors = new List<string>();
        var validated = new HashSet<string>(StringComparer.Ordinal);

        foreach (var xmlFile in changedXmlFiles)
        {
            if (File.Exists(xmlFile))
                TryValidateXmlFile(xmlFile, validated, parseErrors);
        }

        if (targetMod is not null)
        {
            ValidateModXmlFolders(targetMod, validated, parseErrors);
        }
        else
        {
            foreach (var mod in LoadedModManager.RunningModsListForReading)
            {
                if (!mod.IsOfficialMod)
                    ValidateModXmlFolders(mod, validated, parseErrors);
            }
        }

        if (parseErrors.Count > 0)
        {
            throw new LinkCommandException(
                LinkErrorCodes.InvalidParams,
                $"Refused XML hot reload — broken XML: {string.Join("; ", parseErrors)}");
        }
    }

    private static void ValidateModXmlFolders(
        ModContentPack mod,
        HashSet<string> validated,
        List<string> parseErrors)
    {
        foreach (var folder in GetModLoadFolders(mod))
        {
            foreach (var sub in new[] { "Defs", "Patches" })
            {
                var dir = FindSubdirectoryIgnoreCase(folder, sub);
                if (dir is null)
                    continue;

                foreach (var file in Directory.EnumerateFiles(dir, "*.xml", SearchOption.AllDirectories))
                    TryValidateXmlFile(file, validated, parseErrors);
            }
        }
    }

    private static void TryValidateXmlFile(string path, HashSet<string> validated, List<string> parseErrors)
    {
        var fullPath = Path.GetFullPath(path);
        if (!validated.Add(fullPath))
            return;

        try
        {
            _ = XDocument.Load(fullPath, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            parseErrors.Add($"{fullPath}:{ex.LineNumber}:{ex.LinePosition}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            parseErrors.Add($"{fullPath}: {ex.Message}");
        }
    }

    private static HashSet<DefKey> CollectLiveModDefs(ModContentPack mod)
    {
        var defs = new HashSet<DefKey>();
        foreach (var def in mod.AllDefs)
        {
            if (def is null || def.generated || string.IsNullOrWhiteSpace(def.defName))
                continue;

            defs.Add(new DefKey(def.GetType().Name, def.defName));
        }

        return defs;
    }

    private static HashSet<DefKey> CollectDiskModDefs(ModContentPack mod)
    {
        var defs = new HashSet<DefKey>();
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var folder in GetModLoadFolders(mod))
        {
            var defsDir = FindSubdirectoryIgnoreCase(folder, "Defs");
            if (defsDir is null)
                continue;

            foreach (var file in Directory.EnumerateFiles(defsDir, "*.xml", SearchOption.AllDirectories))
            {
                var fullPath = Path.GetFullPath(file);
                if (!seenFiles.Add(fullPath))
                    continue;

                var doc = XDocument.Load(fullPath, LoadOptions.SetLineInfo);
                if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.Ordinal))
                    continue;

                foreach (var el in doc.Root.Elements())
                {
                    var isAbstract = string.Equals(
                        el.Attribute("Abstract")?.Value.Trim(),
                        "true",
                        StringComparison.OrdinalIgnoreCase);
                    if (isAbstract)
                        continue;

                    var defName = el.Element("defName")?.Value.Trim();
                    if (string.IsNullOrWhiteSpace(defName))
                        continue;

                    defs.Add(new DefKey(el.Name.LocalName, defName));
                }
            }
        }

        return defs;
    }

    private static IReadOnlyList<string> GetModLoadFolders(ModContentPack mod)
    {
        if (mod.foldersToLoadDescendingOrder is { Count: > 0 } folders)
            return folders;

        return string.IsNullOrWhiteSpace(mod.RootDir) ? [] : [mod.RootDir];
    }

    private static string? FindSubdirectoryIgnoreCase(string parentDir, string targetName)
    {
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
            return null;

        foreach (var dir in Directory.EnumerateDirectories(parentDir))
        {
            if (string.Equals(Path.GetFileName(dir), targetName, StringComparison.OrdinalIgnoreCase))
                return dir;
        }

        return null;
    }

    private static int ReplaceChangedTextures(ModContentPack? targetMod, IReadOnlyList<TextureReplacement> replacements)
    {
        if (replacements.Count == 0)
            return 0;

        var replaced = 0;
        foreach (var entry in replacements)
        {
            if (!File.Exists(entry.FilePath))
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"Texture file '{entry.FilePath}' for '{entry.TexPath}' does not exist.");
            }

            var bytes = File.ReadAllBytes(entry.FilePath);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true);
            ImageConversion.LoadImage(tex, bytes, markNonReadable: false);
            tex.name = entry.TexPath;

            var holder = FindTextureContentHolder(targetMod, entry.TexPath);
            if (holder is null)
            {
                throw new LinkCommandException(
                    LinkErrorCodes.InvalidParams,
                    $"No active mod texture content holder found for '{entry.TexPath}'.");
            }

            holder.contentList[entry.TexPath] = tex;
            replaced++;
        }

        return replaced;
    }

    private static ModContentHolder<Texture2D>? FindTextureContentHolder(ModContentPack? targetMod, string texPath)
    {
        if (targetMod is not null)
            return targetMod.GetContentHolder<Texture2D>();

        foreach (var mod in LoadedModManager.RunningModsListForReading)
        {
            var holder = mod.GetContentHolder<Texture2D>();
            if (holder?.contentList is not null && holder.contentList.ContainsKey(texPath))
                return holder;
        }

        foreach (var mod in LoadedModManager.RunningModsListForReading)
        {
            if (!mod.IsOfficialMod)
                return mod.GetContentHolder<Texture2D>();
        }

        return null;
    }

    private static bool IsHarmonyLoaded() => FindLoadedType("HarmonyLib.Harmony") is not null;

    private static Type? FindLoadedType(string fullName)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var type = assembly.GetType(fullName, throwOnError: false);
            if (type is not null)
                return type;
        }

        return null;
    }

    private static void EnsureHarmonyNewDefPostfix()
    {
        if (s_harmonyPatched)
            return;

        var harmonyType = FindLoadedType("HarmonyLib.Harmony");
        var harmonyMethodType = FindLoadedType("HarmonyLib.HarmonyMethod");
        if (harmonyType is null || harmonyMethodType is null)
            return;

        var targetMethod = typeof(LoadedModManager).GetMethod(
            nameof(LoadedModManager.ParseAndProcessXML),
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(XmlDocument), typeof(Dictionary<XmlNode, LoadableXmlAsset>), typeof(bool)],
            modifiers: null);
        if (targetMethod is null)
            return;

        var postfixMethod = typeof(XmlHotReloadCommandModule).GetMethod(
            nameof(ParseAndProcessXmlPostfix),
            BindingFlags.NonPublic | BindingFlags.Static);
        if (postfixMethod is null)
            return;

        var harmonyInstance = Activator.CreateInstance(harmonyType, "subcore.link.xmlhotreload");
        var harmonyPostfix = Activator.CreateInstance(harmonyMethodType, postfixMethod);

        var patchMethod = harmonyType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m =>
            {
                if (m.Name != "Patch")
                    return false;

                var ps = m.GetParameters();
                return ps.Length >= 3
                    && ps[0].ParameterType == typeof(MethodBase)
                    && ps[1].ParameterType == harmonyMethodType
                    && ps[2].ParameterType == harmonyMethodType;
            });

        if (patchMethod is null || harmonyInstance is null || harmonyPostfix is null)
            return;

        var parameters = patchMethod.GetParameters();
        var args = new object?[parameters.Length];
        args[0] = targetMethod;
        args[2] = harmonyPostfix;
        patchMethod.Invoke(harmonyInstance, args);
        s_harmonyPatched = true;
    }

    private static void ParseAndProcessXmlPostfix(bool hotReload)
    {
        if (!hotReload || !s_hotReloadNewDefsActive)
            return;

        try
        {
            var touchedDbTypes = new HashSet<Type>();
            var giveShortHashMethod = typeof(ShortHashGiver).GetMethod(
                "GiveShortHash",
                BindingFlags.NonPublic | BindingFlags.Static,
                binder: null,
                types: [typeof(Def), typeof(Type), typeof(HashSet<ushort>)],
                modifiers: null);
            var takenHashesField = typeof(ShortHashGiver).GetField(
                "takenHashesPerDeftype",
                BindingFlags.NonPublic | BindingFlags.Static);
            var takenHashesPerDeftype = takenHashesField?.GetValue(null) as Dictionary<Type, HashSet<ushort>>;

            foreach (var mod in LoadedModManager.RunningModsListForReading)
            {
                foreach (var def in mod.AllDefs)
                {
                    if (def is null || string.IsNullOrWhiteSpace(def.defName))
                        continue;

                    var defType = def.GetType();
                    var dbType = typeof(DefDatabase<>).MakeGenericType(defType);

                    var getNamedMethod = dbType.GetMethod(
                        "GetNamedSilentFail",
                        BindingFlags.Public | BindingFlags.Static,
                        binder: null,
                        types: [typeof(string)],
                        modifiers: null);
                    if (getNamedMethod is null)
                        continue;

                    var existing = getNamedMethod.Invoke(null, [def.defName]);
                    if (existing is not null)
                        continue;

                    // Pick the exact single-parameter DefDatabase<T>.Add(T) overload to avoid ambiguity with Add(IEnumerable<T>).
                    var addMethod = dbType.GetMethod(
                        "Add",
                        BindingFlags.Public | BindingFlags.Static,
                        binder: null,
                        types: [defType],
                        modifiers: null);
                    if (addMethod is null)
                        continue;

                    addMethod.Invoke(null, [def]);
                    touchedDbTypes.Add(dbType);
                    s_newDefsRegisteredCount++;

                    if (giveShortHashMethod is not null && takenHashesPerDeftype is not null)
                    {
                        if (!takenHashesPerDeftype.TryGetValue(defType, out var taken))
                        {
                            taken = [];
                            takenHashesPerDeftype[defType] = taken;
                        }

                        giveShortHashMethod.Invoke(null, [def, defType, taken]);
                    }
                }
            }

            foreach (var dbType in touchedDbTypes)
            {
                dbType.GetMethod(
                    "InitializeShortHashDictionary",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null)?.Invoke(null, null);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[Subcore Link] Failed to register new defs during XML hot reload: {ex}");
        }
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement? parameters, params string[] propertyNames)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj)
            return [];

        foreach (var propertyName in propertyNames)
        {
            if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Array)
                continue;

            var items = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        items.Add(value);
                }
            }

            return items;
        }

        return [];
    }

    private static IReadOnlyList<TextureReplacement> ReadTextureReplacements(JsonElement? parameters, string propertyName)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(propertyName, out var prop)
            || prop.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<TextureReplacement>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var texPath = item.TryGetProperty("tex_path", out var tp) && tp.ValueKind == JsonValueKind.String
                ? tp.GetString()
                : null;
            var filePath = item.TryGetProperty("file_path", out var fp) && fp.ValueKind == JsonValueKind.String
                ? fp.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(texPath) && !string.IsNullOrWhiteSpace(filePath))
                items.Add(new TextureReplacement(texPath.Replace('\\', '/').TrimStart('/'), filePath));
        }

        return items;
    }
}
