#!/usr/bin/env python3
"""Research prototype for ENG-927: launch RimWorld 1.7 with a chosen mod list
straight into a test map, wait until the map is live, then close the game.

This is a spike, not the shipped CLI. `subcore launch` (ENG-939) and
`subcore stop` (ENG-941) reimplement it in C#. Findings are in
docs/research/launch.md.

Linux only, native Steam install, Python 3.9+ standard library only.

    rwlaunch.py --mods subcore.probe
    rwlaunch.py --mods brrainz.harmony,my.mod --window hidden
    rwlaunch.py --mods subcore.probe --keep-open   # leave it running

The run uses an isolated profile (`-savedatafolder`), so the player's own
config, mod list and saves are never touched.
"""

from __future__ import annotations

import argparse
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

APP_ID = "294100"
CORE_ID = "ludeon.rimworld"
HARMONY_ID = "brrainz.harmony"
PROBE_ID = "subcore.probe"

# Must match research/launch/probe/Source/Probe.cs.
MARK_DEFS = "[SubcoreProbe] defs-loaded"
MARK_READY = "[SubcoreProbe] map-ready"
PROBE_QUIT_ENV = "SUBCORE_PROBE_QUIT"

# Written by the game itself, so they work without the probe.
MARK_NEW_GAME = "Initializing new game with mods:"
MARK_LOG_CLOSED = "Log closed."
MARK_CMDLINE_MODS = "Running with command line mod list:"
MARK_MOD_REJECTED = re.compile(r"-mod: (?:'[^']*' is not in the local Mods folder|no installed mod matches '[^']*')")
LOG_PID = re.compile(r"^Process:\s+pid (\d+)", re.M)

DEFAULT_CONFIG = Path(os.environ.get("XDG_CONFIG_HOME", Path.home() / ".config")) / "unity3d/Ludeon Studios/RimWorld by Ludeon Studios"
DEFAULT_PROFILE = Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "subcore/profiles/test"


class LaunchError(Exception):
    pass


# ---------------------------------------------------------------- discovery


def steam_roots() -> list[Path]:
    home = Path.home()
    seen, out = set(), []
    for p in (home / ".local/share/Steam", home / ".steam/steam", home / ".steam/root",
              home / ".var/app/com.valvesoftware.Steam/.local/share/Steam"):
        if p.is_dir():
            r = p.resolve()
            if r not in seen:
                seen.add(r)
                out.append(r)
    return out


def steam_libraries() -> list[Path]:
    libs: list[Path] = []
    for root in steam_roots():
        vdf = root / "steamapps/libraryfolders.vdf"
        if vdf.is_file():
            for m in re.finditer(r'"path"\s+"([^"]+)"', vdf.read_text(errors="replace")):
                libs.append(Path(m.group(1).replace("\\\\", "\\")))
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


def read_package_id(mod_dir: Path) -> str | None:
    about = mod_dir / "About/About.xml"
    if not about.is_file():
        return None
    try:
        node = ET.parse(about).getroot().find("packageId")
    except ET.ParseError:
        return None
    return node.text.strip().lower() if node is not None and node.text else None


@dataclass
class Inventory:
    game: Path
    version: str
    expansions: list[str] = field(default_factory=list)     # Data/* except Core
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
    for d in sorted((game / "Data").iterdir()):
        pid = read_package_id(d) if d.is_dir() else None
        if pid and pid != CORE_ID:
            inv.expansions.append(pid)
    if (game / "Mods").is_dir():
        for d in sorted((game / "Mods").iterdir()):
            pid = read_package_id(d) if d.is_dir() else None
            if pid:
                inv.local[pid] = d
    for lib in steam_libraries():
        ws = lib / "steamapps/workshop/content" / APP_ID
        if ws.is_dir():
            for d in sorted(ws.iterdir()):
                pid = read_package_id(d) if d.is_dir() else None
                if pid:
                    inv.workshop.setdefault(pid, d)
    return inv


# ------------------------------------------------------------------ profile


def resolve_mod_list(inv: Inventory, requested: list[str], with_dlc: bool) -> list[str]:
    requested = [m.strip().lower() for m in requested if m.strip()]
    missing = [m for m in requested if inv.where(m) is None]
    if missing:
        raise LaunchError(f"not installed: {', '.join(missing)}")
    # Same order rule as the in-game mod manager for the cases we care about:
    # Harmony first, then Core, then the DLCs, then everything else as given.
    head = [HARMONY_ID] if HARMONY_ID in requested else []
    dlc = inv.expansions if with_dlc else [m for m in inv.expansions if m in requested]
    rest = [m for m in requested if m not in head and m != CORE_ID and m not in inv.expansions]
    return head + [CORE_ID] + dlc + rest


