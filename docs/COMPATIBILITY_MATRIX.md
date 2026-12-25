# 设备兼容矩阵

> **安全原则**：未通过协议握手校验的设备一律拒绝写入，防止误写未知 HID 设备。`devices.json` 为社区设备声明，用于诊断匹配与运行时按 DMI 自动选择布局，不参与写入判定。

## 状态说明

- `verified`：已通过真机逐键 / 固件回读与异常恢复验证。
- `experimental`：协议或探测命中，部分场景（如休眠恢复、热插拔）仍待真机完整验收。
- `planned`：仅完成接口预留，尚未接通真机验证。

## 当前机型记录

| 厂商 / 模具                            | VID:PID     | 键盘类型               | 状态           | 说明                                                                                                                                                                                                                                                                                                               |
| -------------------------------------- | ----------- | ---------------------- | -------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| 同方（Tongfang / 机械革命等 ITE 方案） | `048D:600B` | 逐键 RGB               | `experimental` | 当前主验证目标（固件 `0x22`、逐键能力已采集）。DMI 匹配 `MECHREVO CANGLONG Series-X6xR55xY`、`MECHREVO CANGLONG Series-X6FR55xx`（苍龙 AMD 版）与 `MECHREVO YAOSHI Series-X6ARxxx`、`MECHREVO YAOSHI Series-X6AR55xY`（耀世 Series），同为 `FF03` 单键 RGB。机械革命多数游戏本共用 `tongfang-ansi-101` 键盘布局。 |
| 同方 GM5（Intel NUC X15 / LAPKC71F）   | `048D:6006` | 逐键 RGB（85 键 ANSI） | `experimental` | 按官方 `KeyMapUS` / `GetKeySpan` 校准 `tongfang-gm5-ansi-85`（含 10 项 `slot_overrides` 与一对多 `mirrors`，`ShiftL` 补齐槽位 `53`）；仅匹配 `Intel Corporation LAPKC71F`，不套用到 UMI PRO3。 |
| 同方 4 区键盘                          | 待实测补充  | 4 区                   | `planned`      | 仅预留接口，暂未实现。                                                                                                                                                                                                                                                                                             |
| 同方 1 区键盘                          | 待实测补充  | 1 区                   | `planned`      | 仅预留接口，暂未实现。                                                                                                                                                                                                                                                                                             |
| 标准 HID LampArray                     | 任意        | 逐灯 / 分区            | `experimental` | 通用 `0x0059/0x0001` 协议接入（按报告描述符解析报告 ID / 长度 / 多灯槽位，Feature 报告分块写入颜色）；仅完成假 HID 单元测试，待真机样本验收。                                                                                                                                                                      |
| 机械革命苍龙 / 耀世（X6 主板）Logo   | EC 工程 `0x1A` | 原厂效果直控（单色 / 呼吸 / 混色） | `experimental` | 仅工程 ID `0x1A` 且 EC `0x7AB` bit0 为 1 时挂载；走原厂效果直控：`static`（单色，写任意 RGB，raw 0..50 量化）、`breathing`（呼吸，取最近 7 种预置色）、`color-cycle`（混色，置硬件彩虹），亮度 4 档，交还时恢复进入前快照；已真机确认颜色可改且寄存器回读与交还恢复正确，原厂效果切换与呼吸/彩虹目视待验收；已上报 `supportedEffects`（`static` / `breathing` / `color-cycle`）、`nativeEffects`（单色 / 呼吸 / 混色）、`effectParams` 与 `brightnessSteps: 4`。 |
| 同方 ITE USB 辅助灯（灯带 / Logo）    | `048D:7001`（灯带与 Logo）/ `048D:7000`（Logo） | 原厂效果直控（灯带 / 字母形 Logo 5 效果，图标形 Logo 2 效果） | `experimental` | 按 EC `0x74C` / `0x7CA` 读取 BIOS 项目码并解码 `0xA2` 能力字节判定灯带与 Logo 形态（字母形 / 图标形）；白名单 ID 保持英文：灯带 `control=34` 支持 `static`（单色）/ `breathing`（呼吸）/ `wave`（波浪）/ `rain`（涟漪，码 6）/ `color-cycle`（七彩跑马，灯带为 code2+七色板），字母形 Logo `control=35` 的 `color-cycle` 对应硬件跑马码 9（显示七彩跑马），图标形 Logo 仅 `static`（单色）/ `breathing`（呼吸）；`nativeEffects` 下发上述厂商显示名，白名单外效果记一次告警并回落单色；亮度 4 档；同一接口的灯带与 Logo 共享通道串行写入，设备键追加 `:lightbar` / `:logo`；不可回读，写入 `save=0`，交还/退出不写默认值；仅完成假 HID 单元测试，待真机验收。 |
| 狼途 LANGTU T98 RGB（外接键盘）       | `1A2C:8FFF`（2.4G 接收器）/ `1A2C:A047`（有线） | 逐键 RGB（102 键） | `experimental` | 私有 HID 通道 `usage_page 0xFF02 / usage 0x02`（MI_00），64 字节定长帧、无 Report ID；进入自定义模式（`0x07` mode 24 + `0x0B`）后每帧 `0x09 01` + 6 块 `0xF0..0xF5`（每块 18 键 × RGB）写入，交还发 `0x08` 重载灯光。协议来自社区逆向资料包（除 `0x0E` 外无应答，灯光写入未在真机确认），仅完成假 HID 单元测试，待 T98 真机验收；`layouts/langtu-t98.json` 按 `key_index` 映射 102 键，几何坐标沿用通用 ANSI 104 近似。 |

## 提交新机型信息

1. **采集报告**：从 Releases 单独下载只读诊断工具 `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`，运行 `TopLapRgb.Diag --json` 导出设备枚举、探针与 DMI 信息。
2. **补充布局**：说明物理按键数量与配列差异（ANSI / ISO / 小键盘 / 方向键分布）。
3. **提交反馈**：按「新设备适配」模板提交 Issue，或参考 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md) 提交 PR。
