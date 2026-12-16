# Building Shapes

Vanilla builds nearly all of its buildings from the shapes below. Start from the nearest one and keep its geometry. Draw new only what makes your building different: its props, its machine, its colour.

One map cell is 64 px. Each block goes inside an `<svg>` of the size in its heading. Black comes first, fills on top. The outline is already part of the first black shape.

One cell is always 64 px, so **`drawSize` is the canvas divided by 64**. Keep the canvas centred on the cells.

| Canvas | Use it for |
| --- | --- |
| Exactly the cells | Buildings that fill them: dressers, end tables, chairs, generators, most machines. 2x1 is 128x64, 2x2 is 128x128. |
| Half a cell more each way | Workbenches: 3x1 is 224x96, `drawSize` (3.5,1.5). |
| One or two cells more each way | Anything with parts outside its cells, or a frame wider than them: small shelf 128x128, 1x2 bed 128x128, armchair 192x192, 2x2 table 256x256. |

A building taller than its cell grows **upward** out of it; the foot stays at the lower edge.

## The two faces

Every boxy building shows a **top** and, below it, a **front**. There are no slanted sides. The front runs along the bottom of the canvas in all facings, also in `_east`.

| Building | Front height |
| --- | --- |
| Workbench, 3x1 | 9 px |
| Table | a 4-6 px rail, with feet showing below it |
| Low machine, casing | 12-16 px |
| Dresser, cabinet, end table | 28 px or more, nearly half the sprite |

The outline is 3 px on benches, beds, shelves and casings, 2 px on dressers and tables that fill their cells, and 3.5 px on tanks.

The top is the lightest face, with a soft glow in the middle. The front is one flat tone: 85% as bright on white furniture, 50-60% on benches and machines. Corners are square, or at most 2 px round. Only upholstery, barrels and tanks are rounded.

## Workbench

`_south`, 224x96. Props go on the top, inside x 22-202, y 20-72.

```svg
<defs><radialGradient id="top"><stop offset="0" stop-color="#d8d8d8"/><stop offset="1" stop-color="#b8b8b8"/></radialGradient></defs>
<rect x="16" y="16" width="192" height="73" rx="1"/>
<rect x="19" y="19" width="186" height="58" fill="url(#top)"/>
<rect x="19" y="77" width="186" height="9" fill="#676767"/>
```

- `_north`: the same box. The centre of a prop at (x, y) moves to **(224 - x, 96 - y)**.
- `_east`, 96x224: outline `x 16, y 16, 64x201`, top `x 19, y 19, 58x186`, front `x 19, y 205, 58x9`. The centre of a prop moves to **(y, 224 - x)**, so what was at the right end is now at the top.
- Move the centre, then draw the prop standing upright again. Bottles, lamps and presses never lie down because the bench turned. A tall one may shift by a few pixels so it does not hide its neighbour.
- A painted metal bench swaps the tones: blue-green top `#2e5b67`, front `#233035`; or brick red `#6a3121`, front `#402922`.
- Dark wood, for brewing or butchering: top `#4f4038`, front `#33291f`.
- The prop area, x 22-202 and y 20-72, includes the greyed line round each prop. Tall props stand with their foot at y 50-70.
- A prop that stands taller than the back edge breaks through it. Above the edge its line becomes the 3 px black outline; on the bench it stays greyed.
- Barrels and sacks may hang over one end by up to 20 px, with a black outline of their own.

## Bed

`_south`, 128x128, for one sleeper. The frame and posts take the stuff colour; the bedding keeps its own.

