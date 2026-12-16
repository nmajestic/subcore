# Storyteller Art

Storyteller portraits are the one place where RimWorld looks like a comic book: a detailed, inked person from the waist up, not a pawn. None of the sprite rules apply. Draw your own character; never redraw or restyle Cassandra, Phoebe or Randy, and never a real person.

## Files

| Field in `StorytellerDef` | Canvas | What it is |
| --- | --- | --- |
| `portraitLarge` | 580x620, transparent | The figure, waist up. It is drawn flush with the bottom of the window, so the body runs off the bottom edge. |
| `portraitTiny` | 116x124, opaque | A crop of the same face. Never a separate drawing. |

Both fields are needed. Without `portraitTiny` the large one is not loaded either. Vanilla keeps them in `UI/HeroArt/Storytellers/`; use a folder of your own below it.

## Pose and framing

- The top of the hair is at y 5-20. Face centre x 270-340, eyes near y 175, chin y 285-300, shoulders y 330-350. The figure is 460-560 px wide, and some margin stays free at the sides.
- The face is straight or turned a little, and tilted by 3-15 degrees. The look goes to the player. Calm and sure of themselves: closed mouth, at most half a smile.
- The shoulders are **not** symmetrical: one is nearer, higher or carries something. Both arms hanging down does not occur.
- **One raised hand near the face shows the idea of the storyteller:** Cassandra's floating metal ball, Phoebe's small animal, Randy's cigarette in a metal hand. Choose an object that explains how your storyteller plays.
- Clothes mix two periods: old-fashioned cut, worn future parts. One odd accent, such as a spiked shoulder, a patch or a visor. Three main colours at most, one of them strong.

## Rendering

- **Silhouette:** black, 4 px, round all of the figure, with loose hair breaking through it.
- **Pen lines:** 1-2 px, black, thick in the middle and thin at the ends. Never an even stroke. Many of them: creases, seams drawn double, single hairs, small fields of parallel hatching.
- **Cel shading:** each material has a middle tone over about 60% of it, a light tone over 25-30% on the side of the light, and a dark tone in the creases. The steps are hard. Only cheeks, nose and metal get a soft glow on top.
- **The edge of a light area is torn**, like a dry brush, with thin slanted teeth. Smooth ovals look foreign.
- Light comes from the upper right. The left half of the face lies in shadow, with one lit patch on the cheekbone, one on the forehead and one on the chin.

| Material | Middle | Light | Dark | Spark |
| --- | --- | --- | --- | --- |
| Skin, fair | `#d0925f` | `#fccf9f` | `#b47548` | `#fde8d0` |
| Skin, tanned | `#b8794c` | `#d3925f` | `#8d5b38` | `#f8c591` |
| Skin, dark | `#7a4a30` | `#a56a45` | `#4f2d1d` | `#c98e63` |
| Lips | `#b25e46` | `#df966f` | `#5c2a1e` | `#f3a48b` |
| Hair, brown | `#8c572e` | `#d38648` | `#55341b` | |
| Hair, blond | `#a76712` | `#f6c537` | `#6f4a0f` | `#fbde4c` |
| Hair, black | `#352f42` | `#6b6384` | `#1b1824` | `#9a93b4` |
| Hair, grey | `#9d9aa2` | `#e4e2e6` | `#63606d` | |
| Cloth, blue | `#43657d` | `#5e91b1` | `#273a49` | `#6ca8cd` |
| Cloth, slate | `#3c414f` | `#585f74` | `#111216` | `#8e99b4` |
| Cloth, purple | `#312646` | `#42355a` | `#1d172a` | `#463861` |
| Cloth, wine | `#4a2230` | `#7c3a44` | `#2a1019` | `#a9606a` |
| Cloth, green | `#355d2b` | `#4f8243` | `#1a1f0e` | |
| Leather | `#70542d` | `#926d3a` | `#49371e` | `#b2894a` |
| White linen | `#aaaaaa` | `#d8d8d8` | `#58606b` | |
| Brass | `#8a6424` | `#d9ac4c` | `#4f3810` | |
| Bare metal | `#5d5a62` | `#909090` | `#1c1b1e` | `#dfdfdf` |

## The pen

Use these helpers for every line and area. Paths may use `M L H V C Q Z`, absolute.

