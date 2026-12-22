"""已废弃（2026-11-28）：目标库 data/avatar_templates 已删除，本脚本仅为方法备份，
现在用的是 build_bust_jpg.py + build_match_templates.py + build_official_avatars.py。

生成「特征匹配」用的半身模板（Maa FeatureMatch）。

128 的头像裁得太紧，特征点太少；实测用「轮廓上半 45%」的半身图，
ORB/SIFT 命中数能达到次优的 4~9 倍（128 头像只有 1.0~1.3 倍）。

输出：
    <out>/feat/<品级>/<式神名>.jpg            主皮肤
    <out>/feat/<品级>/<式神名>__<皮肤>.jpg    全部皮肤
    <out>/feat/index.json

用法：
    python tools/build_feat_templates.py [--out data/avatar_templates] [--height 320]
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

import numpy as np
from PIL import Image

SRC = Path("data/wiki_art")
SAFE = re.compile(r'[\\/:*?"<>|\x00-\x1f]')


def bust(im: Image.Image, part: float = 0.45) -> Image.Image:
    a = np.asarray(im.getchannel("A")) > 32
    ys = np.flatnonzero(a.any(axis=1))
    xs = np.flatnonzero(a.any(axis=0))
    top, bot = int(ys[0]), int(ys[-1])
    left, right = int(xs[0]), int(xs[-1])
    y1 = top + max(8, int((bot - top) * part))
    return im.crop((left, top, right + 1, y1))


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=str(SRC))
    ap.add_argument("--out", default="data/avatar_templates")
    ap.add_argument("--height", type=int, default=320)
    ap.add_argument("--part", type=float, default=0.45)
    ap.add_argument("--quality", type=int, default=88)
    args = ap.parse_args()

    src, out = Path(args.src), Path(args.out)
    mani = json.loads((src / "manifest.json").read_text(encoding="utf-8"))
    idx = []

    for it in mani:
        grade = SAFE.sub("", it.get("grade") or "其他") or "其他"
        name = SAFE.sub("", it.get("name") or "") or "未命名"
        (out / "feat" / grade).mkdir(parents=True, exist_ok=True)
        files = []
        for f in it["files"]:
            label = f.rsplit(".", 1)[0]
            im = Image.open(src / it["dir"] / f).convert("RGBA")
            b = bust(im, args.part)
            h = args.height
            w = max(16, int(b.width * h / b.height))
            flat = Image.new("RGBA", b.size, (128, 128, 128, 255))
            flat.alpha_composite(b)
            small = flat.convert("RGB").resize((w, h), Image.LANCZOS)
            rel = f"{grade}/{name}__{label}.jpg"
            small.save(out / "feat" / rel, quality=args.quality, optimize=True)
            files.append(rel)
        idx.append({"seq": it["seq"], "grade": grade, "name": name, "files": files})

    (out / "feat" / "index.json").write_text(
        json.dumps(idx, ensure_ascii=False, indent=2), encoding="utf-8")
    total = sum(len(x["files"]) for x in idx)
    print(f"done: {len(idx)} 个式神 / {total} 张半身模板 -> {out/'feat'}")


if __name__ == "__main__":
    main()