```svg
<defs><linearGradient id="fold" x2="0" y2="1"><stop offset="0" stop-color="#b6b6b6"/><stop offset="1" stop-color="#989898"/></linearGradient>
<radialGradient id="pillow"><stop offset=".55" stop-color="#ffffff"/><stop offset="1" stop-color="#dedede"/></radialGradient>
<linearGradient id="blanket" x2="0" y2="1"><stop offset="0" stop-color="#5d5d5d"/><stop offset=".12" stop-color="#797979"/><stop offset=".9" stop-color="#797979"/><stop offset="1" stop-color="#626262"/></linearGradient></defs>
<path d="M31,0 H97 V19 H95.5 V108 H97 V128 H84 V125 H44 V128 H31 V108 H32.5 V19 H31 Z"/>
<rect x="35" y="5" width="58" height="30" fill="#a5a5a5"/>
<rect x="43" y="8" width="41" height="24" rx="3" fill="#8f8f8f"/><rect x="43" y="7" width="40" height="23" rx="3" fill="url(#pillow)"/>
<rect x="35" y="35" width="58" height="16" fill="url(#fold)"/>
<rect x="35" y="51" width="58" height="65" fill="url(#blanket)"/>
<rect x="41" y="116" width="46" height="3" fill="#d4d4d4"/><rect x="41" y="119" width="46" height="3" fill="#979797"/>
<path d="M34,3 h7 v5 h-7 Z M87,3 h7 v5 h-7 Z M34,111 h7 v7 h-7 Z M87,111 h7 v7 h-7 Z" fill="#e6e6e6"/>
<path d="M34,8 h3 v8 h-3 Z M91,8 h3 v8 h-3 Z M34,118 h7 v7 h-7 Z M87,118 h7 v7 h-7 Z" fill="#a1a1a1"/>
```

- Double bed: the same bands, frame 128 px wide, two pillows 44 px wide.
- `_north`: the blanket is at the top and the pillow at the bottom, y 88-112.
- `_east`: pillow at the left, 24 px wide and 41 tall; then the fold, x 40-53; then the blanket.
- A bedroll has no frame or posts: one soft dark grey bag, `#4a4a4a`-`#8a8a8a`, with rounded corners and a turned-down flap.

## Chest of drawers

2x1 cells, 128x64. A cabinet, dresser, counter or wardrobe is this box with other doors.

```svg
<defs><radialGradient id="lid" cy=".9" r=".75"><stop offset="0" stop-color="#fdfdfd"/><stop offset="1" stop-color="#bcbcbc"/></radialGradient></defs>
<rect width="128" height="64"/>
<rect x="2" y="2" width="124" height="30" fill="url(#lid)"/>
<rect x="2" y="32" width="124" height="30" fill="#858585"/>
<path d="M3,35 h60 v11 h-60 Z M65,35 h60 v11 h-60 Z M3,50 h60 v11 h-60 Z M65,50 h60 v11 h-60 Z" fill="#c4c4c4"/>
<g fill="#4a4a4a"><circle cx="32" cy="41.5" r="2.4"/><circle cx="95" cy="41.5" r="2.4"/><circle cx="32" cy="56.5" r="2.4"/><circle cx="95" cy="56.5" r="2.4"/></g>
```

- `_north`: the same box with a plain `#a8a8a8` front.
- `_east`, 64x128: top y 2-93, front y 94-126, plain.

## End table

For anything tall on legs in a single cell: end table, nightstand, small stand. 64x64.

```svg
<defs><radialGradient id="lid"><stop offset="0" stop-color="#e6e6e6"/><stop offset="1" stop-color="#fbfbfb"/></radialGradient></defs>
<path d="M8,3 H55 V30 H53 V41 H51.5 V64 H43 V49 H21 V64 H12 V41 H10.5 V30 H8 Z"/>
<rect x="10" y="5" width="43" height="23" fill="url(#lid)"/>
<path d="M12,30 h7 v8 h-5 v-2 h-2 Z M44,30 h7 v6 h-2 v2 h-5 Z M14,38 h5 v24 h-5 Z M44,38 h5 v24 h-5 Z M20,30 h23 v8 h-23 Z M20,39.2 h23 v8 h-23 Z" fill="#e4e4e4"/>
<g fill="#7a7a7a"><circle cx="31.5" cy="34" r="2.6"/><circle cx="31.5" cy="43.2" r="2.6"/></g>
```

`_north`: the same without the knobs. `_east`: narrower, top x 16-47 and y 2-29, legs 6 px wide, one drawer.

## Shelf

1x1, on a 128x128 canvas with `drawSize` 2. The frame is darker than the board, so stored goods stand out.

