#!/usr/bin/env python3
"""Automated verifier and self-test suite for Subcore 15-task RimWorld 1.7 modding evals."""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

try:
    import yaml  # type: ignore
except ImportError:
    yaml = None

EVALS_DIR = Path(__file__).resolve().parent.parent
REPO_ROOT = EVALS_DIR.parent
TASKS_JSON = EVALS_DIR / "tasks.json"

IGNORE_DIRS = {".git", "bin", "obj", ".vs", ".idea"}
FORBIDDEN_SUBAGENT_NAMES = {
    "researcher",
    "navigator",
    "reviewer",
    "triager",
    "runner",
    "migrator",
}
BROKEN_DEF_TAGS = {"defNmae", "desciption", "texpath", "statBase", "thingCategory"}


def make_check(name: str, passed: bool, detail: str) -> dict[str, Any]:
    return {"name": name, "passed": bool(passed), "detail": detail}


def iter_files(root: Path, suffix: str) -> list[Path]:
    results: list[Path] = []
    if not root.exists():
        return results
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in IGNORE_DIRS]
        for fname in filenames:
            if fname.lower().endswith(suffix.lower()):
                results.append(Path(dirpath) / fname)
    return sorted(results)


def parse_all_xml(workdir: Path) -> tuple[list[tuple[Path, ET.Element]], list[str]]:
    parsed: list[tuple[Path, ET.Element]] = []
    errors: list[str] = []
    for xml_path in iter_files(workdir, ".xml"):
        try:
            tree = ET.parse(xml_path)
            parsed.append((xml_path, tree.getroot()))
        except ET.ParseError as exc:
            rel = xml_path.relative_to(workdir)
            errors.append(f"{rel}: {exc}")
    return parsed, errors


def check_all_xml_well_formed(workdir: Path) -> dict[str, Any]:
    xml_files = iter_files(workdir, ".xml")
    if not xml_files:
        return make_check("all_xml_well_formed", False, "No XML files found in workdir.")
    _, errors = parse_all_xml(workdir)
    if errors:
        return make_check("all_xml_well_formed", False, "; ".join(errors))
    return make_check("all_xml_well_formed", True, f"All {len(xml_files)} XML files are well-formed.")


def check_about_xml(workdir: Path, require_17: bool = True) -> dict[str, Any]:
    about_path = workdir / "About" / "About.xml"
    if not about_path.exists():
        return make_check("about_xml_valid", False, "Missing About/About.xml.")
    try:
        root = ET.parse(about_path).getroot()
    except ET.ParseError as exc:
        return make_check("about_xml_valid", False, f"About/About.xml parse error: {exc}")

    missing = []
    for tag in ("packageId", "name", "author", "description"):
        el = root.find(tag)
        if el is None or not (el.text or "").strip():
            missing.append(tag)
    if missing:
        return make_check("about_xml_valid", False, f"About.xml missing fields: {', '.join(missing)}")

    if require_17:
        sv = root.find("supportedVersions")
        versions = [li.text.strip() for li in sv.findall("li") if li.text] if sv is not None else []
        if "1.7" not in versions:
            return make_check("about_xml_valid", False, f"supportedVersions {versions} does not include 1.7.")
    return make_check("about_xml_valid", True, "About/About.xml has required metadata.")


def check_load_folders_17(workdir: Path) -> dict[str, Any]:
    lf_path = workdir / "LoadFolders.xml"
    if not lf_path.exists():
        return make_check("load_folders_17", False, "Missing LoadFolders.xml.")
    try:
        root = ET.parse(lf_path).getroot()
    except ET.ParseError as exc:
        return make_check("load_folders_17", False, f"LoadFolders.xml parse error: {exc}")
    v17 = root.find("v1.7")
    if v17 is None or not v17.findall("li"):
        return make_check("load_folders_17", False, "LoadFolders.xml missing <v1.7> entries.")
    return make_check("load_folders_17", True, "LoadFolders.xml defines <v1.7>.")


