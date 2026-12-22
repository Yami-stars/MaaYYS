"""重建 `data/wiki_art/_索引.html`（并把缺失的 `_thumb` 缩略图补齐）。

页面按品级分组（UR → … → N → 呱 → 素材），每张卡显示皮肤缩略图，卡底写「序号 式神名」。
数据源就是 `data/wiki_art/manifest.json`（seq / grade / name / files / dir），
所以补了新素材之后只要重跑一次本脚本，序号和计数都会自动对齐。

用法：
    python tools/build_wiki_art_index.py
    python tools/build_wiki_art_index.py --no-thumb   # 只重写 html
"""
from __future__ import annotations

import argparse
import json
import os

from PIL import Image

ROOT = os.path.join("data", "wiki_art")
MANIFEST = os.path.join(ROOT, "manifest.json")
HTML = os.path.join(ROOT, "_索引.html")
THUMB = os.path.join(ROOT, "_thumb")
THUMB_BOX = (150, 150)
# 品级展示顺序（素材放最后，它是「非战斗单位」）
ORDER = ["UR", "SP", "SSR", "SR", "R", "N", "呱", "素材"]

HEAD = """<!doctype html><meta charset="utf-8"><title>式神立绘库 {people} 人 / {arts} 张</title>
<style>
body{{background:#fafafa;color:#222;font:14px/1.5 system-ui,"Microsoft YaHei";margin:24px}}
h1{{font-size:20px;margin:0 0 4px}} .sub{{color:#777;margin-bottom:20px}}
h2{{font-size:16px;margin:26px 0 10px;padding-left:8px;border-left:4px solid #4a90d9}}
h2 .n{{color:#999;font-weight:400;font-size:13px}}
.g{{display:flex;flex-wrap:wrap;gap:14px}}
.c{{background:#fff;border:1px solid #e6e6e6;border-radius:8px;padding:8px;width:170px}}
.c img{{width:150px;height:150px;object-fit:contain;display:block}}
.c a{{display:inline-block;position:relative;text-decoration:none}}
.c i{{position:absolute;left:0;right:0;bottom:0;font-size:10px;color:#fff;background:rgba(0,0,0,.55);
     text-align:center;font-style:normal;padding:1px 0;opacity:0;transition:.15s}}
.c a:hover i{{opacity:1}}
.c b{{display:block;text-align:center;font-weight:600;font-size:12px;margin-top:6px}}
</style>
<h1>式神立绘库</h1>
<div class="sub">{people} 个式神 / {arts} 张 · 目录结构 品级/式神名/皮肤.png · 1160×1160 透明 PNG · 点图看原图</div>
"""


def ensure_thumb(rel: str) -> None:
    src = os.path.join(ROOT, rel)
    dst = os.path.join(THUMB, rel)
    if os.path.exists(dst) or not os.path.exists(src):
        return
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    im = Image.open(src).convert("RGBA")
    im.thumbnail(THUMB_BOX, Image.LANCZOS)
    im.save(dst)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-thumb", action="store_true")
    a = ap.parse_args()

    with open(MANIFEST, encoding="utf-8") as f:
        man = json.load(f)

    groups: dict[str, list[dict]] = {}
    for e in man:
        groups.setdefault(e["grade"], []).append(e)

    people = len(man)
    arts = sum(len(e["files"]) for e in man)
    parts = [HEAD.format(people=people, arts=arts)]
    order = ORDER + [g for g in sorted(groups) if g not in ORDER]
    for grade in order:
        entries = sorted(groups.get(grade, []), key=lambda e: int(e["seq"]))
        if not entries:
            continue
        cnt = sum(len(e["files"]) for e in entries)
        parts.append(f'<h2>{grade} <span class="n">{len(entries)} 人 / {cnt} 张</span></h2><div class="g">')
        for e in entries:
            rel = e["dir"]
            cells = []
            for skin in e["files"]:
                path = f"{rel}/{skin}"
                if not a.no_thumb:
                    ensure_thumb(path)
                cells.append(
                    f'<a href="{path}" target="_blank" title="{e["name"]} · {skin[:-4]}">'
                    f'<img loading="lazy" src="_thumb/{path}"><i>{skin[:-4]}</i></a>'
                )
            parts.append(f'<div class="c">{"".join(cells)}<b>{e["seq"]} {e["name"]}</b></div>')
        parts.append("</div>")

    with open(HTML, "w", encoding="utf-8") as f:
        f.write("".join(parts))
    print(f"{people} 人 / {arts} 张 → {HTML}")


if __name__ == "__main__":
    main()
