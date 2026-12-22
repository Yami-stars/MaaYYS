"""全量采集阴阳师「式神纪事」页的带名图库。

流程（由用户实测确认）：
  1. 点左下角「全部」按钮 -> 弹出品级级联菜单（呱/N/R/SR/SSR/SP/VR）
  2. 点某个品级 -> 卡片条切换为该品级式神
  3. 横向拖动卡片条滚动；点卡片切换式神
  4. 每个式神采集：整页截图 + 名字卡 + 立绘 + 皮肤缩略图

依赖：Pillow、numpy、rapidocr-onnxruntime
用法：python tools/collect_shikigami.py <输出目录> [--rarities SP,SSR] [--limit N]
"""
from __future__ import annotations

import ctypes
import json
import sys
import time
from ctypes import wintypes as wt
from pathlib import Path

import numpy as np
from PIL import Image, ImageGrab
from rapidocr_onnxruntime import RapidOCR

TITLE = "阴阳师-网易游戏"
u = ctypes.windll.user32
g = ctypes.windll.gdi32

# ---- 期望的客户区尺寸（窗口需先摆到这个尺寸）----
EXPECT_W, EXPECT_H = 1549, 884


# ---------------- Win32 ----------------
class _BIH(ctypes.Structure):
    _fields_ = [
        ("biSize", ctypes.c_uint32), ("biWidth", ctypes.c_int32),
        ("biHeight", ctypes.c_int32), ("biPlanes", ctypes.c_uint16),
        ("biBitCount", ctypes.c_uint16), ("biCompression", ctypes.c_uint32),
        ("biSizeImage", ctypes.c_uint32), ("biXPelsPerMeter", ctypes.c_int32),
        ("biYPelsPerMeter", ctypes.c_int32), ("biClrUsed", ctypes.c_uint32),
        ("biClrImportant", ctypes.c_uint32),
    ]


