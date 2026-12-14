#!/usr/bin/env python3
"""Research prototype for ENG-927: launch RimWorld 1.7 with a chosen mod list
straight into a test map, wait until the map is live, then close the game.

This is a spike, not the shipped CLI. `subcore launch` (ENG-939) and
`subcore stop` (ENG-941) reimplement it in C#. Findings and measurements are
in docs/research/eng-927-launch.md.

Linux only, native Steam install, Python 3.9+ standard library only.

    rwlaunch.py --install-probe                 # once, after building the probe (installs, then exits)
    rwlaunch.py                                 # probe only, into a test map, then close
    rwlaunch.py --mods <dependency.id>,<your.mod> --window hidden
    rwlaunch.py --keep-open                     # leave the game running

Each run uses an isolated profile: XDG_CONFIG_HOME points at the profile, so
the game's config, mod list, saves, logs and crashes all land there. The
player's own config, mod list, saves and logs are never touched;
`--install-probe` writes the probe into <game>/Mods. Runs with different
--profile values can run side by side; a run locks <profile>.lock for as long
as the game runs.
"""

from __future__ import annotations

import argparse
import fcntl
import os
import re
import shutil
import signal
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import IO

APP_ID = "294100"
CORE_ID = "ludeon.rimworld"
PROBE_ID = "subcore.launchprobe"
PROBE_FOLDER = "SubcoreLaunchProbe"  # folder name under <game>/Mods
PROBE_SRC = Path(__file__).resolve().parent / "launchprobe"
PROFILE_MARKER = ".subcore-profile"  # only folders holding this are deleted by --fresh
KIND_FILE = ".subcore-graphics"  # "graphics" or "headless": the kind of the last run that started the game

# Must match launchprobe/Source/Probe.cs.
MARK_DEFS = "[SubcoreLaunchProbe] defs-loaded"
MARK_READY = "[SubcoreLaunchProbe] map-ready"
MARK_MENU = "[SubcoreLaunchProbe] menu-ready"
MARK_ACTIVE = "[SubcoreLaunchProbe] active-mods="  # followed by the lowercased package IDs in load order, comma-separated
PROBE_QUIT_ENV = "SUBCORE_LAUNCHPROBE_QUIT"

# Written by the game itself.
MARK_NEW_GAME = "Initializing new game with mods:"
MARK_LOG_CLOSED = "INFO Log closed."
MARK_CMDLINE_MODS = "Running with command line mod list:"
MARK_MOD_REJECTED = re.compile(r"-mod: (?:'[^']*' is not in the local Mods folder|no installed mod matches '[^']*')")
# Lines after which the run cannot reach a usable map. The game stays open
# after most of these, so waiting for the timeout would only waste time.
# (kind, needle, why). On a crash the game writes a crash report zip and
# exits by itself, so it is not signalled; the others are.
FATAL = (
    ("async", "Exception from asynchronous event", "a load step threw (quicktest or def loading failed)"),
    ("reset", "Resetting mods config and trying again", "the game rejected the mod list and reset it"),
    ("crash", "[Crash] === CRASH ===", "the game crashed"),
)
LOG_PID = re.compile(r"^Process:\s+pid (\d+)\s*$", re.M)
LOG_STARTED = re.compile(r"^Started:\s+(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})(?:\s+[+-]\d\d:\d\d)?\s*$", re.M)
# Entry timestamps are local time without an offset (the same offset as the
# Started header). The level is right-aligned to 5 characters.
LOG_ENTRY = re.compile(r"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) (TRACE|DEBUG| INFO| WARN|ERROR| CRIT)(?: \[([^\]]+)\])? (.*)$")
LOG_TS_FORMAT = "%Y-%m-%d %H:%M:%S.%f"
DLC_APPID = re.compile(r'"dlcappid"\s+"(\d+)"')
WORKSHOP_ITEMS_INSTALLED = re.compile(r'"WorkshopItemsInstalled"\s*\{')
WORKSHOP_ITEM_KEY = re.compile(r'"(\d+)"\s*\{')

GAME_ROOT_SUFFIX = Path("unity3d/Ludeon Studios/RimWorld by Ludeon Studios")
DEFAULT_PROFILE = Path(os.environ.get("XDG_CACHE_HOME") or str(Path.home() / ".cache")) / "subcore/profiles/test"


