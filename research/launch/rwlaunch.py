#!/usr/bin/env python3
"""Research prototype for ENG-927: launch RimWorld 1.7 with a chosen mod list
straight into a test map, wait until the map is live, then close the game.

This is a spike, not the shipped CLI. `subcore launch` (ENG-939) and
`subcore stop` (ENG-941) reimplement it in C#. Findings and measurements are
in docs/research/eng-927-launch.md.

Linux only, native Steam install, Python 3.9+ standard library only.

    rwlaunch.py --install-probe                 # once, after building the probe
    rwlaunch.py                                 # probe only, into a test map, then close
    rwlaunch.py --mods brrainz.harmony,my.mod --window hidden
    rwlaunch.py --keep-open                     # leave the game running

Each run uses an isolated profile: XDG_CONFIG_HOME points at the profile, so
the game's config, mod list, saves, logs and crashes all land there and the
player's own files are never touched. Runs with different --profile values
can run side by side.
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
from pathlib import Path
from typing import IO

APP_ID = "294100"
CORE_ID = "ludeon.rimworld"
HARMONY_ID = "brrainz.harmony"
PROBE_ID = "subcore.launchprobe"
PROBE_FOLDER = "SubcoreLaunchProbe"  # folder name under <game>/Mods
PROBE_SRC = Path(__file__).resolve().parent / "launchprobe"

# Must match launchprobe/Source/Probe.cs.
MARK_DEFS = "[SubcoreLaunchProbe] defs-loaded"
MARK_READY = "[SubcoreLaunchProbe] map-ready"
PROBE_QUIT_ENV = "SUBCORE_LAUNCHPROBE_QUIT"

# Written by the game itself.
MARK_NEW_GAME = "Initializing new game with mods:"
MARK_LOG_CLOSED = "INFO Log closed."
MARK_CMDLINE_MODS = "Running with command line mod list:"
MARK_MOD_REJECTED = re.compile(r"-mod: (?:'[^']*' is not in the local Mods folder|no installed mod matches '[^']*')")
# Lines after which the run cannot reach a usable map. The game stays open
# after most of these, so waiting for the timeout would only waste time.
FATAL = (
    ("Exception from asynchronous event", "a load step threw (quicktest or def loading failed)"),
    ("Resetting mods config and trying again", "the game rejected the mod list and reset it"),
    ("[Crash] === CRASH ===", "the game crashed"),
)
LOG_PID = re.compile(r"^Process:\s+pid (\d+)", re.M)
ENTRY_LEVEL = re.compile(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} (ERROR| CRIT)")

GAME_ROOT_SUFFIX = Path("unity3d/Ludeon Studios/RimWorld by Ludeon Studios")
DEFAULT_PROFILE = Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "subcore/profiles/test"


class LaunchError(Exception):
    pass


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
            libs += [Path(m.group(1)) for m in re.finditer(r'"path"\s+"([^"]+)"', vdf.read_text(errors="replace"))]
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


def read_about(mod_dir: Path) -> tuple[str | None, int | None]:
    """(packageId lowercased, steamAppId) from About/About.xml."""
    try:
        root = ET.parse(mod_dir / "About/About.xml").getroot()
    except (OSError, ET.ParseError):
        return None, None
    pid = root.findtext("packageId")
    app = root.findtext("steamAppId")
    return (pid.strip().lower() if pid and pid.strip() else None,
            int(app) if app and app.strip().isdigit() else None)


@dataclass
class Inventory:
    game: Path
    version: str
    expansions: list[str] = field(default_factory=list)     # Data/* except Core, in release order
    local: dict[str, Path] = field(default_factory=dict)    # <game>/Mods
    workshop: dict[str, Path] = field(default_factory=dict)  # workshop/content/294100

    def where(self, pkg: str) -> str | None:
        if pkg == CORE_ID or pkg in self.expansions:
            return "data"
        if pkg in self.local:
            return "local"
        if pkg in self.workshop:
            return "workshop"
        return None


def inventory(game: Path) -> Inventory:
    inv = Inventory(game=game, version=(game / "Version.txt").read_text().strip())
    dlc: list[tuple[int, str]] = []
    for d in sorted((game / "Data").iterdir()):
        pid, app = read_about(d) if d.is_dir() else (None, None)
        if pid and pid != CORE_ID:
            dlc.append((app if app is not None else 1 << 62, pid))
    # Expansions must load in release order: later ones build on defs from
    # earlier ones. Alphabetical order (Odyssey before Royalty) breaks defs
    # and makes -quicktest throw. Steam app IDs increase with release date,
    # so sorting by them gives release order without a hard-coded list.
    inv.expansions = [pid for _, pid in sorted(dlc)]
    if (game / "Mods").is_dir():
        for d in sorted((game / "Mods").iterdir()):
            pid, _ = read_about(d) if d.is_dir() else (None, None)
            if pid:
                inv.local[pid] = d
    for lib in steam_libraries():
        ws = lib / "steamapps/workshop/content" / APP_ID
        if ws.is_dir():
            for d in sorted(ws.iterdir()):
                pid, _ = read_about(d) if d.is_dir() else (None, None)
                if pid:
                    inv.workshop.setdefault(pid, d)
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
        raise LaunchError(f"not installed: {', '.join(missing)}.{hint}")
    # Harmony first, then Core, then the DLCs in release order, then the rest
    # in the order given. This covers the cases a test run needs; full
    # loadBefore/loadAfter sorting is ENG-937.
    head = [HARMONY_ID] if HARMONY_ID in requested else []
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


# --------------------------------------------------------------------- logs


class LogTail:
    """Follows one game process's Player.log. The handle stays open, so a
    later launch renaming the file to Player-prev.log cannot make us read
    someone else's log."""

    def __init__(self, path: Path, pid: int):
        self.path, self.pid = path, pid
        self.fh: IO[str] | None = None
        self.buf = ""

    def open_if_ours(self) -> bool:
        if self.fh:
            return True
        try:
            fh = self.path.open(errors="replace")
        except OSError:
            return False
        head = fh.read(4096)
        m = LOG_PID.search(head)
        if not m or int(m.group(1)) != self.pid:
            fh.close()
            return False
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


