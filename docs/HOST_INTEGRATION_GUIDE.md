# 宿主接入约定

本文面向在外部进程中嵌入 TopLapRGB 的宿主，说明 `TopLapRgb.Host` 的输入、生命周期、设备互斥与稳定接口。

## 1. 宿主输入（`TopLapRgbServerOptions` / `TopLapRgbConsoleOptions`）

`TopLapRgbServer` 有两种用法：

- **自有运行时（独立版）**：`new TopLapRgbServer(TopLapRgbServerOptions)`。Server 创建并持有 `TopLapRgbRuntime`，`StopAsync()` / `DisposeAsync()` 同时停止监听与运行时。下表为 `TopLapRgbServerOptions` 的属性。
- **挂载外部运行时**：`new TopLapRgbServer(runtime, TopLapRgbConsoleOptions)`。Runtime 由宿主创建、启动与停止，Server 只管理 HTTP/WS 监听、事件订阅与帧渲染需求，`StopAsync()` / `DisposeAsync()` 不会停止 Runtime，可反复启停监听。`TopLapRgbConsoleOptions` 包含监听层选项：`Token`、`PreferredPort`、`ServeEmbeddedUi`、`UnadaptedDevices`、`StateChanged`、`HotkeysChanged`、`Log`、`LogDirectory`、`OpenDirectory`、`StartupEnabled`、`SetStartup`。

| 属性 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `State` | `LightingStateDocument` | 是 | 初始状态文档 v2（`global` 与按设备 `devices` 配置） |
| `Devices` | `IReadOnlyList<RuntimeDeviceOptions>` | 否 | 设备槽位列表；每项包含 `Device`（`ILightingDevice?`，`null` 为虚拟预览）、`Layout`（`KeyboardLayout`）、`Firmware`（`IFirmwareController?`）与 `LeaseWarning`；空列表时以单个虚拟画布运行 |
| `ScreenBackend` | `string?` | 否 | 当前屏幕采样后端（`DXGI` / `GDI` / `None`），供前端展示；传入 `TopLapRgbRuntimeOptions.ScreenBackend` 也可由宿主设置 |
| `Audio` | `IAudioSpectrumSource` | 否 | 音频频谱源；仅在有可见音频图层时按需采集 |
| `Screen` | `IScreenSampleSource` | 否 | 屏幕取色源 |
| `Telemetry` | `ITelemetryProvider` | 否 | 遥测（温度 / 电量 / 电源模式等） |
| `Power` | `SystemPowerStatusMonitor` | 否 | 电源状态监视 |
| `Idle` | `GlobalIdleMonitor` | 否 | 全局空闲检测 |
| `RawInput` | `RawInputKeyboard` | 否 | 全局原始键盘输入 |
| `AcpiKeyEvents` | `IAcpiKeyEventSource` | 否 | ACPI 热键事件源 |
| `Hotkeys` | `HotkeyConfig` | 否 | 热键配置（`bindings` 默认空） |
| `HotkeysChanged` | `Action<HotkeyConfig>` | 否 | 热键配置变更回调 |
| `HardwareRecoverer` | `Func<ILightingDevice, HardwareRecoveryResult?>?` | 否 | 按设备重建回调，入参为当前故障设备；返回新设备或 `null` 表示本次失败 |
| `DeviceDiscoverer` | `Func<string?, IReadOnlyList<RuntimeDeviceOptions>>?` | 否 | 运行期新设备发现回调（入参为 HID 到达接口路径，可能为 `null`）；返回可追加的设备列表（`Device`/`Layout`/`Firmware`/`LeaseWarning`）。已连接的健康槽位由运行时忽略并释放重复实例；未连接槽位复用原槽位（布局不变时不改 `topologyEpoch`），新槽位递增 `topologyEpoch` 并广播 `devices-changed` |
| `InterfacePathFilter` | `Func<string, bool>` | 否 | 设备到达热插拔过滤（入参为 HID 路径）；`null` 接受全部，通常传驱动条目 `IDeviceDriverEntry.InterfacePathFilter`。只影响 `DeviceArrived` 恢复通知，不影响 `InterfaceArrived` 新设备发现 |
| `StateChanged` | `Action<LightingStateDocument>` | 否 | 状态文档变更回调（克隆快照，锁外触发） |
| `StatePersistAsync` | `Func<LightingStateDocument, CancellationToken, Task>?` | 否 | 状态持久化回调（经单消费者通道合并落盘） |
| `Log` | `Action<string>` | 否 | 运行日志回调 |
| `LogDirectory` | `string?` | 否 | 日志目录；供 `POST /api/logs/open` 打开（为空时该接口返回明确失败） |
| `OpenDirectory` | `Func<string, bool>?` | 否 | 打开目录的宿主操作注入点；未注入时调用 `explorer.exe` |
| `Token` | `string` | 否 | 控制台鉴权令牌；为空时自动生成 |
| `PreferredPort` | `int` | 否 | 首选回环端口（`0` 表示自动，有效范围 `1024–65535`）；未指定时优先复用状态中记录的 `LastUsedPort` |
| `ServeEmbeddedUi` | `bool` | 否 | 是否提供内嵌控制台静态资源（默认 `true`） |

