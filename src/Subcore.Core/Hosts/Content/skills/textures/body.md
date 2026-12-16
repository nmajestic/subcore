# RimWorld 1.7 Textures

Every texture must look like it shipped with the game. The rules here were measured from the Core and DLC textures. Match them exactly; do not add a personal style.

## The look of items, buildings, pawns and icons

1. **Pure black outline** (`#000`) around the whole silhouette: 3 px on a 128 px sprite, 4 px on a 128 px icon.
2. **Few, large shapes.** The sprite must read at 64 px. If a detail is under 2 px, drop it.
3. **Muted colour, in soft gradients or two or three flat tones per material.** No noise, no photo texture, no glossy highlights. Vanilla materials are greyish. If yours is the brightest thing on the map, it is wrong.
4. **Interior lines are a darker shade of the local colour.** Worn apparel and hair are the exception: they use 1-1.5 px near-black seams.
5. **Anything the game tints is drawn in white and grey.** This covers stuffable things, walls, floors, apparel, bodies, hair, and ideoligion and faction icons.

**No black outline:** wild plants, terrain, filth, bullets, fire, smoke, glows, wounds, craters and world map landmarks. Their style sheets say what to do instead. **Storyteller portraits** follow none of the rules above: they are inked comic art with a sheet of their own.

## Workflow

1. **Find the closest vanilla thing.** Run `subcore_def` on it and copy its `graphicClass`, `shaderType` and `drawSize`. Your canvas size and framing follow from that.
2. **Read the style sheet for the category before drawing:**

   | Drawing | Read |
   | --- | --- |
   | Items, weapons, plants | [vanilla-style.md](./references/vanilla-style.md), then [item-shapes.md](./references/item-shapes.md) |
   | Furniture, benches, machines, turrets, doors | [vanilla-style.md](./references/vanilla-style.md), then [building-shapes.md](./references/building-shapes.md) |
   | Bodies, hair, apparel, headgear, gene parts, animals, mechs | [pawn-style.md](./references/pawn-style.md), then [pawn-shapes.md](./references/pawn-shapes.md) |
   | Commands, abilities, genes, ideoligion and faction icons, UI buttons | [icon-style.md](./references/icon-style.md), then [icon-shapes.md](./references/icon-shapes.md) |
   | Storyteller portraits | [storyteller-art.md](./references/storyteller-art.md), then [storyteller-figure.md](./references/storyteller-figure.md), no others |
   | Terrain, floors, walls, fences, filth, projectiles, fire, smoke, world map | [map-style.md](./references/map-style.md), then [effect-shapes.md](./references/effect-shapes.md) |

3. **Draw it as SVG at 1:1 canvas pixels** and render to PNG, starting from [svg-recipes.md](./references/svg-recipes.md). Keep the SVG outside `Textures/`.
4. **Build a proof sheet and look at it.** The recipe is in the same file. Read the image, list what is off, fix it, and repeat. Plan on at least two passes.
5. **Check names, masks and shader** against [rimworld-textures.md](./references/rimworld-textures.md).
6. **Verify in game:** `subcore_def(action="check")`, `subcore_verify(action="lint")`, then `subcore_capture(action="def", ...)`.

If no SVG renderer is available, say so and stop. Never hand over an SVG or an unviewed PNG as finished art. A feature often needs several categories, such as a weapon with its projectile and a command icon. Read each sheet and keep the colours the same across them.

## Reject the texture if

- The outline is grey, broken, or uneven; or it is missing between two separate objects that overlap. Heaps of loose goods, and pipes crossing a tank, are separated by a darker shade instead.
- There are bevels, text, a background or a shadow on the ground, or the subject is hard to name at 64 px.
- Facings disagree: a part changes size or colour, or sits where turning the object would not put it. Terrain or a linked sheet shows seams when tiled.
- A lamp, gem or other coloured detail on a tinted sprite has no mask, so the game will recolour it. Small dark grey parts such as handles, belts and hinges need none.
- It has its own version of something the shape sheets already define: an icon symbol, a body, a crate, a gun part, a bed, a bench.
- The subject is traced or copied from a vanilla texture. Match the style and reuse the shared symbols; draw your own subject.
