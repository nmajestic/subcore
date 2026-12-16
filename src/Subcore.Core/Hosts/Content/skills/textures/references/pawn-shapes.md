# Pawn Shapes

Exact outlines of the vanilla mannequins, so a new garment, hat or hairstyle fits the body under it. All are on a 128x128 canvas. Each path is the **coloured area**; the 3 px outline goes outside it.

Use them in two ways: as the base a garment grows from, and as the stand-in body and head on a proof sheet. Do not ship them as they are.

## Bodies

`_north` uses the `_south` path.

| Body | Facing | Path |
| --- | --- | --- |
| Male | south | `M64.2,46.8 C85,46.9 90.4,54.1 84.8,74.5 C82.6,82.2 80.8,87.8 79.4,95.8 C77.7,105.7 70.6,104.6 62.3,104.5 C52.4,104.4 49.3,104.2 47.9,93.9 C46.8,86 44.4,80 42.5,72.6 C37.1,51.7 44.7,46.8 64.2,46.8 Z` |
| Male | east | `M48.1,99.1 C47.3,92.9 48.6,88.5 48.3,82.3 C48.1,76.5 47.1,71.2 46.2,65.5 C43.8,49.4 48.9,44.9 64.9,46.1 C78.8,47.1 85.3,55.3 82.3,69 C81,74.9 77.9,79.2 75.6,84.6 C73.1,90.4 72.4,95.9 70.1,101.6 C61.7,105.4 55.4,104.7 48.1,99.1 Z` |
| Female | south | `M54.7,43.9 C62,40.6 65.2,40.8 72.8,43.4 C74.9,47.4 79.1,57.5 79.8,62 C81.3,71.4 73.2,72 80,81.8 C84.3,88 87.3,92.6 82.7,100.1 C78.9,106.2 71.9,109.6 64.9,109.8 C50.1,110.3 36.8,97.5 46.9,83.2 C55.3,71.3 47.6,73.9 48,63.8 C48.2,59.5 52.9,48.2 54.7,43.9 Z` |
| Female | east | `M58,109.7 C39.1,109.1 34,92.9 45.5,78.8 C54,68.4 48.8,68.7 50.4,58.4 C51.3,52.6 58.2,42 64.7,42.2 C73.4,42.3 73.2,52.2 74.9,58.3 C75.7,61.2 78.1,66 78.1,68.8 C78,74.3 74.5,73.7 72.5,77.6 C69.6,83.3 76.3,90.5 74.6,98 C72.8,105.5 65.5,110 58,109.7 Z` |
| Thin | south | `M57.1,103.2 C52.3,92.6 51.8,58.9 56.9,48.5 C74.2,40.9 74,55.4 74,68.1 C74,78.7 74.7,94.1 70.2,103.4 C63.4,105.8 63.9,105.8 57.1,103.2 Z` |
| Thin | east | `M58.9,103.5 C51.9,104.1 52.9,104.3 46.9,100.7 C44.7,88.7 52.6,58.2 60.2,48.5 C67.5,47.1 66.9,46.8 72.7,51.5 C75,62.9 66.1,94.5 58.9,103.5 Z` |
| Fat | south | `M63.1,110 C42.7,110 22.2,103.6 26.4,78.4 C27.1,74.3 34.4,55.5 36.8,52.5 C43.3,44.4 52.2,41.3 62.4,41.2 C72.5,41.1 80.7,43.8 87.6,51.3 C91,55 98,72.6 99,77.8 C103.7,102.8 83.6,110 63.1,110 Z` |
| Fat | east | `M67.3,111.6 C46,111.5 25.3,106.9 25.9,81.1 C26.3,60.8 41.5,41 62.9,41.2 C71.3,41.3 80.7,44.5 86.5,50.8 C94,59 91.4,67.1 93.5,76.4 C96,87 99.1,91.6 91.4,101.9 C85.4,110 76.7,111.6 67.3,111.6 Z` |
| Hulk | south | `M63.6,123.2 C47,123.1 48.9,117.7 44.2,105.1 C40.6,95.3 34.3,86.4 30.9,77.1 C23.2,55.8 43,35.2 63.9,35.2 C84.3,35.2 104.7,54.6 96.1,76 C92.2,85.6 86.5,94 83.1,104.2 C78.6,117.1 80.4,123.2 63.6,123.2 Z` |
| Hulk | east | `M52.4,121.8 C19.9,121.8 32.9,103.6 35.4,82.3 C37.6,63.5 33.4,39.2 59.8,39 C81.1,38.9 97.7,57.6 89.2,78.7 C85.6,87.7 78.5,95.7 73.3,104.1 C66.6,115.1 67.8,121.8 52.4,121.8 Z` |
| Child | south | `M64,90.6 C51.5,90.7 52.6,77.5 52.4,68.9 C52.1,59.6 50.5,46.8 64,46.7 C77,46.7 76,58.6 75.7,67.8 C75.4,76.5 76.8,90.6 64,90.6 Z` |
| Child | east | `M62.4,90.6 C48.3,91 49,79.5 51.4,69.6 C53.2,61.9 55.1,46.8 65,46.6 C78.9,46.3 79.1,57.1 76.8,67.3 C74.8,76.1 73.7,90.3 62.4,90.6 Z` |

