# Vanilla Style: Pawns

Pawns are paper dolls. Body, apparel, head, beard, hair and headgear are separate 128x128 sprites drawn on one another, so **position on the canvas matters as much as the drawing**. Never crop or re-centre a part. [pawn-shapes.md](./pawn-shapes.md) has the exact body and head outlines, animal builds, and a function that fits a garment to every body type. Start from those instead of inventing a body.

## How layers line up

- The head layer is drawn .34 cells above the body, which is 29 px up on a 128 canvas. In `_east` it also shifts right: 3 px on Male, 8 on Thin and Fat, 9 on Female and Hulk.
- The head covers the body canvas above about y 60. Collars, scarves and necklaces must reach y 64-70 in `_south` to be seen.
- Boxes below are left, top, right, bottom, including the outline.

| Part | South | East | North |
| --- | --- | --- | --- |
| Body Male | 38,44,90,108 | 42,43,86,107 | 38,43,90,108 |
| Body Female | 40,38,88,113 | 36,39,82,113 | 40,38,88,113 |
| Body Thin | 50,43,77,108 | 43,44,77,107 | 50,43,77,108 |
| Body Fat | 23,38,103,113 | 23,38,100,115 | 24,38,104,113 |
| Body Hulk | 26,32,102,126 | 27,36,95,125 | 26,32,102,126 |
| Body Child | 49,43,79,94 | 46,43,82,94 | 49,43,79,94 |
| Head | 41,39,87,89 | 39,39,89,88 | 41,39,87,89 |
| Hair (Bob) | 38,35,91,79 | 33,34,90,88 | 37,36,91,79 |
| Simple helmet | 35,30,93,69 | 34,31,94,70 | 35,30,94,72 |
| Beard | 43,66,85,92 | 56,58,88,90 | none |

## Light is fixed per facing

Use it on bodies, heads, hair and apparel alike.

- **South:** white `#f7f7f7` centre, grey `#c3c3c3` at the top corners and outer sides.
- **East:** left half grey (the back), right half white (the front), with a soft vertical transition near the middle.
- **North:** flat grey `#aeaeae`-`#cbcbcb`, with a lighter rim at the edge. The back view is the darkest.

Two values, one soft blend. No folds, muscles or wrinkles beyond a few seam lines. Outline 3 px black.

## Bodies and heads

- Limbless bean shapes: no arms, hands, legs or feet. Do not add them in any pawn part.
- Eyes are black dots with a short outward flick. No nose and no mouth.

## Hair

- White with a grey lower or rear part, then tinted by hair colour. Strand lines are few: 2-4 strokes, 1-1.5 px, `#4f4f4f` or near-black.
- Follow the head outline 3 px outside it at the sides and 5-6 px above it. Locks end in **sharp points**, not round lumps; a straight cut ends in two small outward corners.
- A bun, braid or ponytail is its own outlined shape in the grey tone, tucked behind the cap.
- Shaved and stubble styles are one flat `#202020` shape at about half opacity, with no outline and no white.
- `_south`: the cap covers the top of the head, the fringe ends about y 56-60, and the eyes near y 70 stay clear.
- `_east`: hair covers the back two thirds of the head; the face stays open on the right.
- `_north`: one closed shape over the whole head.
- Side-specific parts swap sides between `_south` and `_north`: a braid at the left in `_south` is at the right in `_north`.

## Beards

- Only `_south` and `_east`. They start at the cheek line, y 58-66, and the mouth is a small black shape.
- The outline fades from black at the chin to grey `#5a6260` at the sideburns so it blends into the face.

## Body apparel

- Grow each garment from the body outline with the function and the offset table in [pawn-shapes.md](./pawn-shapes.md), for each of the five body types. Scaling one drawing does not work: Female needs a waist, Fat a belly, Hulk wide shoulders.
- Shirts, vests and bodysuits share the body's outline exactly; use the body path, not the function. Coats stand out at the shoulder, stay close at the waist, and flare to a sharp corner at the hem.
- Shoulder capes, pauldrons and lapels are shapes on top of that silhouette, in the same outline group.
- Seams are 1-1.5 px black: the front closure, lapels, shoulder line, and back pleats in `_north`.
- Three or four seams are enough: one closure, one yoke or shoulder line, one hem or belt, and perhaps two pockets. In `_east`, one curved line marks the sleeve.
- Leather straps, belts and undersuit are `#333333`-`#3c3c3c`, so they stay dark under any tint.
- Simplify on Thin: drop pockets and extra buttons.
- **Neck opening:** a closed collar has a transparent oval hole in `_south`, edged with a 1.5 px black line. The head hides most of it. `_east` has a concave bite out of the front top corner; without it the garment covers the chin. On coats the bite has the full outline, on shirts only a 1 px line. `_north` has no opening.

| Body | `_south` hole | `_east` bite, from and to |
| --- | --- | --- |
| Male | 50,48,77,66 | 64,41 to 86,60 |
| Female | 54,44,73,61 | 64,39 to 80,61 |
| Thin | 54,49,73,67 | 64,44 to 80,60 |
| Fat | 47,44,80,66 | 64,44 to 92,56 |
| Hulk | 45,40,82,66 | 64,35 to 92,62 |

- **Loose garments** (robes, ponchos, cloaks) still follow the body. A shoulder cape or poncho may hang straight from the shoulders instead of pinching at the waist. A long garment ends at the body's hem. A short one ends 8-20 px above it, with the full outline and the body visible below. Hems bow **down** in every facing. Never arch one upward.
- **Dropped item:** the `_south` drawing at 64x64, enlarged to about x 2-62, y 3-61, with every opening filled with flat dark grey `#585858`. Not folded, not seen at an angle.
- An open coat leaves the chest transparent so the shirt shows.

