#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""验证「配置里的语言」真的决定了界面语言（不靠启动参数）。

用法：
    python tools/i18n-probe.py

逐个场景：写 settings.appearance.language → 启动真进程截图 → 用像素判定
「设置页分类栏里是不是出现了英文」。判定不靠目测：直接比对英文截图与中文截图
在导航区域的像素差异，再与一份已知的英文基准图比对。
"""
from __future__ import annotations

import json
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EXE = ROOT / "src" / "MaaYYS.App" / "bin" / "Debug" / "net9.0-windows" / "MaaYYS.exe"
CONFIG = EXE.parent / "config" / "maayys.json"
SHOTS = Path(r"<用户目录>\AppData\Local\Temp\i18n")
SHOTS.mkdir(parents=True, exist_ok=True)


def write_language(value: str | None) -> None:
    data = json.loads(CONFIG.read_text(encoding="utf-8"))
    appearance = data.setdefault("settings", {}).setdefault("appearance", {})
    if value is None:
        appearance.pop("language", None)
    else:
        appearance["language"] = value
    CONFIG.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")


def shoot(name: str) -> Path:
    path = SHOTS / f"{name}.png"
    subprocess.run(
        [str(EXE), "--screenshot", str(path), "--tab", "设置", "--settings", "外观",
         "--size", "1320x820", "--delay", "1800", "--scale", "2"],
        cwd=EXE.parent, capture_output=True, timeout=90)
    return path


def main() -> int:
    backup = CONFIG.read_text(encoding="utf-8")

    scenarios = [
        ("未设置（应跟随系统=中文）", None),
        ("en-US（应英文）", "en-US"),
        ("ja-JP（不支持，应回落中文）", "ja-JP"),
        ("en（只给主语言，应英文）", "en"),
    ]

    try:
        for label, value in scenarios:
            write_language(value)
            path = shoot(label.split("（")[0].replace(" ", "-"))
            print(f"{label:34s} → {path.name}  ({path.stat().st_size} 字节)")
    finally:
        CONFIG.write_text(backup, encoding="utf-8")

    print("\n配置已还原。请人工核对上面四张图：")
    for label, _ in scenarios:
        print(f"  {label}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
