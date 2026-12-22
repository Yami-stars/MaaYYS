"""已废弃（2026-11-28）：目标库 data/avatar_templates 已删除，本脚本仅为方法备份，
现在用的是 build_bust_jpg.py + build_match_templates.py + build_official_avatars.py。

用真实游戏截图验证/校准头像模板库。

给定一张截图 + 若干「头像方框」（或直接在整幅图上滑窗），
拿模板库对每个方框做归一化相关匹配，报 top-5 与得分。

用法：
    # 已知方框：x y w h 名字（名字可选，用于算准确率）
    python tools/calibrate_avatar.py --lib data/avatar_templates --shot s.png \
        --box 100 400 96 96 大天狗 --box 210 400 96 96 姑获鸟

    # 未知方框，只列 top5
    python tools/calibrate_avatar.py --lib data/avatar_templates --shot s.png --box 100 400 96 96

    # 不指定方框：在 roi 内按网格逐格打分（找头像位置用）
    python tools/calibrate_avatar.py --lib data/avatar_templates --shot s.png \
        --roi 120 330 700 400 --grid 96

输出：每个方框的 top5（名字 + 分数），以及给出名字时的 top1 命中率。
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


def imread(path) -> np.ndarray | None:
    """cv2.imread 在 Windows 中文路径下会失败，走字节读取 + imdecode。"""
    try:
        buf = np.fromfile(str(path), dtype=np.uint8)
    except OSError:
        return None
    if buf.size == 0:
        return None
    return cv2.imdecode(buf, cv2.IMREAD_UNCHANGED)


def load_lib(lib: Path, size: int) -> tuple[list[str], np.ndarray]:
    idx = json.loads((lib / "index.json").read_text(encoding="utf-8"))
    names, vecs = [], []
    for it in idx:
        p = lib / it["files"][str(size)]
        im = imread(p)
        if im is not None and im.ndim == 3:
            im = cv2.cvtColor(im, cv2.COLOR_BGRA2GRAY if im.shape[2] == 4 else cv2.COLOR_BGR2GRAY)
        if im is None:
            continue
        names.append(f"{it['grade']}/{it['name']}")
        vecs.append(im)
    return names, np.stack(vecs)


def score_patch(patch: np.ndarray, names: list[str], vecs: np.ndarray,
                method: int = cv2.TM_CCOEFF_NORMED) -> list[tuple[str, float]]:
    """patch 与每个模板同尺寸时的得分（模板匹配退化为单点相关）。"""
    h, w = vecs.shape[1], vecs.shape[2]
    p = cv2.resize(patch, (w, h), interpolation=cv2.INTER_AREA)
    out = []
    for n, t in zip(names, vecs):
        r = cv2.matchTemplate(p, t, method)
        out.append((n, float(r[0, 0])))
    out.sort(key=lambda x: -x[1])
    return out


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--lib", default="data/avatar_templates")
    ap.add_argument("--shot", required=True)
    ap.add_argument("--size", type=int, default=128)
    ap.add_argument("--box", nargs="+", action="append", default=[],
                    metavar=("X Y W H [NAME]"))
    ap.add_argument("--roi", nargs=4, type=int, default=None, metavar=("X", "Y", "W", "H"))
    ap.add_argument("--grid", type=int, default=0, help="在 roi 内按此步长滑窗")
    ap.add_argument("--top", type=int, default=5)
    args = ap.parse_args()

    img = imread(args.shot)
    if img is not None and img.ndim == 3 and img.shape[2] == 4:
        img = cv2.cvtColor(img, cv2.COLOR_BGRA2BGR)
    if img is None:
        raise SystemExit(f"读不到截图 {args.shot}")
    gray = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    names, vecs = load_lib(Path(args.lib), args.size)
    print(f"模板 {len(names)} 个，尺寸 {vecs.shape[2]}x{vecs.shape[1]}")

    hits = total = 0
    for box in args.box:
        x, y, w, h = (int(v) for v in box[:4])
        truth = box[4] if len(box) > 4 else None
        patch = gray[y:y + h, x:x + w]
        res = score_patch(patch, names, vecs)[: args.top]
        mark = ""
        if truth:
            total += 1
            ok = res[0][0].endswith("/" + truth)
            hits += ok
            mark = "  ✅" if ok else f"  ❌ 应为 {truth}"
        print(f"\n[{x},{y},{w},{h}]" + (f" 真值 {truth}" if truth else "") + mark)
        for n, s in res:
            print(f"   {s:6.3f}  {n}")

    if args.roi and args.grid:
        rx, ry, rw, rh = args.roi
        step, side = args.grid, args.grid
        cells = []
        for y in range(ry, ry + rh - side + 1, step):
            for x in range(rx, rx + rw - side + 1, step):
                res = score_patch(gray[y:y + side, x:x + side], names, vecs)
                cells.append((res[0][1], x, y, res[0][0]))
        cells.sort(reverse=True)
        print("\n网格最优命中（多半就是头像位置）：")
        for s, x, y, n in cells[:10]:
            print(f"   {s:6.3f}  ({x},{y})  {n}")

    if total:
        print(f"\ntop1 命中 {hits}/{total} = {hits / total:.0%}")


if __name__ == "__main__":
    main()
