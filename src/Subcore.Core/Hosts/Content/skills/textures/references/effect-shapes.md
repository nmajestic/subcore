# Effect Shapes

Measured shapes for projectiles, fire, smoke and filth. Keep the geometry; change the colour, and add at most one detail of your own.

Each block goes inside an `<svg>` of the size in its heading.

## Projectiles, 64x64, pointing up

The nose sits near the top, at y 4-16, and the trail runs down to the bottom edge. Grenades and thrown things sit in the centre instead and have no trail.

### Bullet

No outline. A solid head, then a trail at a third of its opacity that fades over the last quarter.

```svg
<defs><linearGradient id="trail" x2="0" y2="1"><stop offset="0" stop-color="#fff" stop-opacity=".55"/><stop offset=".35" stop-color="#fff" stop-opacity=".41"/><stop offset=".75" stop-color="#fff" stop-opacity=".36"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient></defs>
<path d="M29,15 H35 V62 H29 Z" fill="url(#trail)"/>
<path d="M32,4 Q35,8 35,15 H29 Q29,8 32,4 Z" fill="#fff"/>
```

A pistol round is 4 px wide and starts at y 11; a heavy round 6 px. A charge shot is a `#9ff7ff` capsule, 7 px wide and 18 long, with a trail of the same colour. A shotgun blast is 15-20 small bullets side by side.

### Shell

No black outline. The white glow of the trail wraps the body.

```svg
<defs><linearGradient id="exhaust" x2="0" y2="1"><stop offset="0" stop-color="#fff"/><stop offset=".55" stop-color="#fff" stop-opacity=".9"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></linearGradient><filter id="soft"><feGaussianBlur stdDeviation=".9"/></filter></defs>
<path d="M25.5,20 L32,12 L38.5,20 L39.5,62 H24.5 Z" fill="url(#exhaust)" filter="url(#soft)"/>
<path d="M32,10.5 L36.5,18.5 V40 H27.5 V18.5 Z" fill="#7b7b7b"/>
<path d="M27.5,21 h9 v4 h-9 Z M27.5,31 h9 v4 h-9 Z" fill="#33679f"/>
```

The two bands carry the meaning: blue EMP, green toxic, teal smoke, none for high explosive. For a new type take one muted colour that none of these uses, and keep both bands the same.

### Rocket and grenade

Black outline, 2 px. Fins and flame are part of the silhouette. A grenade is an egg, 12 px wide and 16 tall, muted green `#8d9c7c`, with a dark 6 px cap on top.

```svg
<defs><path id="r" d="M32,2 L39,13 V45 L43,54 H21 L25,45 V13 Z"/><path id="flame" d="M24,54 H40 L38,62 L35,57 L32,62 L29,57 L26,62 Z"/></defs>
<g stroke="#000" stroke-width="4"><use href="#r"/><use href="#flame"/></g>
<use href="#flame" fill="#d97a2e"/><use href="#r" fill="#686868"/>
<rect x="25" y="18" width="14" height="4.5" fill="#ffc05e"/><rect x="25" y="22.5" width="14" height="1.5" fill="#b4893f"/>
```

## Fire, 128x128

Two flat shapes, a thin lighter rim on the outer one, and a wide soft glow. The base is round and 90 px wide, the bottom near y 108. Four or five licks with round bays between them; the inner shape repeats them smaller.

```svg
<defs><filter id="glow" x="-.4" y="-.4" width="1.8" height="1.8"><feGaussianBlur stdDeviation="5"/></filter>
<path id="outer" d="M18,76 C18,64 24,60 24,48 C26,44 30,42 31,36 C32,42 32,50 36,50 C41,50 38,32 44,25 C46,32 47,39 51,39 C57,38 60,28 66,20 C71,26 73,38 78,38 C82,38 82,32 84,27 C87,40 90,46 96,52 C104,58 109,66 109,78 C109,98 88,108 62,108 C34,108 18,98 18,76 Z"/>
<path id="inner" d="M38,80 C39,70 48,66 50,58 C52,60 52,63 54,62 C58,60 60,56 62,52 C65,56 66,59 68,59 C69,58 69,56 71,55 C73,60 73,63 75,63 C76,63 76,62 78,61 C80,68 85,74 84,83 C83,91 72,97 59,97 C46,97 38,91 38,80 Z"/></defs>
<g filter="url(#glow)"><use href="#outer" fill="#ffb12e" stroke="#ffb12e" stroke-width="9"/></g>
<use href="#outer" fill="#ff922f" stroke="#ffb947" stroke-width="2.4"/>
<use href="#inner" fill="#fffc5d"/>
```

Draw three variants, `A` to `C`, with the licks in other places. For another fire keep the steps: the rim is a little lighter than the outer colour, and the inner colour much lighter. Vanilla's other fires are blue `#4c86e6` with violet `#7f74ea`, and red `#e4544c` with cream `#f3d3a8`.

