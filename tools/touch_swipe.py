"""用 Windows 触摸注入 API（InjectTouchInput）模拟滑动/点击。

阴阳师 PC 客户端是移动端移植，滑动只认触摸事件，普通鼠标拖拽无效。
用法：
  python tools/touch_swipe.py swipe x1 y1 x2 y2 [时长ms]
  python tools/touch_swipe.py tap x y
坐标是屏幕绝对坐标（物理像素）。
"""
from __future__ import annotations

import ctypes
import sys
import time
from ctypes import wintypes as wt

user32 = ctypes.windll.user32

PT_TOUCH = 0x00000002
POINTER_FLAG_NEW = 0x00000001
POINTER_FLAG_INRANGE = 0x00000002
POINTER_FLAG_INCONTACT = 0x00000004
POINTER_FLAG_DOWN = 0x00000010
POINTER_FLAG_UPDATE = 0x00000020
POINTER_FLAG_UP = 0x00000040
POINTER_FLAG_PRIMARY = 0x00002000

TOUCH_MASK_CONTACTAREA = 0x00000001
TOUCH_MASK_ORIENTATION = 0x00000002
TOUCH_MASK_PRESSURE = 0x00000004

TOUCH_FEEDBACK_DEFAULT = 0x1
MAX_TOUCH_COUNT = 10


class POINTER_INFO(ctypes.Structure):
    _fields_ = [
        ("pointerType", ctypes.c_uint32),
        ("pointerId", ctypes.c_uint32),
        ("frameId", ctypes.c_uint32),
        ("pointerFlags", ctypes.c_uint32),
        ("sourceDevice", ctypes.c_void_p),
        ("hwndTarget", ctypes.c_void_p),
        ("ptPixelLocation", wt.POINT),
        ("ptHimetricLocation", wt.POINT),
        ("ptPixelLocationRaw", wt.POINT),
        ("ptHimetricLocationRaw", wt.POINT),
        ("dwTime", ctypes.c_uint32),
        ("historyCount", ctypes.c_uint32),
        ("InputData", ctypes.c_int32),
        ("dwKeyStates", ctypes.c_uint32),
        ("PerformanceCount", ctypes.c_uint64),
        ("ButtonChangeType", ctypes.c_int32),
    ]


class POINTER_TOUCH_INFO(ctypes.Structure):
    _fields_ = [
        ("pointerInfo", POINTER_INFO),
        ("touchFlags", ctypes.c_uint32),
        ("touchMask", ctypes.c_uint32),
        ("rcContact", wt.RECT),
        ("rcContactRaw", wt.RECT),
        ("orientation", ctypes.c_uint32),
        ("pressure", ctypes.c_uint32),
    ]


def _make(x: int, y: int, flags: int, pid: int = 1) -> POINTER_TOUCH_INFO:
    ti = POINTER_TOUCH_INFO()
    ti.pointerInfo.pointerType = PT_TOUCH
    ti.pointerInfo.pointerId = pid
    ti.pointerInfo.pointerFlags = flags
    ti.pointerInfo.ptPixelLocation = wt.POINT(x, y)
    ti.pointerInfo.ptPixelLocationRaw = wt.POINT(x, y)
    ti.pointerInfo.ptHimetricLocation = wt.POINT(x, y)
    ti.pointerInfo.ptHimetricLocationRaw = wt.POINT(x, y)
    ti.touchFlags = 0
    ti.touchMask = TOUCH_MASK_CONTACTAREA | TOUCH_MASK_PRESSURE
    ti.rcContact = wt.RECT(x - 2, y - 2, x + 2, y + 2)
    ti.rcContactRaw = wt.RECT(x - 2, y - 2, x + 2, y + 2)
    ti.orientation = 90
    ti.pressure = 32000
    return ti


def init_touch() -> None:
    if not user32.InitializeTouchInjection(MAX_TOUCH_COUNT, TOUCH_FEEDBACK_DEFAULT):
        raise ctypes.WinError(ctypes.get_last_error())


def inject(ti: POINTER_TOUCH_INFO) -> None:
    if not user32.InjectTouchInput(1, ctypes.byref(ti)):
        raise ctypes.WinError(ctypes.get_last_error())


def swipe(x1: int, y1: int, x2: int, y2: int, duration_ms: int = 350, steps: int = 16) -> None:
    init_touch()
    inject(_make(x1, y1, POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE |
                 POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY))
    delay = duration_ms / 1000.0 / steps
    for i in range(1, steps + 1):
        time.sleep(delay)
        x = x1 + (x2 - x1) * i // steps
        y = y1 + (y2 - y1) * i // steps
        inject(_make(x, y, POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE |
                     POINTER_FLAG_INCONTACT))
    time.sleep(0.02)
    inject(_make(x2, y2, POINTER_FLAG_UP))


def tap(x: int, y: int) -> None:
    init_touch()
    inject(_make(x, y, POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE |
                 POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY))
    time.sleep(0.06)
    inject(_make(x, y, POINTER_FLAG_UP))


def main() -> None:
    if len(sys.argv) < 4:
        raise SystemExit(__doc__)
    mode = sys.argv[1]
    if mode == "swipe":
        x1, y1, x2, y2 = map(int, sys.argv[2:6])
        dur = int(sys.argv[6]) if len(sys.argv) > 6 else 350
        swipe(x1, y1, x2, y2, dur)
        print(f"swipe ({x1},{y1})->({x2},{y2}) {dur}ms")
    elif mode == "tap":
        x, y = int(sys.argv[2]), int(sys.argv[3])
        tap(x, y)
        print(f"tap ({x},{y})")
    else:
        raise SystemExit("mode must be swipe|tap")


if __name__ == "__main__":
    main()