def write_profile(profile: Path, inv: Inventory, active: list[str], dev_mode: bool) -> None:
    cfg = profile / "Config"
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

    # Keep any other prefs the game wrote on an earlier run; only force the
    # ones the launch depends on.
    prefs_path = cfg / "Prefs.xml"
    try:
        prefs = ET.parse(prefs_path).getroot()
    except (FileNotFoundError, ET.ParseError):
        prefs = ET.Element("PrefsData")
    for key, val in (("devMode", "True" if dev_mode else "False"), ("runInBackground", "True")):
        node = prefs.find(key)
        if node is None:
            node = ET.SubElement(prefs, key)
        node.text = val
    ET.indent(prefs)
    ET.ElementTree(prefs).write(prefs_path, encoding="utf-8", xml_declaration=True)


# --------------------------------------------------------------------- logs


def find_log(profile: Path, pid: int, since: float) -> Path | None:
    """The log whose header names our pid. Checks the profile first, then the
    default config folder, because -savedatafolder may or may not move it."""
    for cand in (profile / "Logs/Player.log", DEFAULT_CONFIG / "Logs/Player.log"):
        try:
            if cand.stat().st_mtime + 1 < since:
                continue
            with cand.open(errors="replace") as fh:
                head = fh.read(4096)
        except OSError:
            continue
        m = LOG_PID.search(head)
        if m and int(m.group(1)) == pid:
            return cand
    return None


class LogTail:
    def __init__(self, path: Path):
        self.path, self.pos, self.buf = path, 0, ""

    def lines(self) -> list[str]:
        try:
            with self.path.open(errors="replace") as fh:
                fh.seek(self.pos)
                chunk = fh.read()
                self.pos = fh.tell()
        except OSError:
            return []
        self.buf += chunk
        *done, self.buf = self.buf.split("\n")
        return done


# ------------------------------------------------------------------- launch


@dataclass
class Result:
    ok: bool
    log: Path | None = None
    t_defs: float | None = None
    t_new_game: float | None = None
    t_ready: float | None = None
    t_exit: float | None = None
    exit_code: int | None = None
    stop_method: str = ""
    clean_exit: bool = False
    errors: int = 0
    notes: list[str] = field(default_factory=list)


def stop_game(proc: subprocess.Popen, grace: float) -> tuple[str, bool]:
    """SIGTERM first so the runtime can run its shutdown path, then SIGKILL
    the whole process group if it is still there after `grace` seconds."""
    if proc.poll() is not None:
        return "already-exited", True
    os.killpg(proc.pid, signal.SIGTERM)
    try:
        proc.wait(grace)
        return "sigterm", True
    except subprocess.TimeoutExpired:
        os.killpg(proc.pid, signal.SIGKILL)
        proc.wait()
        return "sigkill", False