```python
import math, random, re

def curve(path, n=14):
    t, p, i, c = re.findall(r"[MLHVCQZ]|-?[\d.]+", path), [], 0, "M"
    while i < len(t):
        if t[i].isalpha(): c = t[i]; i += 1
        if c == "Z": break
        if c in "HV":
            x, y = p[-1]; p.append((float(t[i]), y) if c == "H" else (x, float(t[i]))); i += 1; continue
        k = {"M": 2, "L": 2, "Q": 4, "C": 6}[c]; v = [float(a) for a in t[i:i+k]]; i += k
        q = list(zip(v[::2], v[1::2]))
        if c == "M": p.append(q[0]); c = "L"; continue
        q = [p[-1]] + q; m = len(q) - 1; s = 1 if c == "L" else n
        p += [tuple(sum(math.comb(m, a) * (1 - j/s)**(m-a) * (j/s)**a * q[a][d] for a in range(m+1)) for d in (0, 1)) for j in range(1, s+1)]
    return p

def d(points): return "M" + " L".join(f"{x:.1f},{y:.1f}" for x, y in points)

def sides(p, width):                          # the two edges of a line whose half width is width(0..1)
    L, R, n = [], [], len(p)
    for i, (x, y) in enumerate(p):
        a, b = p[max(i-1, 0)], p[min(i+1, n-1)]; h = width(i / (n-1)) / (math.dist(a, b) or 1)
        L.append((x - (b[1]-a[1])*h, y + (b[0]-a[0])*h)); R.append((x + (b[1]-a[1])*h, y - (b[0]-a[0])*h))
    return L, R

def ink(path, w=1.6, start=0, end=0, color="#000"):
    """Pen line, w px in the middle. start and end (0-1) say how much width is left there."""
    p = curve(path)
    if len(p) == 2: p = [(p[0][0] + (p[1][0]-p[0][0])*i/8, p[0][1] + (p[1][1]-p[0][1])*i/8) for i in range(9)]
    L, R = sides(p, lambda u: max(w/2 * math.sin(math.pi*u)**.6 if 0 < u < 1 else 0, w/2 * (start if u < .5 else end), .3))
    return f'<path fill="{color}" d="{d(L + R[::-1])} Z"/>'

def rough(path, size=5, seed=1):
    """Torn, brushed edge for a light or dark tone."""
    r, p, q = random.Random(seed), curve(path), []
    for a, b in zip(p, p[1:] + p[:1]):
        m = max(1, int(math.dist(a, b) / 4)); q += [(a[0]+(b[0]-a[0])*i/m, a[1]+(b[1]-a[1])*i/m) for i in range(m)]
    cx, cy = (sum(v) / len(q) for v in zip(*q)); out, i = [], 0
    while i < len(q):
        run, teeth = r.randint(4, 9), r.random() < .45
        for j in range(i, min(i+run, len(q))):
            x, y = q[j]
            if teeth and (j-i) % 2:
                a, b = q[j-1], q[(j+1) % len(q)]; l = math.dist(a, b) or 1; tx, ty = (b[0]-a[0])/l, (b[1]-a[1])/l
                nx, ny = (ty, -tx) if (x-cx)*ty - (y-cy)*tx > 0 else (-ty, tx)
                h = r.uniform(.4, 1) * size; x += nx*h + tx*h*1.2; y += ny*h + ty*h*1.2
            out.append((x, y))
        i += run
    return d(out) + " Z"

shapes = []                                   # everything that belongs to the silhouette
clips = [0]
def part(outline, base, tones=(), lines=(), edge=1.6):
    """One area: middle tone, tone shapes (path, colour) or finished SVG, pen lines, all clipped to it; then its contour."""
    clips[0] += 1; k = f"clip{clips[0]}"; shapes.append(outline)
    tones = "".join(t if isinstance(t, str) else f'<path d="{t[0]}" fill="{t[1]}"/>' for t in tones)
    return (f'<clipPath id="{k}"><path d="{outline}"/></clipPath><path d="{outline}" fill="{base}"/><g clip-path="url(#{k})">{tones}{"".join(lines)}</g>'
            f'<path d="{outline}" fill="none" stroke="#000" stroke-width="{edge}" stroke-linejoin="round"/>')

def fold(path, w, dark, light=None):
    """A crease: dark wedge, pen line, lit edge."""
    p = curve(path); dx, dy = p[-1][0]-p[0][0], p[-1][1]-p[0][1]; l = math.hypot(dx, dy)
    move = lambda k: d([(x - dy/l*k, y + dx/l*k) for x, y in p])
    return ink(move(w*.45), w, color=dark) + (ink(move(-w*.35), w*.6, color=light) if light else "") + ink(path, 1.8)

def strands(a, b, n, w=1.1, seed=1):
    """n single hairs between two guide lines, root to tip, each with its own start and end."""
    r, A, B, s = random.Random(seed), curve(a, 24), curve(b, 24), ""
    m = min(len(A), len(B))
    for i in range(n):
        t = (i + .5 + r.uniform(-.3, .3)) / n; u = int(r.uniform(0, .35) * m); v = max(u+4, int(r.uniform(.6, 1) * m))
        s += ink(d([(A[j][0]+(B[j][0]-A[j][0])*t, A[j][1]+(B[j][1]-A[j][1])*t) for j in range(u, min(v, m))]), w * r.uniform(.7, 1.3))
    return s

def wisp(path, color, w=7):
    """A loose lock outside the outline. Draw it before the hair."""
    L, R = sides(curve(path), lambda u: w/2*(1-u) + .1)
    return f'<path fill="{color}" stroke="#000" stroke-width="2" d="{d(L + R[::-1])} Z"/>'

def hatch(x, y, n=5, length=12, angle=-60, gap=4):
    a = math.radians(angle)
    return "".join(ink(d([(x+i*gap, y), (x+i*gap + math.cos(a)*length*(1-.1*i), y + math.sin(a)*length*(1-.1*i))]), 1, .6) for i in range(n))

def glow(cx, cy, rx, ry, color, opacity=.5):
    return f'<ellipse cx="{cx}" cy="{cy}" rx="{rx}" ry="{ry}" fill="{color}" opacity="{opacity}" filter="url(#soft)"/>'

def turned(draw, angle, cx, cy):
    """Turn a finished group, such as a head or a raised arm. draw() returns its parts."""
    k, body = len(shapes), "".join(draw()); t = f"rotate({angle} {cx} {cy})"
    shapes[k:] = [(s, t) for s in shapes[k:]]
    return f'<g transform="{t}">{body}</g>'

def portrait(parts):
    black = "".join(f'<path d="{s}"/>' if isinstance(s, str) else f'<path d="{s[0]}" transform="{s[1]}"/>' for s in shapes)
    return ('<svg xmlns="http://www.w3.org/2000/svg" width="580" height="620"><filter id="soft" x="-.5" y="-.5" width="2" height="2"><feGaussianBlur stdDeviation="7"/></filter>'
            f'<g stroke="#000" stroke-width="9" stroke-linejoin="round">{black}</g>{"".join(parts)}</svg>')
```

