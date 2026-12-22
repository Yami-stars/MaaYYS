"""阴阳师「式神纪事」全量采集（卡片条遍历）。

实测要点（2026-11-26）：
- 卡条：卡中心 y=780，卡间距 PITCH=115。选中卡基本稳定在 x≈772。
- 点下一张后，卡条会左滚让选中卡回到原位；到列表末尾时不再滚动，
  必须用「卡条像素位移」把选中卡的新 x 算出来。
- 卡片下方名字标签 y≈826~876，逐卡裁剪 OCR（多预处理变体）。
- 左侧竖排大字是**滞后**的，不能用来命名。
- 点击/拖动必须真实鼠标（PostMessage 无效）；截图用 PrintWindow。

用法：python tools/collect_all.py <输出目录> [--limit N] [--resume]
"""
from __future__ import annotations

import ctypes
import json
import re
import sys
import time
from ctypes import wintypes as wt
from pathlib import Path

import numpy as np
from PIL import Image, ImageOps
from rapidocr_onnxruntime import RapidOCR

TITLE = "阴阳师-网易游戏"
u = ctypes.windll.user32
g = ctypes.windll.gdi32

CARD_Y = 780
PITCH = 115
BASE_X = 772          # 选中卡常态位置
NAME_Y0, NAME_Y1 = 826, 876
STRIP_L, STRIP_R = 150, 1420
PAGE_ARROW_X = 1443
SHIFT_Y0, SHIFT_Y1 = 826, 845   # 名字文字行（实测 827~843），位移匹配最准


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

    def origin(self) -> tuple[int, int]:
        pt = wt.POINT(0, 0)
        u.ClientToScreen(self.hwnd, ctypes.byref(pt))
        return pt.x, pt.y

    def click(self, x: int, y: int) -> None:
        ox, oy = self.origin()
        u.SetForegroundWindow(self.hwnd)
        u.SetCursorPos(ox + x, oy + y)
        time.sleep(0.05)
        u.mouse_event(0x0002, 0, 0, 0, 0)
        time.sleep(0.06)
        u.mouse_event(0x0004, 0, 0, 0, 0)

    def drag(self, x1: int, y1: int, x2: int, y2: int, steps: int = 22) -> None:
        ox, oy = self.origin()
        u.SetForegroundWindow(self.hwnd)
        u.SetCursorPos(ox + x1, oy + y1)
        time.sleep(0.06)
        u.mouse_event(0x0002, 0, 0, 0, 0)
        time.sleep(0.05)
        for i in range(1, steps + 1):
            u.SetCursorPos(ox + x1 + (x2 - x1) * i // steps,
                           oy + y1 + (y2 - y1) * i // steps)
            time.sleep(0.012)
        time.sleep(0.05)
        u.mouse_event(0x0004, 0, 0, 0, 0)

    def shot(self) -> Image.Image:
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


def strip_shift(a: Image.Image, b: Image.Image, lo: int = -480, hi: int = 480) -> int:
    """b 的卡片条内容相对 a 左移了多少像素（负值=右移）。"""
    def prof(im):
        return np.asarray(im.convert("L")).astype(np.float32)[SHIFT_Y0:SHIFT_Y1,
                                                               STRIP_L:STRIP_R].mean(axis=0)
    A, B = prof(a), prof(b)
    n = min(len(A), len(B))
    best, bd = 0, 1e18
    for d in range(lo, hi + 1, 1):
        if d >= 0:
            x, y = A[d:n], B[:n - d]
        else:
            x, y = A[:n + d], B[-d:]
        if len(x) < 320:
            continue
        s = float(np.abs(x - y).mean())
        if s < bd:
            bd, best = s, d
    return best


def art_diff(a: Image.Image, b: Image.Image) -> float:
    """右侧简介/立绘区域的变化量，用来判断是否换了个式神。"""
    A = np.asarray(a.convert("L"))[70:560, 660:1090].astype(np.int16)
    B = np.asarray(b.convert("L"))[70:560, 660:1090].astype(np.int16)
    if A.shape != B.shape:
        return 99.0
    return float(np.abs(A - B).mean())


def patch_diff(a: Image.Image, b: Image.Image, x: int) -> float:
    """某个卡片区域的像素变化量（判断是否切换了选中项）。"""
    x0, x1 = max(0, x - 58), min(a.width, x + 58)
    A = np.asarray(a.convert("L"))[735:815, x0:x1].astype(np.int16)
    B = np.asarray(b.convert("L"))[735:815, x0:x1].astype(np.int16)
    if A.shape != B.shape or A.size == 0:
        return 0.0
    return float(np.abs(A - B).mean())


class Reader:
    VARIANTS = (("L", 6, "auto"), ("RGB", 5, "auto"), ("L", 6, "bin"),
                ("RGB", 7, "auto"), ("L", 4, "auto"))

    def __init__(self) -> None:
        self.ocr = RapidOCR()
        self.n = 0
        self.known: set[str] = set()
        base = Path(__file__).parent.parent / "data/shikigami"
        for fn in ("pinyin_to_name.json", "hash_to_name_raw.json"):
            p = base / fn
            if not p.exists():
                continue
            try:
                d = json.loads(p.read_text(encoding="utf-8"))
            except Exception:
                continue
            if not isinstance(d, dict):
                continue
            for k, v in d.items():
                if isinstance(v, str) and v and not v.startswith("q_"):
                    self.known.add(v)
                elif isinstance(v, list):
                    self.known.update(x for x in v if isinstance(x, str) and x)
                if fn.startswith("pinyin"):
                    n = k.split("·")[0].rstrip("s0123456789_")
                    if 1 <= len(n) <= 6:
                        self.known.add(n)
        self.known = {n for n in self.known
                      if 1 <= len(n) <= 8 and re.fullmatch(r"[\u4e00-\u9fffA-Za-z0-9]+", n)}
        print(f"known names: {len(self.known)}")

    def _ocr(self, im):
        self.n += 1
        if self.n % 120 == 0:          # 防 ONNX 内存泄漏
            self.ocr = RapidOCR()
        return self.ocr(np.asarray(im))

    def name_at(self, img: Image.Image, x: int) -> str:
        for mode, scale, prep in self.VARIANTS:
            c = img.crop((max(0, x - 60), NAME_Y0, min(img.width, x + 60), NAME_Y1))
            if mode == "L":
                c = ImageOps.autocontrast(c.convert("L"))
                if prep == "bin":
                    c = c.point(lambda v: 0 if v < 150 else 255)
                c = c.convert("RGB")
            else:
                c = ImageOps.autocontrast(c)
            c = c.resize((c.width * scale, c.height * scale))
            try:
                res, _ = self._ocr(c)
            except Exception:
                self.ocr = RapidOCR()
                res = None
            if res:
                txt = "".join(i[1] for i in res).strip().replace(" ", "")
                if txt:
                    return self._fix(txt)
        return ""

    def _fix(self, txt: str) -> str:
        if txt in self.known:
            return txt
        # 前缀补全（OCR 漏尾字）
        pre = [n for n in self.known if n.startswith(txt) and 0 < len(n) - len(txt) <= 2]
        if len(pre) == 1:
            return pre[0]
        best, bd = txt, 99
        for name in self.known:
            if len(name) != len(txt):
                continue
            d = sum(1 for p, q in zip(name, txt) if p != q)
            if d < bd:
                best, bd = name, d
        return best if bd <= 1 else txt

    def find_label(self, img: Image.Image, near: int = BASE_X) -> int:
        """在 near 附近找一个读得到名字的 x。"""
        for off in (0, -15, 15, -30, 30, -45, 45, -60, 60):
            if self.name_at(img, near + off):
                return near + off
        for x in range(STRIP_L + 60, STRIP_R - 60, 15):
            if self.name_at(img, x):
                return x
        return near


SAFE = re.compile(r"[\\/:*?\"<>|\x00-\x1f]")


def save_one(img: Image.Image, out: Path, seq: int, name: str, sx: int = 0) -> dict:
    W, H = img.size
    name = SAFE.sub("", name) or "unknown"
    stem = f"{seq:04d}_{name}"
    img.save(out / f"{stem}_full.png")
    img.crop((int(W * 0.10), int(H * 0.05), int(W * 0.56), int(H * 0.92))).save(
        out / f"{stem}_art.png")
    img.crop((int(W * 0.50), int(H * 0.36), int(W * 0.73), int(H * 0.70))).save(
        out / f"{stem}_skin.png")
    img.crop((STRIP_L, 770, STRIP_R, 884)).save(out / f"{stem}_strip.png")
    return {"seq": seq, "name": name, "x": sx, "file": f"{stem}_full.png"}


def clamp_x(x: int) -> int:
    return max(268, min(STRIP_R - 62, x))


def patch_diff(a: Image.Image, b: Image.Image, x: int) -> float:
    """某个卡片区域的像素变化量（判断是否切换了选中项）。"""
    x0, x1 = clamp_x(x - 58), clamp_x(x + 58)
    A = np.asarray(a.convert("L"))[735:815, x0:x1].astype(np.int16)
    B = np.asarray(b.convert("L"))[735:815, x0:x1].astype(np.int16)
    if A.shape != B.shape or A.size == 0:
        return 0.0
    return float(np.abs(A - B).mean())


def locate_after(img2: Image.Image, rd: Reader, sx: int, tx: int, d: int) -> tuple[int, str]:
    """根据卡条位移推算点击后的选中卡位置，并读出名字。"""
    k = round(d / PITCH)
    sx2 = clamp_x(tx - k * PITCH) if abs(d - k * PITCH) <= 25 else clamp_x(sx)
    for c in (sx2, clamp_x(sx), clamp_x(tx)):
        nm = rd.name_at(img2, c)
        if nm:
            return c, nm
    c = rd.find_label(img2, sx2)
    return c, rd.name_at(img2, c)


def step_forward(gme: Game, rd: Reader, img: Image.Image, sx: int,
                 name: str) -> tuple[int, str, Image.Image] | None:
    """前进一张卡（只点右侧一张，不做跳跃）。

    实测：点「选中卡 +115」后游戏会把选中卡滚回 BASE_X 附近，
    所以优先在 BASE_X 读名字；读不到再按「未滚动」假设在 tx 处读。
    """
    tx = sx + PITCH
    if tx > STRIP_R - 25:
        return None
    for dx in (0, -22, 22, -44, 44):
        x = tx + dx
        gme.click(x, CARD_Y)
        time.sleep(0.65)
        img2 = gme.shot()
        if patch_diff(img, img2, BASE_X) < 0.4 and art_diff(img, img2) < 0.6:
            continue                         # 这一下点空了
        for cand in (BASE_X, clamp_x(tx), clamp_x(sx), clamp_x(x)):
            nm = rd.name_at(img2, cand)
            if nm:
                return cand, nm, img2
        return BASE_X, "", img2
    return None


def turn_page(gme: Game, rd: Reader, img: Image.Image
              ) -> tuple[int, str, Image.Image] | None:
    """点右侧箭头翻到下一页，返回 (首卡 x, 首卡名字, 截图)。"""
    gme.click(PAGE_ARROW_X, CARD_Y)
    time.sleep(0.9)
    img2 = gme.shot()
    if art_diff(img, img2) < 2.0:
        return None
    for x in (251, 236, 266, 221, 281, 206):
        nm = rd.name_at(img2, x)
        if nm:
            gme.click(x, CARD_Y)
            time.sleep(0.55)
            img3 = gme.shot()
            nm3 = rd.name_at(img3, x) or nm
            return x, nm3, img3
    return None


def rewind(gme: Game, rd: Reader, img: Image.Image, sx: int,
           name: str) -> tuple[int, str, Image.Image]:
    """把卡片条拖到最左端，再选中第一个完整可见的卡。"""
    stall = 0
    for i in range(30):
        before = img
        gme.drag(400, CARD_Y, 1290, CARD_Y)
        time.sleep(0.75)
        img = gme.shot()
        d = strip_shift(before, img, -960, 960)
        if d > -150:
            stall += 1
            if stall >= 2:
                print(f"  已拖到最左端 ({i} 次)")
                break
        else:
            stall = 0
    for x in (251, 236, 266, 221, 281):
        gme.click(x, CARD_Y)
        time.sleep(0.7)
        img = gme.shot()
        nm = rd.name_at(img, x) or rd.name_at(img, BASE_X)
        if nm:
            print(f"  起点改为 x={x} name={nm!r}")
            return img, x, nm
    x = rd.find_label(img, 251)
    return img, x, rd.name_at(img, x)


def main() -> None:
    args = sys.argv[1:]
    if not args or args[0].startswith("--"):
        raise SystemExit(__doc__)
    out = Path(args[0])
    limit = int(args[args.index("--limit") + 1]) if "--limit" in args else None
    out.mkdir(parents=True, exist_ok=True)

    manifest: list[dict] = []
    mp = out / "manifest.json"
    if "--resume" in args and mp.exists():
        manifest = json.loads(mp.read_text(encoding="utf-8"))
        print(f"续采：已有 {len(manifest)} 条")

    gme = Game()
    rd = Reader()
    seen = {m["name"] for m in manifest}
    seq = len(manifest)

    img = gme.shot()
    sx = rd.find_label(img)
    name = rd.name_at(img, sx)
    print(f"当前位置 x={sx} name={name!r}")

    if "--rewind" in args:
        print("归零：往左退到最左端…")
        img, sx, name = rewind(gme, rd, img, sx, name)

    stops = 0
    for _ in range(900):
        if name and name not in seen:
            seen.add(name)
            seq += 1
            manifest.append(save_one(img, out, seq, name, sx))
            print(f"[{seq}] {name}  (共 {len(seen)})")
            mp.write_text(json.dumps(manifest, ensure_ascii=False, indent=2),
                          encoding="utf-8")
            if limit and len(seen) >= limit:
                break
        elif name:
            print(f"  跳过 {name}")
        else:
            seq += 1
            uname = f"unknown_{seq:02d}"
            manifest.append(save_one(img, out, seq, uname, sx))
            print(f"[{seq}] {uname} (名字未识别) (共 {len(seen)})")
            mp.write_text(json.dumps(manifest, ensure_ascii=False, indent=2),
                          encoding="utf-8")

        nxt = step_forward(gme, rd, img, sx, name)
        if nxt is None:
            pg = turn_page(gme, rd, img)
            if pg is None:
                print("翻页无变化，全部采完，结束")
                break
            sx, name, img = pg
            stops += 1
            if stops >= 40:
                print("翻页次数超限，结束")
                break
            continue
        stops = 0
        sx, name, img = nxt

    mp.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"done: {len(manifest)} 个式神 -> {out}")


if __name__ == "__main__":
    main()