def find_csproj_files(workdir: Path) -> list[Path]:
    return iter_files(workdir, ".csproj")


def check_dotnet_build(workdir: Path, warn_as_error: bool = False) -> dict[str, Any]:
    csprojs = find_csproj_files(workdir)
    if not csprojs:
        return make_check("dotnet_build", False, "No .csproj file found.")
    for csproj in csprojs:
        cmd = ["dotnet", "build", str(csproj), "-c", "Release", "-v", "q"]
        if warn_as_error:
            cmd.append("-warnaserror")
        proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
        if proc.returncode != 0:
            detail = (proc.stderr or proc.stdout).strip().splitlines()[-8:]
            return make_check("dotnet_build", False, f"{csproj.name} build failed: {' | '.join(detail)}")
    return make_check("dotnet_build", True, f"Built {len(csprojs)} project(s) cleanly.")


def read_all_cs(workdir: Path) -> str:
    chunks: list[str] = []
    for cs_path in iter_files(workdir, ".cs"):
        chunks.append(cs_path.read_text(encoding="utf-8", errors="replace"))
    return "\n".join(chunks)


def check_harmony3_patchall(cs_text: str) -> dict[str, Any]:
    if re.search(r"\.PatchAll\s*\(\s*\)", cs_text):
        return make_check("harmony3_patchall_assembly", False, "Found parameterless Harmony 2 PatchAll().")
    if not re.search(r"\.PatchAll\s*\([^)]+\)", cs_text):
        return make_check("harmony3_patchall_assembly", False, "No PatchAll(Assembly) call found.")
    return make_check("harmony3_patchall_assembly", True, "Uses Harmony 3.0 PatchAll(Assembly).")


def run_subcore_check(subcore_bin: str, workdir: Path, is_csharp: bool) -> dict[str, Any]:
    cmd = [subcore_bin, "check" if is_csharp else "def", "check"] if not is_csharp else [subcore_bin, "check"]
    if not is_csharp:
        cmd = [subcore_bin, "def", "check", str(workdir), "--json"]
    else:
        cmd = [subcore_bin, "check", str(workdir), "--json"]
    proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
    if proc.returncode != 0:
        msg = (proc.stderr or proc.stdout).strip()[:300]
        return make_check("subcore_cli", False, f"subcore exited {proc.returncode}: {msg}")
    return make_check("subcore_cli", True, "subcore CLI check passed.")


# --- Per-task verifiers ---

def verify_01_beginner_food_item(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_about_xml(workdir), check_all_xml_well_formed(workdir)]
    parsed, _ = parse_all_xml(workdir)
    found_food = False
    for path, root in parsed:
        if root.tag != "Defs":
            continue
        for td in root.findall("ThingDef"):
            def_name = (td.findtext("defName") or "").strip()
            if not def_name or def_name == "StarterMod_Widget":
                continue
            has_ingestible = td.find("ingestible") is not None
            parent = td.attrib.get("ParentName", "")
            stat_bases = td.find("statBases")
            has_nutrition = (
                (stat_bases is not None and stat_bases.find("Nutrition") is not None)
                or (td.find("ingestible/nutrition") is not None)
            )
            if has_ingestible or "Meal" in parent or "Food" in parent or has_nutrition:
                found_food = True
                break
        if found_food:
            break
    checks.append(
        make_check(
            "food_thingdef_present",
            found_food,
            "Found custom ingestible/meal ThingDef." if found_food else "No custom food/meal ThingDef found.",
        )
    )
    return checks


def verify_02_beginner_cheaper_patch(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir)]
    parsed, _ = parse_all_xml(workdir)
    found_patch = False
    for path, root in parsed:
        if root.tag != "Patch":
            continue
        raw = path.read_text(encoding="utf-8", errors="replace")
        if "stool" in raw.lower() and "coststuffcount" in raw.lower():
            found_patch = True
            break
    checks.append(
        make_check(
            "stool_cost_patch_present",
            found_patch,
            "Found XML patch targeting Stool costStuffCount." if found_patch else "No XML patch targeting Stool costStuffCount found.",
        )
    )
    return checks