## Headgear

- Fit within about x 31-97, y 26-71, outline included. The eyes are at y 70-71, so in front of them the hat ends at y 65 or higher. The eyes must stay visible unless it is a full-face helmet.
- Helmets and caps follow the head 4-5 px outside it at the sides and 7-10 px above it. The bottom edge is a shallow curve bowing downward: y 62 in the middle of the face, y 68 at the sides, with small outward corners.
- Hats with a brim: the brim is a flat oval or an upturned crescent, x 28-100 at the widest, its lower edge at y 64-67. The crown is a separate outlined shape on it, with one dark band. In `_east` the whole hat tilts down by 4-8 degrees, usually towards the back for caps and the front for brims.
- `_north` is the same drawing in the darker tone.

## Gene and body attachments

- Ears and tails are white and tinted with skin or hair. Horns carry their own dark grey-brown, such as `#9a9484` to `#6a655a`.
- Ears leave the edge that touches the head **without an outline**, so they merge with it.
- Place head parts in head coordinates: ears and horns meet the skull around y 44-58.

- **Tattoos:** flat `#202020` in body or head position, no outline.
- **Wounds and scars:** small, soft-edged, no outline.

## Animals

- `_east` is a full side profile facing right. `_south` is foreshortened: the head is at the bottom with the body rising behind it. `_north` mirrors that, with the rump and tail at the bottom.
- Boxes on a 128 canvas, outline included. For Hoofed, take the box from its outline. Pig is a wide egg, 64 px across in `_south`, with the head fused low in front and no neck:

| Build | South | East | North |
| --- | --- | --- | --- |
| Small, long tail (raccoon) | 42,19,90,113 | 4,47,122,94 | 43,25,91,117 |
| Dog, wolf | 42,14,85,107 | 3,30,124,96 | 42,21,85,106 |
| Heavy, low (bear) | 34,27,93,100 | 2,37,125,91 | 34,23,92,105 |
| Pig | 28,8,99,117 | 0,31,127,96 | 29,7,98,120 |

- **Start from the build outline and the finished example** in [pawn-shapes.md](./pawn-shapes.md), then build each facing from these parts, back to front:

| Facing | Parts |
| --- | --- |
| `_east` | One closed shape for body, neck and head, with the legs as two low bumps at its bottom and a shallow belly arch, 3-8 px deep. Tail and ear join the same outline group. One short tapered stroke marks the jaw. The tail, and usually the ear, has its own seam. |
| `_south` | 1. Tail, upright, behind. 2. Narrow hindquarters at the top, y 32-70. 3. Shoulders and chest in front, wider, ending in two paw bumps with a small notch between. 4. Ears and head on top with a **full** outline, centred at y 55-90, or 74-104 on low-slung animals. |
| `_north` | Head and ears at the top, fused with the body: no line across the neck, only a short tapered stroke at each side. Two haunch bumps at the bottom. The tail lies over the rump with its own full outline. |

- Legs have the body colour, no line where they join, and no separate far legs. Hoofed animals are the same with slightly longer bumps.
- Heads are small: in `_south` about two thirds of the body's width. Ears break the silhouette; they do not sit inside the head.
- The muzzle in `_south` is a paler or darker patch in the lower half of the head, with a small black nose. Eyes sit above it, not on its edge.
- Fur shows only as two to five notches in the outline at the neck, cheeks or back. Never draw hairs.
- Natural colours, muted, lighter on the back and darker on the belly with one soft gradient. Only the one or two markings that identify the species.
- Eyes are small and black, at most with a single tiny highlight. On a dark marking, draw the eye as one pale dot.
- A small animal uses a small part of the canvas or a smaller `drawSize`; it does not get finer detail.
- For coat variants, draw white fur and mask it red. Keep eyes and nose black in the mask.
- A complete animal also has a desiccated set for all three facings: `Dessicated_<Name>_south.png` and so on, spelled that way. See below.
- Flying animals add frames per facing.

### Desiccated animals

Bone is `#c2c2c2` on top fading to `#8e8e8e`, marks are `#828282`, eye sockets `#3c3c3c`. Same outline, same canvas position, about 85% of the living size. No legs, no fur, no ears, and no gaps you can see through.

- `_east`: separate bones in one outline group. A rounded **rib cage** under the front half of the spine, with five to seven curved vertical rib marks 3-4 px wide. A row of short vertebra bumps along the back. A small two-lobed **pelvis** at the rear, with a thin waist between it and the ribs. A neck of three or four small blocks. The skull keeps the living head's shape, with one socket and a mouth line.
- `_south`: the skull at the bottom with its own outline and two sockets, the rib cage behind it with two or three marks curving round each side, the tail bone on top.
- `_north`: the rib cage with a line of vertebra marks down the middle, the tail bone over it.

## Mechs

- White or pale grey rounded shells over dark running gear, `#1f2322` to `#4a4f4d`.
- Labour mechs carry one flat, muted accent colour in two tones, light above and dark below.
- Combat mechs are grey-green shells, about `#bcc2b2` to `#5c6350`, over dark grey.
- Soft metallic gradients, 2-3 px black outline, and few seams in light grey rather than black.
- Parts that take the owner's colour are white and masked.
- Wheels or treads are a simple scalloped bottom edge.
