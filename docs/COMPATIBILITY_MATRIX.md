# 设备兼容矩阵

> **更新日期**：2026-12-18  
> **安全原则**：未命中设备白名单（规划中的 `devices.json`）且未通过协议握手校验的设备，**一律拒绝写入**，防止误写未知 HID 设备造成异常。

## 状态说明

* `verified`：已通过真机逐键/固件回读及强杀自愈验证。
* `experimental`：协议或探测命中，但部分功能（如休眠恢复、热键、分区）仍待真机完整验收。
* `planned`：仅完成代码接口或参考调研，尚未接通真机验证。

## 当前机型记录

| 厂商 / 模具 | VID:PID | 键盘类型 | 状态 | 备注与已知边界 |
| --- | --- | --- | --- | --- |
| 同方（Tongfang / 机械革命等 ITE 方案） | 以 `TongfangProbe` / 白名单实际配置为准 | 逐键 RGB（`0x33` 软件帧 / `0x88` 回读） | `experimental` | 当前主验证目标；待本地 Windows 复验 `WmiAcpiKeyEventSource` `0x80043001`（KI-01）、休眠恢复（KI-05）、GDI/DXGI 抓屏（KI-10）与 MRT 门控（KI-08）。 |
| 同方 4 区键盘 | 待补充真机实测 PID | 4 区 | `planned` | 仅有探针、降采样与 `ITongfangZoneSink` 接口，尚无实现（KI-04）。 |
| 同方 1 区键盘 | 待补充真机实测 PID | 1 区 | `planned` | 同上（KI-04）。 |

> **说明**：切勿混用开源 `BetterRGB`（16 模式）与 ROG 逆向参考（32 模式，PID `0x6006`）的模式编号。

## 社区提交新机型流程

1. 收集信息：机型全称、主板/模具信息、键盘 HID 枚举（VID、PID、UsagePage、Interface Number）。（规划中可用 `toplaprgb diag` 一键导出）
2. 对照布局：说明物理按键数量与布局差异（ANSI / ISO / 小键盘 / 方向键分布）。
3. 提交反馈：按 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md) 提 Issue 或提交 PR，附带真机测试结果与日志摘要。
