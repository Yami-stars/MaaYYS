#!/usr/bin/env python3
"""精简版 NeoX NXPK 解包器（只处理阴阳师 res_render3.npk 这类明文索引包）。

用法: python tools/unpack_npk.py <npk路径> <输出目录>

格式参考: https://github.com/wuqu223/NeoXtractor (core/npk/npk_file.py / decryption.py)
- 头: magic(4) + file_count(u32) + var1(u32) + encrypt_mode(u32) + hash_mode(u32) + index_offset(u32)
- 索引项 32B: signature(u64) + offset(u32) + length(u32) + orig_len(u32)
              + zcrc(u32) + crc(u32) + zip_flag(u16) + encrypt_flag(u16)
- BASIC_XOR key=150 (Onmyoji)，只解前 128 字节
- zip_flag: 1=ZLIB, 2=LZ4, 3=ZSTD

只做解包与文件类型识别，不修改游戏目录。
"""
import argparse
import os
import struct
import sys
import zlib

try:
    import lz4.frame
except ImportError:
    lz4 = None

KEY = 150
KEY_ARRAY = [(KEY + x) & 0xFF for x in range(256)]


def read_header(data):
    magic = data[:4]
    if magic not in (b"NXPK", b"EXPK"):
        raise ValueError(f"not NPK: {magic!r}")
    count, var1, enc, hash_mode, idx_off = struct.unpack_from("<5I", data, 4)
    return {"magic": magic, "count": count, "var1": var1, "enc": enc,
            "hash": hash_mode, "idx_off": idx_off}


def decrypt_basic(data):
    d = bytearray(data)
    n = min(len(d), 0x80)
    for i in range(n):
        d[i] ^= KEY_ARRAY[i % 0xFF]
    return bytes(d)


def detect_ext(data):
    if data[:4] == b"NFXO":
        return "bin"
    if data[:4] == b"NONE":
        return "bin"
    if data[:8] in (b"\x89PNG\r\n\x1a\n",):
        return "png"
    if data[:2] == b"\xff\xd8":
        return "jpg"
    if data[:4] in (b"OggS", b"RIFF"):
        return "bin"
    if data[:4] == b"\x28\xB5\x2F\xFD":
        return "zst"
    # 文本判定：可打印比例
    sample = data[:512]
    if sample and sum(32 <= c < 127 or c in (9, 10, 13) for c in sample) / len(sample) > 0.85:
        if b"local" in data[:200].lower() or b"LIGHT_PROBE" in data[:200]:
            return "txt"
        return "txt"
    return "bin"


def unpack(npk_path, out_dir, verbose=True):
    data = open(npk_path, "rb").read()
    hdr = read_header(data)
    if hdr["magic"] != b"NXPK":
        print("WARN: EXPK needs key generator, not supported", file=sys.stderr)
    if hdr["enc"] or hdr["hash"]:
        print(f"WARN: enc={hdr['enc']} hash={hdr['hash']} may need extra decryption", file=sys.stderr)

    idx = data[hdr["idx_off"]:]
    os.makedirs(out_dir, exist_ok=True)
    stats = {"ok": 0, "fail": 0, "ext": {}}
    manifest = []

    for i in range(hdr["count"]):
        o = i * 32
        sig, off, ln, orig, zcrc, crc = struct.unpack_from("<QIIIII", idx, o)
        zf, ef = struct.unpack_from("<HH", idx, o + 28)
        raw = data[off:off + ln]
        try:
            d = decrypt_basic(raw) if ef == 1 else raw
            if zf == 1:
                out = zlib.decompress(d)
            elif zf == 2 and lz4 is not None:
                out = lz4.frame.decompress(d)
            else:
                out = d
        except Exception as e:
            stats["fail"] += 1
            if verbose:
                print(f"[{i}] sig={sig:#x} FAIL zip={zf} enc={ef}: {e}", file=sys.stderr)
            manifest.append({"i": i, "sig": hex(sig), "error": str(e)})
            continue

        ext = detect_ext(out)
        name = f"{i:04d}_{sig:016x}.{ext}"
        with open(os.path.join(out_dir, name), "wb") as f:
            f.write(out)
        stats["ok"] += 1
        stats["ext"][ext] = stats["ext"].get(ext, 0) + 1
        manifest.append({"i": i, "sig": hex(sig), "file": name, "len": len(out),
                         "orig": orig, "zip": zf, "enc": ef, "ext": ext})

    import json
    with open(os.path.join(out_dir, "_manifest.json"), "w", encoding="utf-8") as f:
        json.dump({"source": npk_path, "header": {k: (v.hex() if isinstance(v, bytes) else v)
                                                  for k, v in hdr.items()},
                   "manifest": manifest}, f, ensure_ascii=False, indent=2)
    print(f"unpacked: {stats['ok']} ok / {stats['fail']} fail -> {out_dir}")
    print("extensions:", stats["ext"])


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("npk")
    ap.add_argument("outdir")
    args = ap.parse_args()
    unpack(args.npk, args.outdir)
