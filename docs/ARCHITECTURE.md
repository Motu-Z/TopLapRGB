# ARCHITECTURE — 调用流、层次与数据所有权

> 只描述当前真实运行链路与稳定边界（当前版本 `0.3.3`）。版本与具体变更见 [`CHANGELOG.md`](../CHANGELOG.md)，机型与协议细节见 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md)、[`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md)，宿主接入契约见 [`HOST_INTEGRATION_GUIDE.md`](./HOST_INTEGRATION_GUIDE.md)。

## 层次与依赖方向

```mermaid
flowchart TB
  App["TopLapRgb.App / 外部宿主"]
  Host["TopLapRgb.Host (无 Drivers.* 引用)"]
  Platform["TopLapRgb.Platform.Windows"]
  Core["TopLapRgb.Core (零外部硬件/平台依赖)"]
  Drivers["TopLapRgb.Drivers.*"]
  Diag["tools/TopLapRgb.Diag"]

  App --> Host
  App --> Platform
  App --> Core
  App --> Drivers
  Host --> Core
  Host --> Platform
  Platform --> Core
  Drivers --> Core
  Drivers --> Platform
  Diag --> Core
  Diag -.可选探测挂件.-> Drivers
```

- `TopLapRgb.Core`：纯渲染与通用契约（`ILightingDevice`、`IDeviceDriverEntry`、`INativeEffectDevice`、`IFirmwareController`、`FirmwarePreset`、`IDeviceLeaseProvider`、`HardwareRecoveryResult`），不依赖硬件、平台或 HTTP。
- `TopLapRgb.Platform.Windows`：平台信号源（RawInput 键盘、全局空闲、电源状态、按需启停的 WASAPI 回环与屏幕采样、系统电源通知与 ACPI 热键监听）、厂商无关的 Win32 HID 共享层及标准 HID LampArray 接入；屏幕采样按能力探测在 DXGI 与 GDI 间选择并在失败时回退。
- `TopLapRgb.Drivers.*`：各厂商 / 设备驱动项目，实现 `IDeviceDriverEntry` 与 `ILightingDevice`（逐帧渲染设备）或 `INativeEffectDevice`（原厂效果直控设备）；VID/PID、协议帧长、接口路径过滤、固件编解码与单写者租约均收敛在各自驱动内，不进入 `Core` / `Host`。
- `TopLapRgb.Host`：只编排 `ILightingDevice` 与 `Platform` 信号源，不引用任何 `Drivers.*`。基于 `TcpListener` + `WebSocket.CreateFromStream` 提供轻量 HTTP/1.1 与 WebSocket 宿主（不依赖 ASP.NET Core），并嵌入 `wwwroot/` 静态资源。
- `TopLapRgb.App`：独立托盘启动器，负责装配驱动条目与 `TopLapRgbServerOptions`；外部宿主按同一契约接入。产物为 NativeAOT 单文件可执行文件。

## 启动、退出与帧循环

- **启动链**：解析参数与布局（`--layout` 优先，其次按本机 DMI 标识从 `devices.json` 匹配，再回退驱动默认布局与通用回退布局）→ 创建电源 / 空闲 / RawInput 与按需启停的音频 / 屏幕信号源 → 遍历 `IDeviceDriverEntry.TryOpen()` 探测并追加全部设备（按灯寻址附属设备由 `KeyboardLayout.CreateLinearZones` 合成线性区域）→ 读取 v2 状态文档 → 组装 `TopLapRgbServerOptions` → 启动服务（按首选端口、上次端口、随机探测的顺序选端口并记录）→ 打开控制台与托盘（或 `--console`）。
- **灯位挂载仲裁**：同一内置灯位最多挂载 1 个驱动，统一优先级为 `USB/HID 专用证据 > EC 显式能力位 > EC 项目码兜底`。
  低优先级驱动发现高优先级证据时必须让位，避免重复挂载同一灯位或写错通道（如 EC Logo 与 USB Logo 共用灯位、ITE 无项目码时按唯一能力位推断）。
- **退出链**：先停服务与帧循环并由运行时交还固件 → 兜底交还未纳入运行时的设备 → 释放设备 / 租约 / 信号源，由锁保证幂等；交还先于停循环会被仍在运行的帧循环重新夺回。电源事件由系统原生通知监听：`Suspend` 暂停输出并交还固件，`Resume` 延迟恢复。
- **帧循环**：单循环每帧共享一次音频 / 屏幕采样后按设备槽位分发渲染；每设备独立硬件门与故障退避，按目标帧率（默认 15 FPS）调度；脏检测跳过未变帧；状态落盘经单消费者通道异步合并，帧循环不碰磁盘。空闲超时后渐暗至全黑再进入空闲行为（`Blackout` 保持软件接管写黑帧，`HandBack` 交还固件），恢复时渐亮。`INativeEffectDevice` 设备不逐帧渲染：在状态应用、模式切换、接管、空闲与恢复时由运行时组合 `NativeEffectRequest` 经硬件门去重后下发一次，写入失败进入既有恢复链。HID 到达由监听线程置标志，按需启动恢复或发现任务；发现与恢复回调经同一设备访问门串行，新设备自动挂载并递增 `topologyEpoch` 广播拓扑变化。
- **硬件安全**：驱动侧有界 HID 超时与未回收资源保护、永久放弃墓碑、进入软件流前的模式快照与按设备键哈希派生的跨进程单写者租约；启动只回读不写硬件，交还须校验已离开软件帧码，退出顺序不可反。

## 数据所有权与前端契约

- `LightingStateDocument` 为服务端权威状态文档（`global` + 按设备 `devices` 配置），原子落盘并支持从 v1 迁移；读取与序列化时通过 `DeviceIdentityAliases` 迁移旧设备键与 `driverId`（新标识优先）。每个设备槽位持有 `LightingState` 作为引擎视图。设备亮度与全局主亮度合成，`syncMode: linked` 的从设备共享主设备图层（不含蒙版与亮度键颜色），主设备离线时回落自身图层；`enabled: false` 保持软件接管并提交全黑帧。`/api/state` 下发的设备能力经 `EffectSupport.Resolve` 填充默认画布区域与默认名称并按能力计算 `supportedEffects`，`effectParams` 只保留支持项，`brightnessSteps` 与 `nativeEffects` 原样下发；默认名称优先取系统设备名，读不到时回落设备形态泛名。
- 前端（`web/`，构建输出到 `src/TopLapRgb.Host/wwwroot/`）通过 `GET /api/state`、`POST /api/state/global`、`POST /api/devices/{key}/state`、`/api/trigger`、`/api/firmware/*`、`/api/calibration/*`、`/api/hotkeys`、`/api/logs/open`、`/api/version` 与 `/ws`（`0x01` 像素帧头含 `devIdx` + `topologyEpoch`，`0x02` 事件含 `devices-changed` / `device-state`）交互；固件自定义槽位以 `FirmwarePreset.IsCustom` 能力标识，不写死协议预设 ID。
- `tools/TopLapRgb.Diag` 输出厂商无关的设备枚举与候选驱动字段，具体厂商探测以可选挂件形式接入。

## 测试边界

- 单元测试以假设备、假 HID 通道与假 EC 寄存器覆盖运行时生命周期、拓扑变化、原厂效果下发、失败隔离与驱动协议，不依赖真实硬件；真机用例通过环境变量单独启用。
- 依赖隔离由 `.csproj` 引用图、编译器与 `ArchitectureGuardTests` 静态护栏共同保证。