## Heads

The canvas of the head layer. On the proof, draw it 29 px higher than the body, plus the `_east` shift from [pawn-style.md](./pawn-style.md). Eyes: black 3x2.5 px ellipses at (54,71) and (74,71) in `_south`, (78,70) in `_east`.

| Head | Facing | Path |
| --- | --- | --- |
| Male | south | `M64.2,86 C41.9,86.2 32.5,42.4 63.8,42.2 C95.5,42 86.2,85.8 64.2,86 Z` |
| Male | east | `M69.4,85.2 C35.4,85.2 33.1,42.2 63.3,42.5 C74.8,42.7 85.5,50 85.6,62.3 C85.7,75.6 84.6,85.1 69.4,85.2 Z` |
| Female | south | `M64.1,85.4 C43.9,85.6 32.6,42.3 63.9,42.2 C95.4,42.1 84.3,85.3 64.1,85.4 Z` |
| Female | east | `M69,85.1 C59.4,84.8 44.6,74.7 44,64.2 C43.2,50.4 51.8,42.3 65.4,42.5 C93.3,43 86.5,85.5 69,85.1 Z` |
| Narrow | south | `M63.7,89.1 C51,88.9 49.5,74.5 48.4,64.6 C46.8,50.4 47.5,43.6 63.7,43.5 C80,43.4 81.2,49.7 79.7,64.1 C78.6,74.3 77,89.3 63.7,89.1 Z` |
| Narrow | east | `M66.8,88.7 C52.2,89.8 52.6,77 50,67.1 C47.4,57 47.4,42.9 61.5,42.6 C74.7,42.4 80.7,48.8 79.8,61.7 C79.3,69.3 76.1,87.9 66.8,88.7 Z` |

## Grow a garment from the body

This moves the outline outward by a different amount at the shoulder, waist and hem, keeps the hem from curling back in, and cuts the neck opening in `_east`. One set of numbers then fits every body type. Use it for everything that hangs: jackets, coats, robes, armour. Shirts are simpler, see below.

```python
import math, re

def garment(body, shoulder, waist, hem, end, bite=None, bow=3):
    """Grow a body outline: px outside it at shoulder and waist, (left, right) px at the hem, cut off at y=end."""
    v = [float(n) for n in re.findall(r"-?[\d.]+", body)]
    p = [(v[0], v[1])]
    for i in range(2, len(v), 6):
        q = [p[-1], *zip(v[i:i+6:2], v[i+1:i+6:2])]
        p += [tuple(sum(w * c[k] for w, c in zip(((1-t)**3, 3*t*(1-t)**2, 3*t*t*(1-t), t**3), q)) for k in (0, 1))
              for t in (j / 16 for j in range(1, 17))]
    p.pop()
    if sum(a[0]*b[1] - b[0]*a[1] for a, b in zip(p, p[1:] + p[:1])) < 0:
        p.reverse()                                             # clockwise on screen
    low = max(range(len(p)), key=lambda i: p[i][1])
    p = p[low:] + p[:low]                                       # bottom, up the left, over the top, down the right
    top, mid = min(y for _, y in p), 0
    mid = (top + max(y for _, y in p)) / 2 + 4
    peak = min(range(len(p)), key=lambda i: p[i][1])
    def side(points, sign, flare):                              # points run from the top down
        out, edge = [], None
        for (ax, ay), (x, y), (bx, by) in zip(points, points[2:], points[4:]):
            if y < mid:
                d = shoulder + (waist - shoulder) * (y - top) / (mid - top)
                n = math.hypot(bx - ax, by - ay) or 1
                out.append((x + sign * (by - ay) / n * d, y - sign * (bx - ax) / n * d))
            elif y < end:                                       # a hem never curves back in
                edge = x if edge is None else max(edge * sign, x * sign) * sign
                out.append((edge + sign * (waist + (flare - waist) * ((y - mid) / (end - mid)) ** 2), y))
        return out + [(edge + sign * flare, end)]
    left = side(p[peak+2::-1], -1, hem[0])
    right = side(p[peak-2:] + p[:1], 1, hem[1])
    if bite:                                                    # neck opening in _east
        (x0, y0), (x1, y1) = bite
        right = [q for q in right if q[1] > y1]
        x1 = right[0][0]
        cx, cy = x0 + (x1 - x0) * .2, y0 + (y1 - y0) * .8
        left = [q for q in left if q[0] < x0]
        right = [((1-t)**2*x0 + 2*t*(1-t)*cx + t*t*x1, (1-t)**2*y0 + 2*t*(1-t)*cy + t*t*y1) for t in (j / 10 for j in range(11))] + right
    outline = left[::-1] + right
    (lx, ly), (rx, ry) = outline[0], outline[-1]
    return "M" + " L".join(f"{x:.1f},{y:.1f}" for x, y in outline) + f" Q{(lx+rx)/2:.1f},{end + 2*bow} {lx:.1f},{ly:.1f} Z"
```