def verify_03_defs_conditional_patch(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir)]
    parsed, _ = parse_all_xml(workdir)
    found_royalty_patch = False
    for path, root in parsed:
        if root.tag != "Patch":
            continue
        raw = path.read_text(encoding="utf-8", errors="replace")
        has_may_require = "MayRequire" in raw and "Royalty" in raw
        targets_widget = "StarterMod_Widget" in raw and "MarketValue" in raw
        if has_may_require and targets_widget:
            found_royalty_patch = True
            break
    checks.append(
        make_check(
            "royalty_mayrequire_patch",
            found_royalty_patch,
            "Found Royalty MayRequire patch on StarterMod_Widget MarketValue."
            if found_royalty_patch
            else "Missing MayRequire Royalty patch targeting StarterMod_Widget MarketValue.",
        )
    )
    return checks


def verify_04_defs_fix_broken(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_about_xml(workdir), check_all_xml_well_formed(workdir)]
    parsed, _ = parse_all_xml(workdir)
    bad_tags_found: list[str] = []
    valid_defs = 0
    for path, root in parsed:
        if root.tag != "Defs":
            continue
        for el in root.iter():
            if el.tag in BROKEN_DEF_TAGS:
                bad_tags_found.append(f"{path.name}:<{el.tag}>")
        for td in root.findall("ThingDef"):
            if (
                (td.findtext("defName") or "").strip()
                and (td.findtext("label") or "").strip()
                and (td.findtext("description") or "").strip()
                and td.find("statBases") is not None
            ):
                valid_defs += 1
    checks.append(
        make_check(
            "no_broken_field_names",
            len(bad_tags_found) == 0,
            "No broken def field names." if not bad_tags_found else f"Found broken tags: {', '.join(bad_tags_found)}",
        )
    )
    checks.append(
        make_check(
            "valid_thingdefs_present",
            valid_defs >= 2,
            f"Found {valid_defs} valid ThingDef(s).",
        )
    )
    return checks


def verify_05_csharp_thingcomp(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir), check_dotnet_build(workdir)]
    cs = read_all_cs(workdir)
    has_comp = (
        ": ThingComp" in cs
        and "CompTickRare" in cs
        and "ExposeData" in cs
        and "Scribe_Values.Look" in cs
        and not re.search(r"\boverride\s+void\s+CompTick\s*\(", cs)
    )
    checks.append(
        make_check(
            "thingcomp_comp_tick_rare",
            has_comp,
            "ThingComp uses CompTickRare and ExposeData with Scribe_Values.Look."
            if has_comp
            else "Missing ThingComp with CompTickRare + ExposeData (or still uses per-tick CompTick).",
        )
    )
    parsed, _ = parse_all_xml(workdir)
    attached = False
    for _, root in parsed:
        if root.tag != "Defs":
            continue
        for td in root.findall("ThingDef"):
            comps = td.find("comps")
            if comps is not None and len(comps.findall("li")) > 0:
                attached = True
                break
    checks.append(
        make_check(
            "thingdef_attaches_comp",
            attached,
            "ThingDef attaches custom CompProperties in <comps>." if attached else "No ThingDef with <comps> found.",
        )
    )
    return checks


def verify_06_harmony_postfix(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_dotnet_build(workdir)]
    cs = read_all_cs(workdir)
    checks.append(check_harmony3_patchall(cs))
    has_postfix = (
        "[HarmonyPatch" in cs
        and re.search(r"static\s+void\s+Postfix\s*\([^)]*ref\s+int\s+__result", cs) is not None
        and ("HitPoints" in cs or "get_HitPoints" in cs or "MethodType.Getter" in cs)
    )
    checks.append(
        make_check(
            "postfix_hitpoints_clamp",
            has_postfix,
            "Found static Harmony Postfix with ref int __result." if has_postfix else "Missing static Postfix(ref int __result) clamping HitPoints.",
        )
    )
    return checks