## The face

A neutral adult face, seen from the front, in position on the canvas. Start here, then make it a person: jaw, brows, nose, age lines, stubble, scar, glasses.

```python
def at(path, cx, cy, m=1):                    # place a small shape; m=-1 mirrors it
    return re.sub(r"(-?[\d.]+),(-?[\d.]+)", lambda q: f"{cx + m*float(q[1]):.1f},{cy + float(q[2]):.1f}", path)

def eye(cx, cy, m, iris, iris_light, lid="#b98a63"):
    white, k = at("M-17,3 C-11,-7 6,-10 16,-2 C13,6 -2,10 -17,3 Z", cx, cy, m), f"eye{cx}"
    return (f'<path d="{at("M-20,2 C-14,-13 8,-17 20,-4 L16,0 C6,-10 -10,-8 -20,2 Z", cx, cy, m)}" fill="{lid}"/><clipPath id="{k}"><path d="{white}"/></clipPath>'
        f'<path d="{white}" fill="#f4f1ee"/><g clip-path="url(#{k})"><path d="{at("M-18,-10 L18,-10 L18,-3 C6,-6 -8,-5 -18,4 Z", cx, cy, m)}" fill="#a8a4a6"/>'
        f'<circle cx="{cx}" cy="{cy-1}" r="8.2" fill="{iris}" stroke="#11131c" stroke-width="1.3"/><circle cx="{cx+1.5}" cy="{cy+2}" r="5.2" fill="{iris_light}"/>'
        f'<circle cx="{cx}" cy="{cy-1}" r="3.4" fill="#0a0a12"/><circle cx="{cx+3.5}" cy="{cy-4.5}" r="1.7" fill="#fff"/></g>'
        + "".join(ink(at(p, cx, cy, m), *w) for p, *w in (("M-18,4 C-11,-8 6,-11 19,-3", 3.6, .3, .5), ("M-14,4 C-4,9 8,8 15,0", 1.5), ("M-17,-4 C-10,-14 6,-16 17,-8", 1.3), ("M-9,12 C-2,15 6,14 12,10", 1))))

def brow(cx, cy, m, base, light):
    return (f'<path d="{at("M-20,7 C-12,0 2,-9 14,-8 C20,-6 24,-2 26,4 C16,-2 4,-1 -18,13 Z", cx, cy, m)}" fill="{base}" stroke="#000" stroke-width="1.1"/>'
            f'<path d="{at("M-14,6 C-4,0 6,-6 14,-6 C8,-3 -2,1 -14,8 Z", cx, cy, m)}" fill="{light}"/>')

def face(mid="#d0925f", light="#fccf9f", dark="#b47548", spark="#fde8d0", iris=("#5d7a4e", "#93b276"), brows=("#2b2a30", "#55535c"), lips=("#b25e46", "#cf7a5c", "#f3a48b")):
    ear = "M216,178 C204,170 200,186 204,200 C207,214 212,224 222,222 Z"
    out = [part(ear, mid, [("M209,184 C207,196 212,208 217,210 L219,190 Z", dark)], [ink("M208,184 C214,180 218,190 214,202", 1.4)]),
           part("M360,178 C372,170 376,186 372,200 C369,214 364,224 354,222 Z", light, [("M367,184 C369,196 364,208 359,210 L357,190 Z", mid)], [ink("M368,184 C362,180 358,190 362,202", 1.4)])]
    skull = "M216,150 C214,172 215,196 221,220 C226,240 246,268 268,286 C280,294 296,294 308,286 C330,268 350,240 355,220 C361,196 362,172 360,150 C356,110 330,92 288,92 C246,92 220,110 216,150 Z"
    out.append(part(skull, mid, [
        ("M302,90 C300,120 312,140 306,152 C300,166 300,196 304,214 L312,226 C330,236 330,262 312,276 L300,300 H370 V90 Z", light),
        ("M262,118 L284,108 L300,124 L306,150 C292,140 270,140 246,150 Z", light),
        ("M226,196 C236,190 252,194 264,200 C262,214 252,226 244,230 C234,222 228,210 226,196 Z", light),
        ("M272,268 C282,260 300,260 306,268 C302,280 278,282 272,268 Z", light),
        ("M300,160 C306,150 338,146 352,158 L350,178 C336,168 316,168 304,182 Z", mid),
        ("M270,232 C280,238 296,238 306,232 L300,240 H276 Z", dark),
        glow(285, 190, 7, 24, light, .5), glow(342, 208, 10, 16, spark, .9), glow(236, 232, 14, 30, dark, .5)],
        [ink("M271,218 C266,224 270,231 277,230 C282,234 292,234 297,230 C304,231 308,224 303,218", 1.7), ink("M273,229 C276,226 280,227 282,230", 2.6), ink("M301,229 C298,226 294,227 292,230", 2.6),
         ink("M278,266 C284,269 292,269 298,266", 1.8), ink("M229,214 C232,224 236,230 240,234", 1.2)], edge=1.8))
    out += [eye(253, 176, -1, *iris), eye(323, 176, 1, *iris), brow(252, 157, -1, *brows), brow(324, 157, 1, *brows)]
    out.append(f'<path d="M262,250 C272,245 281,242 288,245 C295,242 304,245 314,250 C304,262 294,266 288,266 C281,266 272,262 262,250 Z" fill="{lips[0]}"/>'
        f'<path d="M268,252 C280,254 298,254 310,251 C303,262 294,265 288,265 C280,264 273,260 268,252 Z" fill="{lips[1]}"/><path d="M291,256 C298,256 304,255 306,254 C302,260 296,262 290,261 Z" fill="{lips[2]}"/>'
        + ink("M260,249 C272,252 280,254 288,252 C296,254 304,252 316,249", 2.6, .2, .2) + ink("M262,250 C272,245 281,242 288,245 C295,242 304,245 314,250", 1.2) + ink("M276,265 C284,269 294,268 300,264", 1.6))
    return out

def neck(mid="#d0925f", light="#fccf9f", dark="#b47548"):
    return part("M252,262 C252,300 248,318 226,334 L288,372 L352,334 C332,320 326,300 326,258 Z", mid,
        [("M326,262 L352,334 L312,350 C318,320 312,300 306,296 Z", light), ("M246,262 H330 V284 C318,304 270,306 246,284 Z", dark)],
        [ink("M262,300 C266,322 274,338 284,350", 1.8), ink("M318,298 C314,320 306,336 294,350", 1.6)])
```

