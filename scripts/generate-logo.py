#!/usr/bin/env python3
"""Generate Subcore vector and PNG brand assets deterministically.

Uses only the Python 3 standard library and ``rsvg-convert``.

Usage:
  python3 scripts/generate-logo.py           # write docs/assets/ and src/Subcore.Link/About/Preview.png
  python3 scripts/generate-logo.py --verify  # check docs/assets/ and src/Subcore.Link/About/Preview.png match generator output
"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path


@dataclass(frozen=True)
class Palette:
    left: str
    right: str
    core: str
    wordmark: str
    right_opacity: str = "1"


@dataclass(frozen=True)
class EmblemPaths:
    left_bracket: str
    right_bracket: str
    core_octagon: str
    size: int = 256
    ink_left: int = 24
    ink_right: int = 232
    ink_top: int = 29
    ink_bottom: int = 227


@dataclass(frozen=True)
class Glyph:
    width: int
    path: str
    evenodd: bool = False


PALETTES: dict[str, Palette] = {
    "dark": Palette(
        left="#E8EAEE",
        right="#8C929C",
        core="#ECB25C",
        wordmark="#E8EAEE",
        right_opacity="1",
    ),
    "light": Palette(
        left="#141418",
        right="#646B76",
        core="#DE9932",
        wordmark="#141418",
        right_opacity="1",
    ),
    "mono": Palette(
        left="currentColor",
        right="currentColor",
        core="currentColor",
        wordmark="currentColor",
        right_opacity="0.55",
    ),
}

EMBLEM = EmblemPaths(
    left_bracket="M 66,29 H 115 V 71 H 82 L 63,90 V 166 L 82,185 H 115 V 227 H 66 L 24,185 V 71 Z",
    right_bracket="M 141,29 H 190 L 232,71 V 185 L 190,227 H 141 V 185 H 174 L 193,166 V 90 L 174,71 H 141 Z",
    core_octagon="M 112,89 H 144 L 167,112 V 144 L 144,167 H 112 L 89,144 V 112 Z",
)

GLYPHS: dict[str, Glyph] = {
    "s": Glyph(
        width=60,
        path="M 12,32 H 50 L 58,40 V 45 H 16 V 58 H 50 L 60,68 V 84 L 48,96 H 10 L 2,88 V 83 H 44 V 70 H 10 L 0,60 V 44 Z",
    ),
    "u": Glyph(
        width=62,
        path="M 0,32 H 16 V 76 L 22,82 H 46 V 32 H 62 V 96 H 14 L 0,82 Z",
    ),
    "b": Glyph(
        width=62,
        path="M 0,0 H 16 V 32 H 48 L 62,46 V 82 L 48,96 H 0 Z M 16,46 H 40 L 46,52 V 76 L 40,82 H 16 Z",
        evenodd=True,
    ),
    "c": Glyph(
        width=58,
        path="M 14,32 H 50 L 58,40 V 46 H 22 L 16,52 V 76 L 22,82 H 58 V 88 L 50,96 H 14 L 0,82 V 46 Z",
    ),
    "o": Glyph(
        width=62,
        path="M 14,32 H 48 L 62,46 V 82 L 48,96 H 14 L 0,82 V 46 Z M 22,46 H 40 L 46,52 V 76 L 40,82 H 22 L 16,76 V 52 Z",
        evenodd=True,
    ),
    "r": Glyph(
        width=46,
        path="M 0,32 H 38 L 46,40 V 46 H 22 L 16,52 V 96 H 0 Z",
    ),
    "e": Glyph(
        width=62,
        path="M 14,32 H 48 L 62,46 V 70 H 16 V 77 L 22,83 H 58 V 88 L 50,96 H 14 L 0,82 V 46 Z M 22,45 H 40 L 46,51 V 58 H 16 V 51 Z",
        evenodd=True,
    ),
}

WORDMARK_TEXT = "subcore"
WORDMARK_X_HEIGHT_TOP = 32
WORDMARK_BASELINE = 96
WORDMARK_X_HEIGHT_MIDPOINT = (WORDMARK_X_HEIGHT_TOP + WORDMARK_BASELINE) / 2
DEFAULT_TRACKING = 14
PAIR_KERNING: dict[tuple[str, str], int] = {
    ("r", "e"): -6,
}

HORIZONTAL_EMBLEM_SCALE = 0.55
HORIZONTAL_WORDMARK_SCALE = 0.88
HORIZONTAL_GAP = 40.0

ICON_BACKGROUND = "#141418"
ICON_SIZE = 512
ICON_EMBLEM_SCALE = 1.6

PREVIEW_WIDTH = 1280
PREVIEW_HEIGHT = 720
PREVIEW_BACKGROUND = ICON_BACKGROUND
PREVIEW_BRACKET_COLOR = "#2A2D36"
PREVIEW_BRACKET_INSET = 48
PREVIEW_BRACKET_ARM = 40
PREVIEW_BRACKET_CHAMFER = 12
PREVIEW_BRACKET_STROKE = 3
PREVIEW_LOCKUP_SCALE = 1.4
PREVIEW_LOCKUP_CENTER_Y = 346
PREVIEW_ACCENT_WIDTH = 112
PREVIEW_ACCENT_HEIGHT = 4
PREVIEW_ACCENT_Y = 452


def fmt(value: float) -> str:
    rounded = round(value, 4)
    if rounded == int(rounded):
        return str(int(rounded))
    return f"{rounded:.4f}".rstrip("0").rstrip(".")


def measure_wordmark(
    text: str = WORDMARK_TEXT,
    tracking: int = DEFAULT_TRACKING,
    kerning: dict[tuple[str, str], int] = PAIR_KERNING,
) -> int:
    width = 0
    for idx, ch in enumerate(text):
        width += GLYPHS[ch].width
        if idx + 1 < len(text):
            width += tracking + kerning.get((ch, text[idx + 1]), 0)
    return width


def render_emblem_paths(palette: Palette, indent: str = "  ") -> list[str]:
    right_opacity_attr = (
        f' fill-opacity="{palette.right_opacity}"'
        if palette.right_opacity != "1"
        else ""
    )
    return [
        f'{indent}<path d="{EMBLEM.left_bracket}" fill="{palette.left}"/>',
        f'{indent}<path d="{EMBLEM.right_bracket}" fill="{palette.right}"{right_opacity_attr}/>',
        f'{indent}<path d="{EMBLEM.core_octagon}" fill="{palette.core}"/>',
    ]


def render_wordmark_group(
    palette: Palette,
    x: float,
    y: float,
    scale: float = 1.0,
    text: str = WORDMARK_TEXT,
    tracking: int = DEFAULT_TRACKING,
    kerning: dict[tuple[str, str], int] = PAIR_KERNING,
    indent: str = "  ",
) -> list[str]:
    transform = f"translate({fmt(x)}, {fmt(y)})"
    if scale != 1.0:
        transform = f"{transform} scale({fmt(scale)})"

    lines = [f'{indent}<g transform="{transform}" fill="{palette.wordmark}">']
    cursor = 0
    for idx, ch in enumerate(text):
        glyph = GLYPHS[ch]
        attrs = []
        if cursor != 0:
            attrs.append(f'transform="translate({cursor}, 0)"')
        attrs.append(f'd="{glyph.path}"')
        if glyph.evenodd:
            attrs.append('fill-rule="evenodd"')
        lines.append(f'{indent}  <path {" ".join(attrs)}/>')
        cursor += glyph.width
        if idx + 1 < len(text):
            cursor += tracking + kerning.get((ch, text[idx + 1]), 0)
    lines.append(f"{indent}</g>")
    return lines


def wrap_svg(width: int, height: int, aria_label: str, body: list[str]) -> str:
    header = (
        f'<svg xmlns="http://www.w3.org/2000/svg" '
        f'viewBox="0 0 {width} {height}" width="{width}" height="{height}" '
        f'fill="none" role="img" aria-label="{aria_label}">'
    )
    svg = "\n".join([header, *body, "</svg>"]) + "\n"
    if "<text" in svg:
        raise ValueError("Generated SVG must not contain <text> elements.")
    return svg


def render_mark_svg(palette: Palette) -> str:
    return wrap_svg(
        width=EMBLEM.size,
        height=EMBLEM.size,
        aria_label="Subcore",
        body=render_emblem_paths(palette),
    )


def render_horizontal_lockup(
    palette: Palette,
    center_x: float,
    center_y: float,
    scale_factor: float = 1.0,
) -> list[str]:
    emblem_scale = HORIZONTAL_EMBLEM_SCALE * scale_factor
    wordmark_scale = HORIZONTAL_WORDMARK_SCALE * scale_factor
    gap = HORIZONTAL_GAP * scale_factor

    # Optically center wordmark on x-height midpoint so `b` ascender aligns with
    # the emblem's top edge rather than pushing the wordmark below center.
    emblem_ink_width = (EMBLEM.ink_right - EMBLEM.ink_left) * emblem_scale
    wordmark_width = measure_wordmark() * wordmark_scale
    left_margin = center_x - (emblem_ink_width + gap + wordmark_width) / 2

    emblem_x = left_margin - (EMBLEM.ink_left * emblem_scale)
    emblem_y = center_y - (EMBLEM.size * emblem_scale) / 2
    wordmark_x = left_margin + emblem_ink_width + gap
    wordmark_y = center_y - (WORDMARK_X_HEIGHT_MIDPOINT * wordmark_scale)

    return [
        f'  <g transform="translate({fmt(emblem_x)}, {fmt(emblem_y)}) scale({fmt(emblem_scale)})">',
        *render_emblem_paths(palette, indent="    "),
        "  </g>",
        *render_wordmark_group(palette, x=wordmark_x, y=wordmark_y, scale=wordmark_scale),
    ]


def render_horizontal_svg(palette: Palette) -> str:
    width = 620
    height = 144
    body = render_horizontal_lockup(palette, center_x=width / 2, center_y=height / 2)
    return wrap_svg(width=width, height=height, aria_label="Subcore", body=body)


def render_stacked_svg(palette: Palette) -> str:
    width = 560
    height = 440
    emblem_scale = 1.35
    wordmark_scale = 0.72
    gap = 35.0

    emblem_ink_height = (EMBLEM.ink_bottom - EMBLEM.ink_top) * emblem_scale
    wordmark_height = WORDMARK_BASELINE * wordmark_scale
    total_height = emblem_ink_height + gap + wordmark_height
    top_margin = (height - total_height) / 2

    emblem_x = (width - EMBLEM.size * emblem_scale) / 2
    emblem_y = top_margin - (EMBLEM.ink_top * emblem_scale)

    wordmark_width = measure_wordmark() * wordmark_scale
    wordmark_x = (width - wordmark_width) / 2
    wordmark_y = top_margin + emblem_ink_height + gap

    body = [
        f'  <g transform="translate({fmt(emblem_x)}, {fmt(emblem_y)}) scale({fmt(emblem_scale)})">',
        *render_emblem_paths(palette, indent="    "),
        "  </g>",
        *render_wordmark_group(palette, x=wordmark_x, y=wordmark_y, scale=wordmark_scale),
    ]
    return wrap_svg(width=width, height=height, aria_label="Subcore", body=body)


def render_icon_svg(palette: Palette) -> str:
    offset = (ICON_SIZE - EMBLEM.size * ICON_EMBLEM_SCALE) / 2
    body = [
        f'  <rect width="{ICON_SIZE}" height="{ICON_SIZE}" fill="{ICON_BACKGROUND}"/>',
        f'  <g transform="translate({fmt(offset)}, {fmt(offset)}) scale({fmt(ICON_EMBLEM_SCALE)})">',
        *render_emblem_paths(palette, indent="    "),
        "  </g>",
    ]
    return wrap_svg(width=ICON_SIZE, height=ICON_SIZE, aria_label="Subcore", body=body)


def render_preview_svg(palette: Palette) -> str:
    inset = PREVIEW_BRACKET_INSET
    arm = PREVIEW_BRACKET_ARM
    chamfer = PREVIEW_BRACKET_CHAMFER
    right = PREVIEW_WIDTH - inset
    bottom = PREVIEW_HEIGHT - inset
    accent_x = (PREVIEW_WIDTH - PREVIEW_ACCENT_WIDTH) / 2

    brackets = [
        f"M {inset},{inset + arm} V {inset + chamfer} L {inset + chamfer},{inset} H {inset + arm}",
        f"M {right - arm},{inset} H {right - chamfer} L {right},{inset + chamfer} V {inset + arm}",
        f"M {inset},{bottom - arm} V {bottom - chamfer} L {inset + chamfer},{bottom} H {inset + arm}",
        f"M {right - arm},{bottom} H {right - chamfer} L {right},{bottom - chamfer} V {bottom - arm}",
    ]

    body = [
        f'  <rect width="{PREVIEW_WIDTH}" height="{PREVIEW_HEIGHT}" fill="{PREVIEW_BACKGROUND}"/>',
        (
            f'  <g stroke="{PREVIEW_BRACKET_COLOR}" stroke-width="{PREVIEW_BRACKET_STROKE}" '
            f'stroke-linejoin="miter">'
        ),
        *[f'    <path d="{path}"/>' for path in brackets],
        "  </g>",
        *render_horizontal_lockup(
            palette,
            center_x=PREVIEW_WIDTH / 2,
            center_y=PREVIEW_LOCKUP_CENTER_Y,
            scale_factor=PREVIEW_LOCKUP_SCALE,
        ),
        (
            f'  <rect x="{fmt(accent_x)}" y="{PREVIEW_ACCENT_Y}" '
            f'width="{PREVIEW_ACCENT_WIDTH}" height="{PREVIEW_ACCENT_HEIGHT}" '
            f'rx="{PREVIEW_ACCENT_HEIGHT // 2}" fill="{palette.core}"/>'
        ),
    ]
    return wrap_svg(width=PREVIEW_WIDTH, height=PREVIEW_HEIGHT, aria_label="Subcore", body=body)


def rasterize_svg(svg_text: str, width: int, height: int) -> bytes:
    rsvg = shutil.which("rsvg-convert")
    if rsvg is None:
        raise RuntimeError("rsvg-convert is required on PATH to render PNG assets.")
    proc = subprocess.run(
        [rsvg, "-w", str(width), "-h", str(height), "-f", "png"],
        input=svg_text.encode("utf-8"),
        capture_output=True,
        check=False,
    )
    if proc.returncode != 0:
        detail = proc.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(f"rsvg-convert failed (exit {proc.returncode}): {detail}")
    return proc.stdout


def build_assets() -> dict[str, bytes]:
    return {
        "docs/assets/subcore-mark.svg": render_mark_svg(PALETTES["dark"]).encode("utf-8"),
        "docs/assets/subcore-mark-light.svg": render_mark_svg(PALETTES["light"]).encode("utf-8"),
        "docs/assets/subcore-mark-mono.svg": render_mark_svg(PALETTES["mono"]).encode("utf-8"),
        "docs/assets/subcore-logo-dark.svg": render_horizontal_svg(PALETTES["dark"]).encode("utf-8"),
        "docs/assets/subcore-logo-light.svg": render_horizontal_svg(PALETTES["light"]).encode("utf-8"),
        "docs/assets/subcore-logo-stacked-dark.svg": render_stacked_svg(PALETTES["dark"]).encode("utf-8"),
        "docs/assets/subcore-icon.png": rasterize_svg(
            render_icon_svg(PALETTES["dark"]),
            width=ICON_SIZE,
            height=ICON_SIZE,
        ),
        "src/Subcore.Link/About/Preview.png": rasterize_svg(
            render_preview_svg(PALETTES["dark"]),
            width=PREVIEW_WIDTH,
            height=PREVIEW_HEIGHT,
        ),
    }


def write_atomic(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists() and path.read_bytes() == data:
        return
    fd, tmp_name = tempfile.mkstemp(prefix=f".{path.name}.", dir=path.parent)
    try:
        with os.fdopen(fd, "wb") as handle:
            handle.write(data)
        os.replace(tmp_name, path)
    except Exception:
        try:
            os.unlink(tmp_name)
        except OSError:
            pass
        raise


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Generate Subcore logo assets.")
    parser.add_argument(
        "--verify",
        action="store_true",
        help=(
            "Verify docs/assets/ and src/Subcore.Link/About/Preview.png match "
            "freshly generated bytes without modifying files."
        ),
    )
    args = parser.parse_args(argv)

    repo_root = Path(__file__).resolve().parent.parent
    expected = build_assets()

    if args.verify:
        mismatches: list[str] = []
        for rel_path, data in expected.items():
            target = repo_root / rel_path
            if not target.exists():
                mismatches.append(f"MISSING {target}")
            elif target.read_bytes() != data:
                mismatches.append(f"DIFF    {target}")
            else:
                print(f"OK      {rel_path} ({len(data)} bytes)")
        if mismatches:
            for item in mismatches:
                print(item, file=sys.stderr)
            return 1
        return 0

    for rel_path, data in expected.items():
        target = repo_root / rel_path
        write_atomic(target, data)
        print(f"WROTE   {rel_path} ({len(data)} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