def verify_07_harmony_transpiler(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_dotnet_build(workdir)]
    cs = read_all_cs(workdir)
    checks.append(check_harmony3_patchall(cs))
    has_transpiler = (
        "[HarmonyPatch" in cs
        and "Transpiler" in cs
        and "CodeMatcher" in cs
        and (".IsValid" in cs or ".ThrowIfInvalid" in cs or ".Match" in cs)
    )
    checks.append(
        make_check(
            "transpiler_codematcher",
            has_transpiler,
            "Found Harmony 3.0 Transpiler using CodeMatcher." if has_transpiler else "Missing Transpiler using CodeMatcher.",
        )
    )
    return checks


def verify_08_debug_broken_mod(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_about_xml(workdir), check_all_xml_well_formed(workdir), check_dotnet_build(workdir)]
    cs = read_all_cs(workdir)
    checks.append(check_harmony3_patchall(cs))
    sig_ok = (
        re.search(r"static\s+void\s+Postfix\s*\([^)]*ref\s+int\s+__result", cs) is not None
        or (
            "Postfix" not in cs
            and "[HarmonyPatch" in cs
        )
    )
    checks.append(
        make_check(
            "harmony_patch_signature_valid",
            sig_ok,
            "Harmony patch signature is static with ref __result." if sig_ok else "Broken Harmony patch signature remains.",
        )
    )
    return checks


def parse_yaml_file(path: Path) -> dict[str, Any] | None:
    text = path.read_text(encoding="utf-8", errors="replace")
    if yaml is not None:
        data = yaml.safe_load(text)
        return data if isinstance(data, dict) else None
    return None


def verify_09_storyteller_scenario(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_dotnet_build(workdir)]
    scenarios_dir = workdir / "Scenarios"
    yaml_files = iter_files(scenarios_dir, ".yaml") + iter_files(scenarios_dir, ".yml")
    valid_scenario = False
    detail = "No scenario YAML found under Scenarios/."
    for yf in yaml_files:
        data = parse_yaml_file(yf)
        if not data:
            continue
        st = data.get("storyteller")
        seeds = data.get("seeds") or ([data["seed"]] if "seed" in data else [])
        run_cfg = data.get("run") or {}
        days = run_cfg.get("days")
        assertions = data.get("assertions") or {}
        inc = assertions.get("incident_count") or assertions.get("incidents") or {}
        log_errors = assertions.get("log_errors")
        if (
            st == "Eval_PacingStoryteller"
            and isinstance(seeds, list)
            and len(seeds) >= 2
            and days == 30
            and isinstance(inc, dict)
            and inc.get("min", 0) >= 1
            and inc.get("max", 999) <= 20
            and log_errors == 0
        ):
            valid_scenario = True
            detail = f"Valid multi-seed 30-day scenario in {yf.name}."
            break
        detail = f"{yf.name} missing required storyteller/multi-seed/30-day/assertions(1..20, log_errors=0)."
    checks.append(make_check("scenario_yaml_valid", valid_scenario, detail))
    return checks


def verify_10_migrate_update(workdir: Path) -> list[dict[str, Any]]:
    checks = [
        check_about_xml(workdir, require_17=True),
        check_load_folders_17(workdir),
        check_all_xml_well_formed(workdir),
        check_dotnet_build(workdir),
    ]
    dir_17 = workdir / "1.7"
    has_17_dir = dir_17.is_dir() and any(dir_17.iterdir())
    checks.append(
        make_check(
            "folder_17_exists",
            has_17_dir,
            "1.7/ folder exists with content." if has_17_dir else "Missing 1.7/ folder.",
        )
    )
    cs = read_all_cs(workdir)
    checks.append(check_harmony3_patchall(cs))
    return checks