- **Man:** jaw wider, corners near (232,256) and (346,256), chin 34 px wide; thicker brows 4 px lower; mouth flatter, one lip tone, no light on it. Stubble is 60-100 hairs of 3-4 px in a dark skin tone.
- **Older:** lines from nose to mouth corner, two under each eye, two across the forehead, hollow cheeks in the dark tone.
- **Turned head:** move the features 8-14 px toward the far side, make the far eye 20% narrower, hide the far ear, and let the nose overlap the far cheek.

## Hair, cloth, hand

- **Hair is three or four big masses**, not a row of tubes: back, left, right, fringe. Each mass is one `part` that ends in two or three sharp points, with one `rough` light band, a dark band where it turns away, and 6-11 `strands`. Add five to seven `wisp`s at the outside.
- **Cloth:** `rough` light areas along the lit side of each arm and the chest. Folds radiate from elbow and armpit and differ in length, angle and width. Equal, parallel folds look like a ladder. Draw seams as two lines 4-8 px apart.
- **Order:** back hair, neck, coat, shirt, collar, shoulder pieces, head, raised arm. The collar covers the shoulder line, the head covers the collar, the hand comes last.
- **A hand around an upright object** is the simplest one that reads well. Draw the object first, then four fingers, then the thumb across them:

```python
def fist(mid, light, dark):                   # right at x 96-202, y 310-422; the object stands at x 112-180
    out = [part("M100,348 C94,380 98,408 106,422 H190 C202,396 202,366 192,342 Z", mid)]
    for i, (y, a, b) in enumerate(((330, 108, 196), (351, 104, 200), (372, 103, 199), (392, 106, 193))):
        finger = f"M{a+9},{y} C{a+30},{y-3} {b-40},{y-2} {b-11},{y+1} C{b+4},{y+3} {b+3},{y+22} {b-11},{y+21} C{b-40},{y+23} {a+30},{y+23} {a+9},{y+21} C{a-5},{y+19} {a-5},{y+2} {a+9},{y} Z"
        lit = f"M{a+46},{y+1} C{b-30},{y} {b-12},{y+2} {b-8},{y+4} C{b},{y+7} {b-2},{y+12} {b-10},{y+12} C{b-30},{y+10} {a+60},{y+12} {a+50},{y+9} Z"
        out.append(part(finger, mid, [(rough(lit, 2.5, i+2), light), (f"M{a-4},{y+15} C{a+30},{y+19} {b-30},{y+18} {b+4},{y+14} V{y+26} H{a-4} Z", dark)],
            [ink(f"M{x},{y} C{x+4},{y+7} {x+4},{y+13} {x},{y+19}", 1.2) for x in (a+34, b-30)], edge=1.5))
    out.append(part("M98,372 C92,346 102,324 120,312 C132,306 140,316 134,328 C126,342 126,358 130,376 C126,396 104,394 98,372 Z", mid,
        [(rough("M120,316 C130,312 134,320 128,330 C118,344 118,358 120,370 C110,352 108,330 120,316 Z", 3, 4), light)], [ink("M102,350 C110,344 118,346 124,352", 1.2)]))
    return out
```

