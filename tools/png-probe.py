"""读 PNG 并返回 (宽, 高, 逐行像素列表)；只支持 8bit RGB/RGBA（本项目截图即此格式）。"""
import struct
import zlib


def read_png(path):
    data = open(path, 'rb').read()
    assert data[:8] == b'\x89PNG\r\n\x1a\n', '不是 PNG'
    pos = 8
    idat = b''
    width = height = depth = color = None
    while pos < len(data):
        length = struct.unpack('>I', data[pos:pos + 4])[0]
        ctype = data[pos + 4:pos + 8]
        body = data[pos + 8:pos + 8 + length]
        if ctype == b'IHDR':
            width, height, depth, color = struct.unpack('>IIBB', body[:10])
        elif ctype == b'IDAT':
            idat += body
        elif ctype == b'IEND':
            break
        pos += 12 + length

    assert depth == 8 and color in (2, 6), f'unsupported depth/color {depth}/{color}'
    channels = 3 if color == 2 else 4
    raw = zlib.decompress(idat)
    stride = width * channels
    out = bytearray(height * stride)
    prev = bytearray(stride)
    p = 0
    for y in range(height):
        filt = raw[p]
        p += 1
        line = bytearray(raw[p:p + stride])
        p += stride
        if filt == 1:
            for i in range(channels, stride):
                line[i] = (line[i] + line[i - channels]) & 0xFF
        elif filt == 2:
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 0xFF
        elif filt == 3:
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                line[i] = (line[i] + ((a + prev[i]) >> 1)) & 0xFF
        elif filt == 4:
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                c = prev[i - channels] if i >= channels else 0
                b = prev[i]
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                pr = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                line[i] = (line[i] + pr) & 0xFF
        out[y * stride:(y + 1) * stride] = line
        prev = line
    return width, height, channels, bytes(out)


def find_blue_rows(path, y_max=70):
    """在顶部 y_max 行里找强调蓝（蓝分量明显大于红绿）的像素，返回按行的 x 范围。"""
    w, h, ch, px = read_png(path)
    stride = w * ch
    hits = {}
    for y in range(min(y_max, h)):
        xs = []
        for x in range(w):
            i = y * stride + x * ch
            r, g, b = px[i], px[i + 1], px[i + 2]
            if b > 150 and b - r > 60 and b - g > 30:
                xs.append(x)
        if xs:
            hits[y] = (min(xs), max(xs), len(xs))
    return w, h, hits


if __name__ == '__main__':
    import sys
    for path in sys.argv[1:]:
        w, h, hits = find_blue_rows(path)
        print(f'{path}  尺寸 {w}x{h}')
        for y in sorted(hits):
            lo, hi, n = hits[y]
            print(f'   行 y={y}: x {lo}..{hi}  宽 {hi - lo + 1}  像素数 {n}')
        if not hits:
            print('   （顶部未找到蓝色像素）')
