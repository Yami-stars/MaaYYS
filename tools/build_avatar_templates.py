"""已废弃（2026-11-28）：目标库 data/avatar_templates 已删除，本脚本仅为方法备份，
现在用的是 build_bust_jpg.py + build_match_templates.py + build_official_avatars.py。

从 1160x1160 立绘生成「头像模板库」。

裁切：立绘是透明底，用 alpha 轮廓定基准 —— 头顶取轮廓首行，
      横向中心取轮廓顶部 10% 各行中点的中位数，
      边长 = max(0.34*轮廓高, 0.28*轮廓宽)，由此得到「头 + 肩」方形。
      实测 0.32~0.38 都能框住头肩，0.34 居中。

输出：
    <out>/<size>/rgb/<品级>/<式神名>.png       透明底
    <out>/<size>/green/<品级>/<式神名>.png     绿幕版（透明处填 RGB(0,255,0)，
                                                Maa 里配 green_mask: true 使用）
    <out>/skins/<品级>/<式神名>__<皮肤>.png     全部皮肤（单尺寸）
    <out>/index.json                           清单
    <out>/_预览.png                             拼图预览
    <out>/_混淆.json                            相似度高的模板对（易误判）

用法：
    python tools/build_avatar_templates.py --out data/avatar_templates \
        --sizes 96,128,160 --skin-size 128
    # 只跑前 N 个看效果：--limit 36
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

SRC = Path("data/wiki_art")
SAFE = re.compile(r'[\\/:*?"<>|\x00-\x1f]')


def figure_geometry(im: Image.Image) -> tuple[np.ndarray, int, int, int, np.ndarray, np.ndarray]:
    """返回 (alpha 掩码, 顶边 y, 轮廓高, 轮廓宽, 每行最左 x, 每行最右 x)。"""
    a = np.asarray(im.getchannel("A")) > 32
    rows = a.any(axis=1)
    if not rows.any():
        z = np.zeros(im.height, dtype=np.int32)
        return a, 0, int(im.height * 0.8), im.width, z, z + im.width - 1
    ys = np.flatnonzero(rows)
    top, bottom = int(ys[0]), int(ys[-1])
    cols = np.flatnonzero(a.any(axis=0))
    fig_w = int(cols[-1] - cols[0]) + 1
    first = np.argmax(a, axis=1).astype(np.int32)
    last = (a.shape[1] - 1 - np.argmax(a[:, ::-1], axis=1)).astype(np.int32)
    return a, top, bottom - top, fig_w, first, last


def head_box(im: Image.Image, k: float = 2.4,
             lo: float = 0.20, hi: float = 0.52) -> tuple[int, int, int]:
    """算「头 + 肩」方形框，返回 (x0, y0, side)。

    头顶下方 3%~13% 轮廓高这一带的轮廓宽度近似头宽（含发），
    边长取 k 倍头宽，再夹在 [lo, hi] × 轮廓高 之间，
    免得带大面积羽翼/金饰的立绘把头缩成一点、也免得宽扁妖兽裁得太小。
    """
    _, top, fig_h, _, first, last = figure_geometry(im)
    b0 = top + int(fig_h * 0.03)
    b1 = max(b0 + 3, top + int(fig_h * 0.13))
    head_w = float(np.median(last[b0:b1] - first[b0:b1] + 1))
    side = int(np.clip(k * head_w, lo * fig_h, hi * fig_h))
    side = max(24, min(side, min(im.width, im.height)))
    cx = int(np.median((first[b0:b1] + last[b0:b1]) // 2))
    x0 = max(0, min(cx - side // 2, im.width - side))
    y0 = max(0, min(top - int(fig_h * 0.02), im.height - side))
    return x0, y0, side


def crop_head(im: Image.Image, k: float = 2.4,
              lo: float = 0.20, hi: float = 0.52) -> Image.Image:
    x0, y0, side = head_box(im, k, lo, hi)
    return im.crop((x0, y0, x0 + side, y0 + side))


def crop_bust(im: Image.Image, part: float = 0.42, pad: float = 0.05) -> Image.Image:
    """裁「头 + 上半身」并把内容填满正方形（游戏头像就是这个观感）。

    1. 取轮廓顶部 part 比例作为上半身区域；
    2. 在该区域内按 alpha 求左右边界（贴内容，不留白）；
    3. 内容居中放进正方形，四周留 pad 边距。
    """
    m = np.asarray(im.getchannel("A")) > 32
    ys = np.flatnonzero(m.any(axis=1))
    if not ys.size:
        return im
    top, bot = int(ys[0]), int(ys[-1])
    fh = bot - top
    y1 = top + max(8, int(fh * part))
    sub = m[top:y1]
    xs = np.flatnonzero(sub.any(axis=0))
    if not xs.size:
        return im
    box = im.crop((int(xs[0]), top, int(xs[-1]) + 1, y1))
    w, h = box.size
    side = int(max(w, h) * (1 + 2 * pad))
    canvas = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    canvas.paste(box, ((side - w) // 2, (side - h) // 2), box)
    return canvas


def load_overrides(path: Path) -> dict:
    """手工钉正的头像框：{"式神名": [x0, y0, side]}，优先于自动裁切。"""
    if path and path.exists():
        return json.loads(path.read_text(encoding="utf-8"))
    return {}


def to_green(sq: Image.Image, size: int) -> Image.Image:
    im = sq.resize((size, size), Image.LANCZOS)
    bg = Image.new("RGB", (size, size), (0, 255, 0))
    bg.paste(im, (0, 0), im)
    return bg


def confusable(gray_vecs: dict[str, np.ndarray], thr: float = 0.93) -> list[dict]:
    """两两算归一化相关系数，挑出过像的对（多半是同角色不同皮肤或近似角色）。"""
    names = list(gray_vecs)
    mat = np.stack([gray_vecs[n] for n in names])
    mat = mat - mat.mean(axis=1, keepdims=True)
    norm = np.linalg.norm(mat, axis=1, keepdims=True)
    unit = mat / np.maximum(norm, 1e-6)
    sim = unit @ unit.T
    out = []
    for i in range(len(names)):
        for j in range(i + 1, len(names)):
            if sim[i, j] >= thr:
                out.append({"a": names[i], "b": names[j], "sim": round(float(sim[i, j]), 3)})
    out.sort(key=lambda x: -x["sim"])
    return out


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=str(SRC))
    ap.add_argument("--out", default="data/avatar_templates")
    ap.add_argument("--sizes", default="96,128,160")
    ap.add_argument("--skin-size", type=int, default=128)
    ap.add_argument("--k", type=float, default=2.4, help="head 模式：边长 = k × 头宽")
    ap.add_argument("--mode", choices=("bust", "head"), default="bust",
                    help="bust=头+上半身填满画面（默认，接近游戏）；head=按头宽取正方形")
    ap.add_argument("--part", type=float, default=0.42, help="bust 模式：取轮廓顶部多少比例")
    ap.add_argument("--pad", type=float, default=0.05, help="bust 模式：四周留白比例")
    ap.add_argument("--limit", type=int, default=0)
    args = ap.parse_args()

    src, out = Path(args.src), Path(args.out)
    sizes = [int(s) for s in args.sizes.split(",") if s.strip()]
    mani = json.loads((src / "manifest.json").read_text(encoding="utf-8"))
    if args.limit:
        mani = mani[: args.limit]

    for s in sizes:
        (out / str(s) / "rgb").mkdir(parents=True, exist_ok=True)
        (out / str(s) / "green").mkdir(parents=True, exist_ok=True)
    (out / "skins").mkdir(parents=True, exist_ok=True)

    ov = load_overrides(out / "_覆盖.json")
    index, vecs = [], {}
    for it in mani:
        grade = SAFE.sub("", it.get("grade") or "其他") or "其他"
        name = SAFE.sub("", it.get("name") or "") or "未命名"
        d = src / it["dir"]
        files = it["files"]
        canon = next((f for f in files if f.startswith("觉醒后")), files[0])

        def cut(im):
            box = ov.get(f"{grade}/{name}") or ov.get(name)
            if box:
                x0, y0, side = (int(v) for v in box[:3])
                return im.crop((x0, y0, x0 + side, y0 + side))
            if args.mode == "bust":
                return crop_bust(im, args.part, args.pad)
            return crop_head(im, args.k)

        art0 = Image.open(d / canon).convert("RGBA")
        sq = cut(art0)
        box = ov.get(f"{grade}/{name}") or ov.get(name) or []
        for s in sizes:
            for kind in ("rgb", "green"):
                sub = out / str(s) / kind / grade
                sub.mkdir(parents=True, exist_ok=True)
                im = sq.resize((s, s), Image.LANCZOS) if kind == "rgb" else to_green(sq, s)
                im.save(sub / f"{name}.png")

        big = sq.resize((args.skin_size, args.skin_size), Image.LANCZOS)
        vecs[f"{grade}/{name}"] = np.asarray(big.convert("L"), dtype=np.float32).ravel()

        skin_files = []
        for f in files:
            label = f.rsplit(".", 1)[0]
            art = art0 if f == canon else Image.open(d / f).convert("RGBA")
            s2 = cut(art).resize((args.skin_size, args.skin_size), Image.LANCZOS)
            srel = f"{grade}/{name}__{label}.png"
            (out / "skins" / grade).mkdir(parents=True, exist_ok=True)
            s2.save(out / "skins" / srel)
            skin_files.append(srel)

        index.append({"seq": it["seq"], "grade": grade, "name": name,
                      "canonical_skin": canon.rsplit(".", 1)[0],
                      "box": list(box),
                      "files": {str(s): f"{s}/rgb/{grade}/{name}.png" for s in sizes},
                      "green": {str(s): f"{s}/green/{grade}/{name}.png" for s in sizes},
                      "skins": skin_files})

        if len(index) % 40 == 0:
            print(f"  .. {len(index)}/{len(mani)}", flush=True)

    (out / "index.json").write_text(
        json.dumps(index, ensure_ascii=False, indent=2), encoding="utf-8")
    conf = confusable(vecs)
    (out / "_混淆.json").write_text(
        json.dumps(conf, ensure_ascii=False, indent=1), encoding="utf-8")

    cell, cols = 96, 12
    rows = (len(index) + cols - 1) // cols
    sheet = Image.new("RGB", (cols * cell, rows * (cell + 14)), (246, 246, 248))
    dr = ImageDraw.Draw(sheet)
    key = str(sizes[-1])
    for i, it in enumerate(index):
        im = Image.open(out / it["files"][key]).convert("RGBA")
        im.thumbnail((cell - 6, cell - 6))
        x, y = (i % cols) * cell, (i // cols) * (cell + 14)
        sheet.paste(im, (x + 3, y + 2), im)
        dr.text((x + 3, y + cell - 4), it["name"][:8], fill=(80, 80, 85))
    sheet.save(out / "_预览.png")

    print(f"done: {len(index)} 个式神 / {sum(len(i['skins']) for i in index)} 张皮肤"
          f" -> {out}  尺寸 {sizes}")
    print(f"混淆对（sim>=0.93）: {len(conf)}")


if __name__ == "__main__":
    main()
