# 宿主接入约定

本文面向在外部进程中嵌入 TopLapRGB 的宿主，约定当前 `TopLapRgb.Host` 的输入、生命周期、设备互斥与稳定边界。

## 1. 宿主输入（`TopLapRgbServerOptions`）

| 属性 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `Layout` | `KeyboardLayout` | 是 | 键盘布局（`layouts/<型号>.json`） |
| `State` | `LightingState` | 是 | 初始灯效状态与运行模式 |
| `Firmware` | `IFirmwareController` | 否 | 固件控制器；缺省使用 `Device?.Firmware` 或空实现 |
| `Device` | `ILightingDevice` | 否 | 已探测并接管的灯效设备（如 `TongfangLightingDevice`）；`null` 时以虚拟预览运行 |
| `Audio` | `IAudioSpectrumSource` | 否 | 音频频谱源；仅在有可见音频图层时按需采集 |
| `Screen` | `IScreenSampleSource` | 否 | 屏幕取色源 |
| `Telemetry` | `ITelemetryProvider` | 否 | 遥测（温度 / 电量 / 电源模式等） |
| `Power` | `SystemPowerStatusMonitor` | 否 | 电源状态监视 |
| `Idle` | `GlobalIdleMonitor` | 否 | 全局空闲检测 |
| `RawInput` | `RawInputKeyboard` | 否 | 全局原始键盘输入 |
| `AcpiKeyEvents` | `IAcpiKeyEventSource` | 否 | ACPI 热键事件源 |
| `Hotkeys` | `HotkeyConfig` | 否 | 热键配置（默认亮度键 177 / 178） |
| `HardwareRecoverer` | `Func<ILightingDevice?, HardwareRecoveryResult?>` | 否 | 写失败后的设备重建回调 |
| `InterfacePathFilter` | `Func<string, bool>` | 否 | 设备到达热插拔过滤（入参为 HID 路径）；`null` 接受全部，通常传驱动条目 `IDeviceDriverEntry.InterfacePathFilter` |
| `StateChanged` | `Action<LightingState>` | 否 | 状态变更回调（克隆快照，锁外触发） |
| `Log` | `Action<string>` | 否 | 运行日志回调 |
| `Token` | `string` | 否 | 控制台鉴权令牌；为空时自动生成 |
| `PreferredPort` | `int` | 否 | 首选回环端口（`0` 表示自动，有效范围 `1024–65535`）；未指定时优先复用状态中记录的 `LastUsedPort` |
| `ServeEmbeddedUi` | `bool` | 否 | 是否提供内嵌控制台静态资源（默认 `true`） |

信号源类输入均可空；不可用时对应灯效静默退化，不影响运行时启动与控制台访问。宿主负责创建、启动与释放这些平台对象。

## 2. 生命周期

1. `var server = new TopLapRgbServer(options);`
2. `await server.StartAsync(cancellationToken);`
3. 返回后立即读取 `server.Url`（仅监听 `127.0.0.1` 回环端口；未指定 `PreferredPort` 时自动选用并记住上次端口）。
4. 退出时调用 `await server.StopAsync();`（或 `DisposeAsync()`，两者等价，重复调用安全）。

`StartAsync` 返回即完成端口绑定，**`Url` 在其后立即可用**。启动阶段只回读硬件，不写固件。退出路径若只能同步等待，请自行给 `StopAsync()` 加超时边界，再执行交还兜底。

运行期控制：`server.SuspendOutput()`（休眠 / 会话结束交还固件）、`server.DetachHardware()` / `server.AttachHardware(device)`（唤醒重连，新设备为 `ILightingDevice`）。

## 3. 单写者租约

宿主**必须先取得 `TongfangDeviceLease` 再探测硬件**（或通过 `TongfangDriverEntry` 驱动条目由其代为获取租约、探测并产出 `ILightingDevice`）：

```csharp
TongfangDeviceLease.TryAcquire("TopLapRgb.Tongfang.Keyboard", wait, out var lease, out string message);
```

- 未取到租约时不得探测接管或发起任何 HID 写入，仅可空硬件运行虚拟预览。
- 需要强杀自愈时，`TongfangModeMarker.TrySelfHeal` 仅在持租约期间调用。
- 同方驱动通过 `IDeviceDriverEntry`（`TopLapRgb.Drivers.Tongfang.TongfangDriverEntry`）装配设备并默认布局；其 `InterfacePathFilter` 供 `TopLapRgbServerOptions` 过滤热插拔通知。
- 退出顺序：先停止服务器并完成固件交还，再释放设备（`ILightingDevice.Dispose()`）、租约与平台对象。

## 4. 旧灯效门控

宿主需自行持有旧灯效门控，并通过 `server.Runtime.SoftwareOutputChanged`（`Action<bool>`）联动：

- `true`：软件接管生效，停止旧键盘灯效渲染；
- `false`：软件交还固件，恢复旧键盘灯效渲染。

该回调在硬件锁内、当前帧提交前同步触发，订阅者只做轻量赋值，不要阻塞或回调服务器。探测握手前应先停掉旧帧流并等待在途写入结束（建议约 150ms）。

## 5. 硬件恢复

`HardwareRecoverer` 为可选注入点，入参为当前设备（`ILightingDevice?`，可能为 `null`），返回新的 `HardwareRecoveryResult(ILightingDevice)`，或返回 `null` / 抛异常表示本次失败：

- 写失败后按 `2s → 4s → 8s → 16s → 30s` 退避重试，最多 5 次；调用期间不持内部锁。
- 宿主应在持租约时执行重探测，成功后由运行时替换并释放旧设备；未注入时保持故障态。
- `DetachHardware` / `AttachHardware` 会使进行中的恢复尝试失效。

## 6. 稳定边界

当前 `0.x` 阶段的稳定契约包括：`TopLapRgbServer` 公开签名与 `TopLapRgbServerOptions` 既有属性、`/api/state`、`/api/trigger`、`/ws`（含 `?token=` 与同源校验）以及 `web/src/lib/types.ts`。契约变更会随 Minor 版本递增，并在 `CHANGELOG.md` 标明。

宿主集成时须在自身依赖清单中登记 TopLapRGB 程序集及其 NuGet 依赖。`TopLapRgb.Host` 基于 `TcpListener` + `WebSocket.CreateFromStream` 实现 HTTP/WebSocket 服务，不再需要声明 `Microsoft.AspNetCore.App` 框架引用。

## 7. 扩展其他品牌

其他品牌或宿主沿用同一套接入契约，品牌差异收敛在 `TopLapRgb.Drivers.<厂商>`（实现 `ILightingDevice` 与 `IDeviceDriverEntry`）与布局 / profile JSON 中，步骤见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md)。
