"""快速探查 WPK 包里的贴图尺寸（只解密头部，不解码像素）。

用法：python tools/probe_wpk_dims.py <idx> [输出csv]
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
    print(f"{idx_path.name}: {count} 条")

    maps: dict[int, tuple] = {}
    rows = []
    for i in range(count):
        rec = idx[0x20 + i * 28:0x20 + (i + 1) * 28]
        sig, pkg_id, off, size, hdr = parse_idx_record(rec)
        if pkg_id not in maps:
            p = base / f"{idx_path.stem}{pkg_id}.wpk"
            if not p.exists():
                maps[pkg_id] = (None, None)
            else:
                f = p.open("rb")
                maps[pkg_id] = (f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ))
        fh, mm = maps[pkg_id]
        if mm is None or off + 256 > len(mm):
            continue
        raw = mm[off:min(off + size, off + 256)]
        try:
            stage1, _tag = decode_payload_stage1(raw)
            head = unwrap(stage1)[:32]
        except Exception:
            continue
        if head[:4] != b"DDS ":
            continue
        if len(head) < 20:
            continue
        h, w = struct.unpack("<II", head[12:20])
        rows.append({"i": i, "w": w, "h": h, "sig": sig, "pkg": pkg_id,
                     "off": off, "size": size})
    for fh, _mm in maps.values():
        if fh:
            fh.close()

    print(f"解出头部 {len(rows)} 条")
    c = Counter(f"{r['w']}x{r['h']}" for r in rows)
    for k, v in c.most_common(20):
        print(f"  {k}: {v}")
    tall = [r for r in rows if r["h"] >= 600 and r["h"] > r["w"] * 1.15]
    tall.sort(key=lambda r: -r["h"] * r["w"])
    print(f"竖版大图: {len(tall)}")
    for r in tall[:12]:
        print(f"  {r['w']}x{r['h']} i={r['i']} sig={r['sig'][:12]} pkg={r['pkg']} off={r['off']} size={r['size']}")
    if out_csv:
        with out_csv.open("w", newline="", encoding="utf-8") as f:
            w = csv.DictWriter(f, fieldnames=["i", "w", "h", "sig", "pkg", "off", "size"])
            w.writeheader()
            w.writerows(rows)
        print(f"-> {out_csv}")


if __name__ == "__main__":
    main()