class LaunchError(Exception):
    pass


class Interrupted(BaseException):
    """Raised from the SIGTERM/SIGHUP handler so the cleanup path stops the game."""

    def __init__(self, signum: int):
        super().__init__(signum)
        self.signum = signum


def warn(msg: str) -> None:
    print(f"warning: {msg}", file=sys.stderr)


# ---------------------------------------------------------------- discovery


def steam_roots() -> list[Path]:
    # Native Steam only; Flatpak Steam is out of scope (ENG-924).
    home = Path.home()
    seen, out = set(), []
    for p in (home / ".local/share/Steam", home / ".steam/steam", home / ".steam/root"):
        if p.is_dir() and p.resolve() not in seen:
            seen.add(p.resolve())
            out.append(p.resolve())
    return out


def steam_libraries() -> list[Path]:
    libs: list[Path] = []
    for root in steam_roots():
        vdf = root / "steamapps/libraryfolders.vdf"
        if vdf.is_file():
            libs += [Path(m.group(1)) for m in re.finditer(r'"path"\s+"([^"]+)"', vdf.read_text(encoding="utf-8", errors="replace"))]
        libs.append(root)
    out, seen = [], set()
    for lib in libs:
        if lib.is_dir() and lib.resolve() not in seen:
            seen.add(lib.resolve())
            out.append(lib.resolve())
    return out


def find_game(explicit: str | None) -> Path:
    candidates = [Path(explicit).expanduser()] if explicit else [lib / "steamapps/common/RimWorld" for lib in steam_libraries()]
    for c in candidates:
        if (c / "RimWorld").is_file() and (c / "Version.txt").is_file():
            return c.resolve()
    raise LaunchError("RimWorld not found. Pass --game /path/to/RimWorld.")


@dataclass
class About:
    package_id: str | None = None          # lowercased
    steam_app_id: int | None = None
    load_before: set[str] = field(default_factory=set)  # loadBefore + forceLoadBefore, lowercased


def read_about(mod_dir: Path) -> About:
    """The parts of About/About.xml the launcher needs."""
    try:
        root = ET.parse(mod_dir / "About/About.xml").getroot()
    except (OSError, ET.ParseError):
        return About()
    pid = root.findtext("packageId")
    app = root.findtext("steamAppId")
    before = {li.text.strip().lower()
              for tag in ("loadBefore", "forceLoadBefore")
              for li in root.findall(f"{tag}/li") if li.text and li.text.strip()}
    return About(package_id=pid.strip().lower() if pid and pid.strip() else None,
                 steam_app_id=int(app.strip()) if app and app.strip().isdigit() else None,
                 load_before=before)


def game_library(game: Path) -> Path:
    """The Steam library holding the game (<library>/steamapps/common/<installdir>)."""
    return game.parent.parent.parent


def owned_dlc_app_ids(game: Path) -> set[int] | None:
    """DLC app IDs from the Steam app manifest of the library holding the
    game, or None if the manifest could not be read. A manifest with no
    dlcappid entries means the base game only: an empty set."""
    manifest = game_library(game) / "steamapps" / f"appmanifest_{APP_ID}.acf"
    try:
        text = manifest.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    return {int(m.group(1)) for m in DLC_APPID.finditer(text)}


def subscribed_workshop_ids(lib: Path) -> set[str] | None:
    """Published file IDs listed under "WorkshopItemsInstalled" in
    <lib>/steamapps/workshop/appworkshop_294100.acf, or None if the file
    could not be read. The game asks Steam for subscribed items instead of
    scanning the folder, so a folder left behind after unsubscribing is on
    disk but does not load (ENG-924)."""
    acf = lib / "steamapps/workshop" / f"appworkshop_{APP_ID}.acf"
    try:
        text = acf.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    m = WORKSHOP_ITEMS_INSTALLED.search(text)
    if not m:
        return set()
    # Valve KeyValues: take everything up to the brace that closes the block.
    depth, i = 1, m.end()
    while i < len(text) and depth:
        if text[i] == "{":
            depth += 1
        elif text[i] == "}":
            depth -= 1
        i += 1
    return set(WORKSHOP_ITEM_KEY.findall(text[m.end():i - 1]))


