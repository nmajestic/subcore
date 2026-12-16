# Vanilla Style: Icons

Icons are the simplest art in the game: one subject, a heavy black outline, few tones, transparent background.

Vanilla builds them from a shared set of symbols: one head, one person, one arrow, one shield, one X. **Take those from [icon-shapes.md](./icon-shapes.md) and paste them unchanged.** Draw only what is new.

| Family | Canvas | Outline | Fill |
| --- | --- | --- | --- |
| Commands, designators | 128 | 4 px | Symbols flat and bright; real objects muted, with soft gradients |
| Psychic abilities | 128 | 4 px | Completely flat, two or three tones |
| Other abilities, role and ritual commands | 128 | 4 px | Muted objects and tan hands with soft gradients |
| Genes | 128 | 4 px | Flat two-tone; the subject fills 70-80% of the canvas |
| Memes | 128 | 4 px | Full colour, soft gradients |
| Ideoligion symbols, rituals, issues, styles | 128 | 4 px | Pure white only; the game tints it |
| Xenotypes, roles | 64 | 2 px | White, light grey at most |
| World map expanding icons | 64 | 2 px | White and light grey; the game tints it with the faction colour |
| Main tab buttons | 64 | 3 px | Flat `#878787` |
| Speech bubble symbols | 64 | 2 px | Flat, muted |
| Map designations | 64 | 2 px | As a command icon, but the whole sprite at about 40% opacity |

Apart from genes, the subject fills about 95% of the canvas. Leave 2-4 px free on each side.

## Rules for every icon

- Show an **object or a person, not an abstract mark**. Vanilla says "mine" with a pickaxe and "stun" with a head and stars.
- Two objects at most. Where they cross, the front one carries its full outline over the back one.
- Shade each colour with one darker tone. The split runs along the right or lower side.
- No plate, frame, glow, text or shadow. The game draws the button and the gene hexagon itself.
- **Mind the corners of the outline.** In genes and psychic abilities, arrows, crosses, boxes, heads and people have sharp corners; shields, hearts, stars and hands have rounded ones. In commands every corner is slightly rounded.
- People are the person, the peg or the head in profile from the shape set. No faces, except the smile and frown discs.
- A hand doing something is realistic and tan, `#b08d6e` to `#8a6a50`, with a soft gradient and darker brown finger lines. The flat open hand is only for genes and Halt.
- A symbol inside a head or shield fills it. Small symbols in large frames are the most common mistake.

## Modifiers

Most icons need none. If the meaning calls for one, use only one, smaller than the subject, with the same outline.

- **Commands:** a cyan arrow for put, load or take; the same arrow in pale green `#86aa86` for copy and paste; a dark red bar for off or clear; a dark red X for forbid; a red crosshair for a target.
- **Genes:** arrows for stronger and weaker, a flame for passion, a shield for resistance, a heart for dependency.
- **Spoken abilities:** three sound waves at the lower left.

Paths, colours and positions are in [icon-shapes.md](./icon-shapes.md).

## Palettes

Keep each family inside its palette. That is what makes a new icon look like it belongs.

- **Psychic abilities:** olive `#87875d`, dark olive `#635739`, pale olive `#b7b78d`, blue-grey `#99a5b7` and `#636f81`, dark red `#632d21`. Mind effects use olive on a head in profile. Movement and matter use blue-grey.
- **Genes:** white with `#b1b1b1`, red `#b16363` / `#813f3f`, olive `#87875d` / `#635739`, green `#578d51`, blue `#99c9db` / `#637bb1` / `#578da5`, orange `#f3b181` / `#815739`. Body-part genes are white because the game tints them.
- **Commands:** cyan `#00b7f2` for actions, `#a01c20` for off and forbid, pale green `#d5ecd2` for hands and the gather spot, cream `#fbeed0` for people and goods, `#e6e683` for roofs, `#00bcdb` for home.
- **Real objects in commands:** the colours of the thing on the map, one step lighter: wood `#9b6f43` / `#6f4c2c`, steel `#a9aeb1` / `#6d7275`, stone `#b5b0a6` / `#7f7a72`, cloth in one muted colour. A door is an upright leaf, 60 px wide and 105 tall, with two recessed panels and a dark handle at the right.
- **Psychic rituals:** dark maroon on charcoal.
- **Codex entries:** `#494949` silhouette with a 3 px outline, in a known and an unknown version.

## White symbols

Ideoligion and world map icons carry no colour, so the drawing lives in the gaps.

- Build the subject from chunky white pieces, separated by black gaps as wide as the outline.
- No thin lines and no grey shading on ideoligion symbols. World map icons may use one light grey, such as `#8f8f8f`, for windows and doors.
- Anything under 6 px wide at 128, or 3 px at 64, closes up when the game scales it down.

## Test

Render at 64 px and 32 px. Count the colours, black aside: up to six for a command, four for a gene, one for a white symbol. If it has more, or the subject blurs at 32 px, simplify it.
