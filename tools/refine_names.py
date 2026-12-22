"""对已采集的式神截图重新 OCR 名字（加宽裁剪窗口，修正漏字）。

之前的采集窗口是 ±60px，6~7 字的长名（如「天剑韧心鬼切」）会被切掉尾字。

用法：python tools/refine_names.py <采集目录>
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageOps
from rapidocr_onnxruntime import RapidOCR

NAME_Y0, NAME_Y1 = 824, 848
SAFE = re.compile(r"[\\/:*?\"<>|\x00-\x1f]")


def selected_cx(img: Image.Image) -> int | None:
    """用青色选中边框定位选中卡中心（实测边框在 736..741 / 856..860）。"""
    a = np.asarray(img.convert("RGB")).astype(int)[725:830]
    R, G, B = a[:, :, 0], a[:, :, 1], a[:, :, 2]
    m = (B > 150) & (G > 120) & ((B - R) > 60)
    cols = m.sum(axis=0)
    idx = [i for i, c in enumerate(cols) if c >= 12]
    groups: list[list[int]] = []
    for x in idx:
        if groups and x - groups[-1][-1] <= 4:
            groups[-1].append(x)
        else:
            groups.append([x])
    gs = [(g[0], g[-1]) for g in groups if g[-1] - g[0] <= 10]
    for i in range(len(gs) - 1):
        gap = gs[i + 1][0] - gs[i][1]
        if 104 <= gap <= 128:
            return (gs[i][1] + gs[i + 1][0]) // 2
    return None


def ocr_name(ocr, img: Image.Image, cx: int) -> tuple[str, float]:
    """只跑识别模型（不检测），对单行名字最有效。返回 (文字, 置信度)。"""
    best, best_sc = "", 0.0
    for pad, y0, y1, sc in ((58, 822, 850, 3), (54, 823, 849, 4)):
        c = img.crop((max(0, cx - pad), y0, min(img.width, cx + pad), y1)).convert("L")
        c = ImageOps.autocontrast(c)
        d = c.resize((c.width * sc, c.height * sc)).convert("RGB")
        try:
            res, _ = ocr(np.asarray(d), use_det=False, use_cls=False, use_rec=True)
        except Exception:
            continue
        if not res:
            continue
        txt = "".join(i[1] for i in res).strip().replace(" ", "")
        txt = re.sub(r"[^\u4e00-\u9fffA-Za-z0-9·]", "", txt)
        score = sum(float(i[2]) for i in res) / len(res)
        if len(txt) > len(best) or (len(txt) == len(best) and score > best_sc):
            best, best_sc = txt, score
    return best, best_sc


def main() -> None:
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    d = Path(sys.argv[1])
    mf = d / "manifest.json"
    manifest = json.loads(mf.read_text(encoding="utf-8"))
    ocr = RapidOCR()

    changed = 0
    for m in manifest:
        p = d / m["file"]
        if not p.exists():
            continue
        img = Image.open(p).convert("RGB")
        pos = [int(m.get("x") or 798)]
        best = ("", 0.0)
        for c in pos:
            t, sc = ocr_name(ocr, img, c)
            if len(t) >= 2 and sc > best[1]:
                best = (t, sc)
        new = best[0]
        if not new or len(new) < 2:
            continue
        old = m["name"]
        if new and new != old and len(new) >= len(old):
            m["name"] = new
            stem_old = f"{m['seq']:04d}_{SAFE.sub('', old)}"
            stem_new = f"{m['seq']:04d}_{SAFE.sub('', new)}"
            for suf in ("_full.png", "_art.png", "_skin.png", "_strip.png"):
                a, b = d / (stem_old + suf), d / (stem_new + suf)
                if a.exists() and not b.exists():
                    a.rename(b)
            m["file"] = f"{stem_new}_full.png"
            changed += 1
            print(f"[{m['seq']}] {old!r} -> {new!r}")
        if m["seq"] % 30 == 0:
            mf.write_text(json.dumps(manifest, ensure_ascii=False, indent=2),
                          encoding="utf-8")
    mf.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"refine done: {changed} 个名字被修正 -> {d}")


if __name__ == "__main__":
    main()
