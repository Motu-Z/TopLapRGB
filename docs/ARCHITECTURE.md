# ARCHITECTURE — 调用流、层次与数据所有权

> 当前 main（0.2.6）。目录与命名空间按 `TopLapRgb.App` 约定。只描述当前真实运行链路，不混入未启用目标态。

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

- `TopLapRgb.Core`：纯渲染与通用契约（`ILightingDevice`、`IDeviceDriverEntry`、`IFirmwareController`、`FirmwarePreset`），零厂商/平台/HTTP 依赖。
- `TopLapRgb.Platform.Windows`：RawInput 键盘、全局空闲、电源状态、WASAPI 回环、屏幕采样（优先 `DxgiScreenSampleSource.TryCreate`，失败或 1000ms 无首帧回退 `GdiScreenSampleSource`）、WMI ACPI 监听，以及厂商无关的 Win32 HID 共享层（`TopLapRgb.Platform.Windows.Hid`：`HidChannel`、`HidEnumerator`、`HidDeviceDescriptor`）。
- `TopLapRgb.Drivers.*`（当前唯一实现：`src/TopLapRgb.Drivers/Tongfang/`，命名空间 `TopLapRgb.Drivers.Tongfang`）：实现 `IDeviceDriverEntry`（`TongfangDriverEntry`）与 `ILightingDevice`（`TongfangLightingDevice`），独占 `048D`/`600B`、协议帧长、路径过滤（`TongfangHidFilter`）、固件编解码与跨进程租约（`TongfangDeviceLease`）。
- `TopLapRgb.Host`：只编排 `ILightingDevice` 与 `Platform` 信号源，不引用任何 `Drivers.*`。基于 `TcpListener` + `WebSocket.CreateFromStream` 提供轻量 HTTP/1.1 与 WebSocket 宿主（不依赖 ASP.NET Core），并嵌入 `wwwroot/` 静态资源（资源前缀 `TopLapRgb.Host.wwwroot.`）。
- `TopLapRgb.App`：独立托盘启动器，负责注册 `IDeviceDriverEntry[]`、探测并装配 `TopLapRgbServerOptions`。产物名 `TopLapRGB.exe`，以 NativeAOT 单文件发布。

## 启动、退出与帧循环

- **启动链**（`src/TopLapRgb.App/Program.cs`）：解析参数与布局（`--layout` 参数优先，其次按本机 DMI 主板标识从 `devices.json` 自动匹配，再回退驱动默认布局与 `generic-ansi-104.json`）→ 创建 WASAPI / GDI / 电源 / 空闲 / RawInput 信号源 → 遍历 `IDeviceDriverEntry.TryOpen()` 探测并打开设备（同方 `TongfangModeMarker.TrySelfHeal` 在 entry 内部执行）→ 读状态文件 → 组装 `TopLapRgbServerOptions` → `server.StartAsync()`（按 `preferredPort` > `lastUsedPort` > 随机探测选端口并记录 `lastUsedPort`）→ 打开浏览器与托盘（或 `--console` 阻塞）。
- **退出链**：交还固件 → `server.StopAsync()` → 释放设备/租约/信号源，由锁保证幂等。电源事件：`SuspendResumeNotification` 通过 `PowerRegisterSuspendResumeNotification` 回调监听（不依赖窗口或消息循环，托盘与 `--console` 共用），`Suspend` 暂停输出并交还固件，`Resume` 延迟 1.5s 后恢复。
- **帧循环**（`src/TopLapRgb.Host/TopLapRgbRuntime.cs`）：动态按帧间隔等待（默认 15 FPS）；`SequenceEqual` 脏检测跳过未变帧；状态落盘经 `Channel` 单消费者异步合并，帧循环不碰磁盘。
- **硬件安全**：`HidChannel` 150ms Overlapped 超时 + `Unreclaimed` 防内核 UAF + `_abandoned` 永久墓碑（`Open()` 早退）；`TongfangModeMarker` 进入软件模式前快照原子落盘；`TongfangDeviceLease` 跨进程单写者锁。

## 数据所有权与前端契约

- `LightingState` 为服务端权威内存态，落盘 `%LOCALAPPDATA%\TopLapRgb\toplaprgb-state.json`（临时文件 + 原子替换）。
- 前端（`web/`，构建输出到 `src/TopLapRgb.Host/wwwroot/`）通过 `/api/state`、`/api/trigger`、`/api/firmware/*`、`/api/hotkeys`、`/api/version` 与 `/ws`（二进制帧流）交互；固件自定义槽位通过 `FirmwarePreset.IsCustom` 布尔能力标识，不再写死协议预设 ID。
- `tools/TopLapRgb.Diag` 输出厂商无关字段（`matched_driver` / `candidates` / `driver`），仅在匹配同方设备时挂载 `TongfangDiagHook`。

## 测试边界

- `tests/TopLapRgb.Tests/FakeLightingDevice.cs` 用于在不依赖真实厂商驱动的情况下验证 `Host` 运行时行为。
- 依赖隔离由 `.csproj` 引用图、编译器与 `ArchitectureGuardTests` 静态护栏共同保证。

## 证据索引

`src/TopLapRgb.Core/LightingDevice.cs` · `src/TopLapRgb.Core/Firmware.cs` · `src/TopLapRgb.Drivers/Tongfang/TongfangDriverEntry.cs` · `src/TopLapRgb.Drivers/Tongfang/TongfangLightingDevice.cs` · `src/TopLapRgb.Host/TopLapRgbRuntime.cs` · `src/TopLapRgb.Host/TopLapRgbServer.cs` · `src/TopLapRgb.App/Program.cs` · `tests/TopLapRgb.Tests/FakeLightingDevice.cs`