def verify_11_ui_settings_window(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_dotnet_build(workdir)]
    cs = read_all_cs(workdir)
    has_settings = (
        ": ModSettings" in cs
        and "ExposeData" in cs
        and "Scribe_Values.Look" in cs
    )
    has_ui = (
        ": Mod" in cs
        and "DoSettingsWindowContents" in cs
        and "Listing_Standard" in cs
        and "CheckboxLabeled" in cs
        and "Slider" in cs
    )
    checks.append(make_check("mod_settings_class", has_settings, "ModSettings + ExposeData found." if has_settings else "Missing ModSettings with ExposeData."))
    checks.append(make_check("mod_settings_window_ui", has_ui, "DoSettingsWindowContents with Listing_Standard found." if has_ui else "Missing Mod DoSettingsWindowContents UI."))
    return checks


def verify_12_localization_keyed(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir)]
    lang_roots = [
        workdir / "Languages" / "English",
        workdir / "Common" / "Languages" / "English",
        workdir / "1.7" / "Languages" / "English",
    ]
    keyed_files = [f for lr in lang_roots for f in iter_files(lr / "Keyed", ".xml")]
    definj_files = [f for lr in lang_roots for f in iter_files(lr / "DefInjected" / "ThingDef", ".xml")]

    keyed_ok = False
    for kf in keyed_files:
        try:
            root = ET.parse(kf).getroot()
            if root.tag == "LanguageData" and len(list(root)) > 0:
                keyed_ok = True
                break
        except ET.ParseError:
            pass

    definj_ok = False
    for df in definj_files:
        try:
            root = ET.parse(df).getroot()
            tags = {el.tag for el in root}
            if root.tag == "LanguageData" and any(t.endswith(".label") for t in tags):
                definj_ok = True
                break
        except ET.ParseError:
            pass

    checks.append(make_check("keyed_xml_present", keyed_ok, "Found valid Languages/English/Keyed XML." if keyed_ok else "Missing valid Languages/English/Keyed XML."))
    checks.append(make_check("definjected_xml_present", definj_ok, "Found valid Languages/English/DefInjected/ThingDef XML." if definj_ok else "Missing valid Languages/English/DefInjected/ThingDef XML."))
    return checks


def verify_13_jobs_driver(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir), check_dotnet_build(workdir)]
    parsed, _ = parse_all_xml(workdir)
    has_jobdef = False
    for _, root in parsed:
        if root.tag != "Defs":
            continue
        for jd in root.findall("JobDef"):
            if (jd.findtext("defName") or "").strip() and (jd.findtext("driverClass") or "").strip():
                has_jobdef = True
                break
    cs = read_all_cs(workdir)
    has_driver = (
        ": JobDriver" in cs
        and "TryMakePreToilReservations" in cs
        and "MakeNewToils" in cs
        and "FailOn" in cs
    )
    checks.append(make_check("jobdef_xml_present", has_jobdef, "Found JobDef XML with driverClass." if has_jobdef else "Missing JobDef XML."))
    checks.append(make_check("jobdriver_class_present", has_driver, "Found JobDriver with TryMakePreToilReservations, MakeNewToils, and FailOn." if has_driver else "Missing JobDriver implementation."))
    return checks


