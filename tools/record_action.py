"""记录用户在游戏窗口内的鼠标操作（点击/拖动），用于复现正确的交互方式。

用法：python tools/record_action.py [持续秒数=30]
输出：debug/action_log.json + debug/rec_NN.png（每次按下前/松开后各一张）
"""
from __future__ import annotations

import ctypes
import json
import sys
import time
from pathlib import Path

import ctypes.wintypes as wt
from PIL import ImageGrab

u = ctypes.windll.user32
TITLE = "阴阳师-网易游戏"


def main() -> None:
    secs = float(sys.argv[1]) if len(sys.argv) > 1 else 30.0
    hwnd = u.FindWindowW(None, TITLE)
    if not hwnd:
        raise SystemExit("游戏窗口未找到")

    pt = wt.POINT(0, 0)
    u.ClientToScreen(hwnd, ctypes.byref(pt))
    cr = wt.RECT()
    u.GetClientRect(hwnd, ctypes.byref(cr))
    ox, oy, W, H = pt.x, pt.y, cr.right, cr.bottom
    print(f"client {W}x{H} origin {ox},{oy} 记录 {secs}s ...", flush=True)

    def grab(tag: str, idx: int) -> str:
        p = f"debug/rec_{idx:02d}_{tag}.png"
        ImageGrab.grab(bbox=(ox, oy, ox + W, oy + H)).save(p)
        return p

    log: list[dict] = []
    last_down = False
    idx = 0
    t0 = time.time()
    while time.time() - t0 < secs:
        c = wt.POINT()
        u.GetCursorPos(ctypes.byref(c))
        down = bool(u.GetAsyncKeyState(0x01) & 0x8000)
        cx, cy = c.x - ox, c.y - oy
        inside = 0 <= cx < W and 0 <= cy < H
        if down and not last_down and inside:
            idx += 1
            log.append({"ev": "down", "x": cx, "y": cy,
                        "t": round(time.time() - t0, 2),
                        "shot": grab("down", idx)})
            print(f"[down] ({cx},{cy})", flush=True)
        elif not down and last_down:
            log.append({"ev": "up", "x": cx, "y": cy, "t": round(time.time() - t0, 2)})
            print(f"[up]   ({cx},{cy})", flush=True)
        last_down = down
        time.sleep(0.02)

    Path("debug/action_log.json").write_text(
        json.dumps({"client": [W, H], "events": log}, ensure_ascii=False, indent=2),
        encoding="utf-8",
    )
    print("done", len(log), "events -> debug/action_log.json", flush=True)


if __name__ == "__main__":
    main()