@dataclass
class Inventory:
    game: Path
    version: str
    expansions: list[str] = field(default_factory=list)     # owned Data/* except Core, in release order
    local: dict[str, Path] = field(default_factory=dict)    # <game>/Mods
    workshop: dict[str, Path] = field(default_factory=dict)  # workshop/content/294100, subscribed only
    unsubscribed: dict[str, Path] = field(default_factory=dict)  # Workshop folders on disk the game will not load
    about: dict[str, About] = field(default_factory=dict)   # package ID -> About.xml of the copy that loads

    def where(self, pkg: str) -> str | None:
        if pkg == CORE_ID or pkg in self.expansions:
            return "data"
        if pkg in self.local:
            return "local"
        if pkg in self.workshop:
            return "workshop"
        return None


def inventory(game: Path) -> Inventory:
    inv = Inventory(game=game, version=(game / "Version.txt").read_text(encoding="utf-8").strip())
    owned = owned_dlc_app_ids(game)
    if owned is None:
        warn(f"could not read {game_library(game) / 'steamapps' / f'appmanifest_{APP_ID}.acf'}; "
             "treating every Data/* folder as an installed expansion")
    dlc: list[tuple[int, str]] = []
    for d in sorted((game / "Data").iterdir()):
        about = read_about(d) if d.is_dir() else About()
        pid, app = about.package_id, about.steam_app_id
        if not pid:
            continue
        if pid != CORE_ID:
            # Steam can leave Data/<DLC> folders behind for expansions the
            # account does not own; activating those fails.
            if owned is not None and app not in owned:
                warn(f"skipping {d.name} ({pid}): steamAppId {app} is not an installed DLC in the app manifest")
                continue
            dlc.append((app if app is not None else 1 << 62, pid))
        inv.about[pid] = about
    # Expansions must load in release order: later ones build on defs from
    # earlier ones. Alphabetical order (Odyssey before Royalty) breaks defs
    # and makes -quicktest throw. Steam app IDs increase with release date,
    # so sorting by them gives release order without a hard-coded list.
    inv.expansions = [pid for _, pid in sorted(dlc)]
    if (game / "Mods").is_dir():
        for d in sorted((game / "Mods").iterdir()):
            about = read_about(d) if d.is_dir() else About()
            if about.package_id:
                inv.local[about.package_id] = d
                inv.about.setdefault(about.package_id, about)
    # Workshop items live in the library that holds the game. Other libraries
    # are only a fallback for when that library has no Workshop folder.
    lib = game_library(game)
    ws_libs = [lib] if (lib / "steamapps/workshop/content" / APP_ID).is_dir() else steam_libraries()
    for lib in ws_libs:
        ws = lib / "steamapps/workshop/content" / APP_ID
        if not ws.is_dir():
            continue
        subscribed = subscribed_workshop_ids(lib)
        if subscribed is None:
            warn(f"could not read {lib / 'steamapps/workshop' / f'appworkshop_{APP_ID}.acf'}; "
                 f"treating every folder in {ws} as a subscribed Workshop item")
        for d in sorted(ws.iterdir()):
            about = read_about(d) if d.is_dir() else About()
            if not about.package_id:
                continue
            if subscribed is not None and d.name not in subscribed:
                inv.unsubscribed.setdefault(about.package_id, d)
                continue
            inv.workshop.setdefault(about.package_id, d)
            inv.about.setdefault(about.package_id, about)
    return inv


def install_probe(game: Path) -> Path:
    dll = PROBE_SRC / "1.7/Assemblies/SubcoreLaunchProbe.dll"
    if not dll.is_file():
        raise LaunchError(f"probe not built. Run: dotnet build -c Release {PROBE_SRC / 'Source'} -p:RimWorldDir={game}")
    dest = game / "Mods" / PROBE_FOLDER
    if dest.exists():
        shutil.rmtree(dest)
    shutil.copytree(PROBE_SRC / "About", dest / "About")
    shutil.copytree(PROBE_SRC / "1.7", dest / "1.7")
    return dest


# ------------------------------------------------------------------ profile


