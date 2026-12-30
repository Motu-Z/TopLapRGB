#!/usr/bin/env python3
"""将 Keyboard Layout Editor (KLE) 导出的 JSON 转为 TopLapRGB 的 u 单位布局模板。

用法：
  python tools/kle_to_template.py input.json > layouts/templates/my-board.json
  python tools/kle_to_template.py input.json --id ansi-104 --name "Standard 104" --out layouts/templates/ansi-104.json
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from collections import Counter

PUNCT = {
    "`~": "Tilde", "~": "Tilde", "`": "Tilde",
    "-_": "Minus", "-": "Minus",
    "=+": "Equal", "=": "Equal",
    "[{": "BracketL", "[": "BracketL",
    "]}": "BracketR", "]": "BracketR",
    "\\|": "Backslash", "\\": "Backslash",
    ";:": "Semicolon", ";": "Semicolon",
    "'\"": "Quote", "'": "Quote",
    ",<": "Comma", ",": "Comma",
    ".>": "Period", ".": "Period",
    "/?": "Slash", "/": "Slash",
}
DIGITS = {"1": "D1", "2": "D2", "3": "D3", "4": "D4", "5": "D5", "6": "D6", "7": "D7", "8": "D8", "9": "D9", "0": "D0"}
SHIFT_DIGIT = {"!": "D1", "@": "D2", "#": "D3", "$": "D4", "%": "D5", "^": "D6", "&": "D7", "*": "D8", "(": "D9", ")": "D0"}
NUMPAD = {
    "0": "Num0", "1": "Num1", "2": "Num2", "3": "Num3", "4": "Num4",
    "5": "Num5", "6": "Num6", "7": "Num7", "8": "Num8", "9": "Num9",
    ".": "NumDot", "del": "NumDot", "enter": "NumEnter", "+": "NumPlus", "-": "NumMinus",
    "*": "NumMul", "/": "NumDiv", "num lock": "NumLock", "numlock": "NumLock",
}
NAMED = {
    "esc": "Esc", "escape": "Esc", "tab": "Tab", "caps lock": "CapsLock", "capslock": "CapsLock", "caps": "CapsLock",
    "backspace": "Backspace", "bksp": "Backspace", "enter": "Enter", "return": "Enter",
    "prtsc": "PrtSc", "print screen": "PrtSc", "print": "PrtSc", "scrlk": "ScrLk", "scroll lock": "ScrLk",
    "pause": "Pause", "ins": "Insert", "insert": "Insert", "del": "Del", "delete": "Del",
    "home": "Home", "end": "End", "pgup": "PgUp", "page up": "PgUp", "pgdn": "PgDn", "page down": "PgDn",
    "menu": "Menu", "apps": "Menu", "fn": "Fn", "copilot": "Copilot", "sc": "ScreenCapture",
    "screen capture": "ScreenCapture", "space": "Space", "spacebar": "Space",
    "up": "Up", "down": "Down", "left": "Left", "right": "Right",
    "↑": "Up", "↓": "Down", "←": "Left", "→": "Right",
    "iso \\|": "ISO_Backslash", "num lock": "NumLock",
}
SHIFT_LIKE = {"ctrl": "Ctrl", "control": "Ctrl", "shift": "Shift", "alt": "Alt", "opt": "Alt", "option": "Alt",
              "win": "Win", "gui": "Win", "meta": "Win", "cmd": "Win", "command": "Win", "super": "Win"}
FUNCTION_KEYS = {"Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
                 "PrtSc", "ScrLk", "Pause", "Insert", "Home", "Del", "End", "PgUp", "PgDn", "ScreenCapture"}


def parse_kle(data: list) -> tuple[list[dict], list[str]]:
    keys = []
    warnings = []
    y = 0.0
    for row_index, row in enumerate(data):
        if not isinstance(row, list):
            continue
        x = 0.0
        pending: dict = {}
        for item in row:
            if isinstance(item, str):
                props, item_label = pending, item
                pending = {}
            elif isinstance(item, dict):
                if "t" not in item:
                    if item.get("d"):
                        continue
                    if any(k in item for k in ("r", "rx", "ry")):
                        warnings.append(f"第 {row_index + 1} 行存在旋转键（r/rx/ry），已按未旋转处理")
                    pending.update(item)
                    continue
                props = {**pending, **item}
                pending = {}
                item_label = item.get("t", "") or ""
                if item.get("d") or any(k in item for k in ("r", "rx", "ry")):
                    if not item.get("d"):
                        warnings.append(f"第 {row_index + 1} 行存在旋转键（r/rx/ry），已按未旋转处理")
                    if item.get("d"):
                        continue
            else:
                continue
            x += float(props.get("x", 0))
            y += float(props.get("y", 0))
            w = float(props.get("w", 1))
            h = float(props.get("h", 1))
            keys.append({"label": item_label, "x": round(x, 4), "y": round(y, 4), "w": w, "h": h})
            x += w
        y += 1.0
    return keys, warnings


def label_lines(label: str) -> list[str]:
    return [part.strip() for part in str(label).replace("\r", "").split("\n") if part.strip()]


def map_id(key: dict, index: int, numpad_x: float, row_max: dict[float, float]) -> tuple[str | None, str]:
    label = key["label"]
    lines = label_lines(label)
    raw = lines[0].strip() if lines else ""
    low = raw.lower()
    x = key["x"]
    w = key["w"]
    is_pad_cluster = x >= numpad_x - 0.01

    if not raw:
        return ("Space", "") if w >= 2.0 else (None, "空标签且不是长键")

    if is_pad_cluster:
        if low in NUMPAD:
            return NUMPAD[low], ""
        stripped = low[3:].strip() if low.startswith("num") else ""
        if stripped in NUMPAD:
            return NUMPAD[stripped], ""
        return None, f"未知小键盘键：{raw}"

    if re.fullmatch(r"F([1-9]|1[0-2])", raw, re.IGNORECASE):
        return raw.upper(), ""
    if raw in DIGITS:
        return DIGITS[raw], ""
    if raw in SHIFT_DIGIT:
        return SHIFT_DIGIT[raw], ""
    if raw in PUNCT:
        return PUNCT[raw], ""
    if len(raw) == 1 and raw.isalpha():
        return raw.upper(), ""
    if low in NAMED:
        return NAMED[low], ""
    if low in SHIFT_LIKE:
        row_width = row_max.get(round(key["y"], 2), 15.0)
        side = "L" if x + w / 2 < row_width / 2 else "R"
        return SHIFT_LIKE[low] + side, ""
    return None, f"未识别标签：{raw!r}"


def convert(keys: list[dict], template_id: str, name: str, numpad_x: float, category: str = "keyboard", gap: float = 0.005):
    if not keys:
        raise SystemExit("错误：KLE 输入中没有可转换的按键。")
    # 每行总宽用于左右修饰键判定
    row_max: dict[float, float] = {}
    for k in keys:
        ry = round(k["y"], 2)
        row_max[ry] = max(row_max.get(ry, 0.0), k["x"] + k["w"])

    out_keys = []
    missing = []
    for i, k in enumerate(keys):
        kid, reason = map_id(k, i, numpad_x, row_max)
        if kid is None:
            kid = f"Key{i:03d}"
            missing.append((i, k["label"], reason))
        else:
            kid = re.sub(r"\s+", "", kid)
        zone = 0
        if kid in FUNCTION_KEYS and k["y"] < 1.0:
            zone = 1
        elif kid in ("Up", "Down", "Left", "Right"):
            zone = 2
        elif kid.startswith("Num"):
            zone = 3
        out_keys.append({"id": kid, "label": first_label(k["label"], kid), "x": k["x"], "y": k["y"],
                         "w": k["w"], "h": k["h"], "zone": zone})

    ids = Counter(key["id"] for key in out_keys)
    duplicates = [kid for kid, n in ids.items() if n > 1]
    min_x = min(k["x"] for k in out_keys)
    min_y = min(k["y"] for k in out_keys)
    max_x = max(k["x"] + k["w"] for k in out_keys)
    max_y = max(k["y"] + k["h"] for k in out_keys)
    used_zones = sorted({k["zone"] for k in out_keys})
    zone_names = {0: "main", 1: "function", 2: "arrows", 3: "numpad"}
    template = {
        "format": "toplaprgb.layout-template",
        "version": 1,
        "id": template_id,
        "name": name,
        "category": category,
        "gap": gap,
        "zones": [{"id": z, "name": zone_names[z]} for z in used_zones],
        "keys": out_keys,
    }
    summary = {
        "keys": len(out_keys),
        "bbox": {"x": round(min_x, 4), "y": round(min_y, 4), "w": round(max_x - min_x, 4), "h": round(max_y - min_y, 4)},
        "duplicates": duplicates,
        "missing": missing,
    }
    return template, summary


def first_label(label: str, fallback: str) -> str:
    lines = label_lines(label)
    return lines[0] if lines else fallback


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="KLE JSON -> TopLapRGB u 单位布局模板")
    parser.add_argument("input", help="KLE 导出的 JSON 文件")
    parser.add_argument("--id", dest="template_id", help="模板 id（默认取输入文件名）")
    parser.add_argument("--name", help="模板展示名称（默认取 id）")
    parser.add_argument("--category", default="keyboard", choices=["keyboard", "laptop"])
    parser.add_argument("--gap", type=float, default=0.005, help="归一化间距（默认 0.005）")
    parser.add_argument("--numpad-x", type=float, default=15.0, help="小键盘区起始 x（u，默认 15）")
    parser.add_argument("--out", help="输出模板文件路径（缺省打印到标准输出）")
    args = parser.parse_args(argv)

    path = args.input
    template_id = args.template_id or re.sub(r"\.json$", "", path.replace("\\", "/").split("/")[-1], flags=re.IGNORECASE)
    template_id = re.sub(r"[^a-z0-9_-]+", "-", template_id.lower()).strip("-") or "kle-template"
    try:
        with open(path, encoding="utf-8-sig") as fh:
            data = json.load(fh)
    except (OSError, json.JSONDecodeError) as exc:
        print(f"错误：无法读取 KLE JSON：{exc}", file=sys.stderr)
        return 2
    if not isinstance(data, list):
        print("错误：KLE 导出 JSON 顶层应为行数组。", file=sys.stderr)
        return 2

    keys, warnings = parse_kle(data)
    template, summary = convert(keys, template_id, args.name or template_id, args.numpad_x, args.category, args.gap)
    text = json.dumps(template, ensure_ascii=False, indent=2) + "\n"
    if args.out:
        with open(args.out, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        out_stream = sys.stdout
    else:
        sys.stdout.write(text)
        out_stream = sys.stderr

    print(f"[KLE 导入] 模板 {template_id}：{summary['keys']} 键，包围盒 {summary['bbox']['w']}u × {summary['bbox']['h']}u"
          f"（原点 {summary['bbox']['x']}u, {summary['bbox']['y']}u）", file=out_stream)
    if summary["duplicates"]:
        print(f"[KLE 导入] 重复 id：{', '.join(summary['duplicates'])}", file=out_stream)
    else:
        print("[KLE 导入] 重复 id：无", file=out_stream)
    if summary["missing"]:
        detail = "；".join(f"#{idx} {label!r}（{reason}）" for idx, label, reason in summary["missing"])
        print(f"[KLE 导入] 缺失 id：{len(summary['missing'])} 个，已回退 KeyNNN：{detail}", file=out_stream)
    else:
        print("[KLE 导入] 缺失 id：无", file=out_stream)
    for warning in warnings:
        print("[KLE 导入] 警告：" + warning, file=out_stream)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