## Smoke, gas, dust, 128x128

Overlapping **flat** circles, not blurred blobs: 40-50 of them, radius 9-10, in one grey `#b2b2b2` at opacity .16. Pile most within 30 px of the centre and let a few stand alone out to 50 px. Colour comes from the def. A script places them best:

```python
import random
random.seed(3)
dots = []
for i in range(46):
    spread = 16 if i < 34 else 34
    x, y = (max(-46, min(46, random.gauss(0, spread))) for _ in "xy")
    dots.append(f'<circle cx="{64 + x:.1f}" cy="{64 + y:.1f}" r="{random.uniform(9, 10.5):.1f}" fill="#b2b2b2" opacity=".16"/>')
svg = "".join(dots)
```

A thick gas uses the same circles at opacity .45, spread evenly to fill the canvas.

## Filth, 64x64

Pick the form that matches the dirt. Make three or more variants of it. None has a black outline.

| Form | Used for | How to draw it |
| --- | --- | --- |
| Splatter | blood, paint, vomit | White, opaque, tinted by `<color>`. Touching round blobs of 4-12 px form one ragged mass, with 6-8 loose drops around it. |
| Grains | dirt, sand, ash | 60-100 specks of 2-5 px, dense in the middle. White if tinted. |
| Pool | fuel, oil, slime | One wavy shape that nearly fills the canvas, see below. Thin liquids are darker in the middle and see-through; hardened spills such as wax or glue are opaque and lighter in the middle. |
| Bits | rubble, slag, trash, hair | Three to ten separate pieces, each 10-16 px, far apart, in two flat tones at opacity .3-.8. No piece touches another. |
| Sheets | papers, rags | Two to four large flat pieces, overlapping, opaque but greyed. |
| Smear | drag marks | Parallel streaks that taper at both ends. |

```svg
<filter id="edge"><feGaussianBlur stdDeviation=".5"/></filter>
<g fill="#fff" filter="url(#edge)"><circle cx="30" cy="24" r="8"/><circle cx="38" cy="18" r="7"/><circle cx="41" cy="10" r="5"/><circle cx="24" cy="32" r="6"/><circle cx="33" cy="35" r="7"/><circle cx="43" cy="31" r="5.5"/><circle cx="27" cy="13" r="4"/><circle cx="18" cy="23" r="4"/><circle cx="35" cy="44" r="4"/><circle cx="9" cy="35" r="3.5"/><circle cx="14" cy="46" r="2.2"/><circle cx="52" cy="38" r="3"/><circle cx="53" cy="20" r="1.8"/><circle cx="45" cy="50" r="2.6"/><circle cx="27" cy="55" r="3.2"/><circle cx="56" cy="50" r="1.3"/></g>
```

### Pool, 128x128

Dark soft middle, broken lighter rim, opacity .6-.75 for the whole shape.

```svg
<defs><radialGradient id="deep" cx=".45" cy=".6" r=".45"><stop offset="0" stop-color="#55452f"/><stop offset="1" stop-color="#735a3a" stop-opacity="0"/></radialGradient><filter id="soft"><feGaussianBlur stdDeviation="1.2"/></filter></defs>
<g filter="url(#soft)" opacity=".72"><path id="pool" d="M6,22 C12,4 34,1 52,4 C62,6 64,9 74,4 C88,-1 112,2 120,18 C128,36 126,52 114,66 C106,76 118,88 112,108 C106,124 70,126 50,122 C32,122 10,108 8,88 C6,76 14,72 12,60 C8,46 2,38 6,22 Z" fill="#735a3a"/><use href="#pool" fill="url(#deep)"/>
<path d="M7,24 Q12,10 26,9 M96,4 Q116,8 119,26 M118,34 Q118,50 112,64 M17,74 Q4,88 18,104 Q26,114 36,118 M104,78 Q112,94 107,110" fill="none" stroke="#8c6a42" stroke-width="3.5" stroke-linecap="round"/></g>
```

## Barricade tile, 80x80

Straight east-west piece, tile 10. White top, a light far strip, a light near strip with a darker front under it, and dark corner blocks at each joint.

```svg
<rect y="10" width="80" height="50"/>
<rect y="13" width="80" height="44" fill="#d2d2d2"/><rect y="22" width="80" height="19" fill="#ffffff"/><rect y="20" width="80" height="2.5" fill="#959595"/><rect y="49" width="80" height="8" fill="#909090"/>
<path d="M30,13 H50 V22 L44,30 H36 L30,22 Z" fill="#9a9a9a"/><path d="M30,19 L36,27 H44 L50,19 V22 L44,30 H36 L30,22 Z" fill="#6e6e6e"/>
<path d="M36,34 H44 L50,42 V49 H30 V42 Z" fill="#9a9a9a"/><rect x="30" y="49" width="20" height="11" fill="#6e6e6e"/>
```
