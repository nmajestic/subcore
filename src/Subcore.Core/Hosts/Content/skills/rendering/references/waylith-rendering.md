# Waylith / Vulkan 1.7 Rendering Lookup Checklist

Do not assume Unity `AssetBundle`, `ShaderLab`, `MaterialPropertyBlock`, or `CommandBuffer` APIs from RimWorld 1.4–1.6 behave the same way in 1.7. Check the live 1.7 symbol graph first.

## 1.7 Lookup Checklist

1. **Shaders (`ShaderDef` & GLSL 450):**
   - Run `subcore_def(action="fields", target="ShaderDef")` to inspect shader def fields.
   - Run `subcore_def(action="find", def_type="ShaderDef")` to see vanilla shader defs and asset paths.
2. **Render Pipeline (`RenderFeature`):**
   - Run `subcore_src(action="find", target="RenderFeature")` to locate Waylith render feature base types and registration points.
3. **Materials & UI Atlases (`ImGuiMaterialRenderer`):**
   - Run `subcore_src(action="find", target="ImGuiMaterialRenderer")` to check material/atlas batching and budget constraints.
   - Reuse cached `Material` instances; never allocate new materials inside `Draw` or `DoWindowContents`.
4. **Texture Residency (`OnDemand`):**
   - Run `subcore_src(action="find", target="OnDemand")` to inspect `OnDemand` texture loading and eviction patterns.
5. **Pawn Visuals (`PawnRenderTree` / `PawnRenderNode`):**
   - Run `subcore_src(action="subtypes", target="Verse.PawnRenderNode")` and `subcore_src(action="subtypes", target="Verse.PawnRenderNodeWorker")` to find the right base node/worker.
   - Inspect `Verse.PawnRenderTree` via `subcore_src(action="type", target="Verse.PawnRenderTree")` before adding dynamic nodes.
6. **Thing Graphics (`Graphic`):**
   - Run `subcore_src(action="subtypes", target="Verse.Graphic")` to choose the right `Graphic_*` class (`Graphic_Single`, `Graphic_Multi`, `Graphic_Random`, etc.).

## Visual Verification (`subcore_capture`)

- Never rely on `-Headless` when testing rendering or shaders (headless mode has no graphics device).
- Deploy with `subcore_dev(action="deploy", launch=true)`, wait via `subcore_status`, then run `subcore_capture(action="def", ...)` on your custom `ThingDef` or pawn setup.
- Inspect `subcore_log()` for `[Vulkan]`, `[GraphicsDevice]`, `[TextureResidency]`, or `UnityStubs` warnings.
