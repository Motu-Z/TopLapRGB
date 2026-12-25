# ARCHITECTURE — 调用流、层次与数据所有权

> 当前 main（0.3.0 开发中）。目录与命名空间按 `TopLapRgb.App` 约定。只描述当前真实运行链路，不混入未启用目标态。

## 层次与依赖方向

```mermaid
flowchart TB
  App["TopLapRgb.App / 外部宿主"]
  Host["TopLapRgb.Host (无 Drivers.* 引用)"]
  Platform["TopLapRgb.Platform.Windows"]
  Core["TopLapRgb.Core (零外部硬件/平台依赖)"]
  Drivers["TopLapRgb.Drivers.*（当前：Tongfang）"]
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

- `TopLapRgb.Core`：纯渲染与通用契约（`ILightingDevice`、`IDeviceDriverEntry`、`INativeEffectDevice`、`IFirmwareController`、`FirmwarePreset`），零厂商/平台/HTTP 依赖。
- `TopLapRgb.Platform.Windows`：RawInput 键盘、全局空闲、电源状态、按需启停的 WASAPI 回环与屏幕采样（`OnDemandScreenSampleSource` 启动时只探测能力，实际采样时创建 DXGI，初始化失败回退 GDI）、WMI ACPI 监听、标准 HID LampArray（`0x0059/0x0001`）设备驱动（`LampArray/`：`HidLampArrayDevice`、`LampArrayDriverEntry`），以及厂商无关的 Win32 HID 共享层（`TopLapRgb.Platform.Windows.Hid`：`HidChannel`、`HidEnumerator`、`HidDeviceDescriptor`）。
- `TopLapRgb.Drivers.*`（当前实现：`src/TopLapRgb.Drivers/Tongfang/`，命名空间 `TopLapRgb.Drivers.Tongfang`）：实现 `IDeviceDriverEntry` 与 `ILightingDevice`：`TongfangDriverEntry` / `TongfangLightingDevice` 独占 `048D`/`600B`/`6006`、协议帧长、路径过滤（`TongfangHidFilter`）、固件编解码与跨进程租约（`TongfangDeviceLease`）；`EcLogoDriverEntry` / `EcLogoDevice` 经 EC 通道挂载机械革命苍龙/耀世（X6 主板）Logo（`ec:tongfang:mro57:logo`），实现 `INativeEffectDevice` 走原厂效果直控（静态 / 呼吸预置色 / 硬件彩虹、4 档亮度、进入快照与交还恢复）并持有独立租约；`IteAuxDriverEntry` / `IteAuxDevices` / `IteAuxProtocol` 经同方 ITE 7001 / 7000 USB 辅助通道挂载灯带与 Logo（设备键追加 `:lightbar` / `:logo` 功能段），共享引用计数通道串行写入，按 EC BIOS 项目码与 `0xA2` 能力字节识别形态，同走 `INativeEffectDevice` 原厂效果直控（`save=0`，交还/退出不写默认值），支持 EC 读取的假实现单测、待真机验收。另有独立外接键盘驱动 `src/TopLapRgb.Drivers/Langtu/`（命名空间 `TopLapRgb.Drivers.Langtu`）：`LangtuDriverEntry` / `LangtuLightingDevice` 独占 `1A2C`/`8FFF`/`A047` 私有 HID 通道（`0xFF02/0x02`），逐键 RGB 按 6 块写入，协议来自逆向资料包、未真机验证。
- `TopLapRgb.Host`：只编排 `ILightingDevice` 与 `Platform` 信号源，不引用任何 `Drivers.*`。基于 `TcpListener` + `WebSocket.CreateFromStream` 提供轻量 HTTP/1.1 与 WebSocket 宿主（不依赖 ASP.NET Core），并嵌入 `wwwroot/` 静态资源（资源前缀 `TopLapRgb.Host.wwwroot.`）。
- `TopLapRgb.App`：独立托盘启动器，负责注册 `IDeviceDriverEntry[]`（同方键盘 + EC Logo + 同方 ITE USB 辅助灯 + 标准 HID LampArray + 狼途 T98 外接键盘）、探测并装配 `TopLapRgbServerOptions`。产物名 `TopLapRGB.exe`，以 NativeAOT 单文件发布。

## 启动、退出与帧循环

- **启动链**（`src/TopLapRgb.App/Program.cs`）：解析参数与布局（`--layout` 参数优先，其次按本机 DMI 主板标识从 `devices.json` 自动匹配，再回退驱动默认布局与 `generic-ansi-104.json`）→ 创建电源 / 空闲 / RawInput 与按需启停的音频 / 屏幕信号源 → 遍历 `IDeviceDriverEntry.TryOpen()` 探测并追加全部设备（可多设备；按灯寻址辅灯使用 `KeyboardLayout.CreateLinearZones` 合成单行布局）→ 读 v2 状态文件 → 组装 `TopLapRgbServerOptions` → `server.StartAsync()`（按 `preferredPort` > `lastUsedPort` > 随机探测选端口并记录 `lastUsedPort`）→ 打开浏览器与托盘（或 `--console` 阻塞）。
- **退出链**：先 `server.StopAsync()`（停止帧循环并由运行时交还固件）→ 兜底交还未纳入运行时的设备 → 释放设备/租约/信号源，由锁保证幂等；交还先于停循环会被仍在运行的帧循环重新夺回。电源事件：`SuspendResumeNotification` 通过 `PowerRegisterSuspendResumeNotification` 回调监听（不依赖窗口或消息循环，托盘与 `--console` 共用），`Suspend` 暂停输出并交还固件，`Resume` 延迟 1.5s 后恢复。
- **帧循环**（`src/TopLapRgb.Host/TopLapRgbRuntime.cs`）：单循环每帧共享一次音频/屏幕采样后按设备槽位分发渲染；每设备独立 `_hwGate` 与故障退避，动态按帧间隔等待（默认 15 FPS）；`SequenceEqual` 脏检测跳过未变帧；状态落盘经 `Channel` 单消费者异步合并，帧循环不碰磁盘。空闲超时后按 `idleFadeSeconds` 将当前帧线性渐暗至全黑，渐暗结束才进入设备空闲休眠/熄灯（`0` 为立即熄灯）；回到软件输出（启动、空闲唤醒、切回软件模式、睡眠恢复、设备接管或重新启用）时按 `wakeFadeSeconds` 从暗线性渐亮（熄灯中途唤醒从当前亮度接续，`0` 为关闭）。运行模式 `Idle` 按 `global.idleBehavior` 执行：`Blackout`（默认）保持软件接管并写入全黑帧，`HandBack` 交还固件；`Idle` 不参与无操作熄灯调度。实现 `INativeEffectDevice` 的辅助设备（`src/TopLapRgb.Host/TopLapRgbRuntime.Native.cs`）不逐帧渲染：状态应用、硬件模式切换、设备接管、空闲唤醒/熄灯与恢复后由 `SyncNativeDevices` 取设备首个可见层组合 `NativeEffectRequest`（关闭 / 原厂效果 + 颜色、速度、亮度），经 `HwGate` 去重后调用 `ApplyNativeEffect`，写入失败按“辅助设备灯效写入失败”停止硬件输出并进入既有恢复链。HID 到达由监听线程置标志，帧循环按需启动恢复/发现任务；发现回调与恢复回调经同一设备访问门串行，新设备自动 `AttachDevice`（递增 `topologyEpoch` 并广播），虚拟画布占位槽由首个真实设备接管。
- **硬件安全**：`HidChannel` 150ms Overlapped 超时 + `Unreclaimed` 防内核 UAF + `_abandoned` 永久墓碑（`Open()` 早退）；`TongfangModeMarker` 进入软件模式前快照原子落盘；`TongfangDeviceLease` 按 `DeviceKey` 哈希派生跨进程单写者锁。

## 数据所有权与前端契约

- `LightingStateDocument` 为服务端权威状态文档（`global` + 按设备 `devices` 配置），落盘 `%LOCALAPPDATA%\TopLapRgb\toplaprgb-state.json`（v2，临时文件 + 原子替换；启动时从 v1 无损迁移）；每个设备槽位持有 `LightingState` 作为引擎视图。合成设备状态时设备亮度乘以全局 `masterBrightness`；`syncMode: linked` 的从设备渲染时共享主设备图层（不含蒙版与亮度键颜色），主设备离线或未设置时回落自身图层；`enabled: false` 保持软件接管并提交全黑帧。`/api/state` 下发的设备能力经 `EffectSupport.Resolve` 填充 `defaultCoordRect` / `defaultName`，并按能力与音频 / 屏幕 / 遥测可用性计算 `supportedEffects`；`effectParams` 只保留 `supportedEffects` 内的键（为空时下发 `null`），`brightnessSteps` 原样下发，`nativeEffects`（原厂直控效果显示名，仅 `INativeEffectDevice` 设备填充）原样下发；设备 `defaultName` 优先取 HID `ProductString` / SetupAPI 友好名（过滤系统泛称），读不到时回落设备形态泛名（不拼厂商或硬编码机型名）。
- 前端（`web/`，构建输出到 `src/TopLapRgb.Host/wwwroot/`）通过 `GET /api/state`、`POST /api/state/global`、`POST /api/devices/{key}/state`、`/api/trigger`、`/api/firmware/*`、`/api/calibration/*`、`/api/hotkeys`、`/api/version` 与 `/ws`（`0x01` 像素帧头含 `devIdx` + `topologyEpoch`，`0x02` 事件含 `devices-changed` / `device-state`）交互；固件自定义槽位通过 `FirmwarePreset.IsCustom` 布尔能力标识，不再写死协议预设 ID。
- `tools/TopLapRgb.Diag` 输出厂商无关字段（`matched_driver` / `candidates` / `driver`），仅在匹配同方设备时挂载 `TongfangDiagHook`；标准 HID LampArray 由 `LampArrayInspector` 只读采集，机械革命苍龙/耀世（X6 主板）EC Logo 由 `ec_logo` 只读输出。

## 测试边界

- `tests/TopLapRgb.Tests/FakeLightingDevice.cs` 用于在不依赖真实厂商驱动的情况下验证 `Host` 运行时行为；`LampArrayDriverTests` 以假 HID 通道验证报告解析与分块写入，`EcLogoDriverTests` 以假 EC 寄存器验证 EC Logo 原厂效果协议、快照恢复、失败关闭与租约，`IteAuxDriverTests` 以假 HID 通道与假 EC 验证 ITE 7001/7000 协议报文、能力解码、共享通道引用计数与失败关闭，`NativeEffectRuntimeTests` 以假 `INativeEffectDevice` 验证运行时原厂效果下发、去重、首可见层、空闲/固件模式、`linked` 继承与失败隔离，`LangtuDriverTests` 以假 HID 通道验证 T98 帧构造、6 块写入、接管/交还与失败关闭；`HostRuntimeTests` 以假设备覆盖运行期发现新增、重复过滤、Detach 重挂、Remove 拓扑变化与恢复不增 `topologyEpoch`，`PlatformWindowsTests` 覆盖过滤与任意 HID 到达通知。
- 依赖隔离由 `.csproj` 引用图、编译器与 `ArchitectureGuardTests` 静态护栏共同保证。

## 证据索引

`src/TopLapRgb.Core/LightingDevice.cs` · `src/TopLapRgb.Core/Firmware.cs` · `src/TopLapRgb.Drivers/Tongfang/TongfangDriverEntry.cs` · `src/TopLapRgb.Drivers/Tongfang/TongfangLightingDevice.cs` · `src/TopLapRgb.Drivers/Tongfang/EcLogoDriverEntry.cs` · `src/TopLapRgb.Drivers/Tongfang/EcLogoDevice.cs` · `src/TopLapRgb.Drivers/Tongfang/EcLogoProtocol.cs` · `src/TopLapRgb.Drivers/Tongfang/IteAuxDriverEntry.cs` · `src/TopLapRgb.Drivers/Tongfang/IteAuxDevices.cs` · `src/TopLapRgb.Drivers/Tongfang/IteAuxProtocol.cs` · `src/TopLapRgb.Drivers/Langtu/LangtuDriverEntry.cs` · `src/TopLapRgb.Drivers/Langtu/LangtuLightingDevice.cs` · `src/TopLapRgb.Host/TopLapRgbRuntime.cs` · `src/TopLapRgb.Host/TopLapRgbRuntime.Native.cs` · `src/TopLapRgb.Host/TopLapRgbServer.cs` · `src/TopLapRgb.Platform.Windows/LampArray/HidLampArrayDevice.cs` · `src/TopLapRgb.Platform.Windows/LampArray/LampArrayDriverEntry.cs` · `src/TopLapRgb.App/Program.cs` · `tests/TopLapRgb.Tests/FakeLightingDevice.cs`
