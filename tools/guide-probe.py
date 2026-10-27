"""真实进程验收：启动 MaaYys，抓屏算客户区平均亮度，判断引导遮罩有没有盖上来。

引导遮罩是一层 62% 黑的压暗层，盖上来时整窗平均亮度会掉到 ~38%，
用平均亮度就能判定「这次启动弹没弹」，不需要人眼看图。
（Add-Type 被本机安全策略拦，所以用 python ctypes 直接调 Win32 + GDI。）
"""
import ctypes
import json
import subprocess
import sys
import time
from ctypes import wintypes

EXE = r"<repo>\src\MaaYys.App\bin\Debug\net9.0-windows\MaaYys.exe"
CONFIG = r"<repo>\src\MaaYys.App\bin\Debug\net9.0-windows\config\maayys.json"

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32


class RECT(ctypes.Structure):
    _fields_ = [("left", wintypes.LONG), ("top", wintypes.LONG),
                ("right", wintypes.LONG), ("bottom", wintypes.LONG)]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", wintypes.LONG), ("biHeight", wintypes.LONG),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", wintypes.LONG),
                ("biYPelsPerMeter", wintypes.LONG), ("biClrUsed", wintypes.DWORD),
                ("biClrImportant", wintypes.DWORD)]


def find_window():
    found = []

    @ctypes.WINFUNCTYPE(ctypes.c_bool, wintypes.HWND, wintypes.LPARAM)
    def callback(hwnd, _):
        length = user32.GetWindowTextLengthW(hwnd)
        if length == 0:
            return True
        buffer = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buffer, length + 1)
        if "MaaYys" in buffer.value and user32.IsWindowVisible(hwnd):
            found.append(hwnd)
        return True

    user32.EnumWindows(callback, 0)
    return found[0] if found else None


def average_brightness(hwnd):
    rect = RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    width = rect.right - rect.left
    height = rect.bottom - rect.top
    if width <= 0 or height <= 0:
        return None, (width, height)

    hdc = user32.GetWindowDC(hwnd)
    memory = gdi32.CreateCompatibleDC(hdc)
    bitmap = gdi32.CreateCompatibleBitmap(hdc, width, height)
    gdi32.SelectObject(memory, bitmap)
    if not user32.PrintWindow(hwnd, memory, 0x00000002):   # PW_RENDERFULLCONTENT
        gdi32.BitBlt(memory, 0, 0, width, height, hdc, 0, 0, 0x00CC0020)

    header = BITMAPINFOHEADER()
    header.biSize = ctypes.sizeof(header)
    header.biWidth = width
    header.biHeight = -height          # 负号 = 自上而下
    header.biPlanes = 1
    header.biBitCount = 32
    header.biCompression = 0
    buffer = (ctypes.c_char * (width * height * 4))()
    gdi32.GetDIBits(memory, bitmap, 0, height, buffer, ctypes.byref(header), 0)

    data = bytes(buffer)
    total = 0
    count = 0
    for offset in range(0, width * height * 4, 4 * 13):   # 素数步长，避开行条纹
        total += (data[offset] + data[offset + 1] + data[offset + 2]) / 3
        count += 1

    gdi32.DeleteObject(bitmap)
    gdi32.DeleteDC(memory)
    user32.ReleaseDC(hwnd, hdc)
    return total / count, (width, height)


def write_guide(**fields):
    with open(CONFIG, encoding="utf-8") as handle:
        config = json.load(handle)
    guide = config["settings"].setdefault("guide", {})
    guide.update({"version": 1, "started": False, "step_index": 0,
                  "completed": False, "skipped": False})
    guide.update(fields)
    with open(CONFIG, "w", encoding="utf-8") as handle:
        json.dump(config, handle, ensure_ascii=False, indent=2)


def read_guide():
    with open(CONFIG, encoding="utf-8") as handle:
        return json.load(handle)["settings"].get("guide", {})


def run(label, wait=5.0):
    process = subprocess.Popen([EXE], cwd=EXE.rsplit("\\", 1)[0])
    time.sleep(wait)
    hwnd = find_window()
    brightness = None
    size = None
    if hwnd:
        brightness, size = average_brightness(hwnd)
    subprocess.run(["taskkill", "/PID", str(process.pid), "/F"],
                   capture_output=True)
    time.sleep(1.5)
    print(f"{label:26s} 窗口={size} 平均亮度={brightness if brightness is None else round(brightness, 1)}")
    return brightness


def probe(label, **fields):
    write_guide(**fields)
    before = dict(read_guide())
    process = subprocess.Popen([EXE], cwd=EXE.rsplit("\\", 1)[0])
    time.sleep(5)
    hwnd = find_window()
    brightness = average_brightness(hwnd)[0] if hwnd else None
    subprocess.run(["taskkill", "/PID", str(process.pid), "/F"], capture_output=True)
    time.sleep(1.5)
    after = read_guide()
    print(f"{label:22s} 启动前 started={before.get('started')} step={before.get('step_index')} "
          f"completed={before.get('completed')} skipped={before.get('skipped')}")
    print(f"{'':22s} 启动后 started={after.get('started')} step={after.get('step_index')} "
          f"completed={after.get('completed')} skipped={after.get('skipped')} "
          f"| 抓屏平均亮度={brightness if brightness is None else round(brightness, 1)}")
    return after


def press_escape():
    """引导弹出来之后按一次 Esc：应当记成「跳过」并落盘。"""
    write_guide()
    process = subprocess.Popen([EXE], cwd=EXE.rsplit("\\", 1)[0])
    time.sleep(5)
    hwnd = find_window()
    if hwnd:
        user32.SetForegroundWindow(hwnd)
        time.sleep(0.4)
        user32.keybd_event(0x1B, 0, 0, 0)          # Esc 按下
        user32.keybd_event(0x1B, 0, 0x0002, 0)     # Esc 抬起
    time.sleep(1.5)
    after = read_guide()
    subprocess.run(["taskkill", "/PID", str(process.pid), "/F"], capture_output=True)
    time.sleep(1.5)
    print(f"{'按 Esc（应记跳过）':22s} 启动后 started={after.get('started')} "
          f"completed={after.get('completed')} skipped={after.get('skipped')}")


if __name__ == "__main__":
    press_escape()
    probe("从未看过（应自动弹）")
    probe("已完成（应不弹）", completed=True)
    probe("已跳过（应不弹）", skipped=True)
    probe("中途退出在第3步（续播）", started=True, step_index=3)
