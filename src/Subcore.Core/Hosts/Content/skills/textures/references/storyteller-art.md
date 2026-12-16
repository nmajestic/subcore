# Storyteller Art

Storyteller portraits are the one place where RimWorld looks like a comic book: a detailed, inked person from the waist up, not a pawn. None of the sprite rules apply. Draw your own character; never redraw or restyle Cassandra, Phoebe or Randy, and never a real person.

## Files

| Field in `StorytellerDef` | Canvas | What it is |
| --- | --- | --- |
| `portraitLarge` | 580x620, transparent | The figure, waist up. It is drawn flush with the bottom of the window, so the body runs off the bottom edge. |
| `portraitTiny` | 116x124, opaque | A crop of the same face. Never a separate drawing. |

Both fields are needed. Without `portraitTiny` the large one is not loaded either. Vanilla keeps them in `UI/HeroArt/Storytellers/`; use a folder of your own below it.

## Pose and framing

- The top of the hair is at y 5-25. Face centre x 270-340, eyes near y 180, chin y 285-300, shoulders y 330-400. The figure is 460-560 px wide. Elbows may come close to the sides, never past them.
- The face is straight or turned a little, and tilted by 3-15 degrees. The look goes to the player. Calm and sure of themselves: closed mouth, at most half a smile.
- The shoulders are **not** symmetrical: one is nearer, higher or carries something. Both arms hanging down does not occur.
- **One raised hand near the face shows the idea of the storyteller:** Cassandra's floating metal ball, Phoebe's small animal, Randy's cigarette in a metal hand. Choose an object that explains how your storyteller plays.
- **A raised hand needs its whole arm.** Shoulder, elbow and wrist are all on the canvas, and the upper arm and forearm are about equally long. A hand or fist that comes in from the edge, or out of the chest, looks like it belongs to somebody else.
- **The hand is as long as the face,** about 170-210 px from wrist to fingertips. Too small is the most common mistake.
- Clothes mix two periods: old-fashioned cut, worn future parts. One odd accent, such as a spiked shoulder, a patch or a visor. Three main colours at most, one of them strong.

## Rendering

- **Silhouette:** black, 3-4 px, round all of the figure, with thin pointed locks of hair breaking through it.
- **Pen lines:** 1-2 px, black, thick in the middle and thin at the ends. Never an even stroke. Creases, seams drawn double, locks of hair, a few small fields of parallel hatching.
- **Smooth cel shading:** each material has a middle tone, a light tone on the side of the light over 25-40% of it, and a dark tone in the creases and in shadows. The steps between tones are narrow and their edges are clean, flowing curves. **No torn edges, dry-brush teeth, noise or dithering:** they make the picture look rough.
- **Tones follow the form.** The light area of a sleeve runs along the arm and bends with each fold. An oval in the middle of an area looks like a sticker. Only cheeks, nose and metal get a soft glow on top.
- **Parts throw shadows** on what lies behind them: the arm on the coat, the chin on the neck, the lapel on the shirt. These shadows are what makes the figure look solid.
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

## How it is built

Arms, hands and folds drawn freely as 2D paths go wrong, so they come from a small 3D figure. The rest is drawn with a pen.

| Made by | What |
| --- | --- |
| [storyteller-figure.md](./storyteller-figure.md) | Trunk, arms, hands, clothes and armour, with light, shadows, folds and contours. |
| The pen, below | Head, hair, neck, collar, stitching, buttons, scratches and the held object. |

It needs Python with `numpy` and `Pillow`, and `rsvg-convert`. With another SVG renderer, change the last line of `layer()`; it must render at `S` times the canvas size. Put all code blocks in **one script**: first both blocks of storyteller-figure.md, then the blocks below in order. It runs in about 20 seconds. Set `S` to 2 while you try things out.

The script draws one complete example: a woman with plum hair and a chess king. **It shows the method and is not a character to ship.** Change the person, hair, clothes, object and colours until nothing of hers is left.

## The pen

Paths may use `M L H V C Q Z`, absolute.

