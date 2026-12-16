# Storyteller Figure

Body, arms, hands and clothes for a storyteller portrait. Read [storyteller-art.md](./storyteller-art.md) first; it has the rules, the colours and the rest of the script.

A part is a set of round limbs in space that melt together. The renderer finds their surface, lights it from the upper right in clean tones, throws shadows from one part onto the next, and draws pen lines at the contours and in the folds. You place joints; it keeps the anatomy and the light right.

## The renderer

Copy it unchanged. It needs `numpy` and `Pillow`.

```python
import math
import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

W, H, S = 580, 620, 3                         # canvas, and how many pixels are computed per canvas pixel
CM = 11                                       # one centimetre of the person in canvas px
V = lambda x, y, z=0: np.array([x, y, z], float)          # x right, y down, z towards the viewer
unit = lambda v: v / np.linalg.norm(v)
LIGHT = unit(V(.55, -.62, .62))
rgb = lambda h: np.array([int(h[i:i+2], 16) for i in (1, 3, 5)], float)

def blur(a, r):
    n = max(1, int(r*S)); k = 2*n + 1
    for _ in range(3):
        for ax in (0, 1):
            c = np.cumsum(np.pad(a, [(n+1, n) if i == ax else (0, 0) for i in (0, 1)], mode="edge"), axis=ax)
            a = (np.take(c, range(k, c.shape[ax]), ax) - np.take(c, range(c.shape[ax]-k), ax)) / k
    return a

def creases(x, y, z, radius, count, direction, span, depth=8, seed=0.):
    """Folds that fan out from a point of tension: armpit, elbow, knot. Angles in degrees, 0 = right, 90 = down."""
    return dict(c=V(x, y, z), r=radius, n=count, a=math.radians(direction), span=math.radians(span), d=depth, s=seed)

def fan(p, f):
    q = p - f["c"]; r = np.hypot(q[..., 0], q[..., 1]) + 1e-6; u = r / f["r"]
    t = (np.arctan2(q[..., 1], q[..., 0]) - f["a"] + np.pi) % (2*np.pi) - np.pi
    strength = u**1.2 * np.exp(1 - u**1.6) * np.clip(1.15 - np.abs(t)/f["span"], 0, 1)**.5 * np.exp(-(q[..., 2]/(f["r"]*1.6))**2)
    return np.abs(np.sin(f["n"]*t + .55*np.sin(u*4.1 + f["s"]) + .4*np.sin(2.3*t + f["s"]*2) + f["s"])), strength, r

def inside(*polygons):
    """Cut a part to a pattern, such as the open front of a coat or a lapel."""
    im = Image.new("L", (W*S, H*S), 0)
    for p in polygons: ImageDraw.Draw(im).polygon([(x*S, y*S) for x, y in p], fill=255)
    a = np.asarray(im) > 0
    return lambda q: a[np.clip((q[:, 1]*S).astype(int), 0, H*S-1), np.clip((q[:, 0]*S).astype(int), 0, W*S-1)]

class Scene:
    def __init__(s):
        s.z, s.id = np.full((H*S, W*S), -1e4), np.zeros((H*S, W*S), int)
        s.n, s.ink, s.parts = np.zeros((H*S, W*S, 3)), np.zeros((H*S, W*S)), [None]

    @staticmethod
    def distance(p, limbs, blend, folds):
        total = 0
        for a, b, ra, rb in limbs:
            ab, pa = b-a, p-a; h = np.clip(pa@ab / max(ab@ab, 1e-9), 0, 1)
            total = total + np.exp(np.clip(-(np.linalg.norm(pa - h[..., None]*ab, axis=-1) - ra - (rb-ra)*h)/blend, -60, 60))
        d = -blend*np.log(total + 1e-30)
        for f in folds:
            g, k, _ = fan(p, f); d = d + f["d"]*k*(1-g)**1.6
        return d

    def add(s, colors, limbs, blend=6, folds=(), cut=None, group=None):
        """One part. limbs: (start, end, radius at start, radius at end), melted together over `blend` px.
        colors: middle, light, dark, spark or None, and the three brightness steps between them."""
        lo = np.min([np.minimum(a-ra, b-rb) for a, b, ra, rb in limbs], 0) - blend*2
        hi = np.max([np.maximum(a+ra, b+rb) for a, b, ra, rb in limbs], 0) + blend*2
        x0, x1, y0, y1 = max(0, int(lo[0]*S)), min(W*S, int(hi[0]*S)+1), max(0, int(lo[1]*S)), min(H*S, int(hi[1]*S)+1)
        if x1 <= x0 or y1 <= y0: return
        X, Y = np.meshgrid((np.arange(x0, x1)+.5)/S, (np.arange(y0, y1)+.5)/S)
        p = np.stack([X.ravel(), Y.ravel(), np.full(X.size, hi[2])], -1); live, hit = np.arange(len(p)), np.zeros(len(p), bool)
        for _ in range(260):                   # walk from the viewer into the picture until the surface is met
            if not len(live): break
            d = s.distance(p[live], limbs, blend, folds); hit[live[d < .15]] = True
            p[live, 2] -= np.maximum(d, .1)*.85; live = live[(d >= .15) & (p[live, 2] > lo[2])]
        i = np.where(hit)[0]
        if cut: i = i[cut(p[i])]
        q, yy, xx = p[i], y0 + i//(x1-x0), x0 + i % (x1-x0); f = q[:, 2] > s.z[yy, xx]; q, yy, xx = q[f], yy[f], xx[f]
        n = np.stack([s.distance(q+e, limbs, blend, folds) - s.distance(q-e, limbs, blend, folds) for e in np.eye(3)*.6], -1)
        s.parts.append((colors, group or f"part{len(s.parts)}")); s.z[yy, xx] = q[:, 2]; s.id[yy, xx] = len(s.parts)-1
        s.n[yy, xx] = n / (np.linalg.norm(n, axis=-1, keepdims=True) + 1e-9); ink = np.zeros(len(q))
        for f in folds:
            g, k, r = fan(q, f); ink = np.maximum(ink, np.clip((np.clip(k-.45, 0, 1)*1.6 - g*r/f["n"])*2 + .3*(k > .6), 0, 1)*(k > .45))
        s.ink[yy, xx] = ink

    def render(s):
        lam, shade = s.n @ LIGHT, np.zeros(s.z.shape)
        for step in range(3, 130, 3):         # shadows that one part throws on another
            dx, dy, dz = LIGHT*step; sx, sy = round(dx*S), -round(dy*S); far = np.full_like(s.z, -1e4)
            far[sy:, :W*S-sx] = s.z[:H*S-sy, sx:]; d = far - s.z - dz; shade = np.maximum(shade, (d > 4) & (d < 130))
        shade, out = blur(shade, 1), np.zeros(s.n.shape); cut = lambda v, t: np.clip((v-t)/.02 + .5, 0, 1)[:, None]
        for i, part in enumerate(s.parts[1:], 1):
            m = s.id == i
            if not m.any(): continue
            yy, xx = np.where(m); box = (slice(max(0, yy.min()-12), yy.max()+13), slice(max(0, xx.min()-12), xx.max()+13)); mb = m[box]
            v = (blur(np.where(mb, lam[box], 0), 1.5) / np.maximum(blur(mb*1., 1.5), 1e-3))[mb]      # keeps every edge between tones smooth
            mid, light, dark, spark, (t0, t1, t2) = part[0]; lit = 1 - np.clip((shade[m]-.5)*3 + .5, 0, 1)[:, None]
            c = rgb(mid) + (rgb(light)-rgb(mid))*cut(v, t1)*lit; c += (rgb(dark)-c)*np.maximum(1-cut(v, t0), 1-lit)
            if spark: c += (rgb(spark)-c)*cut(v, t2)*lit
            out[m] = c*(.86 + .22*np.clip(v, -.2, 1)[:, None])
        names = [p and p[1] for p in s.parts]; same = np.array([names.index(g) for g in names])[s.id]; edge = np.zeros(s.z.shape)
        for ax in (0, 1):                     # pen lines: where two groups meet, and where depth jumps
            e = (np.diff(same, axis=ax) != 0) | (np.abs(np.diff(s.z, axis=ax)) > 5); pad = lambda *w: np.pad(e, [w if k == ax else (0, 0) for k in (0, 1)])
            edge = np.maximum(edge, pad(0, 1) | pad(1, 0))
        r = np.random.default_rng(8).random((9, 8)); wave = np.asarray(Image.fromarray((r*255).astype("uint8")).resize((W*S, H*S), Image.BICUBIC), float)/255 - .5
        line = np.clip((blur(edge, 1)*S/2 - .2 - wave*.14)*5, 0, 1)                # the pen presses harder in some places
        s.full = Image.fromarray(np.dstack([out*(1-np.maximum(line, s.ink)[..., None]), (s.id > 0)*255]).clip(0, 255).astype("uint8"), "RGBA")
        return s.full

    def layer(s, *groups):
        """Only these groups, to lay them over the head or an object."""
        m = np.isin(s.id, [i for i, p in enumerate(s.parts) if p and p[1] in groups]); im = s.full.copy()
        im.putalpha(ImageChops.darker(Image.fromarray((m*255).astype("uint8")).filter(ImageFilter.MaxFilter(3)), s.full.getchannel("A"))); return im

def outline(im, r=3):
    a = im.getchannel("A").filter(ImageFilter.GaussianBlur(r*S/2)).point(lambda v: min(255, max(0, (v-14)*5)))
    b = Image.new("RGBA", im.size, (0, 0, 0, 255)); b.putalpha(a); b.alpha_composite(im); return b

def bend(a, b, l1, l2, towards):
    """The joint between a and b: elbow or knuckle, for two bones of length l1 and l2."""
    x = b-a; D = min(np.linalg.norm(x), l1+l2-.01); x = unit(x); h = (l1*l1 - l2*l2 + D*D)/(2*D)
    p = towards-a; return a + x*h + unit(p - x*(p@x))*math.sqrt(max(l1*l1-h*h, 0))

def hand(wrist, up, palm, curl, spread=(-2, 0, -5, -12), pinch=True, side=1):
    """Hand with real proportions, 19 cm long. up: from wrist to knuckles. palm: where the palm faces.
    curl: three joint angles for index, middle, ring, little finger, 0 = straight. side=-1 puts the thumb on the other side.
    Returns the parts and the point between thumb and fingertips."""
    U = unit(up); N = unit(palm - U*(palm@U)); X = np.cross(U, N)*side
    at = lambda s, u, n: wrist + (X*s + U*u + N*n)*CM
    limb = lambda a, b, ra, rb: (a, b, ra*CM, rb*CM); out, tips = {}, []
    roots, bones = ((2.7, 9), (.75, 9.5), (-1.2, 9), (-3, 8)), ((4.4, 2.7, 2.2), (4.9, 3.1, 2.3), (4.5, 2.9, 2.3), (3.5, 2.1, 2))
    for name, (s, u), bone, r, angles, sp in zip(("index", "middle", "ring", "little"), roots, bones, (.98, 1.02, .96, .84), curl, spread):
        p, t, sp = [at(s, u, 0)], 0, math.radians(sp)
        for l, a in zip(bone, angles):
            t += math.radians(a); p.append(p[-1] + unit(U*math.cos(t)*math.cos(sp) + N*math.sin(t) + X*math.sin(sp)*abs(math.cos(t)))*l*CM)
        out[name] = [limb(p[0], p[1], r*1.05, r*.92), limb(p[1], p[2], r*.95, r*.84), limb(p[2], p[3], r*.85, r*.7)]; tips.append(p[3])
    knuckle, joint, tip = at(4.1, 5.2, 2.6), at(5.3, 8, 2.2), at(5.3, 10.6, 2.6)
    if pinch:
        tip = (tips[0]+tips[1])/2 + (N-U)*1.2*CM; tip = knuckle + unit(tip-knuckle)*min(np.linalg.norm(tip-knuckle), 6.3*CM)
        joint = bend(knuckle, tip, 3.6*CM, 3*CM, knuckle + X*9*CM + U*8*CM)
    out["thumb"] = [limb(knuckle, joint, 1.12, 1), limb(joint, tip, 1, .78)]
    out["palm"] = [limb(at(*a), at(*b), ra, rb) for a, b, ra, rb in (((.9, 1, 0), (2.5, 8.4, 0), 1.75, 1.25), ((0, 1, 0), (.7, 8.8, 0), 1.75, 1.25),
        ((-.8, 1, 0), (-1.1, 8.4, 0), 1.7, 1.2), ((-1.4, 1.2, 0), (-2.8, 7.4, 0), 1.6, 1.1), ((-1.9, 2.2, .6), (-2.5, 5.6, .5), 1.2, 1),
        ((-.9, -1.6, 0), (-.9, 1, 0), 1.8, 1.75), ((.9, -1.6, 0), (.9, 1, 0), 1.8, 1.75))] + [limb(at(1.8, 1.8, .9), knuckle, 1.7, 1.15)]
    return out, tip
```

