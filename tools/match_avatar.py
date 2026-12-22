"""已废弃（2026-11-28）：目标库 data/avatar_templates 已删除，本脚本仅为方法备份，
现在用的是 build_bust_jpg.py + build_match_templates.py + build_official_avatars.py。

按「特征点匹配」在头像库里认卡片（与 Maa 的 FeatureMatch 同一思路）。

骨架：ORB 提取描述子 -> knn 匹配 -> 0.75 比率筛选 -> 取命中数最多的式神。

用法：
    # 单个卡片框（x y w h）
    python tools/match_avatar.py --shot s.png --box 46 152 74 80 --top 5

    # 直接在 ROI 上按网格逐个识别（4 列 3 行那种列表）
    python tools/match_avatar.py --shot s.png --grid 46 152 4 3 78 92 74 80
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

LIB = Path("data/avatar_templates")
SRC = Path("data/wiki_art")


def imread(p) -> np.ndarray | None:
    try:
        buf = np.fromfile(str(p), dtype=np.uint8)
    except OSError:
        return None
    return cv2.imdecode(buf, cv2.IMREAD_UNCHANGED) if buf.size else None


def gray_of_art(path: Path) -> np.ndarray:
    """立绘 → 灰度（透明处填中性灰，避免黑边干扰特征）。"""
    im = Image.open(path).convert("RGBA")
    flat = Image.new("RGBA", im.size, (128, 128, 128, 255))
    flat.alpha_composite(im)
    return cv2.cvtColor(np.array(flat.convert("RGB")), cv2.COLOR_RGB2GRAY)


def build_db(orb: cv2.ORB, min_kp: int = 8) -> list[tuple[str, str, np.ndarray]]:
    """skins 里的路径 {品级}/{名}__{皮肤}.png 反推原立绘 {品级}/{名}/{皮肤}.png。"""
    idx = json.loads((LIB / "index.json").read_text(encoding="utf-8"))
    db = []
    for it in idx:
        for rel in it["skins"]:
            grade, rest = rel.split("/", 1)
            name, fname = rest.split("__", 1)
            path = SRC / grade / name / fname
            if not path.exists():
                path = LIB / "skins" / rel
            kp, des = orb.detectAndCompute(gray_of_art(path), None)
            if des is not None and len(kp) >= min_kp:
                db.append((name, rel, des))
    return db


def rank(patch: np.ndarray, db, bf: cv2.BFMatcher) -> list[tuple[str, int]]:
    big = cv2.resize(patch, (patch.shape[1] * 3, patch.shape[0] * 3),
                     interpolation=cv2.INTER_CUBIC)
    orb = cv2.ORB_create(nfeatures=600, fastThreshold=8)
    _kp, des = orb.detectAndCompute(big, None)
    if des is None:
        return []
    scores: dict[str, int] = {}
    for name, _f, d2 in db:
        m = bf.knnMatch(des, d2, k=2)
        good = sum(1 for x in m if len(x) == 2 and x[0].distance < 0.75 * x[1].distance)
        scores[name] = max(scores.get(name, 0), good)
    return sorted(scores.items(), key=lambda kv: -kv[1])


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--shot", required=True)
    ap.add_argument("--box", nargs=4, type=int, default=None, metavar=("X", "Y", "W", "H"))
    ap.add_argument("--grid", nargs=8, type=int, default=None,
                    metavar=("X", "Y", "COLS", "ROWS", "DX", "DY", "W", "H"))
    ap.add_argument("--top", type=int, default=5)
    args = ap.parse_args()

    shot = imread(args.shot)
    if shot is None:
        raise SystemExit(f"读不到 {args.shot}")
    if shot.ndim == 3 and shot.shape[2] == 4:
        shot = cv2.cvtColor(shot, cv2.COLOR_BGRA2BGR)
    g = cv2.cvtColor(shot, cv2.COLOR_BGR2GRAY)

    orb = cv2.ORB_create(nfeatures=600, fastThreshold=8)
    db = build_db(orb)
    print(f"特征库 {len(db)} 张（{len({n for n, _, _ in db})} 个式神）")
    bf = cv2.BFMatcher(cv2.NORM_HAMMING)

    boxes = []
    if args.box:
        boxes = [tuple(args.box)]
    elif args.grid:
        x, y, cols, rows, dx, dy, w, h = args.grid
        boxes = [(x + c * dx, y + r * dy, w, h)
                 for r in range(rows) for c in range(cols)]

    for (x, y, w, h) in boxes:
        res = rank(g[y:y + h, x:x + w], db, bf)[: args.top]
        head = "  ".join(f"{n}:{s}" for n, s in res[:3])
        flag = "" if len(res) < 2 or res[0][1] >= 2 * res[1][1] else "  (低置信)"
        print(f"[{x},{y},{w},{h}] {head}{flag}")


if __name__ == "__main__":
    main()