class Game:
    def __init__(self) -> None:
        self.hwnd = u.FindWindowW(None, TITLE)
        if not self.hwnd:
            raise SystemExit("游戏窗口未找到")
        cr = wt.RECT()
        u.GetClientRect(self.hwnd, ctypes.byref(cr))
        self.W, self.H = cr.right, cr.bottom
        print(f"client {self.W}x{self.H}")

    def client_origin(self) -> tuple[int, int]:
        pt = wt.POINT(0, 0)
        u.ClientToScreen(self.hwnd, ctypes.byref(pt))
        return pt.x, pt.y

    def click(self, x: int, y: int) -> None:
        """客户区坐标点击（PostMessage，已验证对按钮生效）。"""
        lp = (y << 16) | x
        u.PostMessageW(self.hwnd, 0x0200, 0, lp)
        u.PostMessageW(self.hwnd, 0x0201, 1, lp)
        u.PostMessageW(self.hwnd, 0x0202, 0, lp)

    def drag(self, x1: int, y1: int, x2: int, y2: int, steps: int = 20) -> None:
        """真实鼠标拖动（已验证对卡片条生效）。"""
        ox, oy = self.client_origin()
        u.SetForegroundWindow(self.hwnd)
        u.SetCursorPos(ox + x1, oy + y1)
        time.sleep(0.06)
        u.mouse_event(0x0002, 0, 0, 0, 0)
        time.sleep(0.05)
        for i in range(1, steps + 1):
            u.SetCursorPos(ox + x1 + (x2 - x1) * i // steps,
                           oy + y1 + (y2 - y1) * i // steps)
            time.sleep(0.012)
        time.sleep(0.03)
        u.mouse_event(0x0004, 0, 0, 0, 0)

    def shot(self) -> Image.Image:
        """PrintWindow 抓完整客户端（含屏幕外部分）。"""
        cr = wt.RECT()
        u.GetClientRect(self.hwnd, ctypes.byref(cr))
        W, H = cr.right, cr.bottom
        hdc = u.GetDC(self.hwnd)
        mdc = g.CreateCompatibleDC(hdc)
        bmp = g.CreateCompatibleBitmap(hdc, W, H)
        g.SelectObject(mdc, bmp)
        u.PrintWindow(self.hwnd, mdc, 2)
        bi = _BIH()
        bi.biSize = ctypes.sizeof(bi)
        bi.biWidth, bi.biHeight = W, -H
        bi.biPlanes, bi.biBitCount = 1, 32
        buf = ctypes.create_string_buffer(W * H * 4)
        g.GetDIBits(mdc, bmp, 0, H, buf, ctypes.byref(bi), 0)
        g.DeleteObject(bmp)
        g.DeleteDC(mdc)
        u.ReleaseDC(self.hwnd, hdc)
        return Image.frombuffer("RGBA", (W, H), buf, "raw", "BGRA", 0, 1).convert("RGB")


# ---------------- 版面分析 ----------------
def strip_geometry(img: Image.Image) -> tuple[int, int, int]:
    """返回（卡片条中心 y，第一张卡中心 x，卡片间距）。"""
    a = np.asarray(img)
    H, W = a.shape[:2]
    # 选中卡的蓝色边框：B 高、R 低
    blue = (a[:, :, 2] > 150) & (a[:, :, 0] < 120) & (a[:, :, 2] - a[:, :, 0] > 60)
    bottom = blue[int(H * 0.55):, :].copy()
    bottom[:, : int(W * 0.11)] = False  # 排除左下角「全部」按钮
    ys, xs = np.nonzero(bottom)
    if len(ys) == 0:
        return int(H * 0.945), int(W * 0.13), int(W * 0.065)
    cy = int(np.median(ys)) + int(H * 0.55)
    return cy, int(np.median(xs)), int(W * 0.065)


def find_all_button(img: Image.Image, cy: int) -> tuple[int, int]:
    """左下角「全部」六边形：找卡片条同高、最左侧的亮蓝块。"""
    a = np.asarray(img)
    band = a[max(0, cy - 60):cy + 40]
    blue = (band[:, :, 2] > 120) & (band[:, :, 2] - band[:, :, 0] > 40)
    cols = blue.sum(axis=0)
    W = a.shape[1]
    left = cols[: int(W * 0.10)]
    if left.max() > 5:
        return int(np.argmax(left)), cy
    return int(W * 0.062), cy


# ---------------- OCR ----------------
class Reader:
    def __init__(self) -> None:
        self.ocr = RapidOCR()

    def texts(self, img: Image.Image, min_x=0, max_x=10_000, min_y=0, max_y=10_000):
        res, _ = self.ocr(np.asarray(img))
        out = []
        for it in (res or []):
            box, txt = it[0], it[1]
            xs = [p[0] for p in box]
            ys = [p[1] for p in box]
            cx, cy = sum(xs) / 4, sum(ys) / 4
            if min_x <= cx <= max_x and min_y <= cy <= max_y:
                out.append((txt, int(cx), int(cy)))
        return out

    def name(self, img: Image.Image) -> str:
        """左侧竖排名字卡：旋转90°后 OCR。"""
        H, W = img.size[1], img.size[0]
        card = img.crop((int(W * 0.06), int(H * 0.09), int(W * 0.15), int(H * 0.38)))
        rot = card.rotate(90, expand=True)
        scale = 64 / rot.height
        rot = rot.resize((max(1, int(rot.width * scale)), 64))
        res, _ = self.ocr(np.asarray(rot))
        raw = "".join(x[1] for x in res) if res else ""
        return raw.replace("·", "·").strip()

    def rarity_menu(self, img: Image.Image) -> dict[str, tuple[int, int]]:
        """品级菜单按钮：OCR 左侧区域，按字母定位。"""
        H, W = img.size[1], img.size[0]
        found: dict[str, tuple[int, int]] = {}
        for txt, cx, cy in self.texts(img, min_x=0, max_x=int(W * 0.45)):
            t = txt.strip().upper()
            for key in ("SSR", "SR", "SP", "VR", "R", "N", "呱"):
                if t == key and key not in found:
                    found[key] = (cx, cy)
        return found


# ---------------- 采集 ----------------
def collect(out: Path, rarities: list[str], limit: int | None) -> None:
    out.mkdir(parents=True, exist_ok=True)
    gme = Game()
    if (gme.W, gme.H) != (EXPECT_W, EXPECT_H):
        print(f"警告：客户区 {gme.W}x{gme.H} != {EXPECT_W}x{EXPECT_H}，版面检测可能不准")
    rd = Reader()

    img0 = gme.shot()
    cy, sel_x, pitch = strip_geometry(img0)
    all_x, all_y = find_all_button(img0, cy)
    print(f"strip y={cy} sel_x={sel_x} pitch={pitch} 全部=({all_x},{all_y})")

    manifest: list[dict] = []
    for rar in rarities:
        print(f"=== {rar} ===")
        gme.click(all_x, all_y)
        time.sleep(1.2)
        menu = rd.rarity_menu(gme.shot())
        print("  menu:", menu)
        if rar not in menu:
            print(f"  跳过：菜单里找不到 {rar}")
            gme.click(all_x, all_y)  # 关掉菜单
            time.sleep(0.6)
            continue
        mx, my = menu[rar]
        gme.click(mx, my)
        time.sleep(2.0)

        img = gme.shot()
        cy, sel_x, pitch = strip_geometry(img)
        seen: set[str] = set()
        idx = 0
        while True:
            img = gme.shot()
            cy, sel_x, pitch = strip_geometry(img)
            name = rd.name(img)
            key = f"{rar}_{name}"
            if key in seen:
                print(f"  {rar}: 回到已见 {name}，结束该品级")
                break
            seen.add(key)
            idx += 1
            full = out / f"{rar}_{idx:03d}_{name or 'unknown'}.png"
            img.save(full)
            H, W = img.size[1], img.size[0]
            img.crop((int(W * 0.05), int(H * 0.08), int(W * 0.16), int(H * 0.40))).save(
                out / f"{rar}_{idx:03d}_{name or 'unknown'}_card.png")
            img.crop((int(W * 0.10), int(H * 0.06), int(W * 0.55), int(H * 0.90))).save(
                out / f"{rar}_{idx:03d}_{name or 'unknown'}_art.png")
            img.crop((int(W * 0.52), int(H * 0.38), int(W * 0.72), int(H * 0.66))).save(
                out / f"{rar}_{idx:03d}_{name or 'unknown'}_skin.png")
            manifest.append({"rarity": rar, "name": name, "file": full.name})
            print(f"  [{rar} {idx}] {name}")
            if limit and idx >= limit:
                break
            # 前进一张：向左拖一格，再点原选中位置
            gme.drag(sel_x + pitch * 2, cy, sel_x + pitch, cy)
            time.sleep(0.8)
            gme.click(sel_x, cy)
            time.sleep(1.4)
        if limit:
            break

    (out / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"done: {len(manifest)} -> {out}")


def main() -> None:
    args = sys.argv[1:]
    if not args:
        raise SystemExit(__doc__)
    out = Path(args[0])
    rarities = ["SP", "SSR", "SR", "R", "N", "呱", "VR"]
    limit = None
    if "--rarities" in args:
        rarities = args[args.index("--rarities") + 1].split(",")
    if "--limit" in args:
        limit = int(args[args.index("--limit") + 1])
    collect(out, rarities, limit)


if __name__ == "__main__":
    main()
