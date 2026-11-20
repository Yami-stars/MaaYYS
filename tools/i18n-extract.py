#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""XAML 界面文案抽取：生成语义键、写 zh-CN 字典、把属性替换成 {l10n:Loc ...}。

用法：
    python tools/i18n-extract.py plan      # 只看清单，不落盘
    python tools/i18n-extract.py apply     # 写字典 + 改 XAML（改前自动备份到 .bak）

键的形如  文件名.元素标识.属性名 ：
    元素标识优先取 x:Name；没有就用「元素类型 + 该文件内同类型序号」（Button3）。
    同一文件内「属性 + 文案」完全相同的复用一个键 —— 文案一样就该共用，
    字典里也就不会出现两条内容相同、翻译却可能写歪的条目。

跳过两类：
  - 值以 { 开头（是 Binding / StaticResource 之类的标记扩展，整体替换会破坏绑定）
  - 属性不在文案属性白名单里（x:Name / x:Key / TargetType 等不是文案）
"""
from __future__ import annotations

import json
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src" / "MaaYYS.App"
SRC = ROOT / "src"
DICT_DIR = ROOT / "src" / "MaaYYS.Engine" / "Localization"

# 只有这些属性是「给用户看的文字」。x:Name / x:Key / TargetType / Style 等不是。
TEXT_ATTRS = {
    "Text", "Content", "Header", "ToolTip", "Title", "Watermark", "PlaceholderText",
    "Description", "Label", "StringFormat", "FallbackText", "EmptyText", "Hint",
}

HAN = re.compile(r"[\u4e00-\u9fff]")
XAML_NS = "{http://schemas.microsoft.com/winfx/2006/xaml}"


def local(tag: str) -> str:
    return tag.split("}", 1)[1] if tag.startswith("{") else tag


def module_of(path: Path) -> str:
    return path.stem


def collect(path: Path) -> list[dict]:
    """解析 XAML，返回待抽取条目。"""
    text = path.read_text(encoding="utf-8")
    try:
        root = ET.fromstring(text)
    except ET.ParseError as exc:
        print(f"  !! 解析失败，跳过 {path.name}: {exc}")
        return []

    module = module_of(path)
    type_counter: Counter[str] = Counter()
    items: list[dict] = []

    for element in root.iter():
        type_counter[local(element.tag)] += 1
        tag = local(element.tag)
        seq = type_counter[tag]
        name = element.get(XAML_NS + "Name")
        ident = name if name else f"{tag}{seq}"

        for attr, value in element.attrib.items():
            attr_local = local(attr)
            if attr_local not in TEXT_ATTRS:
                continue
            if not value or not HAN.search(value):
                continue
            if value.startswith("{"):
                print(f"  !! 跳过（标记扩展，需手工处理）{module}.{ident}.{attr_local}: {value[:44]}")
                continue

            items.append({
                "module": module,
                "ident": ident,
                "attr": attr_local,
                "value": value,
                "key": f"{module}.{ident}.{attr_local}",
            })

    # 同一文件内「属性 + 文案」相同 → 复用第一个键
    seen: dict[tuple[str, str], str] = {}
    for item in items:
        sig = (item["attr"], item["value"])
        if sig in seen:
            item["key"] = seen[sig]
        else:
            seen[sig] = item["key"]

    return items


def scan() -> tuple[list[dict], list[Path]]:
    files = sorted(p for p in APP.rglob("*.xaml")
                   if "obj" not in p.parts and "bin" not in p.parts)
    all_items: list[dict] = []
    touched: list[Path] = []
    for path in files:
        items = collect(path)
        if items:
            all_items.extend(items)
            touched.append(path)
    return all_items, touched


def plan() -> int:
    items, touched = scan()
    print(f"待抽取：{len(items)} 条，涉及 {len(touched)} 个文件\n")

    # 重复文案统计（提醒哪些值得共用）
    dup = Counter(i["value"] for i in items)
    repeated = {v: c for v, c in dup.items() if c > 1}
    print(f"重复出现的文案 {len(repeated)} 条（合计 {sum(repeated.values())} 处）：")
    for v, c in sorted(repeated.items(), key=lambda kv: -kv[1])[:12]:
        print(f"  ×{c}  {v[:40]}")

    print("\n--- 键清单（前 40）---")
    for item in items[:40]:
        print(f"  {item['key']:52s} = {item['value'][:40]}")

    # C# 侧：D3 之后新写的中文字符串要人工判断 —— 用户可见文案用
    # Strings.T("模块.语义.项", "中文原文")，任务名/资源名/内部键/诊断输出不翻。
    # 这里只清点、不自动改写，自动替换容易把中文匹配键一起翻掉。
    cs_hits: list[str] = []
    for path in sorted(SRC.rglob("*.cs")):
        if any(part in ("obj", "bin", "MaaYYS.P1Probe") for part in path.parts):
            continue
        for number, line in enumerate(path.read_text(encoding="utf-8", errors="ignore").splitlines(), 1):
            stripped = line.strip()
            if stripped.startswith("//") or stripped.startswith("*") or "Strings.T(" in line:
                continue
            if not re.search(r'"[^"\n]*[\u4e00-\u9fff]', line):
                continue
            if HAN.search(line):
                cs_hits.append(f"{path.relative_to(ROOT)}:{number}  {stripped[:80]}")
    print(f"\nC# 侧仍含中文且未走 Strings.T 的行：{len(cs_hits)}（含注释/数据/诊断，需人工判断）")
    for hit in cs_hits[:12]:
        print(f"  {hit}")
    return 0


def apply_() -> int:
    items, touched = scan()

    # 1) 增量合并进唯一的 strings.json（zh-CN / en-US 双层）。
    #    早期版本写 strings.zh-CN.json 再由 i18n-merge.py 合成；D3 之后字典已有
    #    1000+ 条（含 C# 侧 Code.* 键），单语言副本会把它覆盖回旧状态。
    #    这里只新增、不删除已有键；en-US 先放中文占位，提醒人工补翻译。
    dict_path = DICT_DIR / "strings.json"
    table = json.loads(dict_path.read_text(encoding="utf-8")) if dict_path.exists() else {"zh-CN": {}, "en-US": {}}
    zh = table.setdefault("zh-CN", {})
    en = table.setdefault("en-US", {})
    added: list[str] = []
    for item in items:
        key, value = item["key"], item["value"]
        if key in zh:
            continue
        zh[key] = value
        en[key] = value
        added.append(key)

    if added:
        dict_path.write_text(json.dumps(table, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"strings.json：新增 {len(added)} 条（zh-CN {len(zh)} / en-US {len(en)}）→ {dict_path.relative_to(ROOT)}")
    if added:
        print("!! 以下 en-US 目前是中文占位，请补英文后再提交：")
        for key in added[:40]:
            print(f"   {key} = {zh[key][:60]}")

    # 2) 改 XAML
    for path in touched:
        text = path.read_text(encoding="utf-8")
        mine = [i for i in items if i["module"] == module_of(path)]

        for item in mine:
            old = f'{item["attr"]}="{item["value"]}"'
            new = f'{item["attr"]}="{{l10n:Loc {item["key"]}}}"'
            text = text.replace(old, new)

        # 3) 补 xmlns（只在真的用到时）
        if "{l10n:Loc " in text and 'xmlns:l10n=' not in text:
            text = text.replace(
                'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"',
                'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"\n'
                '             xmlns:l10n="clr-namespace:MaaYYS.App.Localization"',
                1)

        if not path.with_suffix(".xaml.bak").exists():
            path.with_suffix(".xaml.bak").write_text(
                path.read_text(encoding="utf-8"), encoding="utf-8")
        path.write_text(text, encoding="utf-8")

    print(f"已改 {len(touched)} 个 XAML（原文件备份为 *.xaml.bak）")
    return 0


def main() -> int:
    cmd = sys.argv[1] if len(sys.argv) > 1 else "plan"
    if cmd == "plan":
        return plan()
    if cmd == "apply":
        return apply_()
    print(__doc__)
    return 1


if __name__ == "__main__":
    sys.exit(main())