def resolve_mod_list(inv: Inventory, requested: list[str], with_dlc: bool) -> list[str]:
    requested = list(dict.fromkeys(m.strip().lower() for m in requested if m.strip()))
    if PROBE_ID not in requested:
        requested.append(PROBE_ID)
    missing = [m for m in requested if inv.where(m) is None]
    if missing:
        hint = " Run with --install-probe first." if PROBE_ID in missing else ""
        stale = [f"{m} ({inv.unsubscribed[m]})" for m in missing if m in inv.unsubscribed]
        if stale:
            hint += (" On disk in the Workshop folder but not subscribed in Steam, so the game would not load: "
                     + ", ".join(stale) + ".")
        raise LaunchError(f"not installed: {', '.join(missing)}.{hint}")
    # Mods that declare loadBefore/forceLoadBefore Core first (in the order
    # given), then Core, then the DLCs in release order, then the rest in the
    # order given. This covers the cases a test run needs; full
    # loadBefore/loadAfter sorting is ENG-937.
    head = [m for m in requested if m != CORE_ID and m not in inv.expansions
            and CORE_ID in inv.about.get(m, About()).load_before]
    dlc = inv.expansions if with_dlc else [m for m in inv.expansions if m in requested]
    rest = [m for m in requested if m not in head and m != CORE_ID and m not in inv.expansions]
    return head + [CORE_ID] + dlc + rest


def write_config(game_root: Path, inv: Inventory, active: list[str]) -> None:
    cfg = game_root / "Config"
    cfg.mkdir(parents=True, exist_ok=True)

    root = ET.Element("ModsConfigData")
    ET.SubElement(root, "version").text = inv.version
    am = ET.SubElement(root, "activeMods")
    for m in active:
        ET.SubElement(am, "li").text = m
    ke = ET.SubElement(root, "knownExpansions")
    for m in inv.expansions:  # all installed, so no "new expansion" popup
        ET.SubElement(ke, "li").text = m
    ET.indent(root)
    ET.ElementTree(root).write(cfg / "ModsConfig.xml", encoding="utf-8", xml_declaration=True)

    # Keep whatever the game wrote on an earlier run; only force what the
    # loop depends on. Dev mode is not needed for -quicktest, but test runs
    # want dev tools and the extra config-error checks it enables.
    prefs_path = cfg / "Prefs.xml"
    try:
        prefs = ET.parse(prefs_path).getroot()
    except (OSError, ET.ParseError):
        prefs = ET.Element("PrefsData")
    for key, val in (("devMode", "True"), ("runInBackground", "True")):
        node = prefs.find(key)
        if node is None:
            node = ET.SubElement(prefs, key)
        node.text = val
    ET.indent(prefs)
    ET.ElementTree(prefs).write(prefs_path, encoding="utf-8", xml_declaration=True)


def prepare_profile(profile: Path, fresh: bool) -> IO[str]:
    """Locks <profile>.lock (outside the profile, so --fresh cannot delete it
    from under another run), then clears the profile if asked. Returns the
    open lock file; the lock lasts as long as any process holding it."""
    profile.parent.mkdir(parents=True, exist_ok=True)
    lock = Path(str(profile) + ".lock").open("a", encoding="utf-8")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        lock.close()
        raise LaunchError(f"profile {profile} is in use by another run; pass a different --profile") from None
    try:
        if profile.exists():
            if not profile.is_dir():
                raise LaunchError(f"profile {profile} exists and is not a folder")
            if not (profile / PROFILE_MARKER).is_file() and any(profile.iterdir()):
                raise LaunchError(f"{profile} is not empty and was not made by this launcher (no {PROFILE_MARKER}); "
                                  "refusing to use or delete it. Pass a different --profile")
            if fresh:
                shutil.rmtree(profile)
        profile.mkdir(parents=True, exist_ok=True)
        (profile / PROFILE_MARKER).touch()
    except BaseException:
        lock.close()
        raise
    return lock


# --------------------------------------------------------------------- logs


