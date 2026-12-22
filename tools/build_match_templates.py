"""从「式神头像」生成特征匹配用的模板组（缩小版 + 主皮肤版）。

为什么要缩小：委派选人页的兜底要「按名字找卡」，每张卡都要对每个模板做一次 SIFT。
实测单次调用耗时几乎只跟模板数量/尺寸成正比（512 高时 0.43s/模板/卡，
256 高时 0.15s/模板/卡），所以模板尺寸是唯一有效的速度杠杆。

为什么要「主皮肤」：全皮肤平均 4.5 张/人，4 个推荐式神就是 ~18 个模板，
7 张卡要 20 秒以上；只留觉醒前/觉醒后（或默认）两张，8 个模板 ~8 秒。

Maa 的一个坑：**模板给「只有一张图的目录」会静默失效**（detail 直接不命中），
所以这里每个目录至少放 2 张。

用法：
    python tools/build_match_templates.py                     # 生成主皮肤 + 全皮肤两套（256）
    python tools/build_match_templates.py --sizes 256,192      # 指定尺寸
    python tools/build_match_templates.py --only main          # 只生成主皮肤
"""
from __future__ import annotations

import argparse
import os
import shutil

from PIL import Image

SRC = os.path.join("resource", "resource_pack", "base", "image", "式神头像")
DST_ROOT = os.path.join("resource", "resource_pack", "base", "image")


def base_files(name: str, files: list[str]) -> list[str]:
    """挑「基础观感」的立绘（最多 2 张）。

    wiki 的命名有三种约定，都要认：
      1. 觉醒前.jpg / 觉醒后.jpg（57 人，老牌式神）
      2. {name}.jpg + {name}觉醒.jpg（99 人）
      3. 只有 {name}.jpg（84 人，SP/联动/呱 之类没有觉醒形态）
    后两种没有「觉醒前/后」，就退化用默认立绘；不足 2 张时补一张皮肤
    —— 因为 Maa 把「只有一张图的目录」当模板会静默失效，必须≥2。
    """
    cand = [
        f"{name}觉醒前.jpg",
        "觉醒前.jpg",
        f"{name}觉醒后.jpg",
        "觉醒后.jpg",
        f"{name}.jpg",
        f"{name}觉醒.jpg",
    ]
    pick: list[str] = []
    for f in cand:
        if f in files and f not in pick:
            pick.append(f)
    if not pick:
        pick = list(files[:1])
    for f in files:
        if len(pick) >= 2:
            break
        if f not in pick:
            pick.append(f)
    return pick[:2]


def shrink(src: str, dst: str, height: int) -> None:
    im = Image.open(src).convert("RGB")
    w, h = im.size
    im.resize((max(1, round(w * height / h)), height), Image.LANCZOS).save(dst, quality=90)


def build(kind: str, height: int, dry: bool = False) -> tuple[int, int]:
    """kind: main（主皮肤 2 张）| all（全皮肤）。返回 (人数, 模板数)。"""
    out = os.path.join(DST_ROOT, f"式神头像{'主' if kind == 'main' else '全'}{height}")
    if dry:
        print(f"[dry] {out}")
        return 0, 0
    if os.path.isdir(out):
        shutil.rmtree(out)
    people = tpls = 0
    for name in sorted(os.listdir(SRC)):
        sdir = os.path.join(SRC, name)
        if not os.path.isdir(sdir):
            continue
        files = sorted(f for f in os.listdir(sdir) if f.lower().endswith(".jpg"))
        if not files:
            continue
        want = base_files(name, files) if kind == "main" else files
        odir = os.path.join(out, name)
        os.makedirs(odir, exist_ok=True)
        for f in want:
            shrink(os.path.join(sdir, f), os.path.join(odir, f), height)
            tpls += 1
        people += 1
    print(f"{out}: {people} 人 / {tpls} 张")
    return people, tpls


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--sizes", default="256", help="模板高度，逗号分隔，如 256,192")
    ap.add_argument("--only", choices=["main", "all"], default=None)
    ap.add_argument("--dry", action="store_true")
    a = ap.parse_args()
    sizes = [int(s) for s in a.sizes.split(",") if s.strip()]
    kinds = [a.only] if a.only else ["main", "all"]
    for h in sizes:
        for k in kinds:
            build(k, h, a.dry)


if __name__ == "__main__":
    main()
