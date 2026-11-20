#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把两份分语言字典合并成一份 strings.json（见 MaaYYS.Engine.csproj 里的说明）。

合成一份而不是 strings.zh-CN.json / strings.en-US.json，是因为 MSBuild 的
AssignCulture 会把文件名里的 zh-CN / en-US 识别成卫星资源文化标识，生成到
obj\\...\\zh-CN\\ 而不是嵌进主程序集 —— 结果就是内嵌资源列表为空、界面全是键名。
"""
import json
import collections
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
LOC = ROOT / "src" / "MaaYYS.Engine" / "Localization"

for name in ("strings.zh-CN.json", "strings.en-US.json"):
    if not (LOC / name).exists():
        raise SystemExit(
            f"缺少 {name}：D3 之后字典由 tools/i18n-extract.py 直接维护 strings.json，\n"
            "本工具只用于历史单语言副本合并，不要拿它覆盖当前字典。")

zh = json.loads((LOC / "strings.zh-CN.json").read_text(encoding="utf-8"))
en = json.loads((LOC / "strings.en-US.json").read_text(encoding="utf-8"))

merged = collections.OrderedDict()
merged["zh-CN"] = collections.OrderedDict(sorted(zh.items()))
merged["en-US"] = collections.OrderedDict(sorted(en.items()))

(LOC / "strings.json").write_text(
    json.dumps(merged, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

missing = [k for k in zh if k not in en]
extra = [k for k in en if k not in zh]
print(f"合并完成：zh {len(zh)} 条 / en {len(en)} 条")
print("en 缺：", missing[:8] if missing else "无")
print("en 多：", extra[:8] if extra else "无")
print("旧的 strings.zh-CN.json / strings.en-US.json 需要手工删除（见下一条命令）")