信号源类输入均可空；不可用时对应灯效静默退化，不影响运行时启动与控制台访问。宿主负责创建、启动与释放这些平台对象。

`/api/signals` 目前只读，返回宿主内部采集的信号；外部软件上报信号的能力还在规划中，没有 `POST` 上报接口。

挂载外部运行时使用 `TopLapRgbRuntimeOptions` 创建 Runtime，`HardwareRecoverer`、`DeviceDiscoverer`、`InterfacePathFilter`、`ScreenBackend`、`StatePersistAsync`、`Log`、`LogLevelChanged` 等均在该处提供；`/api/state` 的能力与屏幕后端直接读取 Runtime 当前状态。

## 2. 生命周期

**自有运行时**

1. `var server = new TopLapRgbServer(options);`
2. `await server.StartAsync(cancellationToken);`（重复调用安全；启动阶段只回读硬件，不写固件）
3. 返回后立即读取 `server.Url`（仅监听 `127.0.0.1` 回环端口；未指定 `PreferredPort` 时自动选用并记住上次端口）。
4. 退出时调用 `await server.StopAsync();`（或 `DisposeAsync()`，两者等价，重复调用安全）；`StopAsync` 会停止监听并停止自有 Runtime，之后不可再次 `StartAsync`。

**挂载外部运行时（按需启停网页控制台）**

1. 宿主创建 `var runtime = new TopLapRgbRuntime(runtimeOptions);` 并调用 `runtime.Start();`；Runtime 与热插拔监听常驻运行。
2. 需要网页控制台时创建 `var server = new TopLapRgbServer(runtime, consoleOptions);` 并 `await server.StartAsync();`；此时订阅 Runtime 事件、注册「有 WebSocket 客户端才渲染」的帧需求并开始监听。
3. 关闭网页控制台时 `await server.StopAsync();` 或 `await server.DisposeAsync();`：取消事件订阅、撤销帧需求、关闭连接与端口，Runtime 继续运行；之后可再次用同一实例 `StartAsync()`（事件订阅与取消成对，拓扑与帧缓存每次启动时按 Runtime 当前状态刷新）。
4. 宿主退出时再调用 `await runtime.StopAsync();` 完成固件交还。

`StartAsync` 返回即完成端口绑定，**`Url` 在其后立即可用**。启动阶段只回读硬件，不写固件。退出路径若只能同步等待，请自行给 `StopAsync()` 设置超时，再补做固件交还。

运行期控制：`server.SuspendOutput()` / `server.ResumeOutput()`（休眠熄灯与唤醒恢复；退出软件时交还键盘固件）、`server.DetachHardware()` / `server.AttachHardware(device)`（单设备重连；多设备或指定布局请用 `server.Runtime.AttachDevice(device, layout)` / `RemoveDevice(deviceKey)`，设备增删会递增 `topologyEpoch` 并广播 `devices-changed`）。

## 3. 单写者租约

宿主通过驱动的 `IDeviceDriverEntry.TryOpen(layout, devices, out detail)` 由驱动条目代为获取租约、探测并追加 `ILightingDevice`，或使用 `IDeviceLeaseProvider` 按 `DeviceKey` 申请：

