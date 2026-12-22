"""把 data/wiki_art 的 1160×1160 立绘转成「半身特写 JPG」，供特征匹配当模板源。

为什么要这一步：`resource/.../image/式神头像/<名>/<皮肤>.jpg` 是识别模板的**唯一来源**
（`build_match_templates.py` 从这里生成 256 高的主皮肤/全皮肤模板）。
之前那批 512 高 JPG 是临时脚本产出的，规则没落盘；这里把它固定下来，方便补新素材。

规则（从已有 626 张反向核对出来的，part=0.45 时 5 个样本里 4 个尺寸像素级吻合）：
    取 alpha 轮廓的整幅外框宽度，纵向只截「头顶 → 头顶 + 0.45×轮廓高」，
    等比缩放到高 512，透明处铺 RGB(128,128,128) 灰底，存 JPEG。

用法：
    python tools/build_bust_jpg.py                       # 只补缺（已存在的 jpg 跳过）
    python tools/build_bust_jpg.py --only 招福达摩,奉为达摩  # 只处理指定式神
    python tools/build_bust_jpg.py --force                # 全部重做
    python tools/build_bust_jpg.py --part 0.45 --height 512
"""
from __future__ import annotations

import argparse
import os

import numpy as np
from PIL import Image

ART = os.path.join("data", "wiki_art")
DST = os.path.join("resource", "resource_pack", "base", "image", "式神头像")
BG = (128, 128, 128)


def bust_crop(im: Image.Image, part: float) -> Image.Image:
    """头顶 → 头顶 + part×轮廓高，横向取整幅轮廓宽。"""
    a = np.asarray(im.getchannel("A")) > 32
    ys = np.flatnonzero(a.any(axis=1))
    xs = np.flatnonzero(a.any(axis=0))
    if not len(ys) or not len(xs):
        side = im.height
        return im.crop((0, 0, im.width, side))
    top, bot = int(ys[0]), int(ys[-1])
    fh = max(1, bot - top)
    h = max(8, int(fh * part))
    return im.crop((int(xs[0]), top, int(xs[-1]) + 1, top + h))


def convert(png: str, dst: str, part: float, height: int, quality: int) -> tuple[int, int]:
    im = Image.open(png).convert("RGBA")
    c = bust_crop(im, part)
    w, h = c.size
    out = c.resize((max(1, round(w * height / h)), height), Image.LANCZOS)
    flat = Image.new("RGB", out.size, BG)
    flat.paste(out, (0, 0), out)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    flat.save(dst, quality=quality, subsampling=0)
    return out.size


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default="", help="逗号分隔的式神名，默认全部")
    ap.add_argument("--part", type=float, default=0.45)
    ap.add_argument("--height", type=int, default=512)
    ap.add_argument("--quality", type=int, default=92)
    ap.add_argument("--force", action="store_true")
    a = ap.parse_args()
    only = {s.strip() for s in a.only.split(",") if s.strip()}

    made = skip = 0
    for grade in sorted(os.listdir(ART)):
        gdir = os.path.join(ART, grade)
        if not os.path.isdir(gdir) or grade.startswith("_"):
            continue
        for name in sorted(os.listdir(gdir)):
            if only and name not in only:
                continue
            ndir = os.path.join(gdir, name)
            if not os.path.isdir(ndir):
                continue
            for f in sorted(os.listdir(ndir)):
                if not f.lower().endswith(".png"):
                    continue
                dst = os.path.join(DST, name, f[:-4] + ".jpg")
                if os.path.exists(dst) and not a.force:
                    skip += 1
                    continue
                size = convert(os.path.join(ndir, f), dst, a.part, a.height, a.quality)
                print(f"  {grade}/{name}/{f} → {os.path.basename(dst)} {size[0]}x{size[1]}")
                made += 1
    print(f"完成：新生成 {made}，跳过已有 {skip} → {DST}")


if __name__ == "__main__":
    main()
