# Adopting an Existing RimWorld Mod into Subcore

Standardize an existing mod repository onto RimWorld 1.7, Starlight docs, and Subcore conventions on a dedicated `subcore/adopt` branch without losing git history or mod content.

## How Keep-Allowlist Adoption Works

- **Preserved:** `.git/`, `Source/`, `Tests/`, `Scenarios/`, `About/` (including `Preview.png` and `PublishedFileId.txt`), `LoadFolders.xml`, `1.7/` or root content folders (`Defs/`, `Patches/`, `Assemblies/`, `Languages/`, `Textures/`, `Sounds/`, `Assets/`, `Shaders/`, `Fonts/`), `LICENSE*`, `CHANGELOG.md`, `Directory.Build.props`, and `.github/`.
- **Wiped & Regenerated:** Stale boilerplate (`build.*`, `deploy.*`, `scripts/`, `README.md`, `docs/`, `subcore.json`, `.gitignore`, `bin/`, `obj/`, `artifacts/`) is cleaned and regenerated with standard 1.7 `LoadFolders.xml`, `About.xml` (`1.7` support), CI workflow, and Starlight `docs/`.

## Mandatory Dry-Run Before Execution

1. Ensure the working tree is clean (`git status` has no uncommitted changes).
2. **Always preview first:** Call `subcore_project(action="adopt", mod="<path>", dry_run=true)`.
3. Review the plan carefully: verify there are no unexpected deletions and inspect any `UnknownTopLevelItems` reported.
4. **Confirm before mutating:** Only run `subcore_project(action="adopt", mod="<path>", dry_run=false, confirm=true)` after explicit user confirmation.

## Post-Adoption Verification

1. Run `subcore_verify(action="lint", mod="<path>")` and `subcore_verify(action="docs_check", mod="<path>")`.
2. Run `subcore_dev(action="check", mod="<path>")` to confirm build, tests, and formatting succeed on `subcore/adopt`.