```csharp
var leases = new TongfangDeviceLeaseProvider();
var acquired = leases.TryAcquire(new DeviceKey("hid:<VID>:<PID>:<UsagePage>:<Interface>"), wait);
```

- 租约名基于规范 `DeviceKey` 哈希派生（`DeviceKey` 格式见 [`ARCHITECTURE.md`](./ARCHITECTURE.md) 与 `TopLapRgb.Core/DeviceLease.cs`），不同设备互不阻塞。
- 未取到租约时不得探测接管或发起任何 HID 写入，仅可空硬件运行虚拟预览。
- 需要强杀自愈时，`TongfangModeMarker.TrySelfHeal` 仅在持租约期间调用。
- 驱动条目通过 `IDeviceDriverEntry` 装配设备并获取租约：`TongfangDriverEntry` 装配同方键盘（`driverId = tongfang-hid-keyboard`）并加载默认布局；`EcLogoDriverEntry` 经 EC 通道装配同方 EC Logo（`driverId = tongfang-ec-logo`，设备键 `ec:tongfang:logo`），不参与 HID 路径过滤；`IteAuxDriverEntry` 经同方 ITE USB 其他灯光通道装配灯带与 Logo（设备键在规范 `DeviceKey` 后追加 `:lightbar` / `:logo`），同一接口的灯带与 Logo 共享通道串行写入并各自持有规范键派生租约。各驱动的 `InterfacePathFilter` 供 `TopLapRgbRuntimeOptions.InterfacePathFilter`（自有运行时经 `TopLapRgbServerOptions` 透传）过滤热插拔通知（EC Logo 恒返回 `false`）。具体硬件标识与 DMI 匹配见 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md)。
- 退出顺序：先停止服务器并完成固件交还，再释放设备（`ILightingDevice.Dispose()`）、租约与平台对象。

## 4. 旧灯效门控

宿主需自行持有旧灯效门控，并通过 `server.Runtime.SoftwareOutputChanged`（`Action<bool>`）联动：

- `true`：软件接管生效，停止旧灯效渲染（键盘与其他灯光）；
- `false`：软件交还固件，恢复旧灯效渲染（键盘与其他灯光）。

该回调在硬件锁内、当前帧提交前同步触发，订阅者只做轻量赋值，不要阻塞或回调服务器。探测握手前应先停掉旧帧流并等待在途写入结束（建议约 150ms）。

## 5. 硬件恢复

`HardwareRecoverer` 为可选注入点，入参为故障设备 `ILightingDevice`，返回新的 `HardwareRecoveryResult(ILightingDevice)`，或返回 `null` / 抛异常表示本次失败：

- 写失败后按 `2s → 4s → 8s → 16s → 30s` 退避重试，最多 5 次；调用期间不持内部锁。
- 宿主应在持租约时执行重探测，成功后由运行时替换并释放旧设备；未注入时保持故障态。
- 注入 `HardwareRecoverer` 或 `DeviceDiscoverer` 后运行时才启动 HID 热插拔监听：通过 `InterfacePathFilter` 的到达通知触发对应设备恢复；任意 HID 到达通知触发 `DeviceDiscoverer` 发现（两者串行访问驱动，不并发 `TryOpen`）。发现任务在运行期帧循环中按需启动，不轮询。
- `DetachHardware` / `AttachHardware` 及设备增删会使进行中的恢复尝试失效。

## 6. 稳定接口

当前 `0.x` 阶段保持稳定的是：`TopLapRgbServer` 公开签名与 `TopLapRgbServerOptions` 既有属性、`/api/state`（`GET /api/state`、`POST /api/state/global`、`POST /api/devices/{key}/state`）、`/api/trigger`、`/api/firmware/*`、`/api/calibration/*`、`/api/logs/open`（`POST`，返回 `{ ok, directory }` 或控制错误）、`/ws`（含 `?token=` 与同源校验；`0x01` 帧头携带 `devIdx` / `topologyEpoch`，`0x02` 事件含 `devices-changed` / `device-state`）以及 `web/src/lib/types.ts`。

