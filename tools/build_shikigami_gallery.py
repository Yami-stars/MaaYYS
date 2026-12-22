"""从式神皮肤列表截图裁出单头像，生成图库 + manifest。

用法：
    python tools/build_shikigami_gallery.py <截图目录> <输出目录>

截图命名需含式神代码（如 e14a15f0），代码与式神/皮肤名的映射写在
GROUPS / SKINS 两张表里。新增式神时补表即可，不必改裁图逻辑。

注意：截图是 2~3 张卡片横排 + 底部皮肤名，卡片按「亮度列投影」定位；
      PIL 读图（cv2.imread 读不了中文路径）。
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

GROUPS = {
    "e14a15f0": "大天狗", "e70e6158": "大天狗", "7328b567": "大天狗", "ca6c8cfa": "大天狗",
    "f14915b4": "酒吞童子", "2a67094c": "酒吞童子", "9ee7ab18": "酒吞童子",
    "030d660b": "荒川之主", "048ec65e": "荒川之主",
    "fe35e829": "阎魔", "e7d49664": "阎魔", "5e8227d0": "阎魔",
}

SKINS = {
    "e14a15f0": ["默认", "觉醒", "清风雅乐"],
    "e70e6158": ["崇天高云", "云间飞羽", "黑金羽刃"],
    "7328b567": ["安祭", "修羽风眠", "星坠之风"],
    "ca6c8cfa": ["星坠之风", "韶光雅迹"],
    "f14915b4": ["默认", "觉醒", "酒歌狂行"],
    "2a67094c": ["醉歌纵酒", "赤焰狂歌", "战意狂歌"],
    "9ee7ab18": ["狮子狂歌", "响魂醉曲", "修竹青炎"],
    "030d660b": ["默认", "觉醒", "怒涛沧海"],
    "048ec65e": ["片浪海瑚", "远川游浪", "循迹浪间"],
    "fe35e829": ["默认", "觉醒", "清月之辉"],
    "e7d49664": ["花影阑珊", "冥界之主", "雪化粧"],
    "5e8227d0": ["冥昼炎宵", "浮花白蕊"],
}

IDS = {"大天狗": "otengu", "酒吞童子": "shuten", "荒川之主": "aragami", "阎魔": "yama"}


def detect_cards(im: Image.Image) -> list[tuple[int, int]]:
    a = np.asarray(im.convert("RGB")).astype(int)
    h, w = a.shape[:2]
    lum = a.mean(axis=2)
    top = lum[: int(h * 0.76), :]
    mask = (top > 70).sum(axis=0) >= int(top.shape[0] * 0.35)
    segs: list[list[int]] = []
    start: int | None = None
    for x, v in enumerate(mask):
        if v and start is None:
            start = x
        if not v and start is not None:
            if x - start >= 18:
                segs.append([start, x - 1])
            start = None
    if start is not None and w - start >= 18:
        segs.append([start, w - 1])
    # 中间装饰线会把一张卡切成两段，间距小的合并
    merged: list[list[int]] = []
    for seg in segs:
        if merged and seg[0] - merged[-1][1] < 22:
            merged[-1][1] = seg[1]
        else:
            merged.append(seg)
    return [(a, b) for a, b in merged]


def main(src: Path, out: Path) -> None:
    gallery = out / "头像"
    gallery.mkdir(parents=True, exist_ok=True)
    mapping: dict[str, list[str]] = {}
    for p in sorted(src.glob("*.png")):
        code = next((c for c in GROUPS if c in p.name), None)
        if code is None:
            print(f"跳过未登记截图: {p.name}")
            continue
        im = Image.open(p).convert("RGB")
        w, h = im.size  # PIL size = (宽, 高)
        segs = detect_cards(im)
        names = SKINS[code]
        if len(segs) != len(names):
            print(f"卡片数不匹配 {p.name}: 检测到 {len(segs)}，预期 {len(names)}")
            continue
        god = GROUPS[code]
        for (x0, x1), skin in zip(segs, names):
            crop = im.crop((x0 + 2, 0, x1 - 1, int(h * 0.79)))
            filename = f"{skin}.png"
            crop.save(gallery / god / filename)
            mapping.setdefault(god, []).append(filename)
    manifest = {
        "version": 1,
        "shikigami": [
            {"id": IDS[g], "name": g, "aliases": [], "samples": sorted(v)}
            for g, v in sorted(mapping.items())
        ],
    }
    (out / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8"
    )
    print(f"裁出 {sum(len(v) for v in mapping.values())} 张，图库: {gallery}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("用法: python build_shikigami_gallery.py <截图目录> <输出目录>")
    main(Path(sys.argv[1]), Path(sys.argv[2]))