```python
import math, random, re, subprocess

def curve(path, n=16):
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

clips = [0]
def part(outline, base, tones=(), lines=(), edge=1.4):
    """One area: middle tone, tone shapes (path, colour) or finished SVG, pen lines, all clipped to it; then its contour."""
    clips[0] += 1; k = f"clip{clips[0]}"
    tones = "".join(t if isinstance(t, str) else f'<path d="{t[0]}" fill="{t[1]}"/>' for t in tones)
    return (f'<clipPath id="{k}"><path d="{outline}"/></clipPath><path d="{outline}" fill="{base}"/><g clip-path="url(#{k})">{tones}{"".join(lines)}</g>'
            f'<path d="{outline}" fill="none" stroke="#000" stroke-width="{edge}" stroke-linejoin="round"/>')

def glow(cx, cy, rx, ry, color, opacity=.5):
    return f'<ellipse cx="{cx}" cy="{cy}" rx="{rx}" ry="{ry}" fill="{color}" opacity="{opacity}" filter="url(#soft)"/>'

def hatch(x, y, n=5, length=12, angle=-60, gap=4):
    a = math.radians(angle)
    return "".join(ink(d([(x+i*gap, y), (x+i*gap + math.cos(a)*length*(1-.1*i), y + math.sin(a)*length*(1-.1*i))]), 1, .6) for i in range(n))

def wisp(path, color, w=9):
    """A loose lock outside the outline. Draw it before the hair."""
    L, R = sides(curve(path), lambda u: w/2*(1-u) + .1)
    return f'<path fill="{color}" stroke="#000" stroke-width="2" d="{d(L + R[::-1])} Z"/>'

def lock(path, w, tones, seed=0, wave=4):
    """One lock of hair (or one fall of soft cloth) from root to tip: wavy, pointed, lit on the side of the light."""
    base, light, dark = tones; r = random.Random(seed); q = curve(path, 20); n = len(q); phase = r.uniform(0, 6)
    push = [wave*math.sin(phase + i/n*9)*min(1, i/n*3) for i in range(n)]; c = iter(push)
    L, R = sides(q, lambda u: next(c)); q = L
    L, R = sides(q, lambda u: w/2*min(1, .06+u*4)**.8*(1-max(0, u-.45)/.55)**.75 + .15); i = n//2
    lit, shade = (L, R) if (L[i][0]-R[i][0]) - (L[i][1]-R[i][1]) > 0 else (R, L)
    def band(a, b, t0, t1, k):                # a sickle along edge a
        i = int(n*t0); j = max(i+3, int(n*t1)); a, b = a[i:j], b[i:j]; m = len(a)-1
        return d(a + [(p[0]+(o[0]-p[0])*k*math.sin(math.pi*x/m)**.7, p[1]+(o[1]-p[1])*k*math.sin(math.pi*x/m)**.7) for x, (p, o) in enumerate(zip(a, b))][::-1]) + " Z"
    s = r.uniform(.3, .7); line = [(a[0]+(b[0]-a[0])*s, a[1]+(b[1]-a[1])*s) for a, b in zip(L, R)][int(n*.12):int(n*r.uniform(.5, .9))]
    return part(d(L + R[::-1]) + " Z", base, [(band(lit, shade, r.uniform(.08, .3), r.uniform(.62, .85), r.uniform(.5, .75)), light),
        (band(shade, lit, r.uniform(.2, .4), 1, r.uniform(.2, .36)), dark)], [ink(d(line), .8)] if w > 9 else [], .85)

def locks(a, b, n, w, tones, seed=1, wave=5, other={}):
    """n overlapping locks between two guide lines, the last one on top. other={index: tones} colours single locks."""
    r, A, B, out = random.Random(seed), curve(a, 24), curve(b, 24), ""; m = min(len(A), len(B))
    A, B = ([p[int(i*(len(p)-1)/(m-1))] for i in range(m)] for p in (A, B))
    for i in range(n):
        t = min(1, max(0, (i+.5+r.uniform(-.25, .25))/n))
        p = [(A[j][0]+(B[j][0]-A[j][0])*t, A[j][1]+(B[j][1]-A[j][1])*t) for j in range(int(m*r.uniform(.86, 1)))]
        out += lock(d(p), w*r.uniform(.8, 1.25), other.get(i, tones), seed*50+i, wave)
    return out

def layer(body, name):
    """Write one SVG layer and render it at the working size."""
    open(f"{name}.svg", "w").write('<svg xmlns="http://www.w3.org/2000/svg" width="580" height="620"><filter id="soft" x="-1" y="-1" width="3" height="3">'
        f'<feGaussianBlur stdDeviation="5"/></filter>{body}</svg>')
    subprocess.run(["rsvg-convert", "-z", str(S), f"{name}.svg", "-o", f"{name}.png"], check=True)
```