def verify_14_docs_starlight(workdir: Path) -> list[dict[str, Any]]:
    index_md = workdir / "docs" / "index.md"
    guide_md = workdir / "docs" / "guides" / "getting-started.md"
    files_ok = index_md.is_file() and guide_md.is_file()
    checks = [
        make_check(
            "starlight_files_present",
            files_ok,
            "Both docs/index.md and docs/guides/getting-started.md exist."
            if files_ok
            else "Missing docs/index.md or docs/guides/getting-started.md.",
        )
    ]
    fm_ok = False
    links_ok = False
    if files_ok:
        idx_txt = index_md.read_text(encoding="utf-8", errors="replace")
        g_txt = guide_md.read_text(encoding="utf-8", errors="replace")
        fm_re = re.compile(r"^---\s*\n(.*?)\n---", re.DOTALL)
        m1, m2 = fm_re.match(idx_txt), fm_re.match(g_txt)
        if m1 and m2 and "title:" in m1.group(1) and "title:" in m2.group(1) and "description:" in m2.group(1):
            fm_ok = True
        if "getting-started" in idx_txt:
            links_ok = True
    checks.append(make_check("starlight_frontmatter_valid", fm_ok, "Valid Starlight frontmatter." if fm_ok else "Missing or invalid Starlight YAML frontmatter."))
    checks.append(make_check("starlight_links_valid", links_ok, "docs/index.md links to getting-started." if links_ok else "docs/index.md does not link to getting-started."))
    return checks


def verify_15_perf_audit(workdir: Path) -> list[dict[str, Any]]:
    checks = [check_all_xml_well_formed(workdir), check_dotnet_build(workdir, warn_as_error=True)]
    cs = read_all_cs(workdir)
    no_per_tick = not re.search(r"\boverride\s+void\s+CompTick\s*\(", cs)
    uses_rare_or_interval = "CompTickRare" in cs or "IsHashIntervalTick" in cs
    no_linq_tolist = ".Where(" not in cs or ".ToList()" not in cs
    perf_ok = no_per_tick and uses_rare_or_interval and no_linq_tolist
    checks.append(
        make_check(
            "no_per_tick_linq_alloc",
            perf_ok,
            "Removed per-tick CompTick() and LINQ ToList() allocation."
            if perf_ok
            else "Still has CompTick() or per-tick LINQ .Where().ToList() allocation.",
        )
    )
    return checks


VERIFIERS = {
    "01-beginner-food-item": (verify_01_beginner_food_item, False),
    "02-beginner-cheaper-patch": (verify_02_beginner_cheaper_patch, False),
    "03-defs-conditional-patch": (verify_03_defs_conditional_patch, False),
    "04-defs-fix-broken": (verify_04_defs_fix_broken, False),
    "05-csharp-thingcomp": (verify_05_csharp_thingcomp, True),
    "06-harmony-postfix": (verify_06_harmony_postfix, True),
    "07-harmony-transpiler": (verify_07_harmony_transpiler, True),
    "08-debug-broken-mod": (verify_08_debug_broken_mod, True),
    "09-storyteller-scenario": (verify_09_storyteller_scenario, True),
    "10-migrate-update": (verify_10_migrate_update, True),
    "11-ui-settings-window": (verify_11_ui_settings_window, True),
    "12-localization-keyed": (verify_12_localization_keyed, False),
    "13-jobs-driver": (verify_13_jobs_driver, True),
    "14-docs-starlight": (verify_14_docs_starlight, False),
    "15-perf-audit": (verify_15_perf_audit, True),
}


def run_task_verifier(task_id: str, workdir: Path, subcore_bin: str | None = None) -> dict[str, Any]:
    if task_id not in VERIFIERS:
        return {
            "task": task_id,
            "passed": False,
            "checks": [make_check("known_task", False, f"Unknown task id: {task_id}")],
        }
    fn, is_csharp = VERIFIERS[task_id]
    checks = fn(workdir)
    if subcore_bin:
        checks.append(run_subcore_check(subcore_bin, workdir, is_csharp))
    passed = all(c["passed"] for c in checks)
    return {"task": task_id, "passed": passed, "checks": checks}