```svg
<defs><radialGradient id="board"><stop offset=".3" stop-color="#ffffff"/><stop offset="1" stop-color="#dedede"/></radialGradient></defs>
<path d="M31,26 H97 V101 H84 V93 H44 V101 H31 Z"/>
<rect x="34" y="29" width="60" height="61" fill="#747474"/>
<path d="M34,90 h7 v8 h-7 Z M87,90 h7 v8 h-7 Z" fill="#606060"/>
<rect x="41" y="36" width="46" height="39" fill="url(#board)"/>
<rect x="41" y="75" width="46" height="6" fill="#bdbdbd"/><rect x="41" y="81" width="46" height="9" fill="#474747"/>
```

Two cells: the same, 128 px wide. A rack with a tall back has a `#474747` strip, 16 px, between the top rail and the board.

## Table

Fills its cells: a table of 2x2 is 128x128 plus the feet, so the canvas needs at least 16 px below it. Vanilla adds a full cell on every side.

```svg
<defs><radialGradient id="face"><stop offset=".4" stop-color="#fcfcfc"/><stop offset="1" stop-color="#dcdcdc"/></radialGradient></defs>
<path d="M0,0 H128 V64 H120 V79 H110 V73 H18 V79 H8 V64 H0 Z"/>
<rect x="2" y="2" width="124" height="60" fill="url(#face)"/>
<rect x="10" y="66" width="108" height="4" fill="#b3b3b3"/>
<path d="M10,66 h7 v11 h-7 Z M111,66 h7 v11 h-7 Z" fill="#d8d8d8"/>
```

## Seats

Chairs use the fields of `DiningChair`: 64x64, seen from the front, thin 2-2.5 px outline.

```svg
<g stroke="#000" stroke-linecap="round" fill="none"><path d="M20,28 L15,10 Q14,5 20,4.5 Q32,3 43,4.5 Q50,5 49,10 L44,28" stroke-width="8.5"/><path d="M21,47 L17,57 M43,47 L46,57" stroke-width="10"/><path d="M22,53 H42" stroke-width="5"/></g>
<ellipse cx="32" cy="37" rx="21" ry="11.5"/>
<g stroke="#f0f0f0" stroke-linecap="round" fill="none"><path d="M20,28 L15,10 Q14,5 20,4.5 Q32,3 43,4.5 Q50,5 49,10 L44,28" stroke-width="4"/><path d="M21,47 L17,57 M43,47 L46,57" stroke-width="5.5"/><path d="M22,53 H42" stroke="#cfcfcf" stroke-width="1.6"/></g>
<ellipse cx="32" cy="37" rx="18.8" ry="9.4" fill="#dcdcdc"/><ellipse cx="32" cy="35.5" rx="18" ry="7.6" fill="#ffffff"/>
```

- `_east`: the back is a narrow leaning loop at the left. `_north`: the back is drawn last, over the seat.
- A stool is a light box, 43 px wide and 24 tall, on two feet.
- Armchairs and sofas are cream `#f9f7ed` with seams in `#b3afa8`: a sloped back, two fat arms that widen toward the floor, one bottom cushion.

## Tank

The base of most machines. Use two or three in different sizes, the tallest at the back. This one lies toward the viewer, with a bolted end plate.

```svg
<defs><linearGradient id="tank"><stop offset="0" stop-color="#55584e"/><stop offset=".35" stop-color="#676a60"/><stop offset=".8" stop-color="#757a6e"/><stop offset="1" stop-color="#5c6055"/></linearGradient></defs>
<path d="M53,20 Q56,3 87,3 Q118,3 121,20 V100 Q116,117 87,117 Q58,117 53,100 Z" stroke="#000" stroke-width="7"/>
<path d="M53,20 Q56,3 87,3 Q118,3 121,20 V100 Q116,117 87,117 Q58,117 53,100 Z" fill="url(#tank)"/>
<path d="M53,36 Q58,21 87,21 Q116,21 121,36" fill="none" stroke="#484b42" stroke-width="1.8"/>
<ellipse cx="87" cy="96" rx="34" ry="21" fill="#4a4d43"/>
<g fill="#6c6f65"><circle cx="87" cy="81" r="2.8"/><circle cx="87" cy="111" r="2.8"/><circle cx="62" cy="96" r="2.8"/><circle cx="112" cy="96" r="2.8"/><circle cx="69" cy="85" r="2.8"/><circle cx="105" cy="85" r="2.8"/><circle cx="69" cy="107" r="2.8"/><circle cx="105" cy="107" r="2.8"/></g>
```

