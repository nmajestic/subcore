# Contributing to Subcore

Contributions are welcome. Please read the build requirements and RimWorld EULA boundaries below before opening a pull request.

## Prerequisites

- **OS:** Linux (`x86_64`) or Windows (`x64`)
- **SDK:** .NET 10 SDK (pinned via `global.json` at `10.0.100`, `rollForward: latestPatch`)
- **Optional (for integration/smoke tests):** A local RimWorld 1.7 install, `glslangValidator`, and Vulkan (`libvulkan.so.1` or Mesa `lavapipe` on Linux, `vulkan-1.dll` on Windows)

## Local Build & Verification

Run these three commands before pushing or opening a PR:

```bash
dotnet format --verify-no-changes
dotnet build -c Release -warnaserror
dotnet test -c Release
```

All warnings are treated as errors in Release builds, and `dotnet format --verify-no-changes` must pass cleanly.

If you change `scripts/generate-logo.py` or any brand asset under `docs/assets/` or `src/Subcore.Link/About/Preview.png`, verify deterministic output (requires `rsvg-convert`):

```bash
python3 scripts/generate-logo.py --verify
```

## EULA & IP Rules (Strict)

Under Ludeon Studios' EULA:
- **NEVER commit or redistribute** RimWorld game DLLs (`Assembly-CSharp.dll`, `Waylith`, Unity assemblies), decompiled game source code, game logs, or game textures/assets/sounds.
- All compilation against RimWorld types in this repository must use `Krafs.Rimworld.Ref` with `ExcludeAssets="runtime"` (already configured in `Subcore.Link.csproj`).
- Local decompilation caches belong strictly outside the repository in the user's cache directory.

## Pull Request Expectations

- Keep changes focused on a single feature or bug fix.
- Add or update NUnit tests in `tests/` for behavioral changes.
- Preserve LF line endings with a trailing newline on all source and documentation files.
- Do not modify unrelated existing comments, docstrings, or documentation.

---

## Disclaimer

RimWorld is a trademark of Ludeon Studios. Subcore is an independent community development tool and is not endorsed by, affiliated with, or sponsored by Ludeon Studios.