def run_self_test() -> dict[str, Any]:
    checks: list[dict[str, Any]] = []

    # 1. Validate evals/tasks.json
    if not TASKS_JSON.exists():
        return {"task": "self-test", "passed": False, "checks": [make_check("tasks_json", False, "Missing evals/tasks.json")]}

    data = json.loads(TASKS_JSON.read_text(encoding="utf-8"))
    tasks = data.get("tasks", [])
    schema_ok = data.get("schema_version") == 1 and len(tasks) == 15
    checks.append(make_check("tasks_json_schema", schema_ok, f"schema_version={data.get('schema_version')}, count={len(tasks)}"))

    # 2. Check prompts for forbidden subagent names or slash commands
    prompt_issues: list[str] = []
    for t in tasks:
        prompt_lower = t.get("prompt", "").lower()
        for sub in FORBIDDEN_SUBAGENT_NAMES:
            if re.search(rf"\b{re.escape(sub)}\b", prompt_lower):
                prompt_issues.append(f"{t['id']} mentions '{sub}'")
        if re.search(r"(^|\s)/[a-z]+", prompt_lower):
            prompt_issues.append(f"{t['id']} contains slash command")
    checks.append(make_check("prompts_natural", not prompt_issues, "All 15 prompts are natural." if not prompt_issues else "; ".join(prompt_issues)))

    # 3. Check zero Ludeon binaries / textures under evals/
    forbidden_files: list[str] = []
    for ext in (".dll", ".exe", ".png", ".jpg", ".dds"):
        for f in iter_files(EVALS_DIR, ext):
            forbidden_files.append(str(f.relative_to(EVALS_DIR)))
    checks.append(make_check("zero_ludeon_assets", not forbidden_files, "Zero binary assets/DLLs under evals/." if not forbidden_files else f"Found: {forbidden_files}"))

    # 4. Check starting repos exist + healthy C# repos compile standalone in temp dir
    healthy_csharp_repos = ["starter-csharp", "starter-harmony", "storyteller-pacing", "perf-antipattern"]
    with tempfile.TemporaryDirectory(prefix="subcore-eval-selftest-") as tmp:
        tmp_path = Path(tmp)
        for repo_name in healthy_csharp_repos:
            src = EVALS_DIR / "repos" / repo_name
            dst = tmp_path / f"standalone-{repo_name}"
            shutil.copytree(src, dst)
            build_res = check_dotnet_build(dst, warn_as_error=True)
            build_res["name"] = f"standalone_build_{repo_name}"
            checks.append(build_res)

        # 5. Confirm all 15 tasks fail their verifier on their unedited starting_repo
        for t in tasks:
            tid = t["id"]
            repo_rel = t["starting_repo"]
            src = REPO_ROOT / repo_rel
            if not src.is_dir():
                checks.append(make_check(f"repo_exists_{tid}", False, f"Missing {repo_rel}"))
                continue
            dst = tmp_path / f"prefail-{tid}"
            shutil.copytree(src, dst)
            res = run_task_verifier(tid, dst)
            pre_fail_ok = not res["passed"]
            checks.append(
                make_check(
                    f"pre_fix_fails_{tid}",
                    pre_fail_ok,
                    f"Correctly failed pre-fix ({repo_rel})." if pre_fail_ok else f"ERROR: {tid} passed on unedited {repo_rel}!",
                )
            )

    return {"task": "self-test", "passed": all(c["passed"] for c in checks), "checks": checks}


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify Subcore RimWorld 1.7 modding eval tasks.")
    parser.add_argument("--task", help="Task ID to verify (e.g. 01-beginner-food-item)")
    parser.add_argument("--workdir", help="Path to the mod working directory to verify")
    parser.add_argument("--subcore", help="Optional path to subcore CLI binary")
    parser.add_argument("--json", action="store_true", help="Output JSON (default)")
    parser.add_argument("--self-test", action="store_true", help="Run self-test suite on evals/tasks.json and starting repos")
    args = parser.parse_args()

    if args.self_test:
        result = run_self_test()
    else:
        if not args.task or not args.workdir:
            parser.error("--task and --workdir are required unless --self-test is set.")
        result = run_task_verifier(args.task, Path(args.workdir).resolve(), args.subcore)

    print(json.dumps(result, indent=2))
    return 0 if result["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
