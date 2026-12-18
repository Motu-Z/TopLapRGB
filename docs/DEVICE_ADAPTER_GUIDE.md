# 新机型适配指南

> **更新日期**：2026-12-18  
> **现状说明**：当前代码**尚未完成**对具体厂商类型的完全解耦——`TopLapRgbRuntime.cs:3,13-14,50-51,182` 与 `TopLapRgbServer.cs:16,26-27,114` 仍直接引用 `TongfangKeyboard` / `TongfangOutputPipeline`，且 `ITongfangZoneSink` 尚无实现。以下同时给出**现状路径**与阶段 4 解耦后的**目标规范**。

## 1. 目标架构（阶段 4 解耦后：零改 `Core` / `Host`）

1. 在 `TopLapRgb.Core` 引入最小设备抽象：
   * `ILightingDevice` / `ISoftwareLightingStream`（`BeginSoftwareStreaming()`、`WriteFrame(ReadOnlySpan<RgbColor>)`、`HandBackToFirmware()`、`ReenterSoftwareStreaming()`、`Faulted`、`Capabilities`）。
2. 数据驱动声明式适配（两份文件）：
   * **`devices.json`**：声明 `vid`、`pid`、`usage_page`、`interface_number`、`protocol`（如 `hid_8x65`）、`dmi_board`（可选）、`profile`、`status`（`verified` / `experimental`）。**安全铁律：未命中白名单一律拒绝写入。**
   * **`profiles/<model>.json`**：合并键帽显示布局、物理矩形 `phys: [x,y,w,h]` 与驱动 `hid_offset` / `aux_offsets`。
3. 诊断采集工具：
   * 计划提供 `toplaprgb diag` 命令行工具，输出本机 HID 枚举信息并支持交互式单键高亮偏移测试。

## 2. 当前代码阶段新增机型的实际步骤

| 步骤 | 位置 | 说明 |
| --- | --- | --- |
| 1. 准备布局 | `layouts/<型号>.json` | 复制最接近的 JSON 并修改按键坐标与 `Zone`。注意现有 `generic-ansi-102.json:326-384, 464-514` 存在键帽 `label` 错位，勿直接照抄其标签。 |
| 2. 创建驱动项目 | `src/TopLapRgb.Drivers/<厂商>/` | 程序集命名沿用 `TopLapRgb.Drivers.<厂商>`，引用 `TopLapRgb.Core`；可参考同方驱动的探针、`HidChannel` 150ms 有界超时与强杀自愈标记设计。 |
| 3. 注册与接入 | `Host` / `Playground` | 在项目引用与设备探测处注册；在阶段 4 抽象落地前，非同方协议可能需要同步调整 `TopLapRgbRuntime` 与 `TopLapRgbServer`。 |
| 4. 验证 | 构建与真机 | `dotnet build`（Debug/Release，含 `net8.0` 与 `net10.0`）0 警告 0 错误，`dotnet test` 通过，并记录真机回读校验结果至 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md)。 |

## 3. 约定与边界

* 驱动项目与现有同方驱动并列，品牌常量集中在驱动项目内，不扩散到 `Core`。
* **不要替换 `HidChannel.cs` 为 `HidSharp`** 处理存在固件挂死风险的同方 ITE 设备；`HidChannel` 需保留 `Unreclaimed` 防内核 UAF 设计。
* 布局格式与驱动抽象变更须向后兼容，并在 `CHANGELOG.md` 记录。
* 新机型适配请提交 Issue 并附上：机型名称、HID 枚举（VID/PID/UsagePage）、区域数（逐键/4 区/1 区）及布局草稿。
