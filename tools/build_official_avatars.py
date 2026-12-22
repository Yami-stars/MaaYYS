"""把抓下来的灰机官方头像（180×180）整理成和现有头像库同样结构的成品库。

产物（data/avatar_official/）：
    96/ 128/ 160/            ← 三档尺寸，每档分 rgb / green
      rgb/<品级>/<式神名>.png     透明底（原图就是透明底 + 浅色底纹）
      green/<品级>/<式神名>.png   透明处填 RGB(0,255,0)，配 Maa 的 green_mask
    index.json               清单：名字/品级/源文件名/各尺寸路径
    _预览.png                 拼图预览（带名字）
    _索引.html                浏览器里翻看

用法：
    python tools/build_official_avatars.py
    python tools/build_official_avatars.py --sizes 128 --no-html
"""
from __future__ import annotations

import argparse
import glob
import json
import os

from PIL import Image, ImageDraw, ImageFont

SRC = os.path.join("data", "wiki_avatars")
DST = os.path.join("data", "avatar_official")
FONT_CANDIDATES = [
    r"C:\Windows\Fonts\msyh.ttc",
    r"C:\Windows\Fonts\msyhbd.ttc",
    r"C:\Windows\Fonts\simhei.ttf",
]


def load_font(size: int) -> ImageFont.FreeTypeFont | ImageFont.ImageFont:
    for p in FONT_CANDIDATES:
        if os.path.exists(p):
            try:
                return ImageFont.truetype(p, size)
            except OSError:
                continue
    return ImageFont.load_default()


def make_green(im: Image.Image) -> Image.Image:
    """透明处填纯绿（Maa green_mask 用），半透明像素按 alpha 混合。"""
    bg = Image.new("RGBA", im.size, (0, 255, 0, 255))
    bg.alpha_composite(im)
    return bg


def fit_square(im: Image.Image, size: int) -> Image.Image:
    return im.resize((size, size), Image.LANCZOS)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--sizes", default="96,128,160")
    ap.add_argument("--no-html", action="store_true")
    a = ap.parse_args()
    sizes = [int(s) for s in a.sizes.split(",") if s.strip()]

    items = []
    for p in sorted(glob.glob(os.path.join(SRC, "*", "*.png"))):
        rarity = os.path.basename(os.path.dirname(p))
        name = os.path.splitext(os.path.basename(p))[0]
        items.append((rarity, name, p))
    print(f"源头像 {len(items)} 张")

    for size in sizes:
        for variant in ("rgb", "green"):
            for rarity, _, _ in items:
                os.makedirs(os.path.join(DST, str(size), variant, rarity), exist_ok=True)

    for rarity, name, src in items:
        im = Image.open(src).convert("RGBA")
        rgb = fit_square(im, max(sizes))
        grn = make_green(rgb)
        for size in sizes:
            r = rgb.resize((size, size), Image.LANCZOS)
            g = grn.resize((size, size), Image.LANCZOS)
            r.save(os.path.join(DST, str(size), "rgb", rarity, f"{name}.png"))
            g.save(os.path.join(DST, str(size), "green", rarity, f"{name}.png"))

    # 清单
    idx = []
    for i, (rarity, name, src) in enumerate(sorted(items, key=lambda t: (t[0], t[1])), 1):
        idx.append({
            "序号": i,
            "品级": rarity,
            "式神名": name,
            "源文件": os.path.basename(src),
            "各尺寸": {str(s): os.path.join(str(s), "rgb", rarity, f"{name}.png") for s in sizes},
        })
    os.makedirs(DST, exist_ok=True)
    with open(os.path.join(DST, "index.json"), "w", encoding="utf-8") as f:
        json.dump(idx, f, ensure_ascii=False, indent=1)

    # 预览拼图：每格 120，带名字
    cell, pad, cols = 120, 34, 12
    rows = (len(idx) + cols - 1) // cols
    font = load_font(15)
    sheet = Image.new("RGB", (cols * cell, rows * (cell + pad)), (255, 255, 255))
    draw = ImageDraw.Draw(sheet)
    big = max(sizes)
    for i, it in enumerate(idx):
        r, c = divmod(i, cols)
        x, y = c * cell, r * (cell + pad)
        im = Image.open(os.path.join(DST, it["各尺寸"][str(big)])).convert("RGBA").resize((cell - 8, cell - 8), Image.LANCZOS)
        sheet.paste(im, (x + 4, y + 4), im)
        draw.text((x + 4, y + cell - 4), it["式神名"], fill=(20, 20, 20), font=font)
    sheet.save(os.path.join(DST, "_预览.png"))
    print(f"预览 -> {os.path.join(DST, '_预览.png')}")

    if not a.no_html:
        rows_html = []
        for it in idx:
            rel = it["各尺寸"][str(max(sizes))].replace("\\", "/")
            rows_html.append(
                f'<figure><img src="{rel}" alt="{it["式神名"]}">'
                f'<figcaption>{it["品级"]} {it["式神名"]}</figcaption></figure>'
            )
        html = (
            "<!doctype html><meta charset='utf-8'><title>官方式神头像</title>"
            "<style>body{font-family:system-ui,'Microsoft YaHei';margin:16px;background:#fafafa}"
            "main{display:grid;grid-template-columns:repeat(auto-fill,minmax(112px,1fr));gap:10px}"
            "figure{margin:0;text-align:center}img{width:104px;height:104px;image-rendering:auto;"
            "background:#eef;border-radius:8px}figcaption{font-size:12px;color:#333;margin-top:2px}"
            "</style><h3>灰机 wiki 官方头像（180×180 源）</h3><main>"
            + "".join(rows_html) + "</main>"
        )
        with open(os.path.join(DST, "_索引.html"), "w", encoding="utf-8") as f:
            f.write(html)
        print(f"索引 -> {os.path.join(DST, '_索引.html')}")


if __name__ == "__main__":
    main()