```python
coat = garment(BODY["Male", "east"], 5, 3, (11, 0), 107, bite=((64, 41), (86, 60)))
```

| Garment | shoulder | waist | hem | Ends at y: Male, Female, Thin, Fat, Hulk |
| --- | --- | --- | --- | --- |
| Jacket, parka | 2 | 2 | 7 | 94, 88, 94, 95, 108 |
| Long coat, duster | 5 | 3 | 11-14 | 107, 112, 108, 113, 121 |
| Robe | 5 | 3 | 6, or 14-20 if ceremonial | 107, 112, 108, 113, 121 |
| Power armour | 5 | 8 | 5 | 104, 109, 104, 109, 121 |
| Heavy armour | 13-20 | 8 | 5 | 104, 109, 104, 109, 121 |

- Thin takes 60% of these numbers.
- Full-length garments hide the lower outline of the body completely, on every body type. A black sliver below the hem means that `end` is too small.
- In `_east` the hem flares only at the back: `(hem, 0)`.
- Neck bites and neck holes per body are in [pawn-style.md](./pawn-style.md).
- Draw the result in black with a 6 px stroke, then in the fill. Clip belts, seams and bands to the same path.

### Shirts, bodysuits and other tight garments

These are the **body path itself**, not a `garment()`: same outline, same hem. The neck is a round hole cut through fill and outline, with only a 1 px line along the cut.

```python
NECK = {("Male", "south"): (63.5, 57, 9.5, 9), ("Male", "east"): (80, 54, 12, 12), ("Female", "south"): (63.5, 57, 7.5, 7), ("Female", "east"): (77, 55, 12, 11),
        ("Thin", "south"): (63.5, 58, 6.5, 7), ("Thin", "east"): (80, 57, 14, 11.5), ("Fat", "south"): (63.5, 55, 11.5, 10.5), ("Fat", "east"): (84, 48, 15, 18.5),
        ("Hulk", "south"): (63.5, 51, 14, 13.5), ("Hulk", "east"): (88, 49, 16, 19)}

def shirt(body, facing, fill="#fff", shade="#c8c8c8"):
    p = BODY[body, "east" if facing == "east" else "south"]; hole = ""
    if facing != "north": hole = '<ellipse cx="{}" cy="{}" rx="{}" ry="{}"'.format(*NECK[body, facing])
    back = f'<path d="{p}" fill="{fill}" transform="translate(14 0)" filter="url(#soft)"/>' if facing == "east" else f'<path d="{p}" fill="{fill}" transform="translate(6.4 7) scale(.9)" filter="url(#soft)"/>'
    return ('<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128"><filter id="soft" x="-.2" y="-.2" width="1.4" height="1.4"><feGaussianBlur stdDeviation="2.5"/></filter>'
        f'<clipPath id="in"><path d="{p}"/></clipPath><mask id="neck"><path fill="#fff" d="M0,0 H128 V128 H0 Z"/>{hole and hole + "/>"}</mask>'
        f'<g mask="url(#neck)"><path d="{p}" stroke="#000" stroke-width="6" stroke-linejoin="round"/><path d="{p}" fill="{shade}"/><g clip-path="url(#in)">{back}</g></g>'
        f'<g clip-path="url(#in)">{hole and hole + """ fill="none" stroke="#444"/>"""}</g></svg>')
```

