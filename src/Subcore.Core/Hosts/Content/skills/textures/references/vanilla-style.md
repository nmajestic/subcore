# Vanilla Style: Items, Weapons, Buildings, Plants

Crates, trays, blocks, rolls, boxes and gun parts have fixed shapes: take them from [item-shapes.md](./item-shapes.md).

Outline widths are the visible black, measured inward from the edge of the silhouette.

| Category | Canvas | Outline |
| --- | --- | --- |
| Items | 64 | 2.5 px |
| Weapons | 128 | 2.5-3 px |
| Furniture, machines | 64 / 128 / 256 | 2 / 3 / 2 px |
| Workbenches | 224x96 | 3 px |
| Wild plants | 128 | none, use a dark local green |
| Crops, large mushrooms | 128 | thin, dark brown or dark green |
| Small glowing fungus | 128 | none, scattered flat bits |
| Meals | 128 | dark shade of the tray, not black |

## Items

- **Pose:** lying on the ground, seen from above at an angle. Cast or cut goods show a light top, a mid front and a dark right side.
- **Stack variants:** `_a` is one small piece near the centre. `_b` is about three pieces. `_c` is a pile that fills the canvas, outline included. A piece is the same size in all three.
- **A pile has one black outline around all of it.** Inside, blocks, logs, bars and lumps are told apart by tone, or by a line in a dark shade of their own colour. Only big rough chunks and shells keep a black outline each.
- Draw pile pieces back to front, and nudge them so the pile is not a grid.
- Rough or rusty goods, such as steel and stone chunks, carry a few blurred stains, 4-8 px wide. Clean goods are flat.

| Goods | How vanilla shows them |
| --- | --- |
| Cloth, leather | Folded scrap at `_a`, rolls at `_c` |
| Raw plant food | Loose at `_a`, in a wooden crate at `_c` |
| Medicine | Box or kit, stacked higher per step |
| Drugs | Small pieces on a tray |
| Shells | Diagonal bundle, pointing up |
| Fish | Tilted, one, three, then a heap |
| Bottles, jars | Upright, flat opaque body with a darker right side and edge, a cap or a label; a few in front, a few behind |
| Liquids | A bucket or can, or a flat coloured panel in a grey pack |

Glass is opaque. At most one pale streak; no reflections and no see-through parts.

## Weapons

- Pointing right, horizontal. Guns centre near y 70, melee near y 62. Long guns span x 2-126 and y 50-92. Launchers span y 36-98. Pistols span x 25-105.
- **Guns:** hard-edged cel shading, two or three flat tones per part and no gradients, unlike other items. Light strip on top, dark strip below. Barrels are 4-5 px thick plus the outline; exaggerate the stock and receiver.
- **Stuff-made melee:** blade `#ffffff` with a `#dadada` lower half. Handle `#9e9f9e` / `#646464`, grip `#505150`.
- Bows stand vertically.

## Workbenches (3x1)

Slab, sizes and tones: [building-shapes.md](./building-shapes.md).

- Three to five props, grouped, with empty tabletop between them. A prop is 22-35 px wide, washed out, with a 2 px greyed outline and a soft shadow down and right.
- The canvas margin is deliberate; do not trim it.
- Tall props rise above the back edge and take the black outline with them. A machine larger than the tabletop may push the silhouette out on one side.
- If the bench is stuffable, the whole body is red in the mask and the props are black.

Facings are the same layout turned on the spot. The props move, but each is still drawn upright and seen from the front:

| In `_south` | In `_north` | In `_east` |
| --- | --- | --- |
| Left end | Right end | Bottom |
| Right end | Left end | Top |
| Back edge (top) | Front edge (bottom) | Left side |
| Front edge (bottom) | Back edge (top) | Right side |

- `_east` is a separate 96x224 drawing with the front face still along the bottom. Never rotate the `_south` image.
- A machine longer than half the bench is the exception: redraw it in `_east` running top to bottom, so it does not overhang the sides.
- Hide screens, doors and openings in `_north`.

## Machines

Tanks, pipes, casings and turrets: [building-shapes.md](./building-shapes.md).

- Two or three masses of different heights, joined by thick pipes. The silhouette has bumps, not one clean box.
- Colours are greys and dull greens, with one small accent only: a window, a gauge, a glowing slit or a painted panel.

## Furniture and other buildings

