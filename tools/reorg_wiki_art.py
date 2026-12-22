"""把 data/wiki_art 下的立绘整理成 {品级}/{式神名}/{皮肤}.png 的结构。

用法：
    python tools/reorg_wiki_art.py [目录，默认 data/wiki_art]

产物：
    <dir>/<品级>/<式神名>/<皮肤标签>.png
    <dir>/_thumb/<品级>/<式神名>/<皮肤标签>.png
    <dir>/manifest.json   每项增加 dir 字段，files 改为该目录下的文件名
    <dir>/_reorg_map.json 旧路径 -> 新路径，用于回滚
"""
from __future__ import annotations

import json
import re
import shutil
import sys
from pathlib import Path


SAFE = re.compile(r'[\\/:*?"<>|\x00-\x1f]')


def main() -> None:
    d = Path(sys.argv[1] if len(sys.argv) > 1 else "data/wiki_art")
    mf = d / "manifest.json"
    mani = json.loads(mf.read_text(encoding="utf-8"))

    mapping: dict[str, str] = {}
    moved = skipped = 0

    for it in mani:
        grade = SAFE.sub("", it.get("grade") or "其他") or "其他"
        name = SAFE.sub("", it.get("name") or "") or "未命名"
        sub = f"{grade}/{name}"
        (d / sub).mkdir(parents=True, exist_ok=True)

        new_files: list[str] = []
        for f in it["files"]:
            src = d / f
            label = f.split("__", 1)[1] if "__" in f else f
            dst = d / sub / label

            # 同名皮肤冲突时加序号（实测没有，兜底用）
            n = 2
            while dst.exists() and src.exists() and dst.resolve() != src.resolve():
                dst = d / sub / f"{Path(label).stem}_{n}{Path(label).suffix}"
                n += 1

            if src.exists():
                if dst.parent != src.parent:
                    shutil.move(str(src), str(dst))
                    moved += 1
                mapping[str(src.relative_to(d)).replace("\\", "/")] = \
                    str(dst.relative_to(d)).replace("\\", "/")
            else:
                skipped += 1
            new_files.append(dst.name)

        # 缩略图跟着搬家，结构保持一致
        for f in it["files"]:
            tsrc = d / "_thumb" / (f.rsplit(".", 1)[0] + ".png")
            if not tsrc.exists():
                continue
            tdir = d / "_thumb" / sub
            tdir.mkdir(parents=True, exist_ok=True)
            tdst = tdir / (f.split("__", 1)[1].rsplit(".", 1)[0] + ".png") \
                if "__" in f else tdir / (f.rsplit(".", 1)[0] + ".png")
            if tdst.parent != tsrc.parent:
                shutil.move(str(tsrc), str(tdst))

        it["dir"] = sub
        it["files"] = new_files

    mf.write_text(json.dumps(mani, ensure_ascii=False, indent=2), encoding="utf-8")
    (d / "_reorg_map.json").write_text(
        json.dumps(mapping, ensure_ascii=False, indent=1), encoding="utf-8")

    # 清理搬空的 _thumb 顶层残留
    print(f"moved {moved} files, skipped {skipped}, entries {len(mani)}")


if __name__ == "__main__":
    main()
