# RimWorld 1.7 Textures & Sprites

RimWorld 1.7 runs on the **Waylith** engine with **Vulkan** rendering. Author mod sprites as transparent PNGs (`RGBA32`) under your mod's `Textures/` folder and verify them live in-game rather than assuming legacy Unity asset behavior.

## Directory & Naming Conventions

- **`Textures/` & `texPath`:** Place sprites under `Textures/...` (or `1.7/Textures/...` when versioned in `LoadFolders.xml`). Reference them in XML via `<texPath>` relative to `Textures/` **without** the `.png` extension.
- **Directional Suffixes:** Multi-facing sprites use `_north`, `_south`, and `_east` suffixes (e.g., `MyChair_north.png`). `_west` is automatically horizontally flipped from `_east` unless you supply an explicit `_west.png`.
- **Color Masks (`_m.png`):** Pair `<shaderType>CutoutComplex</shaderType>` (`ShaderTypeDef`) with a matching `_m.png` mask (e.g., `MyChair_south_m.png`) where **Red** drives primary `color` and **Green** drives secondary `colorTwo`.
- **Workshop Preview:** Place `About/Preview.png` at a 16:9 resolution (e.g., `640x360`), PNG format, strictly under `1 MB`.

## Choosing a `Graphic` Class

- **`Graphic_Single`:** Single static sprite at `texPath`.
- **`Graphic_Multi`:** Directional `_north` / `_south` / `_east` (and optional `_west`) sprites.
- **`Graphic_StackCount`:** Point `texPath` to a folder of stack-size variant PNGs ordered alphabetically/numerically by stack threshold.
- **`Graphic_Random`:** Point `texPath` to a folder of variant PNGs chosen randomly per thing instance.

## Verification

- Validate `texPath` and `graphicClass` with `subcore_def(action="check")`, asset hygiene with `subcore_verify(action="lint")`, rendered output via `subcore_capture(action="def", ...)`, and `subcore_log()` for `[Vulkan]` or `[TextureResidency]` warnings.

For art-style rules, canvas sizing, pawn/apparel body-type suffixes, and `OnDemand` residency guidelines, read [references/rimworld-textures.md](./references/rimworld-textures.md).