## The face

An adult face from the front, in position on the canvas. Start here, then make it a person: jaw, brows, nose, age lines, stubble, scar, glasses.

```python
def at(path, cx, cy, m=1):                    # place a small shape; m=-1 mirrors it
    return re.sub(r"(-?[\d.]+),(-?[\d.]+)", lambda q: f"{cx + m*float(q[1]):.1f},{cy + float(q[2]):.1f}", path)

def eye(cx, cy, m, iris=("#9a6a1c", "#e0ac42"), lid=("#6b3f35", "#a66a4f")):
    white, k = at("M-17,3 C-11,-6 5,-9 16,-2 C13,5 -2,9 -17,3 Z", cx, cy, m), f"eye{cx}"
    return (f'<path d="{at("M-21,2 C-16,-13 8,-18 22,-6 L16,-1 C6,-9 -10,-7 -20,3 Z", cx, cy, m)}" fill="{lid[0]}"/><path d="{at("M-14,-7 C-4,-14 8,-13 17,-7 C8,-11 -4,-11 -14,-7 Z", cx, cy, m)}" fill="{lid[1]}"/>'
        f'<clipPath id="{k}"><path d="{white}"/></clipPath><path d="{white}" fill="#efe9e4"/><g clip-path="url(#{k})"><path d="{at("M-18,-10 L18,-10 L18,-2 C6,-5 -8,-4 -18,5 Z", cx, cy, m)}" fill="#a19a9c"/>'
        f'<circle cx="{cx}" cy="{cy-1}" r="7.9" fill="{iris[0]}" stroke="#1a1208" stroke-width="1.3"/><path d="M{cx-5.5},{cy+1} A6,6 0 0 0 {cx+6},{cy} L{cx},{cy-1} Z" fill="{iris[1]}"/>'
        f'<circle cx="{cx}" cy="{cy-1}" r="3.3" fill="#0a0a12"/><circle cx="{cx+3.2}" cy="{cy-4.2}" r="1.7" fill="#fff"/></g>'
        + "".join(ink(at(p, cx, cy, m), *w) for p, *w in (("M-18,4 C-11,-7.5 6,-10.5 20,-3.5", 3, .3, .4), ("M-13,4.5 C-4,8.5 8,7.5 15,0", 1.1), ("M-16,-5 C-9,-14 6,-16 18,-8", 1),
            ("M-9,11 C-2,14 6,13 12,9", .8), ("M15,-4 C18,-6 21,-9 23,-12", 1.3), ("M11,-7 C14,-9 16,-11 17,-14", 1))))

def brow(cx, cy, m, dark="#2a2236", hair="#5a4d70"):
    s = f'<path d="{at("M-20,6 C-12,0 2,-8 14,-8 C20,-7 25,-3 28,3 C17,-3 4,-2 -19,12 Z", cx, cy, m)}" fill="{dark}"/>'
    return s + "".join(ink(at(f"M{x:.1f},{y:.1f} L{x+7:.1f},{y-6+k/4:.1f}", cx, cy, m), 1, .5, 0, hair if k % 4 == 1 else "#17121f")
                       for k in range(13) for x, y in [(-19+3.5*k, 11-13*math.sin(min(1, k/9.6)*math.pi/2) + max(0, k-9))])

def face(mid="#b87a4e", light="#dba06f", dark="#8a5738", spark="#f3c79a", lips=("#9a4d43", "#c27062", "#e59c88"), iris=("#9a6a1c", "#e0ac42")):
    out = part("M216,178 C204,170 200,186 204,200 C207,214 212,224 222,222 Z", mid, [("M209,184 C207,196 212,208 217,210 L219,190 Z", dark)], [ink("M208,184 C214,180 218,190 214,202", 1.1)], 1.2)
    out += part("M360,178 C372,170 376,186 372,200 C369,214 364,224 354,222 Z", light, [("M367,184 C369,196 364,208 359,210 L357,190 Z", mid)], [ink("M368,184 C362,180 358,190 362,202", 1.1)], 1.2)
    out += part("M217,150 C214,172 215,196 220,218 C223,232 232,246 246,262 C256,273 268,283 277,288 C284,291 293,291 300,288 C310,283 322,272 331,261 C344,246 353,232 356,218 C361,196 362,172 359,150 C356,110 330,92 288,92 C246,92 220,110 217,150 Z", mid, [
        ("M300,90 C296,118 310,138 305,152 C300,164 299,190 303,208 C305,216 312,222 316,230 C324,240 322,256 312,266 C304,274 306,284 298,296 H372 V90 Z", light),     # the lit half
        ("M256,122 C264,110 284,102 296,112 C300,124 301,138 303,147 C292,139 268,140 244,150 C246,140 250,130 256,122 Z", light),                                       # forehead
        ("M227,200 C236,193 250,195 262,202 C262,214 254,228 246,236 C236,226 229,214 227,200 Z", light),                                                               # shaded cheek
        ("M274,272 C281,265 297,264 303,271 C300,281 281,283 274,272 Z", light),                                                                                        # chin
        ("M300,158 C306,148 338,145 353,157 L350,176 C336,167 318,167 306,180 C300,176 298,166 300,158 Z", mid), ("M230,158 C240,148 264,150 276,160 C278,172 272,180 268,184 C256,168 240,168 228,176 Z", dark),
        ("M272,232 C280,238 296,238 304,232 L298,241 C292,244 284,244 279,241 Z", dark), ("M216,150 C222,196 226,232 262,276 L250,276 C226,250 212,220 212,150 Z", dark),
        glow(286, 196, 6, 20, light, .75), glow(290, 218, 6, 5, spark, .9), glow(341, 206, 12, 13, spark, .8), glow(330, 122, 14, 12, spark), glow(346, 240, 10, 16, mid, .8), glow(290, 279, 8, 4, spark, .6)],
        [ink("M272,217 C267,223 270,230 277,229 C282,234 292,234 297,229 C304,230 307,223 302,217", 1.3), ink("M273,228 C276,225 280,226 282,229", 2.4), ink("M301,228 C298,225 294,226 292,229", 2.4),
         ink("M279,268 C284,271 292,271 297,268", 1.4), ink("M280,160 C276,172 277,184 280,192", 1), ink("M300,162 C302,168 302,172 300,178", .9), 
         ink("M245,190 C252,194 260,194 266,191", .8), ink("M312,191 C320,194 328,194 334,190", .8)], 1.5)
    out += eye(253, 176, -1, iris) + eye(323, 176, 1, iris) + brow(252, 157, -1) + brow(324, 157, 1)
    return out + (f'<path d="M261,251 C270,246 280,242 288,245.5 C296,242 305,246 315,251 C305,262 296,267 288,267 C280,267 271,262 261,251 Z" fill="{lips[0]}"/>'
        f'<path d="M269,254 C280,255 298,255 309,253 C303,262 295,266 288,266 C281,265 274,261 269,254 Z" fill="{lips[1]}"/><path d="M289,258 C296,257 303,256 305,256 C301,261 296,263 291,262 Z" fill="{lips[2]}"/>'
        + ink("M258,250 C270,253 280,254.5 288,252.5 C296,254.5 305,253 319,248.5", 2.2, .2, .3) + ink("M262,250 C271,245 281,242 288,245.5 C295,242 304,245 314,250", .9) + ink("M275,265 C284,269.5 294,268.5 301,264", 1.3))

def neck(mid="#b87a4e", light="#dba06f", dark="#8a5738"):
    return part("M250,250 C252,292 248,318 218,344 L288,400 L362,344 C332,322 326,296 328,250 Z", mid, [("M318,262 L364,346 L306,366 C316,330 314,306 306,296 Z", light), ("M244,250 H332 V284 C322,306 274,314 248,290 Z", dark)],
        [ink("M262,304 C266,326 274,342 284,356", 1.4), ink("M318,300 C314,322 306,338 294,352", 1.2), ink("M284,356 C288,362 292,360 295,354", 1.2)])
```