状态契约：`GlobalLightingState` 使用 `lifecycle`（`Active` / `Idle`）表达全局生命周期，保留自动超时省电的 `idleEcoMaxFps` / `idleEcoBrightnessCap` / `idleEcoSpeedScale`（默认 8 / 0.30 / 0.8）与 `globalSpeedScale`、`syncCanvasAspect`、电池省电细调 `dcMaxFps` / `dcBrightnessCap` / `dcSpeedScale`（默认 8 / 0.30 / 0.8），移除 `runMode` 与 `targetFps`；`DeviceLightingState` 使用 `controlSource`（`Software` / `Firmware` / `Native`，`Native` 由 `INativeEffectDevice` 决定）与 `targetFps`（1–60，受设备能力 `maxFps` 可选上限钳制）。`DeviceLightingState` 另可带可选 `idleOverride`（`{ timeoutSeconds, behavior, idleFadeSeconds?, wakeFadeSeconds?, idleEcoMaxFps?, idleEcoBrightnessCap?, idleEcoSpeedScale? }`，`behavior` 为 `Blackout` / `Eco`，`timeoutSeconds: 0` 表示从不，缺省或 `null` 表示跟随全局自动空闲策略，上限 86400；其余字段缺省继承全局）：渐暗 / 唤醒渐亮对省电与熄灯通用；自动空闲按各设备有效策略（覆写优先，否则继承全局）分别判定；全局手动切到 `Idle` 忽略单设备覆写统一熄灯。系统挂起 / 休眠直接熄灯、不交还固件；退出软件时交还键盘固件。旧状态里的 `idleOverride.behavior` 为 `None` 时迁移为超时 0，为 `HandBack` 时迁移为 `Blackout`，全局 `idleBehavior` 字段忽略。旧 v2 文档若 `global` 不含 `lifecycle` 即按旧格式迁移并回写新格式：`runMode == "Idle"` → `lifecycle: "Idle"`，`runMode == "FirmwareNative"` → 按设备实际能力迁移（支持固件的键盘 `Firmware`、原生其他灯光 `Native`、其余 `Software`），`global.targetFps` → 各设备 `targetFps`。`DeviceCapabilities` 末尾追加可选 `maxFps`（默认 `null`，表示上限 60）。

设备能力中的 `effectParams`（`color` 取 `rgb` / `preset` / `none`，及 `speed` / `brightness` / `direction` 支持）与 `brightnessSteps`（亮度档位数，`null` 为连续 0..1）随 Minor 版本加入；可选字段 `nativeEffects`（`INativeEffectDevice` 原厂直控设备的效果 ID → 厂商显示名，非空时前端走独立效果列表与精简参数面板）亦按可选字段追加，既有字段与默认值不变；`POST /api/firmware/preset` 在既有 `presetId` / `persist` 之外可选追加 `brightness`（0–100）、`speed`（1–10）、`direction`（0–4）、`colors`（RGB 对象或十六进制字符串，最多 7 项），`FirmwarePreset` 追加的能力字段带默认值、`FirmwareState` 追加 `currentParams`，均向后兼容。`POST /api/firmware/save` 在既有 `persist` / `deviceKey` 之外可选追加 `keyColors`（按布局 LED 顺序逐键颜色数组，元素为十六进制字符串或 `{r,g,b}` 对象，数量须与设备 LED 数一致），用于把控制台自定义涂色直接写入固件静态帧；省略时沿用当前软件帧快照。接口变更会随 Minor 版本递增，并在 `CHANGELOG.md` 标明。

宿主集成时须在自身依赖清单中登记 TopLapRGB 程序集及其 NuGet 依赖。`TopLapRgb.Host` 基于 `TcpListener` + `WebSocket.CreateFromStream` 实现 HTTP/WebSocket 服务，不再需要声明 `Microsoft.AspNetCore.App` 框架引用。

## 7. 扩展其他品牌

其他品牌或宿主沿用同一套接入接口，品牌差异放在 `TopLapRgb.Drivers.<厂商>`（实现 `ILightingDevice` 与 `IDeviceDriverEntry`）与布局 / profile JSON 中，步骤见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md)。
