"""重建 `data/wiki_art/_总览.png`：一张图看完所有立绘（默认皮肤 + 名字）。

格子 96×96，方阵边长 = ceil(sqrt(人数))（现在 256 人正好 16×16）。
数据源同 `build_wiki_art_index.py`：`data/wiki_art/manifest.json`。

用法：
    python tools/build_wiki_art_overview.py
    python tools/build_wiki_art_overview.py --cell 120
"""
from __future__ import annotations

import argparse
import json
import math
import os

from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.join("data", "wiki_art")
MANIFEST = os.path.join(ROOT, "manifest.json")
OUT = os.path.join(ROOT, "_总览.png")
FONTS = [r"C:\Windows\Fonts\msyh.ttc", r"C:\Windows\Fonts\simhei.ttf"]


def font(size: int):
    for p in FONTS:
        if os.path.exists(p):
            try:
                return ImageFont.truetype(p, size)
            except OSError:
                continue
    return ImageFont.load_default()


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--cell", type=int, default=96)
    a = ap.parse_args()

    with open(MANIFEST, encoding="utf-8") as f:
        man = json.load(f)
    man.sort(key=lambda e: int(e["seq"]))
    n = len(man)
    cols = math.ceil(math.sqrt(n))
    rows = math.ceil(n / cols)
    cell = a.cell
    sheet = Image.new("RGB", (cols * cell, rows * cell), (255, 255, 255))
    draw = ImageDraw.Draw(sheet)
    f = font(max(9, cell // 9))

    for i, e in enumerate(man):
        r, c = divmod(i, cols)
        x, y = c * cell, r * cell
        path = os.path.join(ROOT, e["dir"], e["files"][0])
        if os.path.exists(path):
            im = Image.open(path).convert("RGBA")
            im.thumbnail((cell - 6, cell - 14), Image.LANCZOS)
            sheet.paste(im, (x + (cell - im.width) // 2, y + 2), im)
        label = e["name"]
        w = draw.textlength(label, font=f)
        if w > cell - 4:  # 名字太长就截断
            while label and draw.textlength(label + "…", font=f) > cell - 4:
                label = label[:-1]
            label += "…"
        draw.text((x + (cell - draw.textlength(label, font=f)) / 2, y + cell - 12),
                  label, fill=(70, 70, 70), font=f)
    sheet.save(OUT)
    print(f"{n} 人 → {OUT} ({sheet.width}×{sheet.height}, {cols}×{rows})")


if __name__ == "__main__":
    main()