## The body

This is the part to rewrite for your own character. x goes right, y goes down, both in canvas pixels, and z comes towards the viewer. Colours are middle, light, dark, spark or `None`, and the three brightness steps between them.

```python
SKIN  = ("#8a5738", "#c08357", "#5b3522", "#e3ad7c", (.10, .50, .93))
COAT  = ("#5a2836", "#8f4350", "#32131e", "#b5646e", (.10, .50, .97))
LAPEL = ("#332e45", "#565072", "#1a1626", None, (.10, .52, .94))
SHIRT = ("#8f8b80", "#d9d3c2", "#58554f", None, (.10, .50, .95))
BRASS = ("#8a6424", "#c99a3f", "#4f3810", "#f2d27e", (.42, .80, .955))

def body():
    s = Scene()
    shoulder, elbow, wrist = V(166, 398, -12), V(64, 584, 80), V(176, 424, 150)      # the raised arm: all three are on the canvas
    far_shoulder, far_elbow = V(486, 398, -30), V(530, 690, 20)
    trunk = lambda g: [(V(200, 402, -30), V(452, 398, -45), 62+g, 62+g), (V(255, 440), V(402, 436, -10), 84+g, 84+g), (V(325, 450, -20), V(325, 720, -20), 108+g, 100+g)]
    s.add(SHIRT, trunk(0), 14, [creases(322, 360, 80, 90, 7, 90, 50, 4, .4)], inside([(0, 342), (580, 342), (580, 640), (0, 640)]))
    s.add(COAT, trunk(12), 14, [creases(206, 470, 60, 95, 5, 40, 90, 9, .6), creases(468, 455, 50, 105, 5, 140, 90, 9, 1.3)],
          inside([(0, 0), (268, 330), (300, 470), (292, 640), (0, 640)], [(580, 0), (378, 330), (352, 470), (368, 640), (580, 640)]))
    s.add(LAPEL, trunk(21), 14, [creases(250, 440, 90, 70, 3, 60, 90, 3, .6)],
          inside([(250, 300), (206, 352), (196, 432), (236, 450), (222, 474), (292, 610), (304, 476)], [(396, 300), (444, 350), (456, 430), (414, 450), (428, 474), (358, 610), (348, 476)]))
    s.add(COAT, [(far_shoulder, far_elbow, 58, 50)], 8, [creases(462, 462, 20, 120, 3.2, 55, 70, 9, .9), creases(478, 640, 50, 95, 2.6, -40, 70, 7, .3)])
    s.add(BRASS, [(V(432, 384, -25), far_shoulder, 74, 66), (far_shoulder, V(500, 452, -20), 66, 62)], 12, cut=inside([(448, 300), (580, 300), (580, 470), (546, 474), (500, 446), (462, 424), (440, 372)]))
    s.add(BRASS, [(V(452, 384, -25), far_shoulder, 80, 72), (far_shoulder, V(494, 424, -22), 72, 69)], 12, cut=inside([(462, 300), (580, 300), (580, 420), (540, 424), (500, 402), (468, 386)]))
    along = unit(wrist-elbow); cuff = elbow + (wrist-elbow)*.8
    s.add(COAT, [(shoulder, elbow, 56, 46), (V(190, 400, -20), shoulder, 58, 58)], 10, [creases(208, 450, 40, 105, 4, 140, 80, 9, .2)])
    s.add(COAT, [(elbow, cuff, 46, 40)], 10, [creases(128, 590, 130, 95, 3.4, -150, 75, 9, .5)], group="sleeve")
    s.add(LAPEL, [(cuff-along*16, cuff+along*12, 42, 46)], 4, group="cuff")
    s.add(SHIRT, [(cuff+along*12, cuff+along*26, 35, 34)], 4, group="linen")
    fingers, grip = hand(wrist, V(-.1, -1, .1), V(.77, 0, .64), ((52, 56, 26), (60, 54, 28), (34, 46, 28), (14, 34, 22)))
    s.add(SKIN, fingers["palm"], 7, group="palm")
    for f in ("little", "ring", "middle", "index"): s.add(SKIN, fingers[f], 2.5, group=f)
    s.add(SKIN, fingers["thumb"], 3, group="thumb")
    s.render(); return s, grip
```

