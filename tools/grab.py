"""游戏窗口抓图/点击的小工具（PostMessage 点击，PrintWindow 抓图）。

用法：
    python tools/grab.py shot out.png [hwnd]
    python tools/grab.py click x y [hwnd]
    python tools/grab.py find                  # 列出游戏窗口 hwnd 与客户区尺寸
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


def find_window(title: str = "阴阳师") -> int | None:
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
    return found[0] if found else None


def client_size(hwnd: int) -> tuple[int, int]:
    r = wintypes.RECT()
    u.GetClientRect(hwnd, ctypes.byref(r))
    return r.right, r.bottom


def shot(hwnd: int) -> Image.Image:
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


def click(hwnd: int, x: int, y: int, delay: float = 0.05) -> None:
    lp = (y << 16) | x
    u.PostMessageW(hwnd, 0x0200, 0, lp)
    time.sleep(delay)
    u.PostMessageW(hwnd, 0x0201, 1, lp)
    time.sleep(0.06)
    u.PostMessageW(hwnd, 0x0202, 0, lp)


def main() -> None:
    args = sys.argv[1:]
    if not args or args[0] == "find":
        h = find_window()
        print(h, client_size(h) if h else None)
    elif args[0] == "shot":
        out = args[1]
        h = int(args[2]) if len(args) > 2 else find_window()
        shot(h).save(out)
        print("saved", out, client_size(h))
    elif args[0] == "click":
        x, y = int(args[1]), int(args[2])
        h = int(args[3]) if len(args) > 3 else find_window()
        click(h, x, y)
        print("clicked", x, y)


if __name__ == "__main__":
    main()
