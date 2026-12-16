# Icon Shapes

Vanilla builds its icons from a small set of symbols and repeats each one with the same geometry. The head in the Stun ability is the head in Focus, Painblock and Berserk. A new icon looks foreign when its head or arrow is a different head or arrow, even when the style is right.

**If your icon needs one of these symbols, paste the path below. Do not redraw it.** Draw your own only for the subject that is new.

## How to draw one

All paths are the coloured area on a 128 px canvas, in the place vanilla uses. Draw each path twice: once in black with a thick stroke, once in colour on top.

```svg
<path d="PATH" fill="#000" stroke="#000" stroke-width="8" stroke-linejoin="JOIN" stroke-miterlimit="3"/>
<path d="PATH" fill="COLOUR"/>
```

- `stroke-width="8"` gives the 4 px outline. If you scale a shape with `transform`, divide the stroke by the same scale so that the outline stays 4 px.
- `JOIN` is `miter` or `round`, as listed. It matters: rounded corners on an arrow, or sharp corners on a heart, are visible at once.
- When two objects overlap, finish the back one, then draw the front one with its own outline.

## People

| Shape | Join | Path |
| --- | --- | --- |
| Head in profile | miter | `M33,115.5 C36,105 37.5,94 36.5,85 C34.5,68 25,60 25,43 C25,21.5 43,9.5 65,9.5 C90,9.5 106,22.5 106,44 V63 L115,73 Q119.5,81 113,81 H104 V89.5 Q104,102 93,102 H85 V115.5 Z` |
| Person | miter | `M18,99 V60 Q18,49.5 28,48.5 Q23,43.5 23,37.5 A13.3,13.3 0 0 1 49.6,37.5 Q49.6,43.5 44.5,48.5 Q54.5,49.5 54.5,60 V99 Z` |
| Face from the front | round | `M36,55 C36,38 47,29 64,29 C82,29 92.5,39 92.5,55 C92.5,74 84,93 70,93 H58 C45,93 36,74 36,55 Z` |
| Open hand | round | `M50.5,60 V38.5 A4,4 0 0 1 58.5,38.5 V56 H60.5 V33.5 A4,4 0 0 1 68.5,33.5 V56 H70.5 V38.5 A4,4 0 0 1 78.5,38.5 V60.5 H80.5 V48.5 A3.7,4 0 0 1 88,48.5 V75 C88,87.5 78,96 66,96 C56.5,96 51,90 45,84 L31.5,70 C31,66 36,61.5 40,66.5 L50.5,77.5 Z` |
| Colonist peg | round | `M10.5,45 H25 V61.5 H23.5 V66.5 H27 V112.5 H8.5 V66.5 H12.5 V61.5 H10.5 Z` |

- **Head:** always faces right and has no eye, ear, mouth or hair. The symbol sits in the skull and fills it: roughly x 30-100, y 18-90. Its outline may touch the head's outline. A small symbol floating in a large head is the usual mistake.
- **Person:** the psychic and ritual figure. Shift it 47 px right for the second person of a pair.
- **Peg:** the caravan figure in commands, always in groups of two or three, cream `#fbeed0`.

## Gene symbols

| Shape | Join | Colour | Path |
| --- | --- | --- | --- |
| Shield, immune | round | `#635739` | `M27.5,23.5 Q46,37 64.5,23.5 Q83,37 101.5,23.5 V70 C100,90 83,105 64.5,108.5 C46,105 29,90 27.5,70 Z` |
| Half shield, resistant | round | `#635739` | `M27.5,23.5 Q46,37 64.5,23.5 V108.5 C46,105 29,90 27.5,70 Z` |
| Heart, dependency | round | `#87875d` | `M64.5,38.5 C58,29.5 50,26 42,26 C28,26 17.5,35.5 17.5,48.5 C17.5,57 21,60.5 26,66 L64.5,109.5 L103,66 C108,60.5 111.5,57 111.5,48.5 C111.5,35.5 101,26 87,26 C79,26 71,29.5 64.5,38.5 Z` |
| Blood drop | miter | `#813f3f` | `M64,23 L86,57.5 Q93,67 93,78 A29,28.5 0 0 1 35,78 Q35,67 42,57.5 Z` |
| Healing cross | miter | `#99c9db` | `M48.5,22 H79.5 V50 H107.5 V80.5 H79.5 V108.5 H48.5 V80.5 H20.5 V50 H48.5 Z` |
| Mood disc | round | `#8dbce0` | `M95.5,64 A31.5,31.5 0 1 1 32.5,64 A31.5,31.5 0 1 1 95.5,64 Z` |

The subject of a shield or heart gene goes on top, in the middle, about 55 px wide. Disc features are a darker shade of the disc, never black: eyes `r="7"` at (53.5,56) and (74.5,56), and a mouth arc with a 7 px round stroke, `M48.5,82 C54,71 74,71 79.5,82` for a frown or `M48.5,74 C54,85 74,85 79.5,74` for a smile.

## Gene modifiers

These sit at the lower right, in front of the subject. The subject keeps the upper left and is grey `#b1b1b1` in skill genes.