- **Man:** jaw wider, corners near (232,256) and (346,256), chin 34 px wide; thicker brows 4 px lower; mouth flatter, one lip tone, no light on it. Stubble is 60-100 hairs of 3-4 px in a dark skin tone.
- **Older:** lines from nose to mouth corner, two under each eye, two across the forehead, hollow cheeks in the dark tone.
- **Turned head:** move the features 8-14 px toward the far side, make the far eye 20% narrower, hide the far ear, and let the nose overlap the far cheek.

## Hair

Hair is **overlapping locks that all start at the parting or crown**, follow the skull and end in points at different heights. Build it from back to front: dark back mass, roots above the forehead, one mass per side, fringe. Each mass is a plain `part` with `locks` over it, so no gap shows. Every lock has its own light and dark side and one pen line. Short hair uses the same calls with shorter guide lines; tied-up hair runs from the hairline to the knot.

```python
HAIR, DEEP, SILVER = ("#463c5c", "#7a6c99", "#211b30"), ("#2b2438", "#4a4163", "#15111e"), ("#a6a2ae", "#eceaee", "#6a6776")

def wisps():
    return "".join(wisp(w, HAIR[0]) for w in ("M316,48 C340,24 368,18 392,28", "M390,112 C408,126 422,128 438,122", "M394,206 C408,224 420,228 436,224", "M180,236 C166,250 152,254 138,250", "M390,274 C398,300 412,306 426,302"))

def hair_back():
    return (part("M222,110 C190,160 180,220 186,300 C206,322 232,326 250,320 V120 Z M356,110 C390,160 398,220 392,296 C372,318 346,326 326,320 V120 Z", DEEP[2])
        + locks("M230,130 C190,170 190,240 176,306", "M250,140 C232,190 238,250 250,326", 5, 32, DEEP, 3) + locks("M350,130 C392,170 388,240 404,300", "M330,140 C344,190 340,250 326,326", 5, 32, DEEP, 4))

def hair():
    return (part("M216,150 C214,104 246,78 290,78 C336,78 362,104 360,150 C352,122 334,106 312,98 C300,94 290,96 282,102 C254,112 232,126 216,150 Z", HAIR[2], edge=.8)      # roots above the forehead
        + part("M312,44 C356,24 398,64 396,124 C400,160 396,190 388,214 C366,180 366,130 340,100 C326,86 312,84 300,92 Z", HAIR[0], edge=1)                                   # right mass
        + locks("M310,46 C372,18 410,88 398,144 C392,194 412,232 398,286", "M306,74 C344,82 356,116 364,150 C368,190 376,220 366,268", 6, 36, HAIR, 11)
        + part("M316,44 C248,12 186,62 186,130 C184,150 186,168 194,200 C216,170 226,132 256,108 C276,94 296,92 308,96 Z", HAIR[0], edge=1)                                   # left mass
        + locks("M314,46 C232,8 176,74 184,146 C188,196 166,236 172,296", "M312,76 C268,84 228,116 224,158 C220,196 206,230 216,276", 7, 38, HAIR, 12, other={5: SILVER})
        + lock("M316,50 C276,58 246,90 238,124 C234,150 226,176 204,200", 30, HAIR, 21) + lock("M316,52 C284,66 258,94 250,124 C244,150 236,166 220,182", 20, SILVER, 5)      # fringe, parted
        + lock("M308,52 C336,62 356,92 358,124 C360,150 370,166 378,186", 26, HAIR, 8) + lock("M310,58 C324,74 318,94 328,110 C338,124 334,138 346,152", 9, HAIR, 9))
```