## Put it together

```python
coat = part("M226,338 C186,350 140,352 110,378 C84,410 76,480 64,560 L54,640 H520 C524,600 512,560 520,520 C522,480 516,430 500,396 C474,362 404,350 356,336 L290,430 Z", "#4a2230",
    [(rough("M366,344 C420,352 466,366 490,400 C508,440 512,500 508,560 L496,640 H474 C478,580 470,520 456,470 L446,512 C442,470 432,440 418,420 L410,470 C404,420 388,384 358,366 Z", 6), "#7c3a44")],
    [fold("M470,410 C450,470 434,540 442,640", 9, "#2a1019"), fold("M446,520 C470,532 492,528 508,510", 8, "#2a1019", "#a9606a")])
head = turned(lambda: face() + [], -4, 288, 300)                          # add the hair parts to the list
hand = turned(lambda: fist("#5a3a22", "#946137", "#30200f"), -7, 150, 460)
open("Teller.svg", "w").write(portrait([neck(), coat, head, hand]))
```

Then render, and cut the small portrait out of the large one, from just above the brows to just below the mouth:

```python
from PIL import Image
large = Image.open("Teller.png").convert("RGBA")
tiny = Image.new("RGBA", large.size, "#000")
tiny.alpha_composite(large)
tiny.crop((225, 130, 351, 264)).resize((116, 124), Image.LANCZOS).save("TellerTiny.png")      # 126 px wide, the face fills it
```

## Check it

Look at the large portrait at full size on `#2a2b2c`, the colour of the window, and the small one at 116 px.

- Are there lines of even width, smooth oval lights, or large areas without one pen line? Add work there. Vanilla has no empty area larger than about 60 px.
- Does the pose say something, and can you name the object in the hand?
- Is the figure cut off by the bottom edge, not by the sides? Is the face in the small one clear, with both eyes and the mouth in it?

A finished portrait takes five or more passes. If it still looks plain next to these rules, say so and suggest an illustrator; do not present a weak portrait as finished.
