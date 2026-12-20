# 新机型适配指南

当前运行时与服务端仍直接引用同方驱动类型，分区写入接口暂未实现。以下分别列出目标规范与当前代码的实际适配步骤。

## 1. 目标架构（解耦后）

1. 在 `TopLapRgb.Core` 定义统一设备抽象（`ILightingDevice` / `ISoftwareLightingStream`）。
2. 数据驱动声明：
   - **`devices.json`**：声明 `vid`、`pid`、`usage_page`、`interface_number`、`protocol`、`dmi_board`（可选）、`profile` 与 `status`。当前仅作社区声明，运行时写入仍由探测与握手校验把关。
   - **`profiles/<model>.json`**：合并键帽显示布局、物理矩形 `phys: [x,y,w,h]` 与驱动偏移。
3. 只读采集工具：`TopLapRgb.Diag` 可从 Releases 单独下载（`TopLapRgb.Diag-vX.Y.Z-win-x64.zip`），`--json` 输出结构化枚举报告。

## 2. 当前代码新增机型的步骤

| 步骤 | 位置 | 说明 |
| --- | --- | --- |
| 1. 准备布局 | `layouts/<型号>.json` | 复制最接近的 JSON 并调整按键坐标与 `Zone`，核对键帽标签。 |
| 2. 创建驱动项目 | `src/TopLapRgb.Drivers/<厂商>/` | 命名沿用 `TopLapRgb.Drivers.<厂商>`，引用 `TopLapRgb.Core`；可参考同方驱动的探针与 `HidChannel` 150ms 超时设计。 |
| 3. 注册与接入 | `TopLapRgb.Host` / `TopLapRgb.Playground` | 在项目引用与设备探测处注册；非同方协议需同步调整运行时与服务端接入点。 |
| 4. 验证 | 构建与真机 | Debug / Release 构建 0 警告 0 错误，`dotnet test` 通过，并在 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md) 记录真机验证结果。 |

## 3. 约定与边界

- 品牌常量收敛在各自驱动项目内，不扩散到 `TopLapRgb.Core`。
- 处理存在固件挂死风险的同方 ITE 设备时，保留 `HidChannel` 的有界超时与未回收资源保护机制，不要直接替换为 `HidSharp`。
- 布局与驱动契约变更需同步更新 `CHANGELOG.md`。
- 若仅提交设备信息，请在「新设备适配」Issue 中附上机型名称、`TopLapRgb.Diag --json` 输出、区域数与布局草稿。