# ------------------------------------------------------------------- launch


@dataclass
class Result:
    ok: bool = False
    log: Path | None = None
    t_defs: float | None = None
    t_new_game: float | None = None
    t_ready: float | None = None
    t_exit: float | None = None
    exit_code: int | None = None
    stop_method: str = ""
    log_closed: bool = False
    errors: int = 0
    fatal: str | None = None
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


def launch(args: argparse.Namespace) -> Result:
    game = find_game(args.game)
    if args.install_probe:
        print(f"probe    installed to {install_probe(game)}", file=sys.stderr)
    inv = inventory(game)
    active = resolve_mod_list(inv, args.mods.split(",") if args.mods else [], with_dlc=not args.no_dlc)

    profile = Path(args.profile).expanduser().resolve()
    if args.fresh and profile.exists():
        shutil.rmtree(profile)
    profile.mkdir(parents=True, exist_ok=True)
    lock = (profile / ".lock").open("w")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        raise LaunchError(f"profile {profile} is in use by another run; pass a different --profile") from None

    game_root = profile / GAME_ROOT_SUFFIX
    write_config(game_root, inv, active)
    log_path = game_root / "Logs/Player.log"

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

    quit_by_probe = args.stop == "probe" and not args.keep_open
    if quit_by_probe and args.no_quicktest:
        raise LaunchError("--stop probe needs a map; drop --no-quicktest")
    env = dict(os.environ, XDG_CONFIG_HOME=str(profile))
    if quit_by_probe:
        env[PROBE_QUIT_ENV] = "1"
    ready_marker = MARK_DEFS if args.no_quicktest else MARK_READY

    print(f"game     {game} ({inv.version})", file=sys.stderr)
    print(f"profile  {profile}", file=sys.stderr)
    print(f"mods     {', '.join(active)}", file=sys.stderr)
    print(f"argv     {' '.join(argv[1:]) or '(none)'}", file=sys.stderr)

    t0 = time.monotonic()
    # The game inherits the lock, so the profile stays locked for as long as
    # the game runs, including after --keep-open returns.
    proc = subprocess.Popen(argv, cwd=game, env=env, start_new_session=True, pass_fds=(lock.fileno(),),
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    res = Result(log=log_path)
    tail = LogTail(log_path, proc.pid)

    def el() -> float:
        return round(time.monotonic() - t0, 1)

    def scan() -> None:
        for line in tail.lines():
            if ENTRY_LEVEL.match(line):
                res.errors += 1
            if MARK_LOG_CLOSED in line:
                res.log_closed = True
            elif MARK_DEFS in line and res.t_defs is None:
                res.t_defs = el()
            elif MARK_NEW_GAME in line and res.t_new_game is None:
                res.t_new_game = el()
            elif MARK_READY in line and res.t_ready is None:
                res.t_ready = el()
            elif MARK_CMDLINE_MODS in line or MARK_MOD_REJECTED.search(line):
                res.notes.append(line.split("[Verse] ", 1)[-1].strip())
            elif res.fatal is None:
                for needle, why in FATAL:
                    if needle in line:
                        res.fatal = why
                        res.notes.append(f"fatal: {line.strip()[:200]}")
                        break

    try:
        deadline = t0 + args.timeout
        reached = False
        while True:
            scan()
            reached = (res.t_defs if args.no_quicktest else res.t_ready) is not None
            if proc.poll() is not None or res.fatal:
                break
            if reached and not quit_by_probe:
                break
            if time.monotonic() > deadline:
                res.notes.append(f"timed out after {args.timeout:g}s waiting for {ready_marker}")
                break
            time.sleep(0.2)

        if args.keep_open and reached and not res.fatal:
            res.ok, res.stop_method = True, "kept-open"
            print(f"pid      {proc.pid} (left running; stop with: kill -TERM -{proc.pid})", file=sys.stderr)
            return res

        if quit_by_probe and reached and proc.poll() is None:
            try:
                proc.wait(args.grace)
            except subprocess.TimeoutExpired:
                res.notes.append("probe quit did not finish in time")
        if proc.poll() is None:
            res.stop_method = stop_game(proc, args.grace)
        else:
            res.stop_method = "probe" if quit_by_probe and reached else "exited-by-itself"
        res.t_exit = el()
        res.exit_code = proc.returncode
        time.sleep(0.3)
        scan()  # pick up "Log closed." written during shutdown
        res.ok = reached and not res.fatal
        return res
    except BaseException:
        if proc.poll() is None:
            stop_game(proc, args.grace)
        raise
    finally:
        tail.close()


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--mods", default="", help="comma-separated package IDs to activate. Core, the DLCs and the probe are added")
    p.add_argument("--game", help="RimWorld install folder (default: found through the Steam libraries)")
    p.add_argument("--profile", default=str(DEFAULT_PROFILE), help=f"isolated profile folder, used as XDG_CONFIG_HOME (default: {DEFAULT_PROFILE})")
    p.add_argument("--fresh", action="store_true", help="delete the profile first (cold shader and texture caches: slower)")
    p.add_argument("--install-probe", action="store_true", help=f"copy the built probe into <game>/Mods/{PROBE_FOLDER} first")
    p.add_argument("--no-dlc", action="store_true", help="only activate DLCs named in --mods")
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
        res = launch(args)
    except LaunchError as e:
        print(f"error: {e}", file=sys.stderr)
        return 2

    def fmt(v: float | None) -> str:
        return "-" if v is None else f"{v:.1f}s"

    print(f"log      {res.log}")
    print(f"defs     {fmt(res.t_defs)}   new-game {fmt(res.t_new_game)}   map-ready {fmt(res.t_ready)}   exit {fmt(res.t_exit)}")
    print(f"stop     {res.stop_method}   exit-code {res.exit_code}   log-closed {'yes' if res.log_closed else 'no'}   errors {res.errors}")
    for n in res.notes:
        print(f"note     {n}")
    print("result   " + ("ok" if res.ok else "FAILED"))
    return 0 if res.ok else 1


if __name__ == "__main__":
    sys.exit(main())