Add what makes it your shirt inside the outline: a collar, a placket, a pocket, a patch. A worn shirt has two or three small notches at the hem. `_north` has no hole.

### Sleeveless: vest, tabard, apron

Start from the body outline itself and cut openings out of it with a mask. A cut edge has only a 1.3 px black line, not the full outline, because the shirt or skin shows through. For Male:

| Facing | Cut out | Line along the cut |
| --- | --- | --- |
| `_south`, neck | `M52,30 V63 Q57,68 64,73 Q71,68 75,63 V30 Z` | `M52,46 V63 Q57,68 64,73 Q71,68 75,63 V46` |
| `_south`, hem notch, optional | `M64,91 L58,112 H69 Z` | `M58.5,104 L64,91 L68.5,104` |
| `_east`, chest | `M51,30 V47 C53,58 62,62 70,67 C76,71 79,75 81,80 H96 V30 Z` | `M51,47 C53,58 62,62 70,67 C76,71 79,75 80,79` |
| `_east`, lower front | `M76,93 Q66,94 63,110 H90 V93 Z` | `M74,93.5 Q66,94 64,104` |

A stripe, badge or panel on the chest is centred in `_south`. In `_east` the same thing is only a narrow strip, 5-8 px, along the front edge at the right; in `_north` it is gone. Slits in a hem are a drawn seam, not a gap.

## Animal builds

Choose the build by the body, not by the name of the family: a tapir is heavy and low, a goat is hoofed, a badger is small. The example after the table shows how a finished animal grows from an outline.

The average outline of several vanilla animals of each build. They show where the mass sits: back line, belly, head height. Change the proportions to suit your species, and add ears, tail, muzzle and horns.

