# SVG Recipes

Draw at 1:1: a 128 px sprite has `viewBox="0 0 128 128"`. Think in whole pixels; that is the size the player sees.

## Render

```bash
rsvg-convert Coat_Male_south.svg -o Textures/Coat/Coat_Male_south.png
```

`resvg in.svg out.png`, `cairosvg in.svg -o out.png` and `inkscape in.svg -o out.png` also work. Check with `command -v`.

For sets such as five body types, generate the SVGs from a script. [pawn-shapes.md](./pawn-shapes.md) has the function and the outlines.

## Outline: silhouette first, fills second

Put **every** outer shape in one black group, stroked at twice the outline width. Then paint the fills on top without strokes. The shapes fuse into one clean contour, even at the joins.

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128" width="128" height="128">
  <g fill="#000" stroke="#000" stroke-width="6" stroke-linejoin="round" stroke-linecap="round">
    <path d="...body..."/><path d="...lid..."/>
  </g>
  <path d="...body..." fill="url(#bodyFill)"/>
  <path d="...lid..." fill="#a4a6a7"/>
</svg>
```

`stroke-width` 6 gives 3 px. Use 4.6 for items on a 64 px canvas, 5.6 for weapons, 5 for turret tops and chairs, 8 for icons. Coordinates in the shape sheets are the coloured area; the outline comes outside it. Some icon symbols need `stroke-linejoin="miter"`; [icon-shapes.md](./icon-shapes.md) says which. Keep fills at least one outline width inside the canvas, or the contour is cut off.

One group fuses everything in it. Where a part must stay distinct, such as a head over a body or one jar over another, draw that part's black silhouette again just before its fill, with the same stroke.

## Pawn lighting

```xml
<radialGradient id="south" cx=".5" cy=".55" r=".68">
  <stop offset="0" stop-color="#fff"/><stop offset=".62" stop-color="#f7f7f7"/><stop offset="1" stop-color="#c6c6c6"/>
</radialGradient>
<linearGradient id="east" x1="0" y1="0" x2="1" y2="0">
  <stop offset="0" stop-color="#c3c3c3"/><stop offset=".42" stop-color="#c8c8c8"/><stop offset=".6" stop-color="#f7f7f7"/><stop offset="1" stop-color="#fff"/>
</linearGradient>
<radialGradient id="north" cx=".5" cy=".6" r=".66">
  <stop offset="0" stop-color="#b6b6b6"/><stop offset=".72" stop-color="#bbb"/><stop offset="1" stop-color="#ebebeb"/>
</radialGradient>
```

Belts and other details that run to the edge: clip them to the garment with a `clipPath`, then stroke them at 1.2 px.

## Tank, pipe, box

Take them from [building-shapes.md](./building-shapes.md).

## Prop on a bench

Blurred black shape at opacity .3-.4, offset 3-4 px down and right with `feGaussianBlur stdDeviation="2.2"`, then the prop with a 2 px stroke. Props are washed out: saturation under .25, and the stroke is a greyed shade at about 60% of the fill's brightness, such as `#6f6a68` around `#9c9181`. Use that shadow only on a bench top, never on the ground.

## Soft plant edge

Wrap the finished plant in `<g filter="url(#soft)">` with `feGaussianBlur stdDeviation=".8"`. Layer leaves from the top of the canvas to the bottom, with the darkest behind.

## Mask

```xml
<rect width="128" height="128" fill="#f00"/>
<circle cx="64" cy="43" r="7" fill="#000"/>
```

Renderers save an opaque image as RGB. Convert the mask: `Image.open(p).convert("RGBA").save(p)`.

## Wall sheet

Build one function that draws an 80 px tile from its four links, then place 16 of them.

```python
L, T, B = 13, 13, 67          # outer edges; the right side is 80 - L
l, b = 24, 45                 # top plate: x 24-56, y 13-45

def tile(i):
    n, e, s, w = (bool(i & bit) for bit in (1, 2, 4, 8))
    out = rect(0, 0, 80, 80, "#000")
    for mirror, linked in ((False, w), (True, e)):
        x = (lambda v: 80 - v) if mirror else (lambda v: v)
        if not linked:        # full side face; the cut corner at the bottom only if south is open
            out += side([(x(L), 0 if n else T), (x(l), 0 if n else T), (x(l), 80 if s else b), (x(L), 80 if s else B)])
        else:                 # only the pieces above and below the arm
            if n: out += side([(x(L), 0), (x(l), 0), (x(l), T), (x(L), T)])
            if s: out += side([(x(l), b), (x(l), 80), (x(L), 80), (x(L), B)])
        if s and linked:      # front face of this arm, up to the inner corner
            out += front([(x(0), b), (x(l), b), (x(L), B), (x(0), B)])
    if not s:
        out += front([(0 if w else l, b), (80 if e else 80 - l, b), (80 if e else 80 - L, B), (0 if w else L, B)])
    return out + top_plate(n, e, s, w)

sheet = "".join(f'<svg x="{80 * (i % 4)}" y="{240 - 80 * (i // 4)}" width="80" height="80">{tile(i)}</svg>' for i in range(16))
```

`side` and `front` fill the polygon and clip the joint pattern to it. `top_plate` is a centre rectangle plus one per linked arm, drawn in the rim colour and again 3 px smaller in the top colour.

## Natural ground

SVG noise does not tile in most renderers. Use NumPy and Pillow; this noise is periodic, so it always tiles.