class LogTail:
    """Follows one game process's Player.log. The handle stays open, so a
    later launch renaming the file to Player-prev.log cannot make us read
    someone else's log."""

    def __init__(self, path: Path, pid: int):
        self.path, self.pid = path, pid
        self.fh: IO[str] | None = None
        self.buf = ""
        self.started: datetime | None = None  # the header's Started: time

    def open_if_ours(self) -> bool:
        if self.fh:
            return True
        try:
            fh = self.path.open(encoding="utf-8", errors="replace")
        except OSError:
            return False
        head = fh.read(4096)
        m = LOG_PID.search(head)
        if not m or int(m.group(1)) != self.pid:
            fh.close()
            return False
        s = LOG_STARTED.search(head)
        if s:
            self.started = datetime.strptime(s.group(1), LOG_TS_FORMAT)
        fh.seek(0)
        self.fh = fh
        return True

    def lines(self) -> list[str]:
        if not self.open_if_ours():
            return []
        self.buf += self.fh.read()
        *done, self.buf = self.buf.split("\n")
        return done

    def close(self) -> None:
        if self.fh:
            self.fh.close()


def find_crash_zip(crash_dir: Path, before: dict[Path, float], since: float) -> Path | None:
    """Newest finished crash report written by this run. The game writes
    <name>.zip.tmp and renames it, so *.zip is complete."""
    found = []
    for z in crash_dir.glob("*.zip"):
        try:
            mtime = z.stat().st_mtime
        except OSError:
            continue
        if mtime >= since and before.get(z) != mtime:
            found.append((mtime, z))
    return max(found)[1] if found else None


# ------------------------------------------------------------------- launch


@dataclass
class Result:
    ok: bool = False
    log: Path | None = None
    t_defs: float | None = None      # seconds since the log's Started:, from entry timestamps
    t_menu: float | None = None
    t_new_game: float | None = None
    t_ready: float | None = None
    t_exit: float | None = None      # wall clock since launch
    exit_code: int | None = None
    stop_method: str = ""
    forced: bool = False             # SIGKILL was needed
    log_closed: bool = False
    errors: int = 0
    fatal: str | None = None
    fatal_kind: str | None = None
    seen: set[str] = field(default_factory=set)  # markers read from the log
    reached: bool = False                          # ready marker seen (as of the last scan)
    notes: list[str] = field(default_factory=list)


def stop_game(proc: subprocess.Popen, grace: float) -> str:
    """SIGTERM lets the runtime run the game's shutdown path; SIGKILL the
    whole process group if it is still there after `grace` seconds."""
    if proc.poll() is not None:
        return "already-exited"
    os.killpg(proc.pid, signal.SIGTERM)
    try:
        proc.wait(grace)
        return "sigterm"
    except subprocess.TimeoutExpired:
        os.killpg(proc.pid, signal.SIGKILL)
        proc.wait()
        return "sigkill"


def _raise_interrupted(signum: int, _frame: object) -> None:
    raise Interrupted(signum)


def launch(args: argparse.Namespace) -> Result:
    if args.mod_list == "flag" and args.no_dlc:
        raise LaunchError("--mod-list flag cannot be combined with --no-dlc: -mod= always loads every installed expansion")
    quit_by_probe = args.stop == "probe" and not args.keep_open
    if quit_by_probe and args.no_quicktest:
        raise LaunchError("--stop probe needs a map; drop --no-quicktest")

    game = find_game(args.game)
    inv = inventory(game)
    active = resolve_mod_list(inv, args.mods.split(",") if args.mods else [], with_dlc=not args.no_dlc)

    argv = [str(game / "RimWorld")]
    if args.mod_list == "flag":
        workshop = [m for m in active if inv.where(m) == "workshop"]
        if workshop:
            raise LaunchError("-mod= only accepts mods in <game>/Mods; these are Workshop mods: " + ", ".join(workshop)
                              + ". Use --mod-list config.")
        argv.append("-mod=" + ";".join(m for m in active if inv.where(m) == "local"))
    if not args.no_quicktest:
        argv.append("-quicktest")
    argv += {"normal": [], "hidden": ["-NoWindow"], "headless": ["-Headless"]}[args.window]
    argv += args.extra

    profile = Path(args.profile).expanduser().resolve()
    lock = prepare_profile(profile, args.fresh)
    # A -Headless run empties the profile's texture cache, so the next run with
    # graphics starts cold (menu in ~13.5 s instead of ~7.5 s). Warn when a
    # profile switches between the two; better, keep one profile for each.
    # _run records this run's kind once the game has started.
    kind = "headless" if args.window == "headless" else "graphics"
    try:
        last = (profile / KIND_FILE).read_text(encoding="utf-8").strip()
    except OSError:
        last = None
    if last == "graphics" and kind == "headless":
        warn("this headless run will empty the profile's texture cache; the next graphics run on this profile "
             "starts cold. Use a separate --profile for headless runs.")
    elif last == "headless" and kind == "graphics":
        warn("the last run on this profile was headless and emptied the texture cache; this run starts cold. "
             "Use a separate --profile for headless runs.")
    try:
        return _run(args, game, inv, active, argv, profile, lock, quit_by_probe, kind)
    finally:
        # The game holds its own copy of the lock fd, so closing ours does not
        # release the lock while the game (e.g. --keep-open) is running.
        lock.close()


