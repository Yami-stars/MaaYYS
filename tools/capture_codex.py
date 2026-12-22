"""从阴阳师「式神图鉴/纪事」界面批量采集带名式神截图。

前提：游戏窗口已打开并停在式神图鉴页（点过某个式神进入纪事详情）。
用法：python tools/capture_codex.py <输出目录> [数量=20]

每页保存：
  NNNN_full.png    完整客户区截图
  NNNN_card.png    左侧名字卡裁剪（竖排中文）
  NNNN_art.png     中间立绘裁剪
坐标基于 932x525 客户区（当前窗口分辨率）；如窗口尺寸变化需调整常量。
"""
from __future__ import annotations

import ctypes
import json
import sys
import time
from pathlib import Path

import ctypes.wintypes as wt
from PIL import Image, ImageGrab

import numpy as np
from rapidocr_onnxruntime import RapidOCR

KNOWN_NAMES_PATH = Path(__file__).parent.parent / "data/shikigami/pinyin_to_name.json"


def ocr_name(card: Image.Image, ocr: RapidOCR, known: set[str]) -> str:
    """竖排名字卡 -> 中文名。旋转 90° + 缩放后 OCR，再用已知名表纠错。"""
    rot = card.convert("RGB").rotate(90, expand=True)
    scale = 64 / rot.height
    rot = rot.resize((max(1, int(rot.width * scale)), 64))
    try:
        result, _ = ocr(np.asarray(rot))
        raw = "".join(x[1] for x in result) if result else ""
    except Exception:
        raw = ""
    raw = raw.strip()
    # 精确命中
    if raw in known:
        return raw
    # 模糊匹配：已知名中与 OCR 结果最接近的（允许 1 字差）
    best, best_d = raw, 99
    for name in known:
        if not name or len(name) > 8:
            continue
        # 简单的编辑距离（长度差 + 逐字不同数）
        d = abs(len(name) - len(raw)) + sum(
            1 for a, b in zip(name, raw) if a != b
        )
        if d < best_d:
            best, best_d = name, d
    return best if best_d <= 2 else raw

# 客户区坐标（932x525）
CARD_BOX = (65, 90, 125, 320)   # 左侧名字卡
ART_BOX = (180, 40, 700, 500)   # 中间立绘
NEXT_BTN = (595, 450)           # 名字旁的切换箭头


def main():
    out = Path(sys.argv[1] if len(sys.argv) > 1 else "data/shikigami_capture")
    count = int(sys.argv[2]) if len(sys.argv) > 2 else 20
    out.mkdir(parents=True, exist_ok=True)

    u = ctypes.windll.user32
    hwnd = u.FindWindowW(None, "阴阳师-网易游戏")
    if not hwnd:
        raise SystemExit("阴阳师窗口未找到")
    u.SetForegroundWindow(hwnd)
    time.sleep(0.5)
    pt = wt.POINT(0, 0)
    u.ClientToScreen(hwnd, ctypes.byref(pt))
    cr = wt.RECT()
    u.GetClientRect(hwnd, ctypes.byref(cr))
    w, h = cr.right, cr.bottom
    print(f"client {w}x{h} origin {pt.x},{pt.y}")
    if (w, h) != (932, 525):
        print("警告：窗口尺寸非 932x525，裁剪坐标可能不准")

    def click(cx: int, cy: int):
        lp = (cy << 16) | cx
        u.PostMessageW(hwnd, 0x0200, 0, lp)
        u.PostMessageW(hwnd, 0x0201, 1, lp)
        u.PostMessageW(hwnd, 0x0202, 0, lp)

    def grab():
        return ImageGrab.grab(bbox=(pt.x, pt.y, pt.x + w, pt.y + h))

    ocr = RapidOCR()
    p2n = json.loads(KNOWN_NAMES_PATH.read_text(encoding="utf-8"))
    known = set(p2n.values())

    manifest = []
    for i in range(count):
        img = grab()
        img.save(out / f"{i:04d}_full.png")
        card = img.crop(CARD_BOX)
        card.save(out / f"{i:04d}_card.png")
        img.crop(ART_BOX).save(out / f"{i:04d}_art.png")
        name = ocr_name(card, ocr, known)
        manifest.append({"i": i, "card": f"{i:04d}_card.png",
                         "art": f"{i:04d}_art.png", "name": name,
                         "source": "式神图鉴采集"})
        print(f"captured {i}: {name}")
        if i < count - 1:
            click(*NEXT_BTN)
            time.sleep(1.0)
    (out / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8"
    )
    print(f"done: {count} samples -> {out}")


if __name__ == "__main__":
    main()