- Anything made from stuff is drawn white and grey. Beds, tables, shelves, seats, drawers and doors have fixed shapes in [building-shapes.md](./building-shapes.md).
- **Sculptures:** small is a subject on a round plinth (64 px), large is a free-standing subject on a small base (192), grand is a relief on a square slab (256).
- **Rugs and floor slabs:** white, low contrast, no outline.
- **Torches and fires:** draw the stand only; the flame is a separate sprite.
- **Holes, craters, vents:** soft edges, no outline.
- **Ruins:** broken silhouette, grey-green or dull red with flat rust patches, and several damage variants.

Each faction has its own shapes and colours. Stay inside one:

| Origin | Look |
| --- | --- |
| Colony industrial | Grey casings, thick pipes, rust brown |
| Tribal, medieval | Wood, rope, hide, rough stone |
| Mechanoid | Pale grey-green shells, petal and hexagon shapes, one red or yellow core |
| Imperial | White panels with gold trim |
| Biotech labs | Grey casing with teal glass or dark red |
| Anomaly | Pink flesh, spiky black metal, dark grey stone with red lines |
| Gravship | Grey panels with blue light |

## Plants

No black. Every wild plant has a soft edge about 2 px wide in its own darkest green, such as `#2c3314`, then a blur of .8 over the whole drawing. Pick one of vanilla's forms:

| Form | Examples | How to draw it |
| --- | --- | --- |
| Rosette | alocasia, agave, strawberry | 5-9 large leaves from one centre, each 12-30 px wide, with a tapered tip and a darker rib. The centre is the darkest part. |
| Tuft | grass, haygrass, rice | 8-12 upright blades, 7-12 px wide, uneven heights, flat foot, lighter at the tip. |
| Stalk | corn, cotton, sunflower | One thick stem, 6-10 px, with 4-6 leaves in pairs and one large head, 20-40 px. |
| Flowers | daylily, rose | Several stems from the base, each with a blossom 14-18 px wide in two flat tones. |
| Bush | berry bush | A round dark mass. Many small leaf strokes in four close greens on top. |
| Tree | oak, birch, pine, palm | Trunk 16-30 px wide, light on the left. Dark crown clumps with small leaves over them; a pine is stacked zigzag skirts; a palm is six big fronds. |
| Cactus, mushroom | saguaro, devilstrand | One or two solid shapes with ribs or spots. Mushrooms have a dark brown or purple edge. |

- Side view, standing on a flat base near the bottom of the canvas. A rosette may be seen from above.
- Few shapes: if you can count the leaves at 64 px, the form is right. Only bushes and tree crowns have uncountable ones.
- Wild plants are dark and muted: saturation near .37, brightness near .39. Crops are brighter and greener, up to `#4f8a35`. Mushrooms may be pale, up to `#c9bfa8`, but stay greyish.
- Fruit is 8-11 px, muted, and scattered without a pattern.
- Full support means more sprites: immature, leafless, and a snow overlay that shows only white-grey clumps. Copy the fields from the closest vanilla plant.

## Material ramps

Light to dark, sampled from vanilla. Take neighbouring steps; do not jump from the first to the last inside one face.

| Material | Ramp |
| --- | --- |
| Steel item | `#948a81` `#867d73` `#796d63` `#695645` `#423c36` |
| Silver | `#b5b2a8` `#9d998e` `#827e72` `#676357` `#33312c` |
| Gold | `#f5da7b` `#e0be3d` `#c3a022` `#9b7f1b` `#564817` |
| Plasteel | `#729393` `#6a8b8b` `#608080` `#557474` `#303e3d` |
| Uranium | `#919191` `#7a7a7a` `#696969` `#515151` `#414141` |
| Jade | `#739960` `#5b8347` `#487034` `#385d26` `#233e16` |
| Wood log | `#a88d5c` `#8f7448` `#5f471e` `#503c19` `#433114` |
| Stone blocks (tinted) | `#fefefe` top, `#afafaf` front, `#666666` side |
| Gun metal | `#909090` `#646464` `#3c3c3c` `#222222` |
| Gun wood | `#9b5d42` `#684433` |
| Machine casing | `#a4a6a7` `#8f9294` `#75787a` `#4a4c4e` |
| Rust pipe | `#94694a` `#7a5335` `#54381f` |

For a new material, start from the nearest ramp and shift the hue. Keep its brightness steps and low saturation.
