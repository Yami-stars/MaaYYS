"""抓取联动式神立绘，按联动 IP 分文件夹，编号独立（按上线时间从前往后）。

数据源：wiki 的 Semantic MediaWiki 查询 `[[单元::式神]][[本家/联动::联动]]`。

用法：python tools/fetch_liandong_art.py <输出目录> [--list-only]
"""
from __future__ import annotations

import csv
import json
import re
import sys
import time
import urllib.parse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from fetch_wiki_art import BASE, fetch, parse_arts  # noqa: E402

ASK = ("https://wiki.biligame.com/yys/api.php?action=ask&format=json&limit=500&"
       "query=" + urllib.parse.quote(
           "[[单元::式神]][[本家/联动::联动]]|?式神名|?稀有度|?上线日期|?联动IP|sort=上线日期|order=asc"))

# 这两个页面「上线日期」还是占位（未上线），IP 也没填
FIX = {
    "月城雪兔&月": {"ip": "魔卡少女樱 透明牌篇", "date": "未上线"},
    "知世&小可": {"ip": "魔卡少女樱 透明牌篇", "date": "未上线"},
}
SF = re.compile(r'[\\/:*?"<>|\x00-\x1f]')


def val(v) -> str:
    if not v:
        return ""
    x = v[0]
    if isinstance(x, dict):
        return x.get("fulltext") or x.get("timestamp") or ""
    return str(x)


def load_rows() -> list[dict]:
    raw = json.loads(fetch(ASK).decode("utf-8"))
    res = raw["query"]["results"]
    rows = []
    for i, (title, v) in enumerate(res.items()):
        p = v["printouts"]
        name = val(p.get("式神名")) or title
        rows.append({
            "name": name,
            "grade": val(p.get("稀有度")),
            "ts": int(val(p.get("上线日期")) or 0),
            "ip": val(p.get("联动IP")) or FIX.get(name, {}).get("ip", "未分类"),
            "i": i,
        })
    for r in rows:
        if r["ts"] <= 0:                       # 1900 年的占位值
            r["ts"] = 10 ** 11
    rows.sort(key=lambda r: (r["ts"], r["i"]))
    for n, r in enumerate(rows, 1):
        r["seq"] = n
    return rows


def main() -> None:
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    rows = load_rows()

    # 名单
    with (out / "名单.csv").open("w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["编号", "联动IP", "品级", "式神名", "上线日期", "文件数"])
        for r in rows:
            d = "" if r["ts"] >= 10 ** 11 else time.strftime("%Y-%m-%d", time.gmtime(r["ts"]))
            w.writerow([f"{r['seq']:02d}", r["ip"], r["grade"], r["name"], d, ""])
    print(f"联动式神 {len(rows)} 个，涉及 IP {len({r['ip'] for r in rows})} 个", flush=True)
    if "--list-only" in sys.argv:
        for r in rows:
            print(f"  {r['seq']:02d} [{r['grade']:3s}] {r['name']}  <- {r['ip']}")
        return

    manifest, counts = [], {}
    for r in rows:
        ipdir = out / SF.sub("", r["ip"])
        ipdir.mkdir(exist_ok=True)
        page = BASE + urllib.parse.quote(r["name"])
        try:
            html = fetch(page).decode("utf-8", "ignore")
        except Exception as e:
            print(f"  {r['name']}: 取页失败 {e}", flush=True)
            continue
        arts = parse_arts(html)
        if not arts:
            print(f"  {r['name']}: 无立绘", flush=True)
            continue
        files = []
        for label, url in arts:
            fn = SF.sub("", f"{r['seq']:02d}_{r['grade']}_{r['name']}__{label}.png")
            p = ipdir / fn
            if not p.exists():
                try:
                    p.write_bytes(fetch(url))
                except Exception as e:
                    print(f"    {label} 下载失败 {e}", flush=True)
                    continue
                time.sleep(0.2)
            files.append(fn)
        counts[r["name"]] = len(files)
        manifest.append({"seq": r["seq"], "ip": r["ip"], "grade": r["grade"],
                         "name": r["name"], "dir": ipdir.name,
                         "files": files, "all": [a[0] for a in arts]})
        print(f"[{r['seq']:02d}] {r['name']} ({r['grade']}) -> {len(files)} 张  [{r['ip']}]", flush=True)
        time.sleep(0.3)

    (out / "manifest.json").write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2), encoding="utf-8")
    total = sum(counts.values())
    print(f"done: {len(manifest)} 个式神 / {total} 张 -> {out}")

    # 回填文件数
    with (out / "名单.csv").open("w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["编号", "联动IP", "品级", "式神名", "上线日期", "文件数"])
        for r in rows:
            d = "" if r["ts"] >= 10 ** 11 else time.strftime("%Y-%m-%d", time.gmtime(r["ts"]))
            w.writerow([f"{r['seq']:02d}", r["ip"], r["grade"], r["name"], d,
                        counts.get(r["name"], 0)])


if __name__ == "__main__":
    main()