| Shape | Meaning | Colour | Path |
| --- | --- | --- | --- |
| Short arrow up | Strong | `#578d51` | `M92.5,64 L118.5,88.5 H106 V106.5 H79 V88.5 H66.5 Z` |
| Long arrow up | Very strong | `#578d51` | `M92.5,53.5 L118.5,78 H106 V118 H79 V78 H66.5 Z` |
| Short arrow down | Weak | `#813f3f` | `M92.5,106.5 L118.5,82 H106 V64 H79 V82 H66.5 Z` |
| Long arrow down | Very weak | `#813f3f` | `M92.5,122.5 L118.5,98 H106 V58 H79 V98 H66.5 Z` |
| X | Lost | `#813f3f` | `M80,59 L92.5,72 L105.5,59 L115,68.5 L102,81.5 L115,94.5 L105.5,104 L92.5,91 L80,104 L70,94.5 L83,81.5 L70,68.5 Z` |
| Flame | Passion | `#f99b3a` | `M102,39 C98.5,47 98,54 100,60 C102.5,66 112,74 112,87 C112,98.5 103,107 92,107 C81,107 73.5,98.5 73.5,86 C73.5,69 87,50 102,39 Z` |

Arrows and the X use `miter`, the flame uses `round`. The flame has a yellow core, `#fdf060`, with no outline: `M95.5,61 C98,70 102,76 102,87 C102,94 98,98.5 92,98.5 C86,98.5 82,94 82,88 C82,78 91,71 95.5,61 Z`.

## Command modifiers

All use `round`.

| Shape | Meaning | Colour | Path |
| --- | --- | --- | --- |
| Straight arrow | Put down, go in | `#00b7f2` | `M41.5,16 H89.5 V69.5 H107.5 L65.5,100 L24,69.5 H41.5 Z` |
| Bent arrow | Load, insert | `#00b7f2` | `M97.5,13 V28 H83 Q79,28 79,32.5 V44 H92.5 L71.5,73 L50,44 H64.5 V32.5 Q65.5,13 85,13 Z` |
| Diagonal arrow | Take away | `#4bc5d8` | `M72,17 L113.5,16 V59 L99.5,46.5 L76,70.5 L60,54.5 L84,30.5 Z` |
| Bar | Off, clear | `#a01c20` | `M15,90.5 L110,20 V45.5 L15,114.5 Z` |
| X | Forbid | `#a01c20` | `M23,40 L64,69.5 L105,40 V61 L78,80 L104,99 V119 L64,90.5 L24,119 V99 L50,80 L23,61 Z` |
| Plus | Medical | `#41c3e6` | `M50,22 H79.5 V52 H110 V81.5 H79.5 V112 H50 V81.5 H20 V52 H50 Z` |
| House | Home area, roof | `#00bcdb` | `M64,7 L120.5,58 V62 H106 V118 H22 V62 H7.5 V58 Z` |

- The bent arrow uses a 2.5 px outline (`stroke-width="5"`) because it lies on top of another object. The diagonal arrow has **no outline** and is 90% opaque.
- Cancel is a ring, `#b83224`: centre (64,64), outer radius 53, inner radius 37, with a bar of the same width from upper right to lower left. Every edge of it is outlined.
- Target is a red `#f00` crosshair: a disc `r="8"` at (64,64) and four bars 8 px wide and 34 px long, 16 px from the centre, each outlined on its own.

## Sound and speech

Three curved strokes at the lower left mean "spoken". Draw each with round caps, first 16.5 px wide in black, then 8.5 px wide in `#87875d`. The subject goes at the upper right.

`M29,55 Q50,72 56,104` · `M19,72 Q36,84 39,107` · `M9,85 Q22,95 25,112`

## Skull

Grey `#9c9c9c`, `round`. It is the gene and psychic skull. The map sprite of a skull is a different, realistic drawing.

`M39,66 C39,50 50,42.5 63.5,42.5 C77,42.5 88,50 88,66 V80 C84,82 75,83 75,88 V95 H52 V88 C52,83 43,82 39,80 Z`

Then, in black: eyes `r="7.5"` at (53,70) and (74,70), the nose `M63.5,78 L68.5,83.5 H58.5 Z`, and three tooth gaps 3.5 px wide from y 89 to 95 at x 55.5, 62 and 68.5.

## Worked example: an ability that locks a mind

The head is pasted. Only the lock is new. It is drawn large, with square corners and two parts, and it uses the two olives of the psychic palette.

```svg
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128" width="128" height="128">
  <path d="M33,115.5 C36,105 37.5,94 36.5,85 C34.5,68 25,60 25,43 C25,21.5 43,9.5 65,9.5 C90,9.5 106,22.5 106,44 V63 L115,73 Q119.5,81 113,81 H104 V89.5 Q104,102 93,102 H85 V115.5 Z" fill="#000" stroke="#000" stroke-width="8" stroke-miterlimit="3"/>
  <path d="M33,115.5 C36,105 37.5,94 36.5,85 C34.5,68 25,60 25,43 C25,21.5 43,9.5 65,9.5 C90,9.5 106,22.5 106,44 V63 L115,73 Q119.5,81 113,81 H104 V89.5 Q104,102 93,102 H85 V115.5 Z" fill="#635739"/>
  <path d="M51,46 V35 A15,15 0 0 1 81,35 V46" fill="none" stroke="#000" stroke-width="16"/>
  <path d="M51,46 V35 A15,15 0 0 1 81,35 V46" fill="none" stroke="#87875d" stroke-width="8"/>
  <path d="M42,46 H90 V82 H42 Z" fill="#000" stroke="#000" stroke-width="8"/>
  <path d="M42,46 H90 V82 H42 Z" fill="#87875d"/>
  <circle cx="66" cy="59.5" r="5.5"/><path d="M63.5,59 H68.5 L70.5,73 H61.5 Z"/>
</svg>
```
