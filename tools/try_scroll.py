"""试各种「横向滚动卡片条」的输入方式，判断游戏吃哪一种。

用法：
    python tools/try_scroll.py drag  [hwnd]    # 合成拖动（带中间移动）
    python tools/try_scroll.py wheel [hwnd]    # 滚轮
    python tools/try_scroll.py keys  [hwnd]    # 左右方向键

每种方式都会在前后各抓一张图，打印卡片行的变化量（平均像素差），
>1 基本可以认为「滚动了」。
"""
from __future__ import annotations

import ctypes
import sys
import time
from ctypes import wintypes

import numpy as np

sys.path.insert(0, __file__.rsplit("\\", 1)[0])
from grab import client_size, find_window, shot  # noqa: E402

u = ctypes.windll.user32

WM_MOUSEMOVE, WM_LBUTTONDOWN, WM_LBUTTONUP = 0x0200, 0x0201, 0x0202
WM_MOUSEWHEEL = 0x020A
WM_KEYDOWN, WM_KEYUP = 0x0100, 0x0101
VK_LEFT, VK_RIGHT = 0x25, 0x27


def lp(x: int, y: int) -> int:
    return (y << 16) | x


def row_diff(before, after) -> float:
    a = np.asarray(before).astype(int)
    b = np.asarray(after).astype(int)
    h = a.shape[0]
    return float(np.abs(a[int(h * 0.66):int(h * 0.90)] - b[int(h * 0.66):int(h * 0.90)]).mean())


def drag(hwnd: int) -> None:
    w, h = client_size(hwnd)
    y = int(h * 0.78)
    x1, x2 = int(w * 0.84), int(w * 0.17)
    u.PostMessageW(hwnd, WM_MOUSEMOVE, 0, lp(x1, y))
    time.sleep(0.05)
    u.PostMessageW(hwnd, WM_LBUTTONDOWN, 1, lp(x1, y))
    time.sleep(0.08)
    steps = 24
    for i in range(1, steps + 1):
        x = x1 + (x2 - x1) * i // steps
        u.PostMessageW(hwnd, WM_MOUSEMOVE, 1, lp(x, y))
        time.sleep(0.02)
    time.sleep(0.05)
    u.PostMessageW(hwnd, WM_LBUTTONUP, 0, lp(x2, y))


def wheel(hwnd: int, delta: int = -120) -> None:
    w, h = client_size(hwnd)
    # 滚轮消息的 lParam 用屏幕坐标，但 PostMessage 到窗口时按客户区近似即可
    u.PostMessageW(hwnd, WM_MOUSEWHEEL, (delta & 0xFFFF) << 16, lp(int(w * 0.5), int(h * 0.78)))


def keys(hwnd: int, vk: int = VK_RIGHT) -> None:
    u.PostMessageW(hwnd, WM_KEYDOWN, vk, 0)
    time.sleep(0.05)
    u.PostMessageW(hwnd, WM_KEYUP, vk, 0)


def main() -> None:
    mode = sys.argv[1] if len(sys.argv) > 1 else "drag"
    hwnd = int(sys.argv[2]) if len(sys.argv) > 2 else find_window()
    if not hwnd:
        print("找不到游戏窗口")
        return
    before = shot(hwnd)
    if mode == "drag":
        drag(hwnd)
    elif mode == "wheel":
        for _ in range(3):
            wheel(hwnd)
            time.sleep(0.2)
    elif mode == "keys":
        for _ in range(3):
            keys(hwnd)
            time.sleep(0.2)
    else:
        print("未知模式", mode)
        return
    time.sleep(0.8)
    after = shot(hwnd)
    print(f"{mode}: 卡片行平均差 {row_diff(before, after):.2f}")
    after.save(f"data/scroll_{mode}.png")
    print(f"saved data/scroll_{mode}.png")


if __name__ == "__main__":
    main()