## Working with it

- **Place shoulder, elbow and wrist first** and check them as dots on the canvas. Upper arm and forearm are 200-250 px long each, measured in all three directions. If one looks shorter on the canvas, it must come towards the viewer: raise z along it.
- **`bend(a, b, l1, l2, towards)`** finds the elbow when you know only shoulder and wrist.
- **Hand:** `up` points from wrist to knuckles, `palm` where the palm faces. The joint angles are for index, middle, ring and little finger.

  | Gesture | `curl` | Other |
  | --- | --- | --- |
  | Hold something between thumb and fingers | `((52,56,26), (60,54,28), (34,46,28), (14,34,22))` | `pinch=True` |
  | Fist | `((80,95,50),) * 4` | `pinch=True` |
  | Open, offering | `((12,18,10), (8,14,10), (12,18,12), (18,24,14))` | `pinch=False`, palm turned up and to the viewer |
  | Pointing | `((4,6,4), (75,90,45), (80,90,45), (80,90,45))` | `pinch=False` |

  If the thumb is on the wrong side, use `side=-1`.
- **Clothes** are the same limbs 8-20 px thicker, cut to a pattern with `inside`: shirt, then coat, then lapel, each a little larger than the last. Skin below a short sleeve is a limb that goes on past the cuff.
- **Folds** start where cloth is pulled or pressed: armpit, inside of the elbow, belt, knot. Use one or two `creases` per part, each with its own count, span and seed. Folds everywhere look like crumpled paper.
- **Metal** has high steps (`.42, .80, .955`) so that it is mostly dark with a sharp light. Cloth has low ones. Matte parts have no spark.
- **`group`:** parts of one group get no pen line between them, and `layer()` can draw a group over the head. Give every finger its own group.
- **Both hands:** call `hand` twice, the second with `side=-1`, and name the groups apart.
