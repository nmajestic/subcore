# Item Shapes

Vanilla reuses the same containers, blocks and gun parts everywhere. Take them from here **unchanged**, and draw only what is new: the contents, the colour, the label.

Draw every outer shape first in one black group (see [svg-recipes.md](./svg-recipes.md)), then the fills. Coordinates are the coloured area.

## Goods: 64x64 canvas, `stroke-width="4.6"`

Long things point from the lower left to the upper right, and you see their near end.

### Wooden crate

For raw food, seeds, and small loose goods. Draw the contents before the crate, inside x 7-57, with the top of the heap at y 12-22 and its base hidden behind the front edge.

| Part | Path | Fill |
| --- | --- | --- |
| Front | `M6,35 L33,40.5 V57.5 L6,51.5 Z` | `#947034` |
| Side | `M33,40.5 L45,34.5 V50.5 L33,57.5 Z` | `#775223` |
| Corner post | `M45,34.5 L50,33 V50 L45,50.5 Z` | `#8d692f` |
| End | `M50,33 L58,29 V46.5 L50,50 Z` | `#775223` |
| Rim | `M6.8,36.2 L33,41.6 L45,35.6 L50,34 L57.2,30.2` | none, stroke `#a47f3b` 2.4 |

The heap is 6-9 lumps, each 12-16 px wide, with a light top and a darker underside, separated by a dark shade of their own colour. Small berries become one lumpy mass with a few lighter specks.

### Drug tray

For pills, powders and other small doses. The dose sits in the middle, 12-18 px wide, with its own 1.6 px black outline.

| Part | Path | Fill |
| --- | --- | --- |
| Tray and rim | `M11,26.5 L40,19 L54.5,33 L54,36 L23.5,46 L21,45 Z` | `#aeaeae` |
| Inside | `M15,28.5 L39,22 L50.5,33.5 L24.5,42.5 Z` | `#898989` |

### Block

For bricks, bars, ingots and cut goods.

| Part | Path | Fill |
| --- | --- | --- |
| Top | `M15,30.5 L33,17 L48.5,19 L32,33 Z` | light tone, stone `#fefefe` |
| Front | `M15,30.5 L32,33 V47 L15,43 Z` | mid tone, stone `#afafaf` |
| Side | `M32,33 L48.5,19 V31 L32,47 Z` | dark tone, stone `#666666` |

`_a` is one block. `_c` is three, moved by (-11,5), (12,10), then (1,-3.5) on top. `_b` is the first two, moved up by 4.

### Log or bar

| Part | Path | Fill |
| --- | --- | --- |
| Body | `M17,36.5 L36,17.5 C40,14 50,22 47.5,28 L27,46.5 Z` | `#5f471d` |
| Lower half | `M24,40 L44,22 L48,25 L47.5,28 L27,46.5 Z` | `#463414` |
| End | ellipse at (21.5,41), radius 6 by 6.5 | `#ab8f5e` |

`_c` is three, with the ends at (9,45), (29,51.5), then (21,34) on top.

### Cloth roll, the `_c` of any fabric or leather

| Part | Path | Fill |
| --- | --- | --- |
| Whole | `M5,40 L45,4 C52,0 60,8 58,16 L61,18 V22 L38,62 H11 C2,60 1,48 5,40 Z` | `#f4f4f4` |
| Fold shadow | `M56,18 L26,56 L24,62 H30 L58,22 Z` | `#8e8e8e`, blurred by 2 |
| End | circle at (14,48), radius 12, with two thin `#d8d8d8` rings | `#ececec` |
| Hole | ellipse at (14,47), radius 6 | `#717171` |

### Bucket

For liquids.

| Part | Shape | Fill |
| --- | --- | --- |
| Outside | `M10.5,24 L16,53 C22,58.5 43,58.5 49,53 L54.5,24 C54.5,8 10.5,8 10.5,24 Z` | `#3c3018` left to `#5a4720` right |
| Inside | ellipse at (32.5,23), radius 20 by 10 | `#3f3318` |
| Liquid | ellipse at (32.5,26), radius 19.5 by 9.5 | flat colour, a slightly lighter middle |

### Kit box

For medicine, repair kits and tools. `_a` is one box, `_c` a taller one with a third band.

