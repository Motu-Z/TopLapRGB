# 设备兼容矩阵

> **安全原则**：未通过协议握手校验的设备一律拒绝写入，防止误写未知 HID 设备。`devices.json` 为社区设备声明，当前不参与运行时写入判定。

## 状态说明

- `verified`：已通过真机逐键 / 固件回读与异常恢复验证。
- `experimental`：协议或探测命中，部分场景（如休眠恢复、热插拔）仍待真机完整验收。
- `planned`：仅完成接口预留，尚未接通真机验证。

## 当前机型记录

| 厂商 / 模具 | VID:PID | 键盘类型 | 状态 | 说明 |
| --- | --- | --- | --- | --- |
| 同方（Tongfang / 机械革命等 ITE 方案） | `048D:600B` | 逐键 RGB | `experimental` | 当前主验证目标（固件 `0x22`、逐键能力已采集）；休眠恢复与热插拔待真机验收，详见 [`KNOWN_LIMITATIONS.md`](./KNOWN_LIMITATIONS.md)。 |
| 同方 4 区键盘 | 待实测补充 | 4 区 | `planned` | 仅预留接口，暂未实现。 |
| 同方 1 区键盘 | 待实测补充 | 1 区 | `planned` | 仅预留接口，暂未实现。 |

## 提交新机型信息

1. **采集报告**：从 Releases 单独下载只读诊断工具 `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`，运行 `TopLapRgb.Diag --json` 导出设备枚举、探针与 DMI 信息。
2. **补充布局**：说明物理按键数量与配列差异（ANSI / ISO / 小键盘 / 方向键分布）。
3. **提交反馈**：按「新设备适配」模板提交 Issue，或参考 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md) 提交 PR。
