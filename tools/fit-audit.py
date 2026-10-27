#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""排版体检：换语言后的英文普遍比中文长，写死的列宽 / 按钮宽会把字切掉。

用法：
    python tools/fit-audit.py             # 全部页签 × zh-CN / en-US × 宽窄两种窗口
    python tools/fit-audit.py --lang en-US

判定不靠目测：让真进程跑 --fit-audit，由程序量「文字自然宽度 vs 布局实际宽度」，
结果汇总到 stdout 与 debug/fit-audit.log。
"""
from __future__ import annotations

import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXE = ROOT / "src" / "MaaYys.App" / "bin" / "Debug" / "net9.0-windows" / "MaaYys.exe"
LOG = EXE.parent / "debug" / "fit-audit.log"

# （名字，切页参数）覆盖四个一级页签 + 小工具三个 + 设置里排版最紧的几个分类
PAGES: list[tuple[str, list[str]]] = [
    ("一键长草", ["--tab", "一键长草"]),
    ("一键长草/高级", ["--tab", "一键长草", "--right-tab", "1"]),
    ("多实例", ["--tab", "多实例"]),
    ("小工具/定时任务", ["--tab", "小工具", "--tool", "定时任务"]),
    ("小工具/运行日志", ["--tab", "小工具", "--tool", "运行日志"]),
    ("小工具/设备探测", ["--tab", "小工具", "--tool", "设备探测"]),
    ("设置/外观", ["--tab", "设置", "--settings", "外观"]),
    ("设置/窗口", ["--tab", "设置", "--settings", "窗口"]),
    ("设置/连接", ["--tab", "设置", "--settings", "连接"]),
    ("设置/启动", ["--tab", "设置", "--settings", "启动"]),
    ("设置/运行", ["--tab", "设置", "--settings", "运行"]),
    ("设置/通知", ["--tab", "设置", "--settings", "通知"]),
    ("设置/更新", ["--tab", "设置", "--settings", "更新"]),
    ("设置/远程控制", ["--tab", "设置", "--settings", "远程控制"]),
    ("设置/公告", ["--tab", "设置", "--settings", "公告"]),
    ("设置/日志与缓存", ["--tab", "设置", "--settings", "日志与缓存"]),
    ("设置/引导", ["--tab", "设置", "--settings", "引导"]),
    ("设置/关于", ["--tab", "设置", "--settings", "关于"]),
]

# 窗口尺寸：常规 + 挤一点（标签列与按钮最先扛不住的就是窄窗口）
SIZES = ["1280x800", "1000x680"]


def main() -> int:
    languages = sys.argv[1:] or []
    if not languages:
        languages = ["zh-CN", "en-US"]

    if LOG.exists():
        LOG.unlink()

    for language in languages:
        for size in SIZES:
            for name, page_args in PAGES:
                subprocess.run(
                    [str(EXE), "--fit-audit", "--lang", language, "--size", size,
                     "--delay", "900", *page_args, "--screenshot", str(LOG.with_suffix(".png"))],
                    cwd=EXE.parent, capture_output=True, timeout=120)

    if not LOG.exists():
        print("没有产出 fit-audit.log —— 检查 --fit-audit 是否生效")
        return 1

    text = LOG.read_text(encoding="utf-8")
    print(text)
    dirty = text.count("溢出")
    print(f"\n合计：{dirty} 处被切" if dirty else "\n合计：干净")
    return 0


if __name__ == "__main__":
    sys.exit(main())
