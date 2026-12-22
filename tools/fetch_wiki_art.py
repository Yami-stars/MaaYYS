"""从 biligame wiki 抓式神立绘（1160x1160 透明 PNG）。

原理：式神页里的立绘是 MediaWiki 的 File 引用，
      缩略图名形如 `700px-大天狗_觉醒前.png`，原图在 srcset 的 2x 里。

用法：python tools/fetch_wiki_art.py <名单csv> <输出目录> [--limit N] [--skins]
默认只下「觉醒前」；加 --skins 下全部皮肤。
"""
from __future__ import annotations

import csv
import json
import re
import sys
import time
import urllib.parse
import urllib.request
from pathlib import Path

UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/120 Safari/537.36")
BASE = "https://wiki.biligame.com/yys/"
FILE_RE = re.compile(
    r'data-file-width="1160"[^>]*?data-file-height="1160"', re.S)
# 在 img 标签里抓 2x 原图 + 缩略名
IMG_RE = re.compile(r"<img\b[^>]*?>", re.S)
SRCSET_2X = re.compile(r"(https://patchwiki\.biligame\.com/images/yys/[^\"\s]+?) 2x")
THUMB_NAME = re.compile(r"/(?:700|1050)px-([^\"'\s]+?)\.png")


def fetch(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": UA,
                                              "Referer": "https://wiki.biligame.com/yys/"})
    with urllib.request.urlopen(req, timeout=30) as r:
        return r.read()


def parse_arts(html: str) -> list[tuple[str, str]]:
    """返回 [(皮肤标签, 原图URL)]，按页面顺序。"""
    out = []
    seen = set()
    for tag in IMG_RE.findall(html):
        if 'data-file-width="1160"' not in tag or 'data-file-height="1160"' not in tag:
            continue
        m2 = SRCSET_2X.search(tag)
        if not m2:
            continue
        url = m2.group(1)
        if url in seen:
            continue
        seen.add(url)
        label = ""
        allthumb = re.findall(r"/(?:700|1050)px-([^\"'\s]+?)\.png", tag)
        if allthumb:
            raw = urllib.parse.unquote(allthumb[0])
            parts = raw.split("_")
            label = "_".join(parts[1:]) if len(parts) > 1 else raw
        out.append((label or "未命名", url))
    return out


def main() -> None:
    if len(sys.argv) < 3:
        raise SystemExit(__doc__)
    csv_path = Path(sys.argv[1])
    out = Path(sys.argv[2])
    out.mkdir(parents=True, exist_ok=True)
    limit = int(sys.argv[sys.argv.index("--limit") + 1]) if "--limit" in sys.argv else None
    all_skins = "--skins" in sys.argv

    rows = list(csv.DictReader(csv_path.open(encoding="utf-8-sig")))
    manifest_path = out / "manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else []
    by_name = {m["name"]: m for m in manifest}

    ok = miss = skip = 0
    for r in rows:
        name = r["式神名"].strip()
        if not name:
            continue
        prev = by_name.get(name)
        if prev and (not all_skins or len(prev.get("files", [])) >= len(prev.get("all", []) or [])):
            skip += 1
            continue
        seq = r["序号"]
        grade = r.get("品级", "")
        page = BASE + urllib.parse.quote(name)
        try:
            html = fetch(page).decode("utf-8", "ignore")
        except Exception as e:
            print(f"  {name}: 取页失败 {e}", flush=True)
            miss += 1
            continue
        arts = parse_arts(html)
        if not arts:
            print(f"  {name}: 页面无 1160x1160 立绘", flush=True)
            miss += 1
            continue
        pick = [a for a in arts if "觉醒前" in a[0]]
        targets = arts if all_skins else (pick or arts[:1])
        saved = list(prev.get("files", [])) if prev else []
        new_cnt = 0
        for label, url in targets:
            fn = f"{seq}_{grade}_{name}__{label}.png"
            fn = re.sub(r"[\\/:*?\"<>|\x00-\x1f]", "", fn)
            if (out / fn).exists() and fn in saved:
                continue
            try:
                data = fetch(url)
            except Exception as e:
                print(f"    {label} 下载失败 {e}", flush=True)
                continue
            (out / fn).write_bytes(data)
            if fn not in saved:
                saved.append(fn)
            new_cnt += 1
            time.sleep(0.2)
        if saved:
            ok += 1
            entry = {"seq": seq, "grade": grade, "name": name,
                     "files": saved, "all": [a[0] for a in arts]}
            if prev:
                prev.update(entry)
            else:
                manifest.append(entry)
                by_name[name] = entry
            manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2),
                                     encoding="utf-8")
            print(f"[{seq}] {name} ({grade}) 新增 {new_cnt} 张, 每人共 {len(saved)}/{len(arts)} 张",
                  flush=True)
        else:
            miss += 1
        time.sleep(0.3)
        if limit and ok >= limit:
            break

    print(f"done: ok={ok} skip={skip} miss={miss} -> {out}")


if __name__ == "__main__":
    main()
