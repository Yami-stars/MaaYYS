#!/usr/bin/env python3
"""生成程序图标 src/MaaYYS.App/Assets/MaaYYS.ico（P6.4 第二批）。

为什么用脚本而不是塞一个二进制：图标要跟主题强调色走，将来改色时要能重新生成，
且要能一眼看出每一档尺寸长什么样。脚本只依赖标准库（无 Pillow）。

画什么：暗色圆角方块 + 强调蓝的五芒星（阴阳师的晴明纹是五芒星，一眼能认出题材），
方块底色带轻微纵向渐变，避免小尺寸下一坨死黑。

做法：4 倍超采样后盒式降采样做抗锯齿；每档尺寸输出 32 位 BMP 条目（不用 PNG 条目，
16/20 这类小尺寸上 PNG-in-ICO 在部分老外壳里显示不出来）。
"""

from __future__ import annotations

import math
import struct
from pathlib import Path

SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
SUPERSAMPLE = 4

BG_TOP = (38, 38, 49)       # #262631
BG_BOTTOM = (21, 21, 27)    # #15151B
STAR = (76, 166, 255)       # #4CA6FF（与 Theme.Dark 的 AccentColor 一致）
STAR_CORE = (176, 208, 255)  # 中心一点高光，16px 下不至于糊成一块


def lerp(a: float, b: float, t: float) -> float:
    return a + ((b - a) * t)


def star_polygon(cx: float, cy: float, outer: float, inner: float) -> list[tuple[float, float]]:
    """五芒星的 10 个顶点（外/内交替，从正上方开始）。"""
    points: list[tuple[float, float]] = []
    for i in range(10):
        radius = outer if i % 2 == 0 else inner
        angle = math.radians(-90 + (i * 36))
        points.append((cx + (radius * math.cos(angle)), cy + (radius * math.sin(angle))))
    return points


def inside_polygon(x: float, y: float, polygon: list[tuple[float, float]]) -> bool:
    """射线法（奇偶规则），五芒星的中空部分因此会被正确挖出来。"""
    inside = False
    count = len(polygon)
    for i in range(count):
        x1, y1 = polygon[i]
        x2, y2 = polygon[(i + 1) % count]
        if (y1 > y) != (y2 > y):
            cross_x = x1 + ((y - y1) * (x2 - x1) / (y2 - y1))
            if cross_x > x:
                inside = not inside
    return inside


def render(size: int, scale: int) -> list[tuple[float, float, float, float]]:
    """返回 size*size 的 (r, g, b, a) 列表，坐标按行优先。"""
    n = size * scale
    radius = 0.22 * n
    cx = cy = n / 2
    outer = 0.36 * n
    inner = outer * 0.382
    star = star_polygon(cx, cy, outer, inner)
    core_radius = 0.075 * n

    # 星的包围盒，超出直接跳过（省掉 90% 的逐点判定）
    xs = [p[0] for p in star]
    ys = [p[1] for p in star]
    min_x, max_x = min(xs), max(xs)
    min_y, max_y = min(ys), max(ys)

    acc = [0.0] * (size * size * 4)
    inv = 1.0 / (scale * scale)

    for by in range(size):
        for bx in range(size):
            sr = sg = sb = sa = 0.0
            for dy in range(scale):
                py = (by * scale) + dy + 0.5
                for dx in range(scale):
                    px = (bx * scale) + dx + 0.5

                    # 圆角矩形：四个角用圆角判定
                    qx = min(px, n - px)
                    qy = min(py, n - py)
                    if qx < radius and qy < radius:
                        ddx = radius - qx
                        ddy = radius - qy
                        if (ddx * ddx) + (ddy * ddy) > radius * radius:
                            continue  # 角外，保持透明

                    t = py / n
                    r = lerp(BG_TOP[0], BG_BOTTOM[0], t)
                    g = lerp(BG_TOP[1], BG_BOTTOM[1], t)
                    b = lerp(BG_TOP[2], BG_BOTTOM[2], t)

                    if min_x <= px <= max_x and min_y <= py <= max_y and inside_polygon(px, py, star):
                        ddx = px - cx
                        ddy = py - cy
                        if (ddx * ddx) + (ddy * ddy) <= core_radius * core_radius:
                            r, g, b = STAR_CORE
                        else:
                            r, g, b = STAR

                    sr += r
                    sg += g
                    sb += b
                    sa += 255.0

            offset = ((by * size) + bx) * 4
            alpha = sa * inv
            if alpha <= 0.5:
                continue
            # 按覆盖率反算颜色（避免边缘发黑）
            coverage = sa / 255.0
            acc[offset] = sr / coverage
            acc[offset + 1] = sg / coverage
            acc[offset + 2] = sb / coverage
            acc[offset + 3] = alpha

    return [(acc[i], acc[i + 1], acc[i + 2], acc[i + 3]) for i in range(0, len(acc), 4)]


def bmp_entry(pixels: list[tuple[float, float, float, float]], size: int) -> bytes:
    """32 位 BMP 条目：BITMAPINFOHEADER + 自下而上的 BGRA + 全零 AND 掩码。"""
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, size * size * 4, 0, 0, 0, 0)
    body = bytearray()
    for y in range(size - 1, -1, -1):
        for x in range(size):
            r, g, b, a = pixels[(y * size) + x]
            body += bytes((int(round(b)), int(round(g)), int(round(r)), int(round(a))))

    mask_row = ((size + 31) // 32) * 4
    mask = bytes(mask_row * size)  # 全 0 = 全部不透明（透明度交给 alpha 通道）
    return header + bytes(body) + mask


def main() -> None:
    out = Path(__file__).resolve().parent.parent / "src" / "MaaYYS.App" / "Assets" / "MaaYYS.ico"
    out.parent.mkdir(parents=True, exist_ok=True)

    entries = []
    for size in SIZES:
        entries.append((size, bmp_entry(render(size, SUPERSAMPLE), size)))

    blob = bytearray(struct.pack("<HHH", 0, 1, len(entries)))
    offset = 6 + (16 * len(entries))
    for size, data in entries:
        blob += struct.pack(
            "<BBBBHHII",
            size if size < 256 else 0,
            size if size < 256 else 0,
            0,
            0,
            1,
            32,
            len(data),
            offset,
        )
        offset += len(data)
    for _, data in entries:
        blob += data

    out.write_bytes(blob)
    print(f"已生成 {out} · {len(blob)} 字节 · 尺寸 {SIZES}")


if __name__ == "__main__":
    main()