### Upright tank and pipe

Lit from the left: light grey for two thirds of the width, then a quick fall to dark at the right edge. Lid, bands and body are told apart by tone; none of them has a line around it.

```svg
<defs><linearGradient id="steel"><stop offset="0" stop-color="#989898"/><stop offset=".65" stop-color="#848484"/><stop offset=".85" stop-color="#6a6a6a"/><stop offset="1" stop-color="#404040"/></linearGradient>
<linearGradient id="dome"><stop offset="0" stop-color="#949494"/><stop offset=".7" stop-color="#868686"/><stop offset="1" stop-color="#666666"/></linearGradient>
<path id="body" d="M46,30 Q50,6 84,6 Q118,6 122,30 V98 Q116,121 84,121 Q52,121 46,98 Z"/><path id="pipe" d="M15,66 V30 Q15,18 27,18 H68 Q84,18 85,36"/></defs>
<g stroke="#000" fill="none"><use href="#body" stroke-width="7"/><use href="#pipe" stroke-width="19"/></g>
<use href="#body" fill="url(#steel)"/>
<path d="M46,70 Q56,82 84,82 Q112,82 122,70 V90 Q112,104 84,104 Q56,104 46,90 Z" opacity=".22"/>
<path d="M46,30 Q50,6 84,6 Q118,6 122,30 Q116,50 84,50 Q52,50 46,30 Z" fill="url(#dome)"/>
<path d="M70,52 V80 M60,85 Q84,92 108,85 V99 Q84,106 60,99 Z" fill="none" stroke="#5e5e5e" stroke-width="1.4"/>
<g fill="none"><use href="#pipe" stroke="#4f3927" stroke-width="13"/><use href="#pipe" stroke="#755335" stroke-width="9"/><use href="#pipe" stroke="#80593a" stroke-width="4" transform="translate(-1,-1)"/></g>
<ellipse cx="85" cy="39" rx="10" ry="5.5" fill="#5f4025"/><path d="M75,35 Q85,29 95,35 V38 Q85,45 75,38 Z" fill="#755335"/><path d="M78.5,30 H91.5 V36 Q85,40 78.5,36 Z" fill="#7a5638"/>
```

- A pipe is 12-13 px thick, rust brown, with round bends. It leaves one mass, rises, and turns **down** into the lid of the next, ending in a collar 20 px wide with one or two rings.
- Black surrounds a pipe only where it borders the ground, never where it crosses a tank.
- A pipe may also end low on a tank: the same collar, turned so it faces the tank.
- Give one tank a small plate, 14x10 px, one tone darker than the body with four dots for bolts. One is enough.
- A burner is a black slot in the lowest third with a grate of 3-4 dark bars and `#eb7e22` behind it. It is the only bright spot on the machine.
- Machines are joined: masses touch or overlap by a few pixels, and stand on short dark feet or a brown base.

## Casing

For consoles, batteries, coolers and heavy devices: a block with a flat roof and cut corners.

```svg
<path d="M2,8 L9,1 H119 L126,8 V120 L119,127 H9 L2,120 Z"/>
<path d="M5,9 L10,4 H118 L123,9 V108 H5 Z" fill="#8f8f8f"/>
<path d="M5,108 H123 V119 L118,124 H10 L5,119 Z" fill="#5b5b5b"/>
<path d="M44,4 V108 M84,4 V108 M5,76 H123" stroke="#6a6a6a" stroke-width="1.6"/>
<g fill="#5c5c5c"><circle cx="11" cy="10" r="1.6"/><circle cx="117" cy="10" r="1.6"/><circle cx="11" cy="102" r="1.6"/><circle cx="117" cy="102" r="1.6"/></g>
```

Add one or two features, not more: a dark screen `#292929` with short amber dashes `#a07830`, a vent of 4-6 dark slots, a glowing slit `#eb7e22`, or a hatch.