| Part | Path | Fill |
| --- | --- | --- |
| Whole | `M14,10 H49 L54,15 V53 L49,58 H14 L9,53 V15 Z` | dark tone |
| Lid | `M14,10 H49 L54,15 V35 L49,40 H14 L9,35 V15 Z` | main colour |
| Seam | `M10,43.5 L13.5,47 H49.5 L53,43.5` | none, stroke main colour 1.6 |
| Symbol | a cross or sign about 24 px wide at (32,25), light on a darker border of 3-4 px | |

### Bottle

Neck and cap x 26-38, y 8-16, in `#3c3c3c`. Shoulders widen to x 22-42 at y 22. Body down to y 58 with rounded corners. A label covers the lower two thirds.

### Ultratech item

Rounded casing in `#8f8f8f` to `#c8c8c8`, with a printed readout: two rows of short dashes, 2 px high, 4-9 px long, in `#2f8291`.

### Things that fit none of these

- **Candles, rods, tubes:** they may stand upright in a group of three, the middle one in front and lower.
- **How full the canvas is:** on its longer side `_a` covers about 70%, `_b` 85% and `_c` 95%. Small things such as pills start at 45%.

## Guns: 128x128 canvas, `stroke-width="5.6"`

Parts of a rifle, facing right. Move, stretch and combine them. Everything is flat: `#222222` base, `#646464` mid, `#909090` light.

| Part | Path | Note |
| --- | --- | --- |
| Stock | `M4,62 H30 L36,60 V70 L22,74 L8,83 H4 Z` | Wood: `#684433`, upper half `#9b5d42` |
| Receiver | `M33,58 H66 V72 H33 Z` | Mid grey, light strip 4 px high along the top |
| Grip | `M36,71 H46 L42,80 L41,88 H31 L31,84 Z` | Leans back |
| Trigger opening | `M44,72 H56 V78 H44 Z` | Solid black, never see-through |
| Magazine | `M54,72 H65 V80 L69,91 L58,94 Z` | Leans forward, one or two light ribs |
| Handguard | `M66,60 H98 V70 L66,71 Z` | Dark, light strip, three vents |
| Barrel | `M98,62 H122 V67 H98 Z` | Light strip on top |
| Front sight | `M105,62 L108,54 H112 V62 Z` | Always breaks the outline |
| Scope or handle | `M38,49 H62 V56 H38 Z` | Optional, on a short mount |

The outline needs at least three bumps: a sight or scope above, a grip and a magazine or lever below.

## Melee weapons: 128x128 canvas, `stroke-width="5.6"`

The outline is 2.8 px. They lie exactly horizontal on y 60-64, point right, and are symmetrical around that line except for axes and picks.

| Part | Where |
| --- | --- |
| Pommel | circle at (11,61), radius 6 |
| Grip | x 17-31, 8 px high, `#505150` |
| Guard | x 31-37, y 49-72, `#7a7a7a` with a light left half |
| Long blade | `M37,53 H104 L121,60 L104,67 H37 Z`, upper half `#ffffff`, lower half `#dadada` |
| Pole | 7-9 px high from x 3, upper half `#9e9f9e`, lower half `#646464` |
| Axe, pole | `M14,59 H90 V68 H14 Z`, with the dark strip at y 64-68 |
| Axe, head | `M86,58 H104 V54 H114 V92 H91 C84,91 86,86 92,82 C98,78 107,77 106,70 H86 Z`, white |
| Axe, shade | `M86,66 H106 V70 H86 Z M110,76 L112,84 H108 Z`, `#dadada` |
| Pick or breaching tool, pole | `M4,59 H100 V68 H4 Z` |
| Its collar | `M99,56 H125 V70 H99 Z`, white, with a 3 px `#dadada` strip at its top and bottom |
| Its spike, above | `M108,58 V23 C115,31 118,42 118,58 Z`, white |
| Its blade, below | `M103,68 H122 V96 H92 C100,89 103,80 103,68 Z`, white, with a `#dadada` inner curve |

Axe heads hang **below** the pole, with the cutting edge at the bottom. A spear tip is a leaf, 34 px long and 16 high, from x 91. A mace is short, x 27-101, with a head 19 px long and 18 high. A war hammer head stands across the pole, x 101-125, y 32-94.

Stuff tints the metal, so keep heads and blades white. Ice, glass or bone weapons that are not made of stuff carry their own muted colour instead, with the same light upper and dark lower half.