def _run(args: argparse.Namespace, game: Path, inv: Inventory, active: list[str], argv: list[str],
         profile: Path, lock: IO[str], quit_by_probe: bool, kind: str) -> Result:
    game_root = profile / GAME_ROOT_SUFFIX
    write_config(game_root, inv, active)
    log_path = game_root / "Logs/Player.log"
    crash_dir = game_root / "Crashes"
    crashes_before = {z: z.stat().st_mtime for z in crash_dir.glob("*.zip")} if crash_dir.is_dir() else {}

    env = dict(os.environ, XDG_CONFIG_HOME=str(profile))
    if quit_by_probe:
        env[PROBE_QUIT_ENV] = "1"
    ready_marker = MARK_MENU if args.no_quicktest else MARK_READY
    # The mods the game must report as active. -mod= loads the listed local
    # mods plus Core and every installed expansion, so only those are checked.
    expected = active if args.mod_list == "config" else [CORE_ID] + [m for m in active if inv.where(m) == "local"]

    print(f"game     {game} ({inv.version})", file=sys.stderr)
    print(f"profile  {profile}", file=sys.stderr)
    print(f"mods     {', '.join(active)}", file=sys.stderr)
    print(f"argv     {' '.join(argv[1:]) or '(none)'}", file=sys.stderr)

    res = Result(log=log_path)
    proc: subprocess.Popen | None = None
    tail: LogTail | None = None
    # Ctrl-C raises KeyboardInterrupt already; SIGTERM and SIGHUP (a closed
    # terminal) would otherwise kill the launcher and orphan the game.
    old_handlers = {signal.SIGINT: signal.getsignal(signal.SIGINT)}
    old_handlers.update({s: signal.signal(s, _raise_interrupted) for s in (signal.SIGTERM, signal.SIGHUP)})
    t0 = time.monotonic()
    t0_wall = time.time()
    cur_ts: datetime | None = None   # timestamp of the entry the current line belongs to
    base_ts: datetime | None = None  # Started: from the header, else the first entry

    def el() -> float:
        return round(time.monotonic() - t0, 1)

    def since_start() -> float | None:
        if cur_ts is None or base_ts is None:
            return None
        return round((cur_ts - base_ts).total_seconds(), 1)

    def reached() -> bool:
        res.reached = (MARK_MENU if args.no_quicktest else MARK_READY) in res.seen
        return res.reached

    def scan() -> None:
        nonlocal cur_ts, base_ts
        for line in tail.lines():
            m = LOG_ENTRY.match(line)
            msg = line.strip()
            if m:
                cur_ts = datetime.strptime(m.group(1), LOG_TS_FORMAT)
                if base_ts is None:
                    base_ts = tail.started or cur_ts
                    if tail.started is None:
                        res.notes.append("no Started: header in the log; times are from the first entry")
                msg = m.group(4).strip()
                if m.group(2) in ("ERROR", " CRIT"):
                    res.errors += 1
            if MARK_LOG_CLOSED in line:
                res.log_closed = True
            elif MARK_ACTIVE in line and MARK_ACTIVE not in res.seen:
                res.seen.add(MARK_ACTIVE)
                reported = [m for m in line.split(MARK_ACTIVE, 1)[1].strip().split(",") if m]
                missing = [m for m in expected if m not in reported]
                if missing and res.fatal is None:
                    res.fatal, res.fatal_kind = "the game did not activate every requested mod", "mods"
                    res.notes.append(f"fatal: not active in the game: {', '.join(missing)}")
                    res.notes.append(f"active-mods {', '.join(reported) or '(none)'}")
            elif MARK_DEFS in line and MARK_DEFS not in res.seen:
                res.seen.add(MARK_DEFS)
                res.t_defs = since_start()
            elif MARK_MENU in line and MARK_MENU not in res.seen:
                res.seen.add(MARK_MENU)
                res.t_menu = since_start()
            elif MARK_NEW_GAME in line and MARK_NEW_GAME not in res.seen:
                res.seen.add(MARK_NEW_GAME)
                res.t_new_game = since_start()
            elif MARK_READY in line and MARK_READY not in res.seen:
                res.seen.add(MARK_READY)
                res.t_ready = since_start()
            elif MARK_CMDLINE_MODS in line or MARK_MOD_REJECTED.search(line):
                res.notes.append(msg)
            elif res.fatal is None:
                for kind, needle, why in FATAL:
                    if needle in line:
                        res.fatal, res.fatal_kind = why, kind
                        res.notes.append(f"fatal: {line.strip()[:200]}")
                        break

    try:
        # Block the stop signals until proc is assigned: one arriving while
        # Popen runs would otherwise raise before cleanup can see the game, and
        # orphan it. A blocked signal stays pending and is delivered when the
        # mask is restored. The blocked mask is inherited across fork and exec,
        # so the child restores the old mask before exec (preexec_fn is unsafe
        # with threads; this script has none).
        stop_signals = (signal.SIGTERM, signal.SIGHUP, signal.SIGINT)
        old_mask = signal.pthread_sigmask(signal.SIG_BLOCK, stop_signals)
        try:
            # The game inherits the lock, so the profile stays locked for as
            # long as the game runs, including after --keep-open returns.
            proc = subprocess.Popen(argv, cwd=game, env=env, start_new_session=True, pass_fds=(lock.fileno(),),
                                    stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                    preexec_fn=lambda: signal.pthread_sigmask(signal.SIG_SETMASK, old_mask))
        finally:
            signal.pthread_sigmask(signal.SIG_SETMASK, old_mask)
        try:
            (profile / KIND_FILE).write_text(kind + "\n", encoding="utf-8")
        except OSError as e:
            warn(f"could not record the run kind in {profile / KIND_FILE}: {e}")
        tail = LogTail(log_path, proc.pid)
        deadline = t0 + args.timeout
        while True:
            exited = proc.poll() is not None
            scan()  # after poll(), so an exit is only acted on once its last lines are read
            if exited or res.fatal or reached():
                break
            if time.monotonic() > deadline:
                res.notes.append(f"timed out after {args.timeout:g}s waiting for {ready_marker}")
                break
            time.sleep(0.2)

        if args.keep_open and reached() and not res.fatal and proc.poll() is None:
            res.ok, res.stop_method = True, "kept-open"
            print(f"pid      {proc.pid} (left running; stop with: kill -TERM -{proc.pid})", file=sys.stderr)
            return res

        if res.fatal_kind == "crash":
            # The game writes a crash report and exits by itself; a signal
            # now would cut the report short.
            try:
                proc.wait(args.grace)
            except subprocess.TimeoutExpired:
                res.notes.append(f"game still running {args.grace:g}s after the crash")
            if proc.poll() is not None:
                end = time.monotonic() + args.grace
                while find_crash_zip(crash_dir, crashes_before, t0_wall - 1) is None and time.monotonic() < end:
                    time.sleep(0.2)
        elif quit_by_probe and reached() and not res.fatal and proc.poll() is None:
            try:
                proc.wait(args.grace)
            except subprocess.TimeoutExpired:
                res.notes.append("probe quit did not finish in time")

        if proc.poll() is None:
            res.stop_method = stop_game(proc, args.grace)
            res.forced = res.stop_method == "sigkill"
        res.t_exit = el()
        res.exit_code = proc.returncode
        time.sleep(0.3)
        scan()  # the game has exited: read everything, including "Log closed."
        if not res.stop_method:
            res.stop_method = "probe" if quit_by_probe and reached() and not res.fatal else "exited-by-itself"
        if res.fatal_kind == "crash":
            z = find_crash_zip(crash_dir, crashes_before, t0_wall - 1)
            res.notes.append(f"crash report: {z}" if z else f"no finished crash report in {crash_dir}")
        if res.forced:
            res.notes.append(f"game did not exit within {args.grace:g}s of SIGTERM; killed with SIGKILL")
        if MARK_DEFS in res.seen and MARK_ACTIVE not in res.seen:
            res.notes.append("probe did not report active mods (rebuild the probe)")
        res.ok = reached() and not res.fatal and not res.forced
        return res
    except BaseException:
        if proc is not None and proc.poll() is None:
            # Don't let a second signal interrupt the cleanup.
            for s in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
                signal.signal(s, signal.SIG_IGN)
            how = stop_game(proc, args.grace)
            print(f"stop     {how} (launcher interrupted)", file=sys.stderr)
        raise
    finally:
        if tail is not None:
            tail.close()
        for s, h in old_handlers.items():
            signal.signal(s, h if h is not None else signal.SIG_DFL)


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--mods", default="", help="comma-separated package IDs to activate. Core, the DLCs and the probe are added")
    p.add_argument("--game", help="RimWorld install folder (default: found through the Steam libraries)")
    p.add_argument("--profile", default=str(DEFAULT_PROFILE), help=f"isolated profile folder, used as XDG_CONFIG_HOME (default: {DEFAULT_PROFILE})")
    p.add_argument("--fresh", action="store_true", help="delete the profile first (cold shader and texture caches: slower). "
                   f"Only folders made by this launcher (holding {PROFILE_MARKER}) are deleted")
    p.add_argument("--install-probe", action="store_true", help=f"copy the built probe into <game>/Mods/{PROBE_FOLDER} and exit")
    p.add_argument("--no-dlc", action="store_true", help="only activate DLCs named in --mods (not with --mod-list flag)")
    p.add_argument("--mod-list", choices=["config", "flag"], default="config",
                   help="config: ModsConfig.xml in the profile (default; works for Workshop mods). flag: -mod= (local Mods folder only)")
    p.add_argument("--window", choices=["normal", "hidden", "headless"], default="normal", help="normal window, -NoWindow, or -Headless (no GPU; not for rendering checks)")
    p.add_argument("--no-quicktest", action="store_true", help="stop at the main menu instead of a test map")
    p.add_argument("--stop", choices=["signal", "probe"], default="signal",
                   help="signal: SIGTERM, then SIGKILL after --grace (default). probe: the probe calls the game's own shutdown")
    p.add_argument("--keep-open", action="store_true", help="leave the game running once it is ready")
    p.add_argument("--timeout", type=float, default=180, help="seconds to wait for the map (default 180)")
    p.add_argument("--grace", type=float, default=15, help="seconds to wait for a clean exit before SIGKILL (default 15)")
    p.add_argument("extra", nargs="*", help="extra game arguments, after --")
    args = p.parse_args(argv)

    try:
        if args.install_probe:
            game = find_game(args.game)
            print(f"probe    installed to {install_probe(game)}", file=sys.stderr)
            warn(f"the probe lives in {game / 'Mods'}, which every profile shares; "
                 "don't reinstall it while another run is loading")
            return 0
        res = launch(args)
    except LaunchError as e:
        print(f"error: {e}", file=sys.stderr)
        return 2
    except Interrupted as e:
        print(f"error: interrupted by signal {e.signum}", file=sys.stderr)
        return 128 + e.signum
    except KeyboardInterrupt:
        print("error: interrupted", file=sys.stderr)
        return 130

    def fmt(v: float | None) -> str:
        return "-" if v is None else f"{v:.1f}s"

    print(f"log      {res.log}")
    print(f"defs {fmt(res.t_defs)}  menu {fmt(res.t_menu)}  new-game {fmt(res.t_new_game)}  map-ready {fmt(res.t_ready)}  (from log timestamps)"
          f"   exit {fmt(res.t_exit)} (wall clock)")
    print(f"stop     {res.stop_method}   exit-code {res.exit_code}   log-closed {'yes' if res.log_closed else 'no'}"
          f"   errors {res.errors}{'   forced' if res.forced else ''}")
    for n in res.notes:
        print(f"note     {n}")
    if res.ok:
        verdict = "ok"
    elif res.forced and res.reached and not res.fatal:
        verdict = "forced"
    else:
        verdict = "FAILED" + (" (forced)" if res.forced else "")
    print("result   " + verdict)
    return 0 if res.ok else 1


if __name__ == "__main__":
    sys.exit(main())
