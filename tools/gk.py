"""游戏窗口操作小工具（自动还原 + 截图 + 点击）。

比 grab.py 多一步「先 SW_RESTORE」：阴阳师窗口失去前台会自动最小化，
最小化时 PrintWindow 抓到 0 尺寸，PIL 会直接报 cannot write empty image。

用法：
    python tools/gk.py shot out.png
    python tools/gk.py click x y [x2 y2 ...]
    python tools/gk.py drag x1 y1 x2 y2
    python tools/gk.py info
"""
from __future__ import annotations

import ctypes
import sys
import time
from ctypes import wintypes

from PIL import Image

u = ctypes.windll.user32
g = ctypes.windll.gdi32


class BMIH(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", ctypes.c_long),
                ("biHeight", ctypes.c_long), ("biPlanes", wintypes.WORD),
                ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", ctypes.c_long),
                ("biYPelsPerMeter", ctypes.c_long), ("biClrUsed", wintypes.DWORD),
                ("biClrImportant", wintypes.DWORD)]


def find_window(title: str = "阴阳师") -> int:
    found: list[int] = []
    CB = ctypes.WINFUNCTYPE(ctypes.c_bool, wintypes.HWND, wintypes.LPARAM)

    def cb(h, _):
        if u.IsWindowVisible(h):
            n = u.GetWindowTextLengthW(h)
            if n:
                b = ctypes.create_unicode_buffer(n + 1)
                u.GetWindowTextW(h, b, n + 1)
                if title in b.value:
                    found.append(h)
        return True

    u.EnumWindows(CB(cb), 0)
    if not found:
        raise SystemExit("找不到游戏窗口")
    return found[0]


def ensure(hwnd: int) -> None:
    """最小化就还原，并等客户区尺寸有效。"""
    for _ in range(12):
        if not u.IsIconic(hwnd):
            r = wintypes.RECT()
            u.GetClientRect(hwnd, ctypes.byref(r))
            if r.right > 0 and r.bottom > 0:
                return
        u.ShowWindow(hwnd, 9)  # SW_RESTORE
        time.sleep(0.35)
    raise SystemExit("窗口无法还原")


def client_size(hwnd: int) -> tuple[int, int]:
    r = wintypes.RECT()
    u.GetClientRect(hwnd, ctypes.byref(r))
    return r.right, r.bottom


def shot(hwnd: int) -> Image.Image:
    ensure(hwnd)
    w, h = client_size(hwnd)
    hdc = u.GetDC(hwnd)
    mdc = g.CreateCompatibleDC(hdc)
    bmp = g.CreateCompatibleBitmap(hdc, w, h)
    g.SelectObject(mdc, bmp)
    u.PrintWindow(hwnd, mdc, 3)
    bi = BMIH()
    bi.biSize = ctypes.sizeof(BMIH)
    bi.biWidth, bi.biHeight = w, -h
    bi.biPlanes, bi.biBitCount, bi.biCompression = 1, 32, 0
    buf = ctypes.create_string_buffer(w * h * 4)
    g.GetDIBits(mdc, bmp, 0, h, buf, ctypes.byref(bi), 0)
    g.DeleteObject(bmp)
    g.DeleteDC(mdc)
    u.ReleaseDC(hwnd, hdc)
    return Image.frombuffer("RGBA", (w, h), buf, "raw", "BGRA", 0, 1).convert("RGB")


def click(hwnd: int, x: int, y: int) -> None:
    lp = (y << 16) | x
    u.PostMessageW(hwnd, 0x0200, 0, lp)
    time.sleep(0.05)
    u.PostMessageW(hwnd, 0x0201, 1, lp)
    time.sleep(0.06)
    u.PostMessageW(hwnd, 0x0202, 0, lp)


def drag(hwnd: int, x1: int, y1: int, x2: int, y2: int, steps: int = 24) -> None:
    u.PostMessageW(hwnd, 0x0200, 0, (y1 << 16) | x1)
    time.sleep(0.05)
    u.PostMessageW(hwnd, 0x0201, 1, (y1 << 16) | x1)
    for i in range(1, steps + 1):
        x = x1 + (x2 - x1) * i // steps
        y = y1 + (y2 - y1) * i // steps
        u.PostMessageW(hwnd, 0x0200, 1, (y << 16) | x)
        time.sleep(0.014)
    u.PostMessageW(hwnd, 0x0202, 0, (y2 << 16) | x2)


def main() -> None:
    args = sys.argv[1:]
    if not args:
        raise SystemExit(__doc__)
    hwnd = find_window()
    cmd = args[0]
    if cmd == "info":
        ensure(hwnd)
        print(f"hwnd={hwnd} client={client_size(hwnd)}")
    elif cmd == "shot":
        shot(hwnd).save(args[1])
        print(f"saved {args[1]} {client_size(hwnd)}")
    elif cmd == "click":
        ensure(hwnd)
        nums = [int(v) for v in args[1:]]
        for i in range(0, len(nums) - 1, 2):
            click(hwnd, nums[i], nums[i + 1])
            print(f"clicked {nums[i]},{nums[i + 1]}")
            time.sleep(0.45)
    elif cmd == "drag":
        ensure(hwnd)
        x1, y1, x2, y2 = (int(v) for v in args[1:5])
        drag(hwnd, x1, y1, x2, y2)
        print(f"dragged {x1},{y1} -> {x2},{y2}")
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
