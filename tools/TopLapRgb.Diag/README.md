# TopLapRgb.Diag

只读诊断工具：采集 HID 设备清单、可选驱动探针结果、EC 能力字节、DMI 主板、系统型号与 BIOS 版本、布局校验与 `devices/*.json` 匹配状态，输出可直接贴 Issue 的报告。

```text
TopLapRgb.Diag [--json] [--save] [--layout <名称>]
```

- 默认为人类可读文本；`--json` 输出结构化 JSON（设备字段与仓库根 `devices/*.json` 对齐）。
- `--save` 将 JSON 报告保存到桌面（`TopLapRgb-Diag-<Board>[-<VID>_<PID>].json`，同机覆盖）；与 `--json` 同用时保存提示写入标准错误，标准输出仍为纯净 JSON。
- `--layout` 指定 `layouts/<名称>.json`；未指定时优先使用命中设备的 `devices/*.json` profile，否则回退 `generic-ansi-104`。
- 仅当检测到匹配的驱动设备（如同方 VID 048D）时执行对应探针，输出 `matched_driver` / `driver` 字段。
- 每个 HID 设备输出 `bcd_device`（`HIDD_ATTRIBUTES.VersionNumber`，如 `0x0002`），用于区分同 PID 的不同固件/功能变体（例如 `048D:CE00` 四分区与逐键）。
- 对 `usage_page == 0x0059 && usage == 0x0001` 的 HID LampArray 设备附加 `lamp_array`：6 个 Feature Report 的 `report_id`/字节长度/`max_multi_update_slots`、缺失与未识别报告、`array_attributes`、只读 `AutonomousMode`、逐灯属性（通过 `LampAttributesRequest` 选择后只读 `LampAttributesResponse`）与 `summary_counts`。优先读写打开（失败回退只读），逐灯发送 `LampAttributesRequest` Feature 报告；不写颜色、不发送更新报告、不切 `AutonomousMode`。报告描述符 / 灯数 / 多灯槽位超过采集上限时截断并写入 `error`。
- 需要管理员权限读取 EC（`\\.\ACPIDriver`）；不写固件、不写帧、不获取设备租约。
- 仅用于诊断与运行时按 DMI 自动选择布局；`devices/*.json` 不参与运行时写入门控。

```bash
dotnet run --project tools/TopLapRgb.Diag -c Release
```