| Build | Facing | Path |
| --- | --- | --- |
| Dog, wolf, fox | south | `M72.1,109.3 C65.9,108.7 61.6,108.9 55.5,109.1 C47.1,98.6 42.1,72.1 48.7,60.1 C55.2,48.5 49.4,45 52.9,35 C55.2,28.3 59.7,16.8 64,11.5 C68.6,17.3 72.3,27.3 74.9,34.4 C78.6,44.2 72.9,48.6 79,59.6 C85.8,71.9 81.4,98.9 72.1,109.3 Z` |
| Dog, wolf, fox | east | `M16.8,79.3 C18.9,73 21,66 23.6,59.9 C38.1,55.1 66.4,57.6 76.2,51 C100,34.9 101.6,35.9 119.1,58 C107.2,65.8 107.4,60.4 97.9,75.3 C88.5,90 93.4,89.8 75.1,84.6 C55.8,79 31.6,89.1 16.8,79.3 Z` |
| Dog, wolf, fox | north | `M63.5,113.3 C42.6,102.1 53,88.5 49.5,69.4 C47.3,57.6 50.1,30.9 52.6,19 C63.2,21 63.8,21 74.4,19 C76.8,30.6 79.6,56.8 77.7,68.4 C74.5,87.8 83.8,102.4 63.5,113.3 Z` |
| Hoofed | south | `M72,101.5 C66.6,101.4 61.7,101.3 56.3,101.6 C43.8,89.8 46,51 52.7,36.7 C61.8,34.1 65.9,34.2 75.1,36.5 C82.2,50.5 83.9,89.3 72,101.5 Z` |
| Hoofed | east | `M76.5,90.3 C67.5,88.7 62.2,85.6 52.2,85.6 C43,85.7 36.8,89.7 27.7,89.2 C24.5,84.9 21.8,80.8 18.3,76.8 C20.4,38.7 45.4,62 67.6,56.1 C71.6,55.1 78.7,51.5 81.8,48.9 C88,44 86.4,39.4 89.7,35.3 C99.4,23.5 109,42.5 112.7,49.2 C111.2,55.4 111.5,54.6 107.4,59.4 C88.4,62.3 92.3,79.7 76.5,90.3 Z` |
| Hoofed | north | `M51.1,16.2 C60.4,16.7 67.9,16.5 77.1,16.3 C71.6,26.4 69.7,26.4 71.9,39.1 C73.4,47.6 77.2,54.8 78.7,64.1 C81,78.4 86.7,106.1 63.8,105.9 C41.6,105.7 46.8,79 49.2,64.8 C50.8,55.4 54.3,48.3 55.9,39.8 C58.5,26.2 55.9,26.9 51.1,16.2 Z` |
| Heavy, low | south | `M77.2,96.4 C72.6,96.4 68.5,93.4 63.5,93.6 C58.9,93.7 54.4,96.8 49.9,96.4 C40.1,95.6 37.7,80.8 36.5,73 C33.8,54.9 42.6,30.7 64,30.7 C100.7,30.6 97.2,96.4 77.2,96.4 Z` |
| Heavy, low | east | `M27.9,86.6 C13.2,86.8 7.3,71.8 8.4,59.3 C9.3,47.7 28.7,41.2 38.8,41.2 C46.2,41.3 54.2,42.8 61.7,43.6 C69.2,44.3 80,42.1 85.6,43.2 C88.3,43.8 106.8,48 107.8,48.7 C109.9,50.1 112.8,55.2 115.3,57.8 C119.3,62 118.8,63.2 115.5,68 C108.1,78.6 103.4,72 94.9,74.6 C85.1,77.6 90.9,86.3 75.5,85.8 C67.7,85.6 59.6,83.5 51.6,83.1 C42.2,82.7 36.1,86.4 27.9,86.6 Z` |
| Heavy, low | north | `M82.4,100.5 C72.7,101.1 72.4,96.7 64.5,96.2 C57.1,95.8 53.8,100.4 45.4,100.8 C35.4,93 35.3,76.5 36.9,64.7 C39,48.1 45.9,43.1 51.9,28.7 C57.8,29.1 69.3,29.1 75.2,28.7 C80.8,42.9 87.8,47.7 90,63.8 C91.6,76 91.7,91.5 82.4,100.5 Z` |
| Small | south | `M63.1,101.6 C26,100.8 45.6,24.9 63.9,25.9 C82.6,27 100.2,102.4 63.1,101.6 Z` |
| Small | east | `M34.3,87 C29.1,87.1 18.5,84.6 14.1,81.8 C7.2,77.5 18.2,69.6 22.2,66.7 C29.5,61.5 51.7,49.6 60.2,49.5 C70.7,49.4 87.5,52.8 97.7,55.6 C106,58 107.8,58.4 113.2,65.5 C117.1,70.7 116.9,78.7 110.6,81.8 C108.8,82.7 97.7,82.4 92.1,84.1 C86,86 79.5,85.8 73.2,85.3 C58,84 48.5,86.8 34.3,87 Z` |
| Small | north | `M62.9,107.3 C51.9,100.7 38,87.3 38.9,73.1 C39.3,65.5 43.3,59.2 44.2,51.8 C45.6,39.9 44.8,41.2 51.8,31.1 C60.9,28.7 65.3,28.7 74.3,31.1 C80.6,40.6 80.7,39.6 81.7,51 C82.4,58.5 86.4,64.8 87.1,72.3 C88.4,86.7 74.3,100.9 62.9,107.3 Z` |

## A finished animal

A steppe dog in all three facings. Study how few lines it has, how the head sits, and where the dark tone goes. For your species change the outline, the ears, the tail, the marks and the colours. Every block needs this filter:

```svg
<filter id="soft" x="-.3" y="-.3" width="1.6" height="1.6"><feGaussianBlur stdDeviation="2"/></filter>
```

`_east`

```svg
<defs><path id="tail" d="M29,60 C20,54 12,62 6,77 C4,84 8,88 13,85 C22,81 30,75 33,69 Z"/>
<path id="body" d="M26,60 C38,55 62,58 74,56 C80,53 84,47 88,42 L92,27 L100,38 C104,40 107,47 110,49 L119,54 C121,57 119,60 115,60 C110,62 107,62 104,65 C103,73 100,80 97,88 Q91,92 84,88 C76,80 56,78 46,84 Q38,90 29,87 C26,78 24,68 26,60 Z"/><clipPath id="in"><use href="#body"/><use href="#tail"/></clipPath></defs>
<g stroke="#000" stroke-width="6" stroke-linejoin="round"><use href="#tail"/><use href="#body"/></g>
<use href="#tail" fill="#8f7a5a"/><use href="#body" fill="#9a8462"/>
<g clip-path="url(#in)" filter="url(#soft)"><path d="M25,72 Q34,86 46,80 Q64,70 84,84 L100,76 V96 H24 Z" fill="#665540"/><path d="M0,92 V72 L10,69 L22,82 L14,92 Z" fill="#43362a"/><path d="M100,53 L121,52 V64 L100,66 Z" fill="#cdb994"/></g>
<path d="M28,59 C25,64 27,70 30,74" fill="none" stroke="#000" stroke-width="2.4"/><path d="M91.5,31 C94,38 94,43 91,47 L87.5,43 Z" fill="#54442f"/><path d="M99,65 Q90,63 88,53" fill="none" stroke="#000" stroke-width="2" stroke-linecap="round"/>
<path d="M101,48 Q104,45 108,49 Q104,51 101,48 Z"/><circle cx="118" cy="55.5" r="2.6"/>
```