def launch(args: argparse.Namespace) -> Result:
    game = find_game(args.game)
    inv = inventory(game)
    requested = args.mods.split(",") if args.mods else []
    active = resolve_mod_list(inv, requested, with_dlc=not args.no_dlc)
    has_probe = PROBE_ID in active
    profile = Path(args.profile).expanduser().resolve()

    if args.fresh and profile.exists():
        shutil.rmtree(profile)
    write_profile(profile, inv, active, dev_mode=True)

    argv = [str(game / "RimWorld"), f"-savedatafolder={profile}"]
    if args.mod_list == "flag":
        non_local = [m for m in active if inv.where(m) == "workshop"]
        if non_local:
            raise LaunchError("-mod only accepts mods in <game>/Mods; these are Workshop mods: " + ", ".join(non_local)
                              + ". Use --mod-list config instead.")
        argv.append("-mod=" + ";".join(m for m in active if inv.where(m) == "local"))
    if not args.no_quicktest:
        argv.append("-quicktest")
    argv += {"normal": [], "hidden": ["-NoWindow"], "headless": ["-Headless"]}[args.window]
    argv += args.extra

    env = dict(os.environ)
    quit_by_probe = args.stop == "probe" and not args.keep_open
    if quit_by_probe:
        if not has_probe:
            raise LaunchError("--stop probe needs subcore.probe in --mods")
        env[PROBE_QUIT_ENV] = "1"

    print(f"game     {game} ({inv.version})", file=sys.stderr)
    print(f"profile  {profile}", file=sys.stderr)
    print(f"mods     {', '.join(active)}", file=sys.stderr)
    print(f"argv     {' '.join(argv[1:])}", file=sys.stderr)

    t0 = time.monotonic()
    wall0 = time.time()
    proc = subprocess.Popen(argv, cwd=game, env=env, start_new_session=True,
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    res = Result(ok=False)
    tail: LogTail | None = None
    deadline = t0 + args.timeout
    ready_marker = MARK_READY if has_probe else None

    try:
        while True:
            now = time.monotonic()
            if tail is None:
                res.log = find_log(profile, proc.pid, wall0)
                if res.log:
                    tail = LogTail(res.log)
            for line in tail.lines() if tail else []:
                el = round(now - t0, 1)
                if " ERROR " in line[:40]:
                    res.errors += 1
                if MARK_DEFS in line and res.t_defs is None:
                    res.t_defs = el
                elif MARK_NEW_GAME in line and res.t_new_game is None:
                    res.t_new_game = el
                elif ready_marker and ready_marker in line and res.t_ready is None:
                    res.t_ready = el
                elif MARK_CMDLINE_MODS in line or MARK_MOD_REJECTED.search(line):
                    res.notes.append(line.split("[Verse] ", 1)[-1].strip())
                elif MARK_LOG_CLOSED in line:
                    res.clean_exit = True
            if proc.poll() is not None:
                break
            if res.t_ready is not None and not quit_by_probe:
                break
            if now > deadline:
                res.notes.append(f"timed out after {args.timeout}s")
                break
            time.sleep(0.25)

        if args.keep_open and res.t_ready is not None:
            res.ok = True
            res.stop_method = "kept-open"
            print(f"pid      {proc.pid} (left running)", file=sys.stderr)
            return res

        if quit_by_probe and proc.poll() is None and res.t_ready is not None:
            try:
                proc.wait(args.grace)
                res.stop_method = "probe"
            except subprocess.TimeoutExpired:
                res.notes.append("probe quit did not finish in time")
        if proc.poll() is None:
            res.stop_method, _ = stop_game(proc, args.grace)
        elif not res.stop_method:
            res.stop_method = "exited-early" if res.t_ready is None else "probe"
        res.t_exit = round(time.monotonic() - t0, 1)
        res.exit_code = proc.returncode
        # Pick up the last lines (e.g. "Log closed.") written during shutdown.
        if tail:
            time.sleep(0.5)
            res.clean_exit = res.clean_exit or any(MARK_LOG_CLOSED in ln for ln in tail.lines() + [tail.buf])
        res.ok = res.t_ready is not None if has_probe else (res.t_new_game is not None)
        return res
    except BaseException:
        if proc.poll() is None:
            stop_game(proc, args.grace)
        raise


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0], formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--mods", default=PROBE_ID, help="comma-separated package IDs to activate (Core and DLCs are added). Default: subcore.probe")
    p.add_argument("--game", help="RimWorld install folder (default: found through Steam libraries)")
    p.add_argument("--profile", default=str(DEFAULT_PROFILE), help=f"isolated save data folder (default: {DEFAULT_PROFILE})")
    p.add_argument("--fresh", action="store_true", help="delete the profile first")
    p.add_argument("--no-dlc", action="store_true", help="only activate DLCs named in --mods")
    p.add_argument("--mod-list", choices=["config", "flag"], default="config",
                   help="config: write ModsConfig.xml in the profile (default, works for Workshop mods). flag: pass -mod= (local Mods folder only)")
    p.add_argument("--window", choices=["normal", "hidden", "headless"], default="normal", help="normal window, -NoWindow, or -Headless")
    p.add_argument("--no-quicktest", action="store_true", help="stop at the main menu instead of a test map")
    p.add_argument("--stop", choices=["signal", "probe"], default="signal",
                   help="signal: SIGTERM then SIGKILL (default). probe: ask the probe mod to quit through the game")
    p.add_argument("--keep-open", action="store_true", help="leave the game running once the map is ready")
    p.add_argument("--timeout", type=float, default=300, help="seconds to wait for the map (default 300)")
    p.add_argument("--grace", type=float, default=20, help="seconds to wait for a clean exit before SIGKILL (default 20)")
    p.add_argument("extra", nargs="*", help="extra game arguments, after --")
    args = p.parse_args(argv)

    try:
        res = launch(args)
    except LaunchError as e:
        print(f"error: {e}", file=sys.stderr)
        return 2

    def fmt(v: float | None) -> str:
        return "-" if v is None else f"{v:.1f}s"

    print(f"log      {res.log or 'not found'}")
    print(f"defs     {fmt(res.t_defs)}   new-game {fmt(res.t_new_game)}   map-ready {fmt(res.t_ready)}   exit {fmt(res.t_exit)}")
    print(f"stop     {res.stop_method}   exit-code {res.exit_code}   log-closed {'yes' if res.clean_exit else 'no'}   errors {res.errors}")
    for n in res.notes:
        print(f"note     {n}")
    print("result   " + ("ok" if res.ok else "FAILED"))
    return 0 if res.ok else 1


if __name__ == "__main__":
    sys.exit(main())
