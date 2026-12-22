"""解包阴阳师旧版 SKPW/PC 资源包（icon*.wpk）。

用法：python tools/unpack_wpk.py <icon.idx> <输出目录>

格式链（2026-11-26 逆向，客户端 v0.0.670）：
  SKPW idx: 0x20 头 + N×28B 记录
    记录 = hash(16) | payload_size(u32@0x10) | file_offset(u32@0x14)
           | pkg_id(u16@0x18) | hdr_size(u16@0x1A)
  WPK 条目: PC/AC/XC stage1（AES-ECB 前 128B + header_decode）
    -> DTSZ(zstd frame@+4) 或 ENON 包装
    -> DDS(DX10, BC7/BC1 等) -> PNG

依赖：cryptography, zstandard, texture2ddecoder, Pillow
stage1 算法来自 NeoXtractor/NeoXtractor core/wpk/decryption.py (MIT)
"""
from __future__ import annotations

import os
import struct
import sys
from pathlib import Path

import zstandard
from cryptography.hazmat.backends import default_backend
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

sys.path.insert(0, str(Path(__file__).parent / "neox_full"))
from core.wpk.decryption import decode_payload_stage1  # noqa: E402

DXGI_BC1 = (71, 72, 73, 74, 75, 76, 77, 78)      # BC1_TYPELESS/UNORM/UNORM_SRGB...
DXGI_BC3 = (79, 80, 81, 82, 83, 84, 85, 86)      # BC3
DXGI_BC7 = (98, 99)                               # BC7_UNORM / UNORM_SRGB
DXGI_BC5 = (94, 95, 96, 97)
DXGI_BC2 = (87, 88, 89, 90, 91, 92, 93)


def parse_idx_record(rec: bytes):
    payload_size = int.from_bytes(rec[0x10:0x14], "little")
    file_offset = int.from_bytes(rec[0x14:0x18], "little")
    pkg_id = int.from_bytes(rec[0x18:0x1A], "little")
    hdr_size = int.from_bytes(rec[0x1A:0x1C], "little")
    return rec[:16].hex(), pkg_id, file_offset, payload_size, hdr_size


def unwrap(data: bytes, depth: int = 0) -> bytes:
    if depth > 8:
        return data
    if data[:4] == b"DTSZ" and data[4:8] == bytes.fromhex("28b52ffd"):
        try:
            return unwrap(zstandard.ZstdDecompressor().decompress(data[4:]), depth + 1)
        except Exception:
            return data
    if data[:4] == b"ENON":
        return unwrap(data[4:], depth + 1)
    if data[:4] == b"NONE":
        return unwrap(data[4:], depth + 1)
    return data


def dds_to_png(data: bytes):
    """DDS(DX10) -> PIL Image。返回 (Image, info) 或 (None, 原因)。"""
    if data[:4] != b"DDS " or len(data) < 148:
        return None, "not DDS"
    height = struct.unpack_from("<I", data, 12)[0]
    width = struct.unpack_from("<I", data, 16)[0]
    fourcc = data[84:88]
    if fourcc == b"DX10":
        dxgi = struct.unpack_from("<I", data, 128)[0]
        data_off = 148
    else:
        dxgi = None
        data_off = 128
    pixel = data[data_off:]
    try:
        import texture2ddecoder as t2d
        from PIL import Image
        if dxgi in DXGI_BC7:
            raw = t2d.decode_bc7(pixel, width, height)
        elif dxgi in DXGI_BC1:
            raw = t2d.decode_bc1(pixel, width, height)
        elif dxgi in DXGI_BC2:
            raw = t2d.decode_bc2(pixel, width, height)
        elif dxgi in DXGI_BC3:
            raw = t2d.decode_bc3(pixel, width, height)
        elif dxgi in DXGI_BC5:
            raw = t2d.decode_bc5(pixel, width, height)
        else:
            return None, f"unsupported DXGI {dxgi}"
        if raw is None:
            return None, "decode returned None"
        img = Image.frombytes("RGBA", (width, height), bytes(raw))
        if dxgi is None:
            img = img.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
        return img, {"w": width, "h": height, "dxgi": dxgi}
    except Exception as exc:
        return None, f"{type(exc).__name__}: {exc}"


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        sys.exit(1)
    idx_path = Path(sys.argv[1])
    out_dir = Path(sys.argv[2])
    out_dir.mkdir(parents=True, exist_ok=True)
    base = idx_path.parent
    idx = idx_path.read_bytes()
    count = int.from_bytes(idx[12:16], "little")
    wpk_cache = {}
    stats = {"png": 0, "ddsfail": 0, "stage1fail": 0, "other": 0}
    manifest = []
    for i in range(count):
        rec = idx[0x20 + i * 28:0x20 + (i + 1) * 28]
        sig, pkg_id, off, size, hdr = parse_idx_record(rec)
        wpk_path = base / f"{idx_path.stem}{pkg_id}.wpk"
        if pkg_id not in wpk_cache:
            wpk_cache[pkg_id] = wpk_path.read_bytes() if wpk_path.exists() else b""
        blob = wpk_cache[pkg_id]
        if off + size > len(blob):
            stats["other"] += 1
            continue
        raw = blob[off:off + size]
        try:
            stage1, tag = decode_payload_stage1(raw)
        except Exception:
            stats["stage1fail"] += 1
            continue
        final = unwrap(stage1)
        if final[:4] != b"DDS ":
            stats["other"] += 1
            continue
        img, info = dds_to_png(final)
        if img is None:
            stats["ddsfail"] += 1
            manifest.append({"i": i, "sig": sig, "pkg": pkg_id, "error": info})
            continue
        name = f"{i:04d}_{sig[:12]}_{info['w']}x{info['h']}.png"
        img.save(out_dir / name)
        stats["png"] += 1
        manifest.append({"i": i, "sig": sig, "pkg": pkg_id,
                         "w": info["w"], "h": info["h"],
                         "dxgi": info["dxgi"], "file": name})
    import json
    (out_dir / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8"
    )
    print(f"entries={count} stats={stats} out={out_dir}")


if __name__ == "__main__":
    main()
