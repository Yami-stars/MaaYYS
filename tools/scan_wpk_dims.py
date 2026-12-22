"""全量扫描 WPK 包：完整解密每条 payload，只取 DDS 宽高，不解码像素。

用法：python tools/scan_wpk_dims.py <idx> [输出csv]
"""
from __future__ import annotations

import csv
import mmap
import struct
import sys
from collections import Counter
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
sys.path.insert(0, str(Path(__file__).parent / "neox_full"))
from core.wpk.decryption import decode_payload_stage1  # noqa: E402
from unpack_wpk import parse_idx_record, unwrap  # noqa: E402


def main() -> None:
    idx_path = Path(sys.argv[1])
    out_csv = Path(sys.argv[2]) if len(sys.argv) > 2 else None
    base = idx_path.parent
    idx = idx_path.read_bytes()
    count = int.from_bytes(idx[12:16], "little")
    print(f"{idx_path.name}: {count} 条", flush=True)

    maps: dict[int, mmap.mmap] = {}
    rows = []
    fail = 0
    for i in range(count):
        rec = idx[0x20 + i * 28:0x20 + (i + 1) * 28]
        sig, pkg_id, off, size, hdr = parse_idx_record(rec)
        if pkg_id not in maps:
            p = base / f"{idx_path.stem}{pkg_id}.wpk"
            if not p.exists():
                maps[pkg_id] = None
                continue
            f = p.open("rb")
            maps[pkg_id] = mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ)
        mm = maps[pkg_id]
        if mm is None or off + size > len(mm):
            continue
        raw = mm[off:off + size]
        try:
            res = decode_payload_stage1(raw)
            if res is None:
                fail += 1
                continue
            stage1, _tag = res
            head = unwrap(stage1)[:32]
        except Exception:
            fail += 1
            continue
        if head[:4] != b"DDS " or len(head) < 20:
            fail += 1
            continue
        h, w = struct.unpack("<II", head[12:20])
        rows.append({"i": i, "w": w, "h": h, "sig": sig, "pkg": pkg_id,
                     "off": off, "size": size})
        if i % 800 == 0:
            print(f"  ... {i}/{count} ok={len(rows)}", flush=True)

    print(f"成功 {len(rows)} 条，失败 {fail} 条")
    c = Counter(f"{r['w']}x{r['h']}" for r in rows)
    for k, v in c.most_common(15):
        print(f"  {k}: {v}")
    big = [r for r in rows if r["w"] >= 700 and r["h"] >= 700]
    big.sort(key=lambda r: -r["w"] * r["h"])
    print(f"大图(>=700): {len(big)}")
    if out_csv:
        with out_csv.open("w", newline="", encoding="utf-8") as f:
            w = csv.DictWriter(f, fieldnames=["i", "w", "h", "sig", "pkg", "off", "size"])
            w.writeheader()
            w.writerows(rows)
        print(f"-> {out_csv}")


if __name__ == "__main__":
    main()
