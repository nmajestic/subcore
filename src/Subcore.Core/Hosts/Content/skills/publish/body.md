# Preparing a RimWorld Mod Release (Steam Workshop)

Run pre-flight checks, preview release artifacts with a dry run, and prepare a clean Workshop package without ever auto-uploading.

## Pre-Flight Checks

1. Run `subcore_verify(action="lint", mod="<path>")` to confirm XML, `About.xml`, and `LoadFolders.xml` pass.
2. Run `subcore_verify(action="docs_check", mod="<path>")` if `docs/` exists.
3. If `Scenarios/` exists, run `subcore_scenario` to confirm all scenarios pass with zero log errors.

## Dry-Run First, Live Only When Confirmed

1. **Preview with dry-run:** Call `subcore_project(action="publish", mod="<path>", bump="patch|minor|major", dry_run=true)` (or explicit version).
2. **Verify the preview:**
   - Version bump in `About/About.xml` and `Directory.Build.props`, plus `CHANGELOG.md` entry.
   - `About/Preview.png` exists, is valid PNG, and is `<= 1 MB`.
   - `About/PublishedFileId.txt` is preserved (never overwritten or stripped).
   - Release folder (`artifacts/workshop/<ModFolder>/`) and zip exclude dev-only files (`Source/`, `Tests/`, `Scenarios/`, `docs/`, `.git/`, `subcore.json`).
3. **Execute live only after user confirmation:** Re-run with `dry_run=false`.

## Manual Upload Only

- Subcore **never** auto-uploads to Steam Workshop. Hand the user the generated release folder path, zip path, and manual upload checklist (open RimWorld -> Mods -> Upload to Steam Workshop, and `git tag v<version>`).
- Delegate release-prep orchestration to the `publisher` subagent when appropriate.
