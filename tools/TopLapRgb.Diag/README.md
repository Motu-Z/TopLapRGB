# TopLapRgb.Diag

只读诊断工具：采集 HID 设备清单、可选驱动探针结果、EC 能力字节、DMI 主板信息、布局校验与 `devices.json` 匹配状态，输出可直接贴 Issue 的报告。

```text
TopLapRgb.Diag [--json] [--layout <名称>]
```

- 默认为人类可读文本；`--json` 输出结构化 JSON（设备字段与仓库根 `devices.json` 对齐）。
- `--layout` 指定 `layouts/<名称>.json`，默认 `generic-ansi-104`。
- 仅当检测到匹配的驱动设备（如同方 VID 048D）时执行对应探针，输出 `matched_driver` / `driver` 字段。
- 需要管理员权限读取 EC（`\\.\ACPIDriver`）；不写固件、不写帧、不获取设备租约。
- 仅用于诊断与运行时按 DMI 自动选择布局；`devices.json` 不参与运行时写入门控。

```bash
dotnet run --project tools/TopLapRgb.Diag -c Release
```