## Turret

The base never turns and the top does, so they are two files.

### Base, 128x128

```svg
<g stroke="#000" stroke-width="5"><path d="M64,60 L38,46 M64,60 L90,46 M64,60 V92" stroke-width="11"/><path id="feet" d="M27,44 L31,38 L41,42 L37,50 L31,49 Z M101,44 L97,38 L87,42 L91,50 L97,49 Z M58,90 H70 V98 L67,102 H61 L58,98 Z"/><path id="hub" d="M57,49 H71 L77,60 L71,70 H57 L51,60 Z"/></g>
<path d="M64,60 L38,46 M64,60 L90,46 M64,60 V92" stroke="#8d8d8d" stroke-width="6"/>
<use href="#feet" fill="#b4b4b4"/><use href="#hub" fill="#767676"/>
```

Big guns stand on a dark plate that fills the cells: `#484848` top, `#292929` side bevels, `#1d1d1d` front.

### Top, 192x192

```svg
<defs><linearGradient id="barrel" x2="0" y2="1"><stop offset="0" stop-color="#a2a2a2"/><stop offset="1" stop-color="#6c6c6c"/></linearGradient>
<linearGradient id="drum" x2="0" y2="1"><stop offset="0" stop-color="#333d36"/><stop offset=".55" stop-color="#6a766b"/><stop offset="1" stop-color="#465048"/></linearGradient>
<path id="house" d="M56,76 L72,71 H92 V121 H72 L56,116 Z"/><path id="tube" d="M88,88 H163 V104 H88 Z M163,93 H167 V99 H163 Z"/><path id="drums" d="M73,65 H115 V86 H73 Z M73,106 H115 V127 H73 Z"/></defs>
<g stroke="#000" stroke-width="5" stroke-linejoin="round"><use href="#house"/><use href="#tube"/><use href="#drums"/></g>
<use href="#house" fill="#333333"/><rect x="60" y="85" width="10" height="22" rx="4" fill="#5a5a5a"/>
<use href="#tube" fill="url(#barrel)"/><rect x="98" y="88" width="9" height="16" fill="#4c4c4c"/>
<g fill="#1c1c1c"><ellipse cx="123" cy="96" rx="4" ry="4.5"/><ellipse cx="136" cy="96" rx="4" ry="4.5"/><ellipse cx="149" cy="96" rx="4" ry="4.5"/></g>
<use href="#drums" fill="url(#drum)"/><path d="M79,65 h6 v21 h-6 Z M102,65 h6 v21 h-6 Z M79,106 h6 v21 h-6 Z M102,106 h6 v21 h-6 Z" fill="#c9cf8c" opacity=".85"/>
```

- It points right, seen from directly above. The pivot is the centre of the canvas and lies **inside the rear half of the body**, never at its edge.
- A wide body, a thinner barrel in front, nothing hanging below. It is symmetrical top to bottom, apart from an ammo box.
- A light gun uses 128x128 and fills only x 47-100, y 56-71.
- The file is the `graphicData` of the gun `ThingDef`, such as `TurretFlare_Top.png` with `Graphic_Single`. The building's `turretTopDrawSize` sets its size, 1.2 to 2.7 cells.

## Small ones

| Building | Shape |
| --- | --- |
| Lamp | 64x64. Grey `#8a8a8a` foot, 28 px wide, and a pale bulb `#fff6d8`, 17 px wide, with a white middle. One keyhole-shaped outline. |
| Plant pot | 64x64. Upright oval, 32 px wide and 44 tall, white. Soil circle `#a48b74`, 27 px, in the upper part. |
| Column | 64x128. White shaft 26 px wide, wider cap and foot of 33 px, one recessed panel. The top face of the cap is `#c3c3c3`. |
| Door | 64x64. Half a door only: the leaf fills x 0-31, y 13-51, `#d6d6d6`, outline top, bottom and right, a dark 4x13 handle at x 21. The game mirrors it for the other half. |
| Battery | Slate box `#57636f`, beige cells `#99907f`, a dark gap in the middle, a dark front. |
