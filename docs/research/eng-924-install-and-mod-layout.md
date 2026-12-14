# ENG-924: RimWorld 1.7 install layout and mod layout on Linux

Linear: [ENG-924](https://linear.app/nmajestic/issue/ENG-924/map-the-rimworld-17-install-layout) · Milestone v0.1.0

Checked on 2026-12-14 against a native Linux Steam install of RimWorld `1.7.5028 rev893`
(Steam build id `27117547`) with all five expansions installed. Paths were read straight from
disk. Loading rules were confirmed by reading a local decompile of the game, which is not stored
in this repository (see ENG-925 for the legal position). Type and method names are given so
the rules can be re-checked after a game update. No game code is quoted.

`~` below is the user's home folder. `<game>` is the game folder and `<library>` is the Steam
library that holds it.

## Answer

| Question | Answer | How Subcore detects it |
|---|---|---|
| Game folder | `~/.local/share/Steam/steamapps/common/RimWorld` on the test machine | Steam roots → `steamapps/libraryfolders.vdf` → library whose `apps` lists `294100` → `appmanifest_294100.acf` `installdir` |
| Core data | `<game>/Data/Core/` (`About`, `Defs`, `Languages`, `Shaders`). Core's packed assets are `<game>/Assets.zip`, not in `Data/Core` | Fixed path under the game folder |
| DLC data | `<game>/Data/<Name>/` (`About`, `Defs`, `Languages`, `Assets.zip`, and `Patches` for four of the five) | Every folder under `<game>/Data` with `About/About.xml` |
| Local mods folder | `<game>/Mods/` | Fixed path under the game folder |
| Workshop mods folder | `<library>/steamapps/workshop/content/294100/<publishedFileId>/` | Same library as the game. List with `appworkshop_294100.acf` |
| Game version | `<game>/Version.txt` → `1.7.5028 rev893` | Read the file. Cross-check against the `Assembly-CSharp.dll` assembly version |
| Steam build number | `buildid` in `appmanifest_294100.acf` → `27117547` | Read the manifest |
| Installed DLCs | `Data/Royalty`, `Ideology`, `Biotech`, `Anomaly`, `Odyssey` all present | Official folder present with a `Ludeon.RimWorld.*` packageId. Cross-check `steamAppId` against the manifest's `dlcappid` list |
| Save data and config | `~/.config/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/` | `$XDG_CONFIG_HOME` or `~/.config`, then the fixed suffix. `-savedatafolder=` moves config and saves only, not logs or crashes (ENG-926) |
| Mod layout | `About/About.xml`, optional `LoadFolders.xml`, content in load folders such as `Common/` and `1.7/`, assemblies in `<loadFolder>/Assemblies/` | Rules in [Mod layout](#mod-layout) |

Three things here differ from what most modders expect, and Subcore must handle them:

1. **The game's own docs are stale.** `Readme.txt` gives the wrong save path and points at an
   `output_log.txt` and a `Source` folder that do not exist. `Notes for Linux Users.txt` names
   start scripts that are not shipped. `ModUpdating.txt` refers to a "MOD LOAD FOLDERS" section
   it does not contain. Subcore's docs and skills must not repeat any of it.
2. **Textures and sounds are packed.** Core and every DLC ship them in a Zstandard-compressed
   `Assets.zip`. Mods can ship one too, in any load folder. Tools that look for loose
   `Textures/` files will miss most of the game's art.
3. **Every load folder's `Assemblies/` is loaded,** not only the newest version folder's. A DLL
   left in `Common/Assemblies` and another in `1.7/Assemblies` both load.

## Finding the game folder

### Steam roots

A native Steam install keeps its data in one of these. Check them in order and keep every one
that exists, after resolving symlinks and removing duplicates:

1. `~/.local/share/Steam` (the real folder on the test machine)
2. `~/.steam/steam` and `~/.steam/root` (links that Steam's launcher normally creates)

Flatpak Steam (`~/.var/app/com.valvesoftware.Steam/.local/share/Steam`) is out of scope, because
Subcore targets native Steam only. If Subcore finds the game only there, it says so and stops
instead of guessing.

### Libraries

Each Steam root has `steamapps/libraryfolders.vdf`. It is a Valve KeyValues text file. Each
numbered entry has a `path` (the library root) and an `apps` block whose keys are app ids. The
test machine has one library:

```
"libraryfolders"
{
	"0"
	{
		"path"		"/home/<user>/.local/share/Steam"
		"apps"
		{
			"294100"		"1007696062"
			...
		}
	}
}
```

Pick the library whose `apps` contains `294100`, RimWorld's app id (also in
`<game>/steam_appid.txt`). Then read `<library>/steamapps/appmanifest_294100.acf`, which uses the
same format:

| Key | Value on the test machine | Use |
|---|---|---|
| `installdir` | `RimWorld` | Game folder is `<library>/steamapps/common/<installdir>` |
| `buildid` | `27117547` | Steam build number (see [Version](#version-and-build-number)) |
| `StateFlags` | `4` | A bit field. `4` alone means fully installed and up to date. Any other value means Steam has an update, download or validation pending, so warn the user |
| `InstalledDepots` | six depots, five with a `dlcappid` | DLC cross-check (see [DLCs](#installed-dlcs)) |
| `UserConfig` / `BetaKey` | `public` | A beta branch means a different game build. Report it in `subcore doctor` |

Do not trust the `apps` block alone. Steam can leave a stale entry after a library is moved.
Always confirm the manifest exists and `<game>/Version.txt` is readable.

### Overrides

Detection must be overridable, in this order of precedence:

1. CLI flag (`--game-dir`)
2. `SUBCORE_GAME_DIR` environment variable
3. `game_dir` in the Subcore config file (ENG-932)
4. Auto-detection as above

Whatever the source, validate the folder the same way: `Version.txt`, `Assembly-CSharp.dll` and
`Data/Core/About/About.xml` must all exist. Otherwise fail with the path that was checked.

## The game folder

The game is a self-contained .NET 10 app on the Waylith engine. There is no `RimWorld_Data` or
`RimWorldLinux_Data` folder on disk. The game still calls its data path
`<game>/RimWorld_Data`, but that folder exists only inside the root asset pack. ENG-925 lists the
assemblies. The folders and files that matter for Subcore are:

```
<game>/
  RimWorld                      native host executable
  RimWorld.dll                  entry point and engine glue
  Assembly-CSharp.dll           all game code (mods compile against this)
  RimWorld.runtimeconfig.json   runtime switches (see ENG-925)
  Version.txt                   "1.7.5028 rev893"
  steam_appid.txt               "294100"
  Assets.zip                    Core's packed textures, sounds, fonts and engine shaders (~256 MB)
  ModUpdating.txt               Ludeon's modding notes (partly stale)
  Data/                         Core and the official expansions, laid out as mods
    Core/  Royalty/  Ideology/  Biotech/  Anomaly/  Odyssey/
  Mods/                         local mods
```

The game finds `Data/` and `Mods/` as siblings of its data path, so they are always directly
under `<game>` (`Verse.GenFilePaths.OfficialModsFolderPath` and `ModsFolderPath`). The game
creates either folder if it is missing.

## Core and DLC content

Each folder under `Data/` is loaded exactly like a mod. Counts are for `1.7.5028`:

| Folder | packageId | steamAppId | Defs XML | Patches | Languages | Assets.zip entries |
|---|---|---|---|---|---|---|
| `Core` | `Ludeon.RimWorld` | none | 554 | none | English folder + 28 `.tar` | none (uses `<game>/Assets.zip`, 6,150 entries) |
| `Royalty` | `Ludeon.RimWorld.Royalty` | 1149640 | 148 | 2 | English folder + 21 `.tar` | 671 |
| `Ideology` | `Ludeon.RimWorld.Ideology` | 1392840 | 212 | 1 | English folder + 21 `.tar` | 1,488 |
| `Biotech` | `Ludeon.RimWorld.Biotech` | 1826140 | 219 | 5 | English folder + 19 `.tar` | 2,131 |
| `Anomaly` | `Ludeon.RimWorld.Anomaly` | 2380740 | 198 | none | English folder + 19 `.tar` | 2,196 |
| `Odyssey` | `Ludeon.RimWorld.Odyssey` | 3022790 | 231 | 6 | English folder + 19 `.tar` | 2,561 |

What each folder holds and how Subcore should read it:

- **`About/`** holds `About.xml` and `Preview.png`. Official `About.xml` files carry
  `forceLoadBefore` and `forceLoadAfter`, which fix the official load order: Core, Royalty,
  Ideology, Biotech, Anomaly, Odyssey. Core's file has no `name` or `supportedVersions`.
- **`Defs/`** holds loose XML in subfolders by def type (`ThingDefs_Items`, `ShaderDefs`, and so
  on). The def database (ENG-958) reads these directly. There are no load folders or version
  folders inside `Data/`.
- **`Patches/`** holds loose PatchOperation XML. Core has none, and Anomaly has none.
- **`Languages/`** holds English as a plain folder (`Keyed`, `Strings`, and for Core also
  `DefInjected`, `LanguageInfo.xml` and `LangIcon.png`). Every other language is one `.tar` file
  named `<FolderName> (<NativeName>).tar`, for example `German (Deutsch).tar`. The game reads tars
  as folders. Subcore must do the same to check keys in other languages.
- **`Shaders/`** exists only in Core. It holds 225 GLSL sources (`*.glsl`, split into `Map/` and
  `World/`) next to `*.spv-cache` files, which are compiled SPIR-V caches. ShaderDefs in
  `Defs/ShaderDefs` and `Defs/Misc/ShaderTypeDefs` refer to them. The game looks for a `Shaders/`
  folder in every load folder of every mod (`Verse.ShaderDefRegistry`), so mods can ship GLSL
  too. No DLC ships a `Shaders/` folder in 1.7.5028.
- **`Assets.zip`** holds the packed textures and sounds. See below.

### Packed assets (`Assets.zip`)

`<game>/Assets.zip` is Core's pack. It is mounted over the virtual `<game>/RimWorld_Data`, so its
entries appear as `Resources/Textures/...`, `Resources/Sounds/...`, `Resources/Fonts/...`,
`Resources/Backstories/...` and `Resources/Text/...`, plus engine shaders under
`Rendering/Shaders/` and hashed `shaders/*.spv-cache`. Each DLC's `Assets.zip` sits in its own
folder and has `Textures/...` and `Sounds/...` at the top level, mirroring a mod's loose folders.

The format matters to tooling:

- It is a normal zip directory, but entries use **Zstandard compression (zip method 93)**.
  Python's `zipfile` before 3.14 and .NET's `ZipArchive` can list entries but cannot read them. Reading
  contents needs a Zstandard-aware zip reader. `ZstdSharp` ships with the game; Subcore should
  take its own copy from NuGet.
- Textures are stored pre-baked as `<original name>.dds.split`, for example
  `Things/Plant/Agave/AgaveA.psd.dds.split`. The original extension (`.png` or `.psd`) is kept
  inside the name, so a texture path a def refers to (`Things/Plant/Agave/AgaveA`) maps to
  `<path>.<ext>.dds.split`. Sounds are plain `.ogg`.
- Each pack has a `bake.manifest` at its root. A pack without one is treated as empty, and the
  game logs a warning.
- The game opens the root pack at startup. The `-AssetPack <path>` switch points it at another
  file, and `-NoAssetPack` turns it off. For every load folder of every mod, Core and DLC
  included, the game also mounts `<loadFolder>/Assets.zip` if one exists
  (`UnityStubs.ContentPacks.MountLoadFolder`, called from `Verse.ModContentPack`).

To check that a texture or sound path exists, Subcore needs the entry list of every pack plus
every loose file. It never needs to decode the image data for that.

## Version and build number

There are three numbers, and Subcore should record all three in its cache key (ENG-951):

| Number | Where | Value | Meaning |
|---|---|---|---|
| Game version | `<game>/Version.txt` | `1.7.5028 rev893` | What the game shows and logs. Major.minor is the mod-compatibility version (`1.7`) |
| Assembly version | `Assembly-CSharp.dll` metadata | `1.7.9833.26819` | Source of the game version (see below) |
| Steam build id | `appmanifest_294100.acf` `buildid` | `27117547` | Changes on every Steam push, including hotfixes that keep the game version |

The game computes its version from the assembly version (`RimWorld.VersionControl`):

- build = assembly build − 4805 → `9833 − 4805 = 5028`
- rev = assembly revision × 2 ÷ 60, rounded down → `26819 × 2 ÷ 60 = 893`
- build date = 1 January 2000 + assembly build days → 3 December 2026

So Subcore can read the version without running the game, in two ways. One reads
`Version.txt`. The other reads the assembly version with `System.Reflection.Metadata`, which
loads nothing. Use `Version.txt` first and the assembly as a check. If they disagree, the install
is broken or half-updated, so stop and say so.

`<config>/Config/ModsConfig.xml` also has a `<version>`, but that is the version that last
*ran*. Never treat it as the installed version.

Mod compatibility only compares major.minor (`VersionControl.IsCompatible`). Version folders
and `<supportedVersions>` entries use `1.7`, never the build number.

## Installed DLCs

The game treats a DLC as installed when both of these hold
(`Verse.ModLister.RebuildModList` and `TryAddMod`):

1. `<game>/Data/<Name>/About/About.xml` exists.
2. If Steam is running, Steam reports that DLC as installed for the `steamAppId` in that
   `About.xml`. If Steam is not running, the folder alone counts.

Subcore cannot ask Steam directly without the Steamworks API, so it detects them like this:

1. List `<game>/Data/*/About/About.xml`. Read `packageId` and `steamAppId`.
2. Keep entries whose packageId starts with `Ludeon.RimWorld`. Compare case-insensitively,
   because the game lowercases packageIds everywhere (`ModsConfig.xml` stores
   `ludeon.rimworld.biotech`).
3. Cross-check each `steamAppId` against the `dlcappid` values under `InstalledDepots` in
   `appmanifest_294100.acf`. On the test machine all five match. If a folder exists but its
   `dlcappid` is missing, Steam no longer considers it installed. Report it as
   "folder present, not owned or not installed" and leave it out of the def database. That
   matches what the game does when Steam is running.

Do not use these as signals:

- **`knownExpansions` in `ModsConfig.xml`** lists the expansions the player has *seen*, so the
  game can show a "new expansion" notice. It is not an install list.
- **`activeMods` in `ModsConfig.xml`** tells you which DLCs are *active*, not installed. ENG-936
  owns the active list.

DLC packageIds and app ids are fixed facts of the game, not third-party mod names, so Subcore
may hard-code them as a table for messages. Detection itself must come from disk, so a sixth
expansion works without a code change.

## Mod folders

### Local mods: `<game>/Mods/`

The game scans each direct subfolder of `<game>/Mods` (`ModLister.RebuildModList`). A subfolder
is a mod if it has `About/About.xml`. Nothing else is scanned. `Mods/` is the deploy target for
`subcore deploy` (ENG-933).

### Workshop mods: `<library>/steamapps/workshop/content/294100/<publishedFileId>/`

Workshop items live under the library that holds the game, one folder per published file id.
`<library>/steamapps/workshop/appworkshop_294100.acf` lists every installed item with its size,
update time and manifest. The test machine has 146 items.

The game does **not** scan this folder. It asks Steam for the user's subscribed items. A folder
left after unsubscribing still exists on disk but is not loaded. Subcore should read the folder
for def and Harmony indexing, and should mark any item that is missing from
`appworkshop_294100.acf` as "on disk, not subscribed".

Each Workshop item has `About/PublishedFileId.txt`, which holds its id. A local mod with that
file has been uploaded before. Subcore should keep that file in `subcore package` output and
never invent one.

### Duplicate packageIds

The game refuses two mods with the same packageId, with one exception. A local mod and a Workshop
mod may share one. The Workshop copy is then known internally as `<packageId>_steam`, and
`IfModActive`, `IfModActiveAll` and `IfModNotActive` ignore that suffix. Subcore's deploy and test-launch code must
handle a developer who has both the local and the published copy of a mod installed.

## Save data and config

`<config>` = `$XDG_CONFIG_HOME/unity3d/Ludeon Studios/RimWorld by Ludeon Studios/`, falling back
to `~/.config/...` when `XDG_CONFIG_HOME` is unset (`RimWorldWaylith.Bootstrap.ResolvePersistentDataRoot`).
The game's `Readme.txt` gives `~/.config/unity3d/Ludeon Studios/RimWorld/`, which is wrong.

The `-savedatafolder=<path>` switch moves `Config` and `Saves`, but **not** `Logs` or
`Crashes`: ENG-926 observed `Player.log` and crash dumps staying under `<config>` with the
switch set (see [ENG-926](eng-926-logs-and-config.md#paths)). The game uses the value as given,
so a relative path depends on the working directory, not on the game folder as `Readme.txt`
claims. Subcore's test launches (ENG-936, ENG-939) should instead set `XDG_CONFIG_HOME` to a
folder of their own, which moves everything at once, so they never touch the player's real mod
list, saves or log. Reuse one such folder per test setup rather than a new one each run: it
keeps the game's caches warm ([findings](../findings/v0.1.0.md#9-a-throwaway-profile-per-run-or-one-per-test-setup)).

Subfolders on the test machine: `Config` (`ModsConfig.xml`, `Prefs.xml` and others), `Saves`,
`Scenarios`, `Xenotypes`, `Logs`, `Crashes`, `ShaderCache`, `TextureCache`, `HardwareProfile`,
`WorkshopUpload`, plus folders that individual mods create. ENG-926 owns the log and config files
and their formats.

## Mod layout

### The `About` folder

`About/About.xml` is the only required file. The game looks for the folder named exactly `About`,
which is case-sensitive on Linux, and then resolves `About.xml`, `Preview.png` and `ModIcon.png`
inside it without regard to case.

| File | Required | Notes |
|---|---|---|
| `About/About.xml` | Yes | `ModMetaData` root. Fields below |
| `About/Preview.png` | No | Shown on the mod page. Recommended aspect ratio 2.468:1 |
| `About/ModIcon.png` | No | Small icon in the mod list. An `About.xml` `<modIconPath>` texture path takes priority |
| `About/PublishedFileId.txt` | No | Written by the game on first Workshop upload |

`About.xml` fields the 1.7 game reads (`Verse.ModMetaData.ModMetaDataInternal`):

| Field | Notes |
|---|---|
| `packageId` | Required. 1 to 60 characters, letters, digits and dots, at least one dot, no leading, trailing or repeated dots. Must not contain "Ludeon". Missing → warning, and one is generated from author and name |
| `name`, `shortName` | Optional. A missing `name` falls back to the folder name (`Workshop mod <id>` for Workshop items). Always set it |
| `author`, `authors` | `author` defaults to "Anonymous" |
| `supportedVersions` | Required list of `X.Y`. Missing → warning, empty → error |
| `description`, `url` | Optional |
| `modVersion` | Optional free-form mod version string |
| `modIconPath` | Optional texture path for the list icon |
| `steamAppId` | Official content only |
| `modDependencies` | List of `packageId`, `displayName`, and `steamWorkshopUrl` or `downloadUrl` |
| `loadBefore`, `loadAfter`, `incompatibleWith` | Lists of packageIds |
| `forceLoadBefore`, `forceLoadAfter` | Lists of packageIds. The load order the player cannot override. Official content uses these |
| `descriptionsByVersion`, `modDependenciesByVersion`, `loadBeforeByVersion`, `loadAfterByVersion`, `incompatibleWithByVersion` | Per-version overrides keyed `<v1.7>` |

Unknown fields are errors unless they carry `IgnoreIfNoMatchingField="True"`.

### Load folders

A mod's content does not have to sit in its root. The game builds an ordered list of *load
folders* for each mod and reads every content type from each of them
(`Verse.ModContentPack.InitLoadFolders`).

**With `LoadFolders.xml`** in the mod root (file name matched case-insensitively):

```xml
<loadFolders>
  <v1.7>
    <li>/</li>
    <li>Common</li>
    <li IfModActive="Ludeon.RimWorld.Biotech">Compat/Biotech</li>
    <li>1.7</li>
  </v1.7>
</loadFolders>
```

1. The game looks for an entry keyed by the full current version (`1.7.5028`). No real mod
   defines one.
2. Otherwise it takes the highest defined version that is not newer than the game. Here that is
   `v1.7`. Version keys are compared as text, so this will pick `1.9` over `1.10` when 1.10
   ships. Subcore's lint should flag that case.
3. Otherwise it uses a `default` entry, which is deprecated.
4. If none match, it falls back to the rules without `LoadFolders.xml` below.

Within the chosen list, **later entries win**. The last folder listed has the highest priority.
`/` or `\` means the mod root. Each `<li>` can carry `IfModActive` (any of a comma-separated list
of packageIds), `IfModActiveAll` (all of them) and `IfModNotActive` (none of them). PackageIds are
matched case-insensitively and ignore the `_steam` suffix.

The game's own checks (shown in the mod list as warnings) flag: an empty version list, a folder
listed twice, a malformed version key, `default`, versions out of ascending order, a listed folder
that does not exist, and a version key that is not in `supportedVersions`.

**Without `LoadFolders.xml`**, the load folders are, from highest to lowest priority:

1. `<mod>/1.7/` if it exists. Otherwise the folder with the highest `X.Y` name not newer than the
   game. If every version folder is newer, the oldest of them is used.
2. `<mod>/Common/` if it exists.
3. `<mod>/` (the root).

That fallback is how most mods work. On the test machine 103 of 146 Workshop items have no
`LoadFolders.xml`.

### Content folders inside a load folder

Folder names are case-sensitive on Linux, and the game uses exactly these:

| Folder | Content | How layering works |
|---|---|---|
| `Defs/` | `*.xml` in any subfolder layout. Names starting with `.` are skipped | Files are keyed by path relative to the load folder. A file in a higher-priority folder replaces the file with the same relative path in a lower one. The survivors load sorted by that path, ignoring case |
| `Patches/` | PatchOperation `*.xml` | Same as Defs |
| `Languages/<Language>/` | `Keyed/`, `DefInjected/`, `Strings/`. A `.tar` is read like a folder | Every load folder that has the language is read |
| `Textures/` | `.png`, `.jpg`, `.jpeg`, `.psd`, `.dds` | Same as Defs, by relative path |
| `Sounds/` | `.ogg`, `.wav`, `.mp3`, `.xm`, `.it`, `.mod`, `.s3m` | Same as Defs, by relative path |
| `Shaders/` | `.glsl` sources for ShaderDefs | Every load folder's `Shaders/` is searched |
| `Assemblies/` | `.dll` | See below |
| `Assets.zip` | Packed `Textures/` and `Sounds/` for this load folder | Mounted over the load folder, so its entries appear as if they were loose files there |

### Where assemblies go

The game loads `.dll` files from `Assemblies/` (including subfolders) in **every** load folder
(`Verse.ModAssemblyHandler` with `GetAllFilesForModPreserveOrder`):

- It walks load folders from lowest to highest priority, and loads files sorted by name within
  each folder.
- If two load folders have a file at the same relative path, for example
  `Assemblies/MyMod.dll`, only the one from the higher-priority folder loads.
- Files with *different* names in different load folders all load. A stale `Common/Assemblies/Old.dll`
  loads alongside `1.7/Assemblies/New.dll`, which is a common source of duplicate Harmony patches.

The Workshop survey on the test machine shows the convention clearly. Of 358 `Assemblies/`
folders containing DLLs, 304 are `<X.Y>/Assemblies/`, 47 are under some other load folder
(`Common`, compatibility folders, nested version folders), and only 7 are at the mod root.

**Rule for Subcore:** build output goes to `<mod>/1.7/Assemblies/`. `subcore check` warns
when the same assembly name is loaded from two active load folders, and when a DLL sits in the
mod root or `Common/`, because it then loads for every game version. DLLs in `IfModActive`
compatibility folders are fine.

### Recommended layout

This is the layout `subcore new` (ENG-985) should generate, and what `subcore check` should
expect. It matches what Ludeon's notes describe and what most 1.7 Workshop mods do:

```
MyMod/
  About/
    About.xml             packageId, name, author, supportedVersions = [1.7]
    Preview.png
    ModIcon.png           optional
  LoadFolders.xml         <v1.7>: Common, then 1.7 (1.7 wins)
  Common/                 content shared by every game version
    Defs/
    Patches/
    Languages/English/Keyed/
    Textures/
    Sounds/
  1.7/                    content for 1.7 only
    Assemblies/           build output, MyMod.dll
    Defs/                 1.7-only defs or replacements
    Patches/
  Source/                 C# projects. Not a load folder, so the game ignores it
```

Notes:

- Write `LoadFolders.xml` explicitly, even though the fallback would give the same result. It
  makes the load order obvious and lets `IfModActive` compatibility folders be added later.
- Keep `Source/` and any `.git` outside every load folder. `subcore package` (ENG-1008) must
  leave out `Source/`, `.git`, `.gitkeep`, `obj/` and `bin/`.
- Before a Workshop upload, the game bakes each load folder's `Textures/` and `Sounds/` into
  `<loadFolder>/Assets.zip` (the "build asset pack" option in the upload dialog, on by default).
  It can also leave the loose source textures out. `-BakeModAssetPacks=<mod folder>` does the
  same bake from the command line. ENG-987 should use that switch instead of baking itself.
  When a load folder has a pack, the game looks a texture up in the pack before the loose file.
  Mod packs record stamps of their sources, but Subcore should not rely on that during
  development. Never keep a generated `Assets.zip` in the source tree. Git-ignore it and let
  `subcore package` or the upload build it.

## Detection summary

What ENG-932 (`subcore` config and detection) should implement:

| Item | Path | Detection | Failure |
|---|---|---|---|
| Steam roots | `~/.local/share/Steam`, `~/.steam/steam`, `~/.steam/root` | Exist, resolve symlinks, remove duplicates | None found → ask for `--game-dir` |
| Library | `<root>/steamapps/libraryfolders.vdf` | Entry whose `apps` contains `294100` | Not listed → ask for `--game-dir` |
| Game folder | `<library>/steamapps/common/<installdir>` | `appmanifest_294100.acf` `installdir`, then validate | Validation fails → show the checked path |
| Install state | `appmanifest_294100.acf` `StateFlags` | `4` = ready | Other → warn that Steam is updating |
| Game version | `<game>/Version.txt` | Parse `X.Y.B revR` | Disagrees with `Assembly-CSharp.dll` → stop |
| Steam build | `appmanifest_294100.acf` `buildid` | Read | Missing → use the game version only |
| Core | `<game>/Data/Core` | `About/About.xml` packageId `Ludeon.RimWorld` | Missing → broken install |
| DLCs | `<game>/Data/*` | `Ludeon.RimWorld.*` packageIds, `steamAppId` in manifest `dlcappid` list | Folder without depot → report, leave out |
| Core packed assets | `<game>/Assets.zip` | Exists, has `bake.manifest` | Missing → broken install |
| DLC packed assets | `<game>/Data/<Name>/Assets.zip` | Exists | Missing → broken install |
| Local mods | `<game>/Mods/*` | Subfolders with `About/About.xml` | None → empty list |
| Workshop mods | `<library>/steamapps/workshop/content/294100/*` | Subfolders with `About/About.xml`. Subscribed if listed in `appworkshop_294100.acf` | Folder missing → empty list |
| Save data and config | `${XDG_CONFIG_HOME:-~/.config}/unity3d/Ludeon Studios/RimWorld by Ludeon Studios` | Exists | Missing → game never ran. Say so |

## How to reproduce

All of this is read-only.

```sh
STEAM=~/.local/share/Steam
cat "$STEAM/steamapps/libraryfolders.vdf"
cat "$STEAM/steamapps/appmanifest_294100.acf"
GAME="$STEAM/steamapps/common/RimWorld"
cat "$GAME/Version.txt"
ls "$GAME/Data" "$GAME/Mods"
grep -h -o '<packageId>[^<]*\|<steamAppId>[^<]*' "$GAME"/Data/*/About/About.xml
python3 -c 'import zipfile,sys; z=zipfile.ZipFile(sys.argv[1]); print(len(z.namelist()), {i.compress_type for i in z.infolist()})' "$GAME/Assets.zip"
ls "$STEAM/steamapps/workshop/content/294100" | wc -l
```

The loading rules come from these types in a local decompile of `Assembly-CSharp.dll`,
`RimWorld.dll` and `UnityStubs.dll` (`1.7.5028`). Re-read them after each game update:
`Verse.GenFilePaths`, `Verse.ModLister`, `Verse.ModMetaData`, `Verse.ModLoadFolders`,
`Verse.LoadFolder`, `Verse.ModContentPack`, `Verse.ModAssemblyHandler`, `Verse.ShaderDefRegistry`,
`RimWorld.VersionControl`, `RimWorldWaylith.Bootstrap`, `RimWorldWaylith.ModAssetPackBake`,
`UnityStubs.ContentPacks` and `UnityStubs.ModAssetPacks`.