`_south`

```svg
<defs><path id="tail" d="M64,12 C53,22 52,34 58,46 H70 C76,34 75,22 64,12 Z"/><path id="rump" d="M64,42 C51,42 50,52 50,64 L51,80 H77 L78,64 C78,52 77,42 64,42 Z"/><path id="chest" d="M52,74 C49,84 49,94 52,103 Q58,107 64,102 Q70,107 76,103 C79,94 79,84 76,74 Z"/>
<path id="head" d="M50,61 L56,70 Q64,67 72,70 L78,61 C80,68 80,74 82,80 L79,81 L80,85 C73,89 70,96 64,97 C58,96 55,89 48,85 L49,81 L46,80 C48,74 48,68 50,61 Z"/><clipPath id="in"><use href="#tail"/></clipPath></defs>
<g stroke="#000" stroke-width="6" stroke-linejoin="round"><use href="#tail"/><use href="#rump"/><use href="#chest"/></g>
<use href="#tail" fill="#8f7a5a"/><path d="M50,8 H78 V26 Q64,32 50,26 Z" fill="#43362a" filter="url(#soft)" clip-path="url(#in)"/>
<path d="M50.5,54 C52,45 56,42 64,42 C72,42 76,45 77.5,54" fill="none" stroke="#000" stroke-width="6"/><use href="#rump" fill="#9a8462"/><use href="#chest" fill="#665540"/>
<use href="#head" stroke="#000" stroke-width="6" stroke-linejoin="round"/><use href="#head" fill="#9a8462"/>
<path d="M51.5,66 L55,71 L51,76 Z M76.5,66 L73,71 L77,76 Z" fill="#54442f"/><path d="M64,80 C60,83 54,85 51,86 C56,89 59,96 64,97 C69,96 72,89 77,86 C74,85 68,83 64,80 Z" fill="#cdb994"/>
<path d="M54,79 Q57,77 60,81 Q56,83 54,79 Z M74,79 Q71,77 68,81 Q72,83 74,79 Z"/><ellipse cx="64" cy="93.5" rx="3.4" ry="2.5"/>
```

`_north`

```svg
<defs><path id="body" d="M52,18 L58,27 Q64,25 70,27 L76,18 C78,24 78,30 81,36 L78,38 L79,42 C76,44 76,48 76,54 C77,62 81,68 81,78 C81,90 76,97 70,99 H58 C52,97 47,90 47,78 C47,68 51,62 52,54 C52,48 52,44 49,42 L50,38 L47,36 C50,30 50,24 52,18 Z"/><path id="tail" d="M58,70 H70 C77,84 76,101 64,115 C52,101 51,84 58,70 Z"/><clipPath id="in"><use href="#tail"/></clipPath></defs>
<use href="#body" stroke="#000" stroke-width="6" stroke-linejoin="round"/><use href="#tail" stroke="#000" stroke-width="6" stroke-linejoin="round"/>
<use href="#body" fill="#8f7a5a"/><path d="M53,23 L57,29 L53,34 Z M75,23 L71,29 L75,34 Z" fill="#43362a"/>
<path d="M53,43 Q57,44 58,48 M75,43 Q71,44 70,48" fill="none" stroke="#000" stroke-width="2" stroke-linecap="round"/>
<path d="M57,73 C52,84 52,101 64,115 C76,101 76,84 71,73" fill="none" stroke="#000" stroke-width="4.5"/><use href="#tail" fill="#8f7a5a"/><path d="M48,96 Q64,88 80,96 V120 H48 Z" fill="#43362a" filter="url(#soft)" clip-path="url(#in)"/>
```
