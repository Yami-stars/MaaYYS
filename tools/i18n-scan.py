#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""清点界面文案：把「要翻译的」和「不用翻译的」分开统计。

用法：
    python tools/i18n-scan.py

输出四类计数与样例：
  xaml-attr   XAML 属性里写死的中文（Text / Content / Header / ToolTip ...）
  cs-string   C# 字符串字面量里的中文（$"..." / "..."）
  cs-comment  C# 注释里的中文（不翻译）
  other       其余（标识符、XML 注释里夹的中文等）
"""
from __future__ import annotations

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src"

HAN = re.compile(r"[\u4e00-\u9fff]")

# XAML：属性="中文..."
XAML_ATTR = re.compile(r'\b([A-Za-z][\w:.]*)\s*=\s*"([^"]*[\u4e00-\u9fff][^"]*)"')

# C#：字符串字面量（$"" / $@"" / @"" / ""），逐字串里的 "" 转义一并吃掉
CS_STRING = re.compile(
    r'(?P<prefix>\$@|\$|@)?(?P<open>")(?P<body>(?:[^"\\\n]|\\.|"")*)(?P<close>")'
)

# C#：// 行注释 与 /* */ 块注释
CS_LINE_COMMENT = re.compile(r"//[^\n]*")
CS_BLOCK_COMMENT = re.compile(r"/\*.*?\*/", re.DOTALL)

# XML 文档注释 /// ...
CS_DOC_COMMENT = re.compile(r"///[^\n]*")


def scan_xaml(path: Path) -> list[tuple[str, str, str]]:
    """返回 (属性名, 值, 行号)。"""
    out = []
    for lineno, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        # 跳过整行注释
        stripped = line.strip()
        if stripped.startswith("<!--"):
            continue
        for m in XAML_ATTR.finditer(line):
            if HAN.search(m.group(2)):
                out.append((m.group(1), m.group(2), f"{lineno}"))
    return out


def strip_comments(text: str) -> tuple[str, int]:
    """去掉注释，返回 (剩余代码, 注释中的汉字数)。"""
    han_in_comments = 0

    def _count_and_blank(pattern: re.Pattern, s: str) -> tuple[str, int]:
        nonlocal han_in_comments
        n = 0

        def repl(m: re.Match) -> str:
            nonlocal n
            n += len(HAN.findall(m.group(0)))
            # 保留换行，避免行号错位
            return "\n" * m.group(0).count("\n")

        return pattern.sub(repl, s), n

    text, n1 = _count_and_blank(CS_BLOCK_COMMENT, text)
    text, n2 = _count_and_blank(CS_LINE_COMMENT, text)
    return text, n1 + n2


def scan_cs(path: Path) -> tuple[list[str], int]:
    """返回 (代码里的中文字符串字面量, 注释里的汉字数)。"""
    text = path.read_text(encoding="utf-8")
    code, comment_han = strip_comments(text)
    strings = []
    for m in CS_STRING.finditer(code):
        body = m.group("body")
        if HAN.search(body):
            strings.append(body)
    return strings, comment_han


def main() -> int:
    xaml_attrs: list[tuple[str, str, str]] = []
    cs_strings: list[str] = []
    comment_han = 0

    for path in sorted(SRC.rglob("*.xaml")):
        if "obj" in path.parts or "bin" in path.parts:
            continue
        xaml_attrs.extend((path.name, a, v) for a, v, _l in scan_xaml(path))

    for path in sorted(SRC.rglob("*.cs")):
        if "obj" in path.parts or "bin" in path.parts:
            continue
        if path.name.endswith(".Designer.cs"):
            continue
        strings, ch = scan_cs(path)
        cs_strings.extend(strings)
        comment_han += ch

    print("=== 界面文案清点 ===")
    print(f"XAML 属性里的中文条目：{len(xaml_attrs)}")
    print(f"C# 代码里的中文字符串：{len(cs_strings)}")
    print(f"C# 注释里的汉字（不翻译）：{comment_han}")

    if "--sample" in sys.argv:
        print("\n--- XAML 样例（前 25）---")
        for f, a, v in xaml_attrs[:25]:
            print(f"  {f:34s} {a:26s} {v[:52]}")
        print("\n--- C# 样例（前 25）---")
        for s in cs_strings[:25]:
            print(f"  {s[:70]}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