```python
import numpy as np
from PIL import Image

def noise(n, scale, seed, slope):
    white = np.random.default_rng(seed).normal(size=(n, n))
    f = np.hypot(np.fft.fftfreq(n)[:, None], np.fft.fftfreq(n)[None, :])
    gain = np.where(f > 0, 1 / (1 + (f * scale) ** 2) ** slope, 0)
    out = np.fft.ifft2(np.fft.fft2(white) * gain).real
    return out / out.std()

def ground(path, rgb, strength, n=1024, seed=1):
    h = noise(n, 1.6, seed, .75)
    grain = np.roll(h, -1, 0) - np.roll(h, 1, 0) + (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * .3
    texture = grain / grain.std() * .85 + noise(n, 6, seed + 3, 1.5) * .55      # lit grain, then clumps
    rough = np.clip(.9 + .2 * noise(n, 90, seed + 1, 1.5), .6, 1.35)            # rougher and smoother areas
    light = texture * strength * rough + noise(n, 60, seed + 2, 1.2) * 1.5
    image = np.array(rgb, float) * (1 + light[..., None] / np.mean(rgb))
    Image.fromarray(image.clip(0, 255).astype("uint8")).save(path)

ground("AshSoil.png", (86, 80, 74), strength=12)
```

`strength` 12 suits soil and 3.5 suits sand. Floors can stay SVG: draw every brick that crosses an edge a second time on the opposite side.

## Proof sheet

Render one before calling anything done. It shows the sprite tinted, at game size and enlarged, on a ground colour. The PNGs must be in the same folder as the proof SVG or below it.

```xml
<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="720" height="300">
  <defs>
    <!-- Diagonal = tint colour / 255. This one is brown leather, 114 88 62. -->
    <filter id="tint" color-interpolation-filters="sRGB"><feColorMatrix values=".447 0 0 0 0  0 .345 0 0 0  0 0 .243 0 0  0 0 0 1 0"/></filter>
  </defs>
  <rect width="720" height="300" fill="#665544"/>
  <image x="10" y="20" width="256" height="256" xlink:href="Coat_Male_south.png" filter="url(#tint)"/>
  <image x="280" y="20" width="256" height="256" xlink:href="Coat_Male_east.png" filter="url(#tint)"/>
  <image x="560" y="40" width="96" height="96" xlink:href="Coat_Male_south.png" filter="url(#tint)"/>
</svg>
```

- 96 px is a pawn layer at normal zoom (1.5 cells). Use 64 px for a one-cell item.
- The filter tints the whole sprite. For a masked one, composite it first:

```python
s, m = (np.asarray(Image.open(p).convert("RGBA"), float) for p in (sprite, mask))
red = m[..., :1] / 255
s[..., :3] *= 1 - red + red * np.array(tint) / 255
Image.fromarray(s.astype("uint8")).save(out)
```

- For headgear, hair, collars and any apparel, use the pawn stack below.
- Put all facings side by side, and all body types for apparel.
- Icons: show 128, 64 and 32 px on `#2a2b2c`. Genes sit on a light grey hexagon.
- Terrain: tile it 2 by 2 and look for seams and repeated marks.
- Walls: assemble a room with a dividing wall and a door gap.

### Pawn stack

Anything worn is judged on a pawn. `BODY` and `HEAD` are the paths from [pawn-shapes.md](./pawn-shapes.md).

```python
from pathlib import Path
import subprocess
EAST = {"Male": 3, "Thin": 8, "Fat": 8, "Female": 9, "Hulk": 9}       # head shift in _east

def skin(path):
    return f'<path d="{path}" fill="#d2a680" stroke="#000" stroke-width="6" stroke-linejoin="round" paint-order="stroke"/>'

def pawn(x, y, body, facing, worn=None, hat=None):
    flat = "south" if facing == "north" else facing
    dx = EAST[body] if facing == "east" else 0
    image = lambda p: f'<image width="128" height="128" xlink:href="{p}_{facing}.png" filter="url(#tint)"/>'
    eyes = {"south": ((54, 71), (74, 71)), "east": ((78, 70),), "north": ()}[facing]
    return (f'<g transform="translate({x},{y})">{skin(BODY[body, flat])}{image(f"{worn}_{body}") if worn else ""}'
            f'<g transform="translate({dx},-29)">{skin(HEAD["Male", flat])}'
            + "".join(f'<ellipse cx="{a}" cy="{b}" rx="3" ry="2.5"/>' for a, b in eyes) + (image(hat) if hat else "") + "</g></g>")

cells = [pawn(130 * i, 40 + 150 * j, b, f, worn="Coat") for i, b in enumerate(EAST) for j, f in enumerate(("south", "east", "north"))]
tint = '<filter id="tint" color-interpolation-filters="sRGB"><feColorMatrix values=".447 0 0 0 0  0 .345 0 0 0  0 0 .243 0 0  0 0 0 1 0"/></filter>'
Path("proof.svg").write_text(f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="660" height="490">{tint}<rect width="660" height="490" fill="#665544"/>{"".join(cells)}</svg>')
subprocess.run(["rsvg-convert", "-z", "2", "proof.svg", "-o", "proof.png"], check=True)
```

### Read the sheet

Ask three questions. Can I name it at the small size? Does the outline look the same weight everywhere? Would it stand out as a mod item beside vanilla things? Fix what fails and render again.
