# 新机型适配指南

运行时与服务端通过 `TopLapRgb.Core` 的 `ILightingDevice` / `IDeviceDriverEntry` 与驱动解耦；分区写入接口暂未实现。

## 1. 接口与数据声明

1. `TopLapRgb.Core` 已提供统一设备抽象 `ILightingDevice`、`IDeviceDriverEntry`、`HardwareRecoveryResult`。
2. 数据驱动声明：
   - **`devices/<vendor>.json`**：按厂商拆分，每个文件声明 `format: "toplaprgb.devices"`、`version: 1`、`vendor` 与 `devices[]`。条目声明 `vid`、`pid`、`usage_page`、`interface_number`、`protocol`、`dmi_board`（可选，精确匹配）、`dmi_boards`（可选，支持 `*` 通配符）、`profile` 与 `status`。运行时启动读取 `devices/` 下全部 JSON 并按本机 DMI 主板标识匹配条目，自动选用 `profile` 指向的布局（`--layout` 参数优先），仍不参与写入判定，写入由探测与握手校验把关；现行匹配规则见 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md)。
   - **`layouts/<id>.json`**：布局定义，通过 `template` 引用 `layouts/templates/<template>.json` 的 `u` 单位模板，可叠加 `overrides` 与可选驱动扩展字段（`slot_overrides` / `mirrors` / `unlit`），详见 [`LAYOUT_GUIDE.md`](./LAYOUT_GUIDE.md)。
3. 只读采集工具：`TopLapRgb.Diag` 可从 Releases 单独下载（`TopLapRgb.Diag-vX.Y.Z-win-x64.zip`），`--json` 输出结构化枚举报告。

## 2. 当前代码新增机型的步骤

### 1. 准备布局

在 `layouts/<型号>.json` 复制最接近的布局定义，按需用 `overrides` 调整按键，或在 `layouts/templates/` 新建模板，核对键帽标签。

### 2. 创建驱动项目

在 `src/TopLapRgb.Drivers/<厂商>/` 新建项目，命名沿用 `TopLapRgb.Drivers.<厂商>`，引用 `TopLapRgb.Core`。

- 需要 Win32 HID 时引用 `TopLapRgb.Platform.Windows` 共享层（`HidChannel` 150ms 超时设计），可参考同方驱动的探针实现。
- 标准 HID LampArray（Usage Page `0x59`）设备无需新增工程，已由 `TopLapRgb.Platform.Windows.LampArray` 统一接入。

### 3. 实现接口

在驱动项目中实现以下接口，可参考 `TongfangLightingDevice` / `TongfangDriverEntry`。

- `ILightingDevice`：
  - `SubmitFrame` / `SaveStaticFrame` 接收预乘线性光 `LinearRgba` 帧，驱动出口负责一次 Linear→PWM 量化（如 `LinearRgba.ToPwm()`）；`SaveStaticFrame` 不支持持久化时保持默认返回 `false`。
  - `Capabilities` 返回 `DeviceCapabilities`，包含 `Primary`、`ZoneCount`、`FormFactor`、`IsBuiltIn`、`SupportsLayers`、`SupportsMask`、`DefaultCoordRect`、`DefaultName`、`SupportedEffects`、`EffectParams`、`BrightnessSteps` 以及校准、固件、空闲控制能力。
  - `SupportedEffects` 留空时由服务端按 `Primary` / `ZoneCount` 与系统能力计算。
  - `EffectParams` 按灯效声明 `color`（`rgb` / `preset` / `none`）、`speed`、`brightness`、`direction` 支持，未列出按 `rgb` / 无速度 / 有亮度 / 无方向处理。
  - `BrightnessSteps` 为亮度档位数，`null` 表示连续 0..1。
- `IDeviceDriverEntry`：
  - 提供 `DriverId`、`DefaultLayoutId`、`InterfacePathFilter` 与可选 `LeaseWarning`。
  - `TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)` 追加一个或多个设备并返回是否至少追加一个；设备键使用规范 `DeviceKey`。
- 如需支持键位校准，可额外实现 `IRawSlotTestable`。`GetKeyMapForLayout` / `GetMirrorOffsetsForLayout` / `ApplyKeyOverrides` 为带默认实现的可选成员，不实现时沿用参考映射且忽略本机覆盖。

### 4. 注册接入

在 `src/TopLapRgb.App/Program.cs` 的 `IDeviceDriverEntry[] drivers` 静态列表中加入条目；`TopLapRgb.Host` 无需修改。

### 5. 验证

Debug / Release 构建 0 警告 0 错误，`dotnet test` 通过；真机回传后按 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md) 的状态与验证口径登记，未验收前保持 `experimental`。

## 3. 约定与限制

- 品牌常量放在各自驱动项目内，不扩散到 `TopLapRgb.Core`。
- 处理存在固件挂死风险的设备时，保留 `HidChannel` 的有界超时与未回收资源保护机制，不要直接替换为 `HidSharp`。
- **其他灯光设备（Logo / 灯带等原厂效果直控）**：不逐帧渲染的设备实现 `INativeEffectDevice`，由运行时按首个可见层调用 `ApplyNativeEffect(NativeEffectRequest)`；`enabled: false` 或亮度为 0 即关闭，固件/交还模式下不下发。驱动只做 `SupportedEffects` 内的效果映射与参数降级，通过 `EffectParams` / `BrightnessSteps` 描述能力。交还 / 退出只停止软件流，设备保持最后下发的原厂效果，不写默认值、不恢复进入前的旧状态；不可回读的 USB 设备写入 `save=0`。同一物理接口承载多个逻辑设备时，设备键在规范 `DeviceKey` 后追加 `:<function>`（如 `:lightbar` / `:logo`），入口按功能分别返回设备并共享通道。
- 布局与驱动接口变更需同步更新 `CHANGELOG.md`。
- 若仅提交设备信息，请在「新设备适配」Issue 中附上机型名称、`TopLapRgb.Diag --json` 输出、区域数与布局草稿。