## Put it together

Order, from back to front: loose locks, back hair, neck, body, trim, head, raised arm, object, and the thumb once more where it crosses the object. The black outline goes round everything at the end.

```python
def trim():                                   # what lies on the clothes: collar, scarf, stitching, buttons, rivets
    m, l, k = "#a9a394", "#e6e0d0", "#6a655a"; stud = lambda x, y, r, c: f'<circle cx="{x}" cy="{y}" r="{r}" fill="{c}" stroke="#000" stroke-width="1.2"/>'
    out = "".join(lock(p, 34, (m, l, k), s, 3) for p, s in (("M322,352 C306,390 302,420 300,452", 1), ("M330,352 C346,390 350,420 350,446", 2), ("M326,352 C322,392 328,430 324,470", 3)))
    out += part("M268,312 C280,338 300,346 326,346 C352,346 374,336 388,308 L392,334 C380,360 352,370 326,370 C300,370 274,362 264,340 Z", m, [("M330,346 C352,346 374,336 388,308 L392,334 C382,354 358,366 338,369 C342,360 338,352 330,346 Z", l),
        ("M268,312 C276,332 290,342 304,345 L300,367 C284,364 270,354 264,340 Z", k)], [ink("M270,324 C288,350 366,350 388,320", 1.1), ink("M276,346 C296,360 354,360 382,342", .9)])
    out += stud(327, 361, 14, "#c99a3f") + stud(327, 361, 8.5, "#1d5560") + '<circle cx="330" cy="357.5" r="2" fill="#d6f3f5"/>'
    for p in ("M214,356 L206,428 L246,447 L233,473 L288,588", "M436,356 L446,426 L403,447 L417,473 L362,588", "M458,312 C500,318 540,348 556,414", "M470,380 L538,418 L562,418", "M490,406 L498,436 L546,466"): out += ink(p, 1.1, .6, .6)
    for p in ("M492,330 L504,344", "M520,360 L538,372", "M512,352 L518,366", "M530,392 L546,396", "M510,440 L522,446"): out += ink(p, 1.3)                         # scratches in the metal
    out += "".join(stud(326+i, 512+44*i, 6.5, "#a9792c") for i in range(3)) + "".join(stud(x, y, 3, "#d9ac4c") for x, y in ((470, 374), (498, 388), (526, 402), (506, 432), (536, 450)))
    return out + hatch(404, 520, 6, 14, -65)

def king(x, y, angle):                        # the object in the hand, drawn upright round 0,0
    b, l, k = "#8a6424", "#d9ac4c", "#4f3810"; p = lambda o, light, dark="", lines=(): part(o, b, [(light, l)] + ([(dark, k)] if dark else []), lines, 1.2)
    return (f'<g transform="translate({x:.0f} {y:.0f}) rotate({angle})">' + p("M-3,-104 H3 V-97 H9 V-91 H3 V-82 H-3 V-91 H-9 V-97 H-3 Z", "M0,-104 H3 V-97 H9 V-94 H0 Z")
        + p("M-14,-72 C-12,-80 -6,-84 0,-84 C6,-84 12,-80 14,-72 L9,-48 H-9 Z", "M0,-84 C6,-84 12,-80 14,-72 L9,-48 H2 C5,-60 4,-74 0,-84 Z", "M-14,-72 L-9,-48 H-5 C-8,-60 -9,-70 -8,-80 Z", [ink("M-14,-72 C-6,-68 6,-68 14,-72", 1)])
        + p("M-13,-48 H13 C16,-46 16,-42 13,-41 H-13 C-16,-42 -16,-46 -13,-48 Z", "M2,-48 H13 C16,-46 16,-44 14,-43 H2 Z") + p("M-9,-41 H9 L11,-36 H-11 Z", "M2,-41 H9 L11,-36 H2 Z")
        + p("M-8,-36 H8 C8,-8 12,10 19,24 H-19 C-12,10 -8,-8 -8,-36 Z", "M1,-36 H8 C8,-8 12,10 19,24 H6 C3,6 1,-14 1,-36 Z", "M-8,-36 H-5 C-5,-8 -9,10 -14,24 H-19 C-12,10 -8,-8 -8,-36 Z")
        + p("M-19,24 H19 C24,26 24,32 21,34 H-21 C-24,32 -24,26 -19,24 Z", "M4,24 H19 C24,26 24,29 22,31 H4 Z")
        + p("M-21,34 H21 C27,38 28,46 25,50 C12,55 -12,55 -25,50 C-28,46 -27,38 -21,34 Z", "M6,34 H21 C27,38 28,44 26,48 C20,51 12,52 8,52 Z", "M-21,34 L-12,34 C-16,40 -16,48 -14,53 L-25,50 C-28,46 -27,38 -21,34 Z") + "</g>")

scene, grip = body()
head = lambda svg: f'<g transform="translate(38 4) rotate(-4 288 300)">{svg}</g>'                  # tilt the head here
slim = lambda svg: f'<g transform="translate(20 0) scale(.93 1)">{svg}</g>'                        # hair volume
layer(head(slim(wisps())), "0-wisps"); layer(head(slim(hair_back())), "1-back"); layer(f'<g transform="translate(38 2)">{neck()}</g>', "2-neck"); layer(trim(), "3-trim")
layer(head(face() + slim(hair())), "4-head"); layer(king(grip[0]+8, grip[1]-4, 8), "5-object")
png = lambda name: Image.open(f"{name}.png").convert("RGBA")

art = Image.new("RGBA", (W*S, H*S))
for im in (png("1-back"), png("2-neck"), scene.full, png("3-trim"), png("4-head"), outline(scene.layer("sleeve", "cuff", "linen", "palm", "little", "ring", "middle", "index", "thumb"), 1.6), outline(png("5-object"), 1.2)):
    art.alpha_composite(im)
thumb = scene.layer("thumb"); rim = outline(thumb, 1.6)                                           # the thumb closes over the object
rim.putalpha(ImageChops.multiply(rim.getchannel("A"), png("5-object").getchannel("A"))); art.alpha_composite(rim); art.alpha_composite(thumb)
full = png("0-wisps"); full.alpha_composite(outline(art)); large = full.resize((W, H), Image.LANCZOS); large.save("Teller.png")

tiny = Image.new("RGBA", large.size, "#000"); tiny.alpha_composite(large)
tiny.crop((258, 142, 386, 279)).convert("RGB").resize((116, 124), Image.LANCZOS).save("TellerTiny.png")      # the face fills it
```

The small portrait is cut from just above the brows to just below the mouth. Move the box when you move the head.

## Check it

Look at the large portrait at full size on `#2a2b2c`, the colour of the window, then at 3x, and at the small one at 116 px. Put it next to a vanilla portrait.

- **Follow each arm with your finger from shoulder to fingertips.** Is every joint where it should be, and is the hand as long as the face?
- Are all edges between tones smooth, also at 3x? Is there a light oval that does not follow the form, or a smudge on the skin?
- Are there lines of even width, or large areas without a fold, seam or line? Vanilla has no empty area larger than about 60 px.
- Does the thumb close over the object, and do the fingers reach it?
- Does the pose say something, and can you name the object in the hand?
- Is the figure cut off by the bottom edge, not by the sides? Does the small portrait show both eyes and the mouth?

A finished portrait takes five or more passes. If it still looks plain next to vanilla, say so and suggest an illustrator; do not present a weak portrait as finished.
