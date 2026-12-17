# RimWorld 1.7 Waylith / Vulkan Rendering

RimWorld 1.7 moved off Unity onto the **Waylith** engine on **.NET 10** with **Vulkan** rendering. Legacy RimWorld 1.4–1.6 Unity `ShaderLab` and `AssetBundle` workflows do **not** apply — always verify current 1.7 rendering types via `subcore_src` and `subcore_def` before designing custom shaders, graphics, or render nodes.

## Key 1.7 Rendering Concepts

- **GLSL 450 & `ShaderDef`:** Shaders target Vulkan/GLSL 450 and are declared via `ShaderDef` rather than Unity `.shader` AssetBundles. Inspect fields with `subcore_def(action="fields", target="ShaderDef")`.
- **`RenderFeature`s:** Custom render passes and pipeline hooks are structured around Waylith `RenderFeature`s. Search with `subcore_src(action="find", target="RenderFeature")`.
- **`ImGuiMaterialRenderer` & Atlas/Material Budgets:** UI and sprite materials share atlas/material budgets managed by Waylith (`ImGuiMaterialRenderer`). Avoid allocating per-frame materials or unbounded texture atlases.
- **`OnDemand` Textures:** Large or infrequently shown textures use `OnDemand` loading/residency; verify residency hooks before forcing eager loads.
- **`PawnRenderTree` / `PawnRenderNode` / `PawnRenderNodeWorker`:** Pawn apparel, genes, and attachments render through the node tree. Inspect subclasses with `subcore_src(action="subtypes", target="Verse.PawnRenderNode")`.
- **`Graphic` Subclasses:** Thing/building/item visuals use `Verse.Graphic` subclasses (`subcore_src(action="subtypes", target="Verse.Graphic")`).

## Verification

- Verify custom graphics, apparel, or pawn render nodes visually in-game using `subcore_capture(action="def", ...)` and check `subcore_log()` for `[Vulkan]` or `[TextureResidency]` warnings.

For the 1.7 rendering lookup checklist and `subcore_capture` verification steps, read [references/waylith-rendering.md](./references/waylith-rendering.md).
