"""从阴阳师灰机 wiki 抓「官方 180×180 头像」（Tx_<id>_s.png）。

为什么用它：游戏里式神录 / 委派卡片用的就是这套官方头像（头肩竖构图、180×180、
透明底），比我们自己从立绘裁出来的「半身模板」更贴合实际界面。

数据来源（灰机 wiki）：
  - 式神索引 Data:CharacterIndex.json  → id / 名字 / 稀有度
  - 图片列表 api.php?list=allimages&aiprefix=Tx_&aiprop=url
  - 图片本体 huiji-public.huijistatic.com（不走 Cloudflare，可直接下）

用法：
    python tools/fetch_huiji_avatars.py                 # 全量抓（跳过已存在的）
    python tools/fetch_huiji_avatars.py --limit 10      # 只抓 10 个（试水）
    python tools/fetch_huiji_avatars.py --list-only     # 只打印清单
"""
from __future__ import annotations

import argparse
import json
import os
import re
import time
import urllib.error
import urllib.parse
import urllib.request

BASE = "https://yys.huijiwiki.com"
INDEX_PAGE = "Data:CharacterIndex.json"
OUT_DIR = os.path.join("data", "wiki_avatars")
CACHE_INDEX = os.path.join("data", "_wiki", "CharacterIndex.json")

# 灰机前面挂了 Cloudflare：只给一个 Mozilla/5.0 会被挑战，带上完整浏览器头才过得去。
HEADERS = {
    "User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                   "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"),
    "Accept": "text/html,application/json,image/avif,image/webp,*/*;q=0.8",
    "Accept-Language": "zh-CN,zh;q=0.9,en;q=0.8",
    "sec-ch-ua": '"Chromium";v="131", "Not_A Brand";v="24"',
    "sec-ch-ua-mobile": "?0",
    "sec-ch-ua-platform": '"Windows"',
    "Sec-Fetch-Dest": "empty",
    "Sec-Fetch-Mode": "cors",
    "Sec-Fetch-Site": "same-origin",
}


def get(url: str, tries: int = 3) -> bytes:
    last = None
    for i in range(tries):
        req = urllib.request.Request(url, headers=HEADERS)
        try:
            with urllib.request.urlopen(req, timeout=30) as r:
                return r.read()
        except urllib.error.URLError as e:  # 网络抖动重试
            last = e
            time.sleep(1.0 + i)
    raise RuntimeError(f"下载失败 {url}: {last}")


def api(params: dict) -> dict:
    params = dict(params)
    params["format"] = "json"
    url = BASE + "/api.php?" + urllib.parse.urlencode(params)
    return json.loads(get(url))


def load_index() -> list[dict]:
    if os.path.exists(CACHE_INDEX):
        with open(CACHE_INDEX, encoding="utf-8") as f:
            return json.load(f)["characters"]
    url = BASE + "/index.php?title=" + urllib.parse.quote(INDEX_PAGE) + "&action=raw"
    data = json.loads(get(url))
    os.makedirs(os.path.dirname(CACHE_INDEX), exist_ok=True)
    with open(CACHE_INDEX, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    return data["characters"]


def list_avatars() -> dict[int, dict]:
    """返回 {式神 id: {name, url, size, sha1}}，只收 Tx_<id>_s.png。"""
    out: dict[int, dict] = {}
    cont: dict = {}
    while True:
        params = {"action": "query", "list": "allimages", "aiprefix": "Tx_",
                  "ailimit": "500", "aiprop": "url|size|sha1"}
        params.update(cont)
        d = api(params)
        for f in d.get("query", {}).get("allimages", []):
            m = re.fullmatch(r"Tx_(\d+)_s\.png", f["name"])
            if not m:
                continue
            cid = int(m.group(1))
            out[cid] = {"name": f["name"], "url": f["url"],
                        "width": f.get("width"), "height": f.get("height"),
                        "size": f.get("size")}
        if "continue" not in d:
            break
        cont = d["continue"]
    return out


def safe_name(name: str) -> str:
    return name.replace("/", "_").replace("\\", "_")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=OUT_DIR)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--list-only", action="store_true")
    a = ap.parse_args()

    chars = load_index()
    imgs = list_avatars()
    print(f"索引 {len(chars)} 个式神，wiki 上找到 {len(imgs)} 张 Tx_*_s.png 头像")

    matched, missing = [], []
    for c in chars:
        meta = imgs.get(c["id"])
        if meta:
            matched.append((c, meta))
        else:
            missing.append(c)
    print(f"有头像 {len(matched)}，缺头像 {len(missing)}")
    for c in missing[:10]:
        print("  缺:", c["id"], c["name"], c["rarity"])

    if a.list_only:
        for c, m in matched[:20]:
            print(c["id"], c["rarity"], c["name"], m["name"], m["width"], m["height"])
        return

    if a.limit:
        matched = matched[: a.limit]

    ok = fail = skip = 0
    for c, m in matched:
        d = os.path.join(a.out, c["rarity"])
        os.makedirs(d, exist_ok=True)
        dst = os.path.join(d, safe_name(c["name"]) + ".png")
        if os.path.exists(dst) and os.path.getsize(dst) > 1000:
            skip += 1
            continue
        try:
            blob = get(m["url"])
        except Exception as e:  # noqa: BLE001
            print("  失败:", c["name"], e)
            fail += 1
            continue
        with open(dst, "wb") as f:
            f.write(blob)
        ok += 1
        if ok % 20 == 0:
            print(f"  已下 {ok} …")
        time.sleep(0.05)
    print(f"完成：新下 {ok}，跳过 {skip}，失败 {fail} → {a.out}")


if __name__ == "__main__":
    main()
