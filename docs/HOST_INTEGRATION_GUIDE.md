# 宿主接入约定

> **更新日期**：2026-12-18  
> 本文面向在第三方进程中嵌入 TopLapRGB 的宿主（含其他品牌适配），约定当前 `TopLapRgb.Host` 的输入、生命周期、设备互斥与冻结边界。

## 1. 宿主提供的输入（`TopLapRgbServerOptions`）

| 属性 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `Layout` | `KeyboardLayout` | 是 | 键盘布局（`layouts/<型号>.json`） |
| `State` | `LightingState` | 是 | 初始灯效状态与运行模式 |
| `Firmware` | `IFirmwareController` | 否 | 固件控制器；缺省回退 `Keyboard` 或空实现 |
| `Keyboard` | `TongfangKeyboard` | 否 | 已探测、已接管的键盘实例 |
| `Pipeline` | `TongfangOutputPipeline` | 否 | 与 `Keyboard` 配套的帧输出管线 |
| `Audio` | `IAudioSpectrumSource` | 否 | 音频频谱源；仅可见音频图层时按需采集 |
| `Screen` | `IScreenSampleSource` | 否 | 屏幕取色源 |
| `Telemetry` | `ITelemetryProvider` | 否 | 遥测（温度/电量/电源模式等） |
| `Power` | `SystemPowerStatusMonitor` | 否 | 电源状态监视 |
| `Idle` | `GlobalIdleMonitor` | 否 | 全局空闲检测 |
| `RawInput` | `RawInputKeyboard` | 否 | 全局原始键盘输入 |
| `AcpiKeyEvents` | `IAcpiKeyEventSource` | 否 | ACPI 热键事件源 |
| `Hotkeys` | `HotkeyConfig` | 否 | 热键配置（默认亮度键 177/178） |
| `HardwareRecoverer` | `Func<TongfangKeyboard?, HardwareRecoveryResult?>` | 否 | 写失败后的硬件重建入口 |
| `StateChanged` | `Action<LightingState>` | 否 | 状态变更回调（克隆快照，锁外触发） |
| `Log` | `Action<string>` | 否 | 运行日志回调 |
| `Token` | `string` | 否 | 控制台鉴权令牌；为空时自动生成 |
| `ServeEmbeddedUi` | `bool` | 否 | 是否提供内嵌控制台静态资源（默认 `true`） |

信号源类输入均可空：不可用时对应灯效静默退化（如整片全黑），不影响运行时启动与控制台访问。宿主负责创建、启动与释放这些平台对象。

## 2. 生命周期

1. `var server = new TopLapRgbServer(options);`
2. `await server.StartAsync(cancellationToken);`
3. 返回后立即读取 `server.Url`（仅监听 `127.0.0.1` 临时端口）。
4. 退出时 `await server.StopAsync();`（或 `await server.DisposeAsync()`，两者等价，重复调用安全）。

`StartAsync` 返回即完成端口绑定，**`Url` 在 `StartAsync` 之后立即可用**，这是冻结行为，所有宿主都依赖该时序。运行时启动阶段只回读硬件，不写固件；帧循环由 `StartAsync` 之后的运行时接管。退出路径若只能同步等待，宿主应自行给 `StopAsync()` 加超时界定，再执行交还兜底。

宿主导出的运行期控制：`server.SuspendOutput()`（休眠/会话结束交还固件）、`server.DetachHardware()` / `server.AttachHardware(keyboard, pipeline)`（唤醒重连）。

## 3. 单写者租约

宿主**必须先取得 `TongfangDeviceLease` 再探测硬件**：

```csharp
TongfangDeviceLease.TryAcquire("TopLapRgb.Tongfang.Keyboard", wait, out var lease, out string message);
```

- 租约名沿用 `TopLapRgb.Tongfang.Keyboard`；未取到租约时不得发起任何 HID 写入，也不得探测接管，只能以空硬件运行虚拟预览。
- 需要强杀自愈时，`TongfangModeMarker.TrySelfHeal` 仅在持租约期间调用。
- 租约由宿主持有至退出：先停止服务器并完成固件交还，再释放键盘、管线、租约与平台对象。

## 4. 旧灯效门控

宿主自行定义并持有旧灯效门控（MRT 示例为 `LegacyLightingGate`），TopLapRGB 不假设宿主实现。约定通过 `server.Runtime.SoftwareOutputChanged`（`Action<bool>`）联动：

- `true`：软件接管生效，宿主停止旧键盘灯效渲染；
- `false`：软件交还固件，宿主恢复旧灯效渲染。

该回调在当前帧提交前同步触发，位于硬件锁内，订阅者应只做轻量赋值、不要阻塞或回调服务器。宿主在探测握手前应自行停旧帧流并等待在途写入结束（MRT 示例为等待 150ms），避免旧流抢占 Feature 报告。

## 5. 硬件恢复

`HardwareRecoverer` 为可选注入点，入参为当前键盘实例（可能为 `null`），返回全新 `TongfangKeyboard` 与配套 `TongfangOutputPipeline`，或返回 `null` / 抛异常表示本次失败：

- 运行时在写失败后按 2s→4s→8s→16s→30s 退避、最多调用 5 次；调用期间不持内部锁，宿主可自行探测。
- 宿主实现应在持有租约时执行重探测（必要时先启用旧灯效门控、静默等待），成功返回新实例，由运行时替换并释放旧实例。
- 未注入时保持故障态，不自动重建；`DetachHardware` / `AttachHardware` 会使进行中的恢复尝试失效。

## 6. 冻结边界

以下契约不随宿主变化：`TopLapRgbServer` 公开签名与 `TopLapRgbServerOptions` 既有属性、`/api/state`、`/api/trigger`、`/ws`（含 `?token=` 与同源校验）以及前端 `web/src/lib/types.ts` 类型约定。第三方宿主据此对接，不依赖内部实现细节。

## 7. 其他品牌与未来宿主

未来其他品牌/宿主沿用同一套接入契约，不需要修改 `Core` / `Host` 公开签名：品牌差异收敛在 `Drivers.<Vendor>` 与 `layouts/` / profile JSON 中，新机型步骤见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md)。
