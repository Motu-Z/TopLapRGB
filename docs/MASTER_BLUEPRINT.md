# TopLapRGB 全面审查与重构蓝图（定稿）

> **审查日期**：2026-12-18  
> **文档状态**：定稿（已合并全部二次复核、校准修正、低占用规格、9 类原语评估与长尾玩法排期决策，消除前后冲突，可直接按阶段落地）  
> **审查范围**：`01-TopLapRGB` 全仓（`Core` 含 20 个灯效、`Drivers.Tongfang`、`Platform.Windows`、`Host`、`Playground`、`web/src`、`tests`、`layouts`、工程与 CI 配置）、`02-MROToolkit-宿主接入` 全部 7 个文件、`03-参考实现`（BetterRGB、ROG 反汇编、Mechrevo 3.1.2 反编译、Linux `keyboardd`/内核模块、旧版 MROToolkit）。  
> **审查方式**：100% 只读源码核对，所有缺陷与结论均锚定具体 `文件:行号`；未修改任何源码。  
> **核心原则**：单一权威总文档，不拆零碎文件；不该占用的性能不占用，需要占用的性能少占用。

## 1. 总评与战略判断

**整体健壮性评分：6.8 / 10。**

项目底层最难的安全底线打得非常扎实，但中上层宿主定位、资源生命周期、前后端状态同步与独立版桌面形态尚未理顺，导致实际日用体验偏重且不稳定。

### 1.1 必须保留的核心底座

* **`TopLapRgb.Core` 渲染热路径零托管堆分配**：20 个灯效的 `Render` 方法与 `Rgba.Blend`、`ZoneDownsampler` 均基于 `Span<T>` / `stackalloc` / 预分配数组，无 LINQ/闭包/字符串拼接。
* **`HidChannel.cs` 防内核卡死与 UAF 设计**：`150ms` Overlapped 超时 + `DrainAfterCancel` 有界回收 + `Unreclaimed` 故意泄漏句柄防止异步 IRP 写回已释放内存引发 BSOD。远胜 BetterRGB / Mechrevo 3.1.2 的同步无超时写入。
* **崩溃自愈与单写者互斥闭环**：`TongfangModeMarker`（进入前 `0x88` 快照原子落盘）+ `TongfangDeviceLease`（跨进程/跨完整性锁）解决了进程强杀后键盘卡死在黑屏/自定义模式的问题。
* **原子 JSON 持久化**：`TopLapRgbHostService.cs:415-461` 采用 `.tmp + File.Move(overwrite: true)`，优于平面文本直接覆盖写。
* **`net10.0;net8.0` 类库多目标**：兼容 `net8.0-windows` 宿主（MRT）与 `net10.0-windows` 独立端（Playground），属正向设计（目前短板仅在测试与 CI 尚未覆盖 `net8.0`）。

### 1.2 导致体验偏重与难日用的 6 个结构性根因

1. **调试期安全阀误入正式宿主（关浏览器灯就灭）**：`TopLapRgbServer.cs:85` 注入 `FrameDemand = () => Volatile.Read(ref _clientCount) > 0`，`TopLapRgbRuntime.cs:244-255` 在断连 `1.5s` 后交还固件停写。该机制在调试期可防抢硬件，但原样带入 MRT 与正式独立版后，想保住灯效就得常驻浏览器标签页，且在 MRT 内触发 `LegacyLightingGate.DisableLegacyKeyboardRendering` 来回反转。
2. **后台常驻栈过重**：本地设置页常驻完整 `Microsoft.AspNetCore.App` Kestrel（`TopLapRgbServer.cs:99` 用 `CreateBuilder()` 而非 `CreateSlimBuilder()`）；同时 `TopLapRgbHostService.cs:82-85` 与 `Program.cs:9-10` **无条件常驻 D3D11/DXGI 抓屏线程 + WASAPI 2048 点 FFT**，哪怕仅使用静态单色。
3. **独立版尚处开发态，缺桌面宿主形态**：`Playground/Program.cs:44-74` 为带黑框控制台的 `Exe`，只从 `%LOCALAPPDATA%\TopLapRgb\toplaprgb-state.json` 读 `hotkeys`，既不恢复 `LightingState` 也不传 `StateChanged` 落盘；缺系统托盘、开机自启、单实例互斥、休眠恢复、滚动日志文件。
4. **模块边界倒挂与“伪解耦”**：`DEVICE_ADAPTER_GUIDE.md:3` 宣称新增机型“零改 Core 和 Host”，但 `TopLapRgbRuntime.cs:3,13-14,50-51,182` 与 `TopLapRgbServer.cs:16,26-27,114` 直接硬编码引用 `TongfangKeyboard` / `TongfangOutputPipeline`；同时 `Host` 反向嵌入 `..\TopLapRgb.Playground\wwwroot\`，且 `Playground` 又重复嵌入了一遍死资源。
5. **前端构建依赖偏重与页面未完工**：`web/src/app.css` 1,619 行（40.8KB），装了 Tailwind 却**全仓零个 `.svelte` 用到 Tailwind 工具类**；Iconify 仅渲染 `fx-icons.ts` 手写的 20 个内联 SVG；`web/src/vendor/coloris/` 合计约 23.5KB（块对齐 32KB），每次切换需 `tick()` 重扫 DOM。功能页面上，目前仅控制台页完工，其余页面尚为框架。
6. **稳态细节缺陷集中**：WMI 超时误退避 30s、RawInput 退出必卡 1s 泄漏线程、遮罩第 2 次点击失联、硬件断线永久 `_faulted` 不自动重连、旧灯效门控死锁。

## 2. 后端全链路问题清单（定稿修复方案）

### 2.1 P1 必改（性能、死锁、资源泄漏、状态错乱）

| # | 文件:行号 | 现象与触发条件 | 根因与代码证据 | 定稿修复方案 | 验证方法 |
| --- | --- | --- | --- | --- | --- |
| B-01 | `TopLapRgbServer.cs:85`<br>`TopLapRgbRuntime.cs:244-255`<br>`LegacyLightingGate.cs:1-8` | 关掉浏览器 `1.5s` 后键盘停止软件灯效并交还固件 | `FrameDemand = () => Volatile.Read(ref _clientCount) > 0`，把“有 WS 预览客户端”等同“需要硬件输出”。 | `FrameDemand` 仅控制 **WS 帧广播开关**，硬件输出只跟随 `RunMode` / `Idle` / `Suspend`。Kestrel 改为打开控制台时懒启动，空闲自动停服。**MRT 集成前提**：先核实 `KeyboardRgb` 读取 `DisableLegacyKeyboardRendering` 的时机，确认接管成功且发首帧前即置 `true`，仅在切回 `FirmwareNative`/退出/探测失败时置 `false`。 | 关掉所有浏览器标签页 10 秒，确认键盘仍维持软件灯效，且 MRT 不回退旧灯效引擎。 |
| B-02 | `DxgiScreenSampleSource.cs:55-80, 113-189, 207-212`<br>`TopLapRgbHostService.cs:84`<br>`Program.cs:10` | **KI-10 成立** + 4 处隐藏缺陷：① 无条件常驻 D3D11/DXGI 线程；② 每帧整张 1080p/2K `CopyResource` 到 CPU 却只读 36 个 **1×1 单点像素**（白字/光标落点即闪屏）；③ HDR 桌面（`R10G10B10A2`/`FP16`）在 `:123` `continue` **每帧空转**；④ `0x887A0026`（`ACCESS_LOST`）不重建；⑤ `Dispose()` `Join(2000)` 超时后强行释放采集线程仍在用的 COM。 | 全帧拷 Staging 并单像素点采样；`:115-117` 只 Sleep(100) 不重建 `DuplicateOutput`。 | **首选方案**：直接复用宿主已有 `ScreenAmbientCapture.cs`（GDI 极小区域 `StretchBlt(HALFTONE)`，`16×9` / `32×18` / `96×54`，几 KB–20KB 内存，内核态区域均值抗闪烁，无 D3D11/HDR/权限问题）作默认屏幕源，首次激活图层时惰性启动、切离 2s 后退出。DXGI 仅作为用户显式开启的可选高速通道：惰性初始化须放后台线程异步完成（禁阻塞帧循环），并补 `ACCESS_LOST` 重建与 HDR 跳过退避。 | 未开 `screen-ambient` 时 GPU 3D = 0%、无抓屏线程；切离 2s 后线程退出；切分辨率与全屏视频正常恢复。 |
| B-03 | `WmiAcpiKeyEventSource.cs:202-232` | 独立模式静置 1s 后，每秒销毁重建 WMI 会话并指数退避至 30s，退避期内按 Fn+F6/F7 丢键。 | `SWbemEventSource.NextEvent(timeoutMs)` 超时抛 `COMException (0x80043001)` 而非返回 `null`；`:221-225` 把所有 `Exception` 当会话失败返回 `-1`。 | 增加 `catch (COMException ex) when (ex.ErrorCode == unchecked((int)0x80043001)) { return 0; }`，正常超时继续阻塞等待；其它异常仍走退避。 | 独立版静置 1 分钟后连续按 Fn 亮度键，确认无退避日志且每次即时响应。 |
| B-04 | `RawInputKeyboard.cs:41-48, 89-93, 110-114` | `Dispose()` 固定卡顿 1s 超时并泄漏 `TopLapRgb.RawInput` 后台线程。 | `WindowProc` 未拦截 `WM_DESTROY (0x0002)` 调 `PostQuitMessage(0)`，`GetMessageW` 永不返回 `0`。 | 在 `WindowProc` 增加 `if (msg == 0x0002) PostQuitMessage(0);`。 | 退出计时 `Dispose()` < 50ms 且线程退出。 |
| B-05 | `TopLapRgbRuntime.cs:117-133, 160-193, 218-309, 322-412, 467-487`<br>`TopLapRgbHostService.cs:415-433` | ① 无需求/空闲时仍以 `PeriodicTimer(5ms)` **200Hz 空转抢锁**；② `_nextFrame = now + interval` 被 5ms tick 向上取整（30 FPS 实际 28.6 FPS，60 FPS 实际 50 FPS）且累计漂移；③ 持 `_gate` 锁同步调 `StateChanged`（MRT 同步落盘）、同步 HID IO（异常单次 150–400ms）、同步 `ReenterSoftwareStreaming()`。 | 状态锁与磁盘/硬件 IO 强耦合；固定 5ms 轮询替代按帧间隔动态等待。 | 采用**“双锁零嵌套”**：`_gate` 仅保护内存态（`_state`/`_engine`/`_frame`，**禁做 IO、禁调外部事件**）；`_hwGate` 仅保护 `_keyboard`/`_pipeline` 启停与帧写入；持有任一锁时绝不拿另一把锁。`FrameLoopAsync` 在 `_gate` 内渲染并拷贝至预分配 `_hwFrame` → 释放 `_gate` → 锁外触发 `StateChanged`（MRT `PersistState` 走 `Channel<LightingState>` 单消费者异步合并落盘）→ 在 `_hwGate` 内提交 `_pipeline.Submit(_hwFrame)`。改用固定间隔累加对齐（超 2 帧重置），空闲/静态降频至 `250ms–500ms`。 | 注入慢 `IHidChannel` 与延迟落盘回调，确认 `/api/state` 与 `Trigger` 不阻塞；对比空载 CPU 占用。 |
| B-06 | `TopLapRgbRuntime.cs:117-133, 517-525`<br>`TopLapRgbServer.cs:176-186` | ① 前端 `POST /api/state` 全量反序列化并**覆盖后端 `PowerEnv` 和 `HwCap`**；② `NormalizeState` 未钳位 `DcMaxFps`、`DcBrightnessCap`、`DcSpeedScale`；③ 无 body 大小上限。 | 服务端盲目信任客户端传入的只读硬件/电源字段。 | `ApplyState` 保留后端当前 `_state.PowerEnv` 与 `_state.HwCap`；补齐 `Dc*` 钳位与请求体上限（如 256KB）。 | 切电源后从旧前端调参，确认后端 `PowerEnv` 不被回滚。 |
| B-07 | `TopLapRgbRuntime.cs:256-262, 327-331`<br>`TongfangKeyboard.cs:159-163` | 浏览器重连重置 `_hardwareFaulted = false` **完全无效**；运行时 USB 瞬断后永久进入虚拟预览态。 | `TongfangKeyboard._faulted` 一旦置 `true` 永久锁死，`:327` 下一帧立即又置回 `_hardwareFaulted = true`；且无热插拔自动重连。 | 区分 `IsAbandoned`：非放弃状态与热插拔（监听 `WM_DEVICECHANGE`）均通过**指数退避（2s→30s）重建全新 `HidChannel` 与 `TongfangKeyboard` 实例**恢复。 | 模拟一次写失败或热插拔后验证退避重连恢复，不无限刷屏。 |
| B-08 | `HidChannel.cs:52, 73-94, 108-120, 161-169` | ① `Unreclaimed` 置 `_abandoned = true` 后旧实例虽已失效，但仍需明确实例生命周期防误用；② 每帧 10 次 IO 都执行 `AllocHGlobal` + `CreateEventW` + 销毁（50fps 下 500 次/秒原生分配与内核句柄操作）。 | `_abandoned` 语义未对外公开；未在 `lock (_io)` 内复用固定缓冲区与事件句柄。 | **严禁在 `Open()` 中重置 `_abandoned = false`**。将 `_abandoned` 定义为实例**永久墓碑**（公开只读属性 `IsAbandoned`），`Open()` 开头加 `if (_abandoned) return false;`，上层重连必须构造全新 `HidChannel` 实例。在 `lock (_io)` 下复用 `_outBuffer`（65B）、`_featInBuffer`/`_featOutBuffer`（9B）、`_evt`、`_ov`；一旦遇到 `IoResult.Unreclaimed`，立刻将这些字段清为 `IntPtr.Zero`（放弃所有权防释放）并置 `_abandoned = true`。 | 扩展 `HidChannelTests`：模拟 `Unreclaimed` 后 `IsAbandoned == true` 且 `Open()` 返回 `false`；断言多次 `Write` 仅分配 1 次原生缓冲与 Event。 |
| B-09 | `TongfangProbe.cs:186-214, 228-241` | 并发抢 `TongfangDeviceLease` 时，`FileOptions.DeleteOnClose` 关闭进入 `STATUS_DELETE_PENDING`，另一进程报 `UnauthorizedAccessException` 被误判 ACL 拒绝；且循环内透传完整 `wait` 给 `TryAcquireMutex`，总阻塞可能翻倍。 | `DeleteOnClose` 瞬态竞态 + 未计算剩余时间。 | 移除 `FileOptions.DeleteOnClose`，使用固定文件名 `lease-<hash>.lock` + `FileShare.None`（OS 随进程退出自动释放锁，磁盘常驻 0 字节文件属正常无害）；`:191` `TryAcquire` 改为传入 `deadline - DateTime.UtcNow`（钳位 `>= TimeSpan.Zero`）。同步调整断言目录清空的测试预期。 | 多线程高频并发获取/释放同名 lease 压测无误报。 |
| B-10 | `TongfangKeyboard.cs:105, 194-195`<br>`TopLapRgbRuntime.cs:334-346` | 固件 `0x88` 回读解析无效（`parsed.Valid == false`）时未置 `_faulted`，导致**每一帧**都反复发 `SetFeature(0x88) + Sleep(1) + GetFeature`。 | 协议解析失败未做次数限制或退避隔离。 | 连续失败 N 次（如 3 次）后隔离或指数退避。 | 单测注入无效 `0x88` 响应，确认 500ms 内不会高频重试。 |
| B-11 | `WasapiLoopbackAudioSource.cs:126-140`<br>`TopLapRgbHostService.cs:82` | 启动即常驻环回 + 2048 点 FFT；`GetDefaultAudioEndpoint` 返回的 `MMDevice` 未 `Dispose()`；切换耳机/外放后无重连永久假死。 | 无按需启停、COM 未释放、无设备变更监听。 | 仅在激活实现 `IRequiresAudio` 的图层时启动采集，切走即停录释放线程；将 `MMDevice` 存为字段随 `WasapiLoopbackAudioSource.Dispose()` 一并释放（避免过早 `using` 释放导致 NAudio 引用失效）；增加默认设备变更监听或异常退避重建。 | 启动不开 `audio-viz` 时无音频线程；切耳机/扬声器频谱恢复。 |
| B-12 | `TopLapRgbHostService.cs:61, 92, 278-281, 384-413, 536` | ① **KI-08 成立**：先置 `DisableLegacyKeyboardRendering = false` 再 `Probe()`，探测失败形成门控死锁；② `ReacquireHardwareAfterResume` **无锁**，连按唤醒或唤醒期 `Shutdown()` 会竞态泄漏 `_probe`；③ 唤醒重连 `:395` **漏传 `ec: new AcpiDriverEcReader()`**（对比 `Program.cs:24`）；④ `:394` 启动未抢到租约则唤醒永不重试；⑤ `MrtTelemetryProvider.ResolvePowerMode()` 每帧调 LINQ `FirstOrDefault`。 | 宿主生命周期缺乏单一互斥锁与清晰探测门控。 | 给 `Initialize`/`Shutdown`/`ReacquireHardwareAfterResume` 加统一门禁；补传 `ec:`；理顺探测期间门控状态；遥测模式按变更缓存而非每帧 LINQ。 | MRT 禁用硬件与连续休眠唤醒实测无泄漏、无抢键。 |

### 2.2 P2 应改（安全、工程卫生、细节边界）

| # | 文件:行号 | 问题与证据 | 定稿修复方案 |
| --- | --- | --- | --- |
| B-13 | `TopLapRgbServer.cs:107, 147-152, 219-226, 232, 296-305` | ① `:232` 在 `lock (_gate)` 内执行 `socket.CloseAsync(...).GetAwaiter().GetResult()`（**锁内 sync-over-async**）；② `Authorized()` 硬编码 `uri.Host == "127.0.0.1"`，手改 `localhost` 会 **403**，且 `host.EndsWith(":" + uri.Port)` 存在端口后缀误匹配；③ Token 用 `!=` 非常量时间比较；④ `GET /` 缺 `Cache-Control: no-store`（重启后旧页缓存 `__TOKEN__` 必 403）；⑤ `/ws` 无 `Origin`/Token 校验。 | 移出锁外 `await`；允许 `127.0.0.1`/`localhost` 并用 `ctx.Request.Host.Port == uri.Port`；`CryptographicOperations.FixedTimeEquals`；加 `no-store`；`/ws` 校验 `Origin`+Token（**前端 `api.ts` 需同一提交在 query string 带 `?token=...`**）。 |
| B-14 | `TopLapRgbServer.cs:348-360` / `HotkeyConfig.cs:58-70` / `TopLapRgbHostService.cs:492-504` | 相同的 `JsonSerializerOptions`（含 5 个 Converter）**逐字复制了 3 份**。 | 收敛到一处共享静态实例（如 `LightingJson.Options`）。 |
| B-15 | `TopLapRgbServer.cs:99` | `WebApplication.CreateBuilder()` 引入完整 ASP.NET Core 中间件栈，仅托管本地少量路由。 | 改用 `WebApplication.CreateSlimBuilder()` 并按需懒启动（或评估 MRT 内走 WebView2 虚拟主机）。 |
| B-16 | `HidChannel.cs:259-283, 373, 395` | 32 位进程 `cbSize` 错写为 `5`（Unicode 应为 `6`）；`TryInspect` 硬编码读写掩码易漏检受写保护接口；`ErrorIoIncomplete` 取消路径 `LastError` 残留 `0`。 | `cbSize` 改 `6`、访问掩码改 `0`、取消失败前补写 Win32 错误码。 |
| B-17 | `TopLapRgbHostService.cs:136` + `ARCHITECTURE-MRT.md:17-24` | 同步初始化里调用 `_server.StartAsync().GetAwaiter().GetResult()`；559 行后端逻辑滞留 `Desktop.Services`；`TopLapRgbServer.cs:45` 硬编码 `ResourcePrefix = "TopLapRgb.Playground.wwwroot."`。 | 异步启动，后续版本将设备生命周期与落盘下沉 MRT `Core`。 |
| B-18 | `tools/ElevatedKill/Program.cs` | 带 `requireAdministrator` 清单，仅 11 行代码，无目标进程名/路径校验即可强杀任意 PID，未纳入 README 说明。 | 明确用途或移除，避免安全审计风险。 |
| B-19 | `TopLapRgb.Host.csproj:17`<br>`TopLapRgb.Playground.csproj:7, 12` | `wwwroot/`（实测 `index.html` 1.5K + CSS 46K + JS 185K ≈ **232.5K**）被**重复嵌入两次**；`TopLapRgbServer` 仅从 `TopLapRgb.Host.dll` 读取，导致 `Playground.dll` 中第二份纯属死重量，且 `Host` 反向引用 `Playground` 造成依赖倒挂。`Playground.csproj:7` 还重复声明了 `Microsoft.AspNetCore.App`。 | 前端构建产物收归单一归属（`Host` 目录或独立 UI 资源项目），删除 `Playground.csproj` 的重复嵌入与重复 `FrameworkReference`。 |

## 3. 前端 Playground 评估与减负建议

> **现状定位校准**：前端 Playground 目前**仅控制台页完工**，首页（`HomeView`）与关于（`AboutView`）等只是搭好的页面框架，**不是故意堆砌的冗余营销页**。它们应在后端稳定后（或按 6.2 节冻结契约并行）继续补完，而不是直接判定为“没用必须删除”。若后续希望界面更聚焦，也可以考虑将“关于”合并进“设置”形成三页结构（**可选方向，视信息密度决定，非强制建议**）。

### 3.1 前端 P0 / P1 缺陷

* **[P0] 遮罩（`mask`）第 2 次点击起失联**：`web/src/lib/store.svelte.ts:668-696` 的 `toggleMaskKey` 与 `toggleZoneMask` 直接对原生 `Set` 调 `.add()` / `.delete()`，Svelte 5 `$state` 深层代理不追踪原生 `Set` 变异，导致第 2 次点击/拖拽开始既不发 `POST /api/state`，已选键数与高亮也不刷新。**定稿修复**：每次增删后执行 `l.mask = new Set(l.mask)`（仅 2 处改动，序列化 `Array.from(l.mask)` 零兼容风险），或改用 `SvelteSet<number>`。
* **[P1] `suppressSave` 微任务竞态 + 后端变更不回推**：`store.svelte.ts:749-752, 772-789` 在 `importJson` / `resetDefaults` 中先置 `suppressSave = true` 再调 `scheduleSave()`；且后端 Fn 亮度键或 AC/DC 切换后 `/ws` 只推二进制像素帧，不通知前端刷新状态。**定稿修复**：去掉多余 `suppressSave = true`；配合 6.2 节 `/ws` 首字节帧类型协议增量拉取 `/api/state`。

### 3.2 组件现状、真实接通情况与处理建议

| 组件 / 功能 | 文件:行号 | 真实接通情况 | 定稿定位与处理建议 |
| --- | --- | --- | --- |
| `HomeView` 首页 | `HomeView.svelte:28-43`<br>`KeyboardCanvas.svelte:116-136` | 框架已搭，内容未写完 | **保留待补完**：不作为冗余强删；待后端稳定或并行开发时补齐真实状态与快捷入口。 |
| `AboutView` 关于页 | `AboutView.svelte:1-57` | 框架已搭，暂为静态文案 | **保留待补完**：可选方向是在不显杂乱的前提下并入 `SettingsView` 底部精简为 3 页，也可维持独立页并补全版本/许可证/诊断入口。 |
| `customPresets` / `skipHome` | `store.svelte.ts:22-24, 851-880` | **仅存 `localStorage`** | **修复**：并入后端 JSON 持久化，避免换浏览器/清缓存丢失。 |
| `Header` 状态灯 | `Header.svelte:24-37, 85-90` | **半真半假** | **修复**：未消费 `firmware.supported=false`，没接硬件也亮绿灯“已连接”（**KI-09**）；严格改为消费 6.2 节 `hardwareAttached` / `hardwareFaulted` / `leaseWarning`。 |
| `wsFps` 计数 | `api.ts:59-62`, `store.svelte.ts:141, 470` | 算了无人展示 | **修复或删减**：顶栏明确区分目标 FPS 与实测 FPS，或移除无用计算。 |
| `KeyboardCanvas` 渲染 | `KeyboardCanvas.svelte:215-233` | 真接通 | **优化**：改为按帧号按需重绘（替代无条件 `rAF` 33FPS 空转）；消除 `board` 模式每帧新建 101 个 `[r,g,b]` 数组；`paint` 模式仅作输入不绕过亮度/遮罩/混合。 |
| `SettingsView` 固件基线卡 | `SettingsView.svelte:92-101` | 纯只读 | **待后端路由**：`i18n.ts:48` 提到写闪存但无按钮；待后端 `/api/firmware/preset` 落地后放开真交互。 |
| `HotkeyConfig` | `HotkeyConfig.cs` | 后端真接通，**前端零 UI** | **补 UI**：按 6.2 节 `/api/hotkeys` 契约接入开关、步长与键位绑定。 |
| Tailwind + Iconify + Coloris | `package.json`, `app.css` (40.8KB), `vendor/coloris/` (23.5K/32K) | **纯冗余依赖** | **瘦身**：零 Tailwind 工具类使用；Iconify 仅画 20 个手写 SVG；Coloris 每次切换需 `tick()` 重扫 DOM。精简后 `wwwroot` 可由 ~232.5K 显著压小。 |

## 4. 低占用规格与 9 类核心灯效原语架构

### 4.1 默认帧率与 6 条硬核降耗手段（独立版与 MRT 通用）

* **默认目标帧率：15 FPS**；预设档位固定为 **`15 / 24 / 30 / 自定义`**。15 FPS（单帧预算 66.7ms）下无需 `SpinWait` 或 `timeBeginPeriod(1)`，普通精准动态等待即可；USB 总线大部分时间空闲，电池模式（DC）也无需大幅跳帧。
* **6 条降耗铁律**：
  1. **帧脏检测（`SequenceEqual` 去重）**：在 `TongfangOutputPipeline` 缓存 `_lastSent512`，写入前 SIMD 比对（<100ns），一致即跳过全部 10 次 HID IO（可选 1–2s 低频保活防固件超时）。
  2. **去掉 `5ms`（200Hz）固定轮询**：按 `nextFrame - now` 动态等待配合唤醒事件；静态无动态层且无脉冲时降频至 `250ms–500ms`。
  3. **`HidChannel` 零分配复用**：`lock (_io)` 下复用固定 `9B`/`65B` 缓冲、`OVERLAPPED` 与 `Event`（遇 `Unreclaimed` 清零放弃并永久标记 `IsAbandoned`）。
  4. **外部源按需启停**：运行时直接按 `IRequiresScreen` / `IRequiresAudio` / `IRequiresTelemetry` 接口判断，**零字符串匹配**。
  5. **默认极小区域 GDI 抓屏**：`StretchBlt(HALFTONE)` 一次缩成 `16×9` 或 `32×18`（或 `9×4`）内存位图（仅几 KB–20KB），内核态完成区域均值抗闪烁，省去常驻 D3D11/DXGI 与 HDR 转换开销。
  6. **Kestrel 懒启动**：未打开网页控制台时不监听端口、不起 ASP.NET Core 后台线程。

### 4.2 5 条可量化性能验收标准

| # | 场景 | 验收指标（独立版与 MRT 通用） | 验证方式 |
| --- | --- | --- | --- |
| 1 | **静态单色 / 关灯 / 熄屏** | `DXGI/GDI` 抓屏线程 = **0**、`WASAPI` 线程 = **0**、USB 写入 = **0 次/s**（可选 1–2s 保活）、CPU ≈ **0%** | 任务管理器 / 诊断日志 / USBPcap |
| 2 | **开启 `screen-ambient`** | 默认 GDI 极小区域均值（~20KB 内存，零 D3D11 设备）；画面静止时 USB 写入 = **0 次/s**；切走 **2s 后**抓屏线程退出 | 任务管理器（GPU 3D = 0%、线程数回落） |
| 3 | **开启 `audio-viz`** | 仅激活该图层时启动采集，切走即停录释放线程；静音时跳过 HID 写入；切换耳机/外放自动重连 | 音频切换实测 + 线程观察 |
| 4 | **动态逐键灯效（默认 15 FPS）** | `HidChannel` 复用非托管缓冲与 `Event`（**0 次/帧**内核对象创建/销毁）；`_gate`（纯内存）与 `_hwGate`（纯 HID）双锁零嵌套，调参无卡顿 | `HidChannelTests` + 运行时延迟观察 |
| 5 | **未打开网页控制台时** | Kestrel 懒启动：**监听端口 = 0、ASP.NET Core 后台线程 = 0**；仅留轻量无头 `TopLapRgbRuntime` 守护硬件 | `netstat` / 进程线程视图 |

### 4.3 9 类核心原语架构与覆盖核对表

用现有 20 个灯效与 BetterRGB/ROG 扩展模式压测后，“6 个概念家族”有两个明显缺口不能硬塞进同一个 C# 类：① `fire`/云雾属于**格点场模拟（`FieldEffect`）**而非点状粒子；② `signal` 若合为 1 类会导致抓屏/音频/遥测 3 种外部源启停边界模糊。因此定稿为 **9 个高内聚、零分配的 C# 类**替代原有 20 个分散类；前端仍以 JSON 预设暴露用户熟悉的中文灯效名，90% 新灯效无需改 C#、无需重编 DLL。

| # | C# 原语类 | 能直接配出的灯效 / 预设 | 核心数学与资源契约 |
| --- | --- | --- | --- |
| 1 | `StaticEffect` | 纯单色、双色/多色静态渐变（横/竖/斜）、逐键自定义涂色（WASD 高亮）、按分区上色 | 查表或单次渐变；**写完 1 帧后 0 FPS 停写** |
| 2 | `CycleEffect` | 全盘呼吸、双色交替呼吸、彩虹呼吸、光谱循环（同步/中心扩散/四周收缩）、脉冲闪烁、节拍频闪 | 单一 `phase(t)` 波形（余弦 / 线性色相 / 方波），`Cos` 循环外计算 |
| 3 | `FlowEffect` | 彩虹波浪、单色/双色扫描（Knight Rider、双向对撞）、跑马灯、外框环绕（`_ring` 路径）、极光/极光云雾、双波干涉、彩虹旋转/旋涡 | 预计算 `(dx, dy)` 向量，循环内仅做 `dot(pos, dir) + phase` |
| 4 | `ParticleEffect` | 繁星闪烁、萤火漫步、星尘爆发、雨滴/数字雨（Matrix）、流星/斜向骤雨、雷电/电弧、碎彩点缀 | 少量活跃粒子槽（8–24 个），统一更新与衰减；告别 `Pow(x, 1.8f)` |
| 5 | `FieldEffect` | 真实火焰（`Fire2012` 热传导+火花）、余烬/熔岩、云雾/等离子（Plasma）、水面微光/慢速呼吸雾 | 格点冷却/扩散缓冲，真实火焰远胜当前正弦条纹 |
| 6 | `InteractEffect` | 单键按亮/按灭、拖尾衰减、按住常亮松开熄灭、按键扩散涟漪（圆环/十字/整行/整列）、击键热力图、打字加温 | 共用 `RawInput` 活跃脉冲环并**严格回收过期脉冲**；归零即 0 FPS 停写 |
| 7 | `ScreenAmbientEffect` | 屏幕区域映射、全屏主色氛围灯、中心聚焦扩散 | 实现 `IRequiresScreen`；`Vector3` 浮点线性平滑（修复 15 FPS 下 `byte` 台阶与不收敛） |
| 8 | `AudioVizEffect` | 音量峰值整盘律动、多频段频谱柱（竖条/横条）、低音鼓点脉冲、对称声波条 | 实现 `IRequiresAudio`；静音跳过 HID，对数分频，4 区降级不坍塌 |
| 9 | `SysTelemetryEffect` | CPU/GPU 温度条（F1–F12 渐变）、电量条、AC/DC 指示、CapsLock/NumLock/静音/性能模式指示灯 | 实现 `IRequiresTelemetry`；1–2Hz 低频轮询，独立版未接入源时自动隐藏 |

### 4.4 现有 20 个灯效、Core 与布局缺陷清单

* **核心保留并修复（10 个）**：
  * `static`：非逐键涂色样式下忽略残留 `KeyColors`（`StaticEffect.cs:43-47`）。
  * `breathing`：将同步模式 `MathF.Cos` 外提到循环外（`BreathingEffect.cs:45-46`）。
  * `color-cycle`：为 `spread` 补 `VisibleWhen`，合并冗余扩散样式（`ColorCycleEffect.cs:15, 60-62`）。
  * `wave`：外提 `Fx.AngleU` 的 `cos/sin`（`WaveEffect.cs:57-58`）。
  * `marquee`：`_ring` 缓存绑布局引用而非仅 `leds.Length`（`MarqueeEffect.cs:47`）。
  * `ripple`：`_count` 只增不减导致静止后仍空跑 32 次循环；宽键容差 `0.045f` 易失准（`RippleEffect.cs:72, 95, 120`）。
  * `reactive`：`_count` 只增不减；环形覆盖在 `_hold==true` 时覆盖仍在按住的旧键（`ReactiveEffect.cs:75-77, 125`）。
  * `screen-ambient`：`smooth[i] = RgbColor.Lerp(smooth[i], target, a)`（`ScreenAmbientEffect.cs:119, 128, 143`）在 **`byte` 精度**上做指数平滑，差值 `<10` 时**永远无法收敛**；sRGB 空间均值偏暗。必须改用 `Vector3` 浮点线性 RGB。
  * `audio-viz`：线性频段改对数/倍频程分频；修 `:132` 硬截断与 Alpha；修 4 区模式下垂直高度坍塌（`AudioVizEffect.cs:112-132`）。
  * `heatmap`：补透明底色叠加开关（`HeatmapEffect.cs:9, 65`）。
* **建议合并/精简（9 个）**：`strobe`、`vortex`（`VortexEffect.cs:65` `(int)r` 恒为 0）、`scan`、`meteor`（并入 `rain`）、`sparkle`（保留样式 0）、`aurora`（删样式 2/3）、`lightning`、`fire`（改为 `Fire2012`）、`rain`（用 `x*x` 替代 `MathF.Pow(x, 1.8f)`）。
* **独立版暂未接数据源（1 个）**：`sys-telemetry` 在 `src/` 无任何 `ITelemetryProvider` 实现（仅 MRT 宿主接了 `MrtTelemetryProvider`），独立版未接入前应隐藏。
* **Core / 布局 / 测试缺陷**：
  * `ZoneDownsampler.cs:18, 21-31`：按 `leds[i].X * zoneCount` 等分，**忽略了 `LedPoint.Zone`**，且在 sRGB 空间直接求平均偏暗。
  * `ParameterSchema.cs:56-66` & `LightingEffect.cs:243`：用中文选项名和 `Contains('多')` 做序列化/判别，改文案即崩。
  * `layouts/generic-ansi-102.json:326-384, 464-514`：键帽 `label` 大面积错位（`W–P` 标成 `R–Z`，`S–L` 标成 `B–I`）。
  * `tests/TopLapRgb.Tests/EffectBehaviorTests.cs:17-51`：20 个灯效仅测 4 个（仅断言非黑）；硬件测试未设环境变量时直接 `return` 假通过而非 Skip；CI 未覆盖 `net8.0`。
  * *说明*：`Rgba.cs:45` 硬编码 `A = 255` 在当前黑底无 Alpha 通道的键盘管线上数学正确，**不是 Bug**；仅未来做“离屏半透明子图层组”时才需保留 Alpha。

### 4.5 长尾玩法排期决策：本轮不做，仅留扩展点

* **结论**：贪吃蛇 / Pong / 康威生命游戏、二进制/进度条时钟、GameSense/Artemis 等外接通知协议，**本轮坚决不做，标为后续扩展**。
* **理由**：① 目标不同频（本轮首要目标是止血稳定、15 FPS 低占用与真日用可用）；② 架构不同构（小游戏需独立按键独占与状态机，外接协议需额外本地 IPC 或监听端口，强行并入会把后台重新做重、扩大安全面）；③ 混做会稀释核心 9 类与后端 P1 的回归验证。
* **本轮唯一顺手做的事**：在 `EffectCatalog` 留一个干净的 `ILightEffect` 注册/发现扩展点，不改核心 9 类、不加任何额外端口或常驻线程。未来按需挂第 10 个类即可，零返工。

## 5. 复用策略与许可证合规边界

> **关键决策**：**保留 `HidChannel.cs`**（按 B-08 修正 `IsAbandoned` 墓碑与原生缓冲复用），不要替换为 `HidSharp`。`HidSharp` 不解决同方 ITE 固件卡死时 `CancelIoEx` 未回收 IRP 的内核 UAF 风险；`HidSharp`/`hidapi` 仅在未来跨平台或常规无怪癖设备上考虑。

| 能力模块 | 来源与 `文件:行号` | 许可证 / 合规边界 | 具体复用方式与收益 |
| --- | --- | --- | --- |
| sRGB↔线性光 + 白平衡校准 | `BetterRGB/source/color_math.c:4-41`, `better_rgb.c:1485-1524` | **MIT**（✅ 可抄，保留声明） | 最弱通道作基准反算三通道增益，解决廉价 RGB 白光偏蓝/偏粉通病 |
| 96×54 GDI 缩略抓屏 | `BetterRGB/source/better_rgb.c:2986-3089` + 宿主已有 `ScreenAmbientCapture.cs` | **MIT**（✅ 可抄） | 几 KB–20KB 内存，内核态 `HALFTONE` 缩略均值，无 DXGI 权限/HDR/全屏失效问题 |
| 自适应帧率与 QPC 节拍 | `BetterRGB/source/better_rgb.c:1395-1474` + 旧版 `FramePacer.cs:18-63` | **MIT**（✅ 可抄） | 连续 3 帧耗时 ≥90% 预算自动 `-5 FPS`（保底 15），稳定 10s `+1 FPS`；自旋上限锁死 ≤2ms |
| 火焰算法 | FastLED `Fire2012`（经典公开算法） | 开源经典算法 | ~20 行 1D/2D 热扩散+冷却+火花 |
| 多 PID 表、物理布局 JSON、30s 电源窗口 | `Mechrevo-control-center-linux-main/linux/keyboardd/internal/keymap/layout.go:9-63`, `recovery.go:80-90, 118-233` | 已获作者许可（✅ 可抄） | `ProductIDs` 声明式匹配、`phys: [x,y,w,h]`、插拔电 **30s 内忽略固件亮度归零**防误判窗口 |
| ROG 22 种扩展灯效 | `MechrevoKeyboardLighting-ROG-decompiled/移植规格.md:10-226`, `spec_data.json` | PE 反汇编（⚠️ **禁抄汇编/二进制**） | 只按 6 类伪算法 + `RogColor`/`RogSpeed` 用 C# 重写 |
| 托盘恢复 / FFT 双速率包络 | `MechrevoKeyboardLighting-decompiled/MechrevoKeyboardLighting-v3.1.2.decompiled.cs` | 反编译（🚫 **禁抄 `.cs` 源码**） | 仅借鉴思路：`TaskbarCreated` 恢复托盘、`WM_POWERBROADCAST` 延迟重连、对数频带快起慢落包络 |
| Linux 内核 EC 驱动 | `mechrevo_canglong16x.c` | **GPL-2.0（🚫 严禁抄入 Apache-2.0）** | 仅作硬件寄存器语义参考 |
| 桌面宿主 / 托盘 / 日志 | WinForms `NotifyIcon` / `Microsoft.Extensions.Logging` 滚动文件 | 官方框架 | 摆脱黑框 Console；独立版静默托盘常驻，MRT 内嵌版高频操作走原生 WPF |

> 特别提醒：**切勿混用**开源 BetterRGB（16 模式）与 ROG 逆向（32 模式，PID `0x6006`）的模式编号。

## 6. 目标架构、并行开发契约与产品化路线

### 6.1 核心解耦与声明式多机型

1. 在 `TopLapRgb.Core` 增设最小设备抽象（替换 `Host` 对 `TongfangKeyboard` / `TongfangOutputPipeline` 的直接引用）：
   * `ILightingDevice` / `ISoftwareLightingStream`：`BeginSoftwareStreaming()`、`WriteFrame(ReadOnlySpan<RgbColor>)`、`HandBackToFirmware()`、`ReenterSoftwareStreaming()`、`Faulted`、`Capabilities`。
2. 抽离两份数据驱动文件：
   * `devices.json`：`vid`、`pid`、`usage_page`、`interface_number`、`protocol`（`hid_8x65` 等）、`dmi_board`（可选）、`profile`、`status`（`verified`/`experimental`）。严格保留**未命中白名单就拒绝写入**的安全底线。
   * `profiles/<model>.json`：合并键帽显示布局、物理矩形 `phys: [x,y,w,h]` 与驱动 `hid_offset` / `aux_offsets`。
3. 补充极小的 **HID 诊断 CLI**（如 `toplaprgb diag`）：输出本机键盘 HID 枚举信息 + 交互式单键高亮偏移测试。

### 6.2 前后端并行开发：冻结的 3 条最小接口契约

先冻结这 3 条契约，后端与前端即可并行推进：

1. **`GET /api/state` 扩展只读状态字段**

   ```json
   {
     "hardwareAttached": true,
     "hardwareFaulted": false,
     "leaseWarning": "",
     "capabilities": {
       "audioAvailable": true,
       "screenAvailable": true,
       "telemetryAvailable": false,
       "firmwareRead": true,
       "firmwarePersist": true
     }
   }
   ```

   前端 `Header` 与 `SettingsView` 严格依据这组字段区分「硬件在线 / 虚拟预览 / 租约退避 / 写入故障 / 信号源不可用」。

2. **`/ws` 首字节帧类型协议**（建立连接时 query string 带 `?token=...`）
   * `0x01` + `byte[ledCount * 3]`：RGB 像素预览帧。
   * `0x02` + UTF-8 JSON：后端主动推送状态与告警事件，例如：
     * `{"type":"state-dirty","reason":"hotkey|power|preset"}`（前端增量拉取 `/api/state`，不覆盖正在编辑的草稿字段）；
     * `{"type":"hw-event","level":"warn|error|info","message":"..."}`（硬件掉线、重连成功、租约冲突、信号源失败）。

3. **预设与热键写路由约定（后端可先占位 `501`，前端一次做完真交互）**
   * `POST /api/firmware/preset`：`{ "presetId": "fw-2", "persist": false }`
   * `GET /api/hotkeys` & `POST /api/hotkeys`：`{ "enabled": true, "brightnessStepPercent": 25, "bindings": [{ "code": 177, "action": "brightnessDown" }, { "code": 178, "action": "brightnessUp" }] }`

### 6.3 日用化产品底座与文档/CI 收口

* **独立版启动器 / 托盘排期**：待后端 P1 与 MRT 集成版稳定后，将 `Playground` 改为 **`WinExe` + WinForms `NotifyIcon` 轻量托盘壳**（静默自启、单实例 Mutex、完整 `LightingState` 持久化、`PowerModeChanged` 休眠恢复、滚动日志文件、一键导出诊断包、右键切开关/亮度/预设/打开控制台/导出日志/退出）。
* **MRT 嵌入版**：高频操作（亮度/预设/开关）直接从 WPF 调 `TopLapRgbRuntime`，高级图层编辑才按需启动 Web/WebView2；统一复用 GDI `ScreenAmbientCapture.cs`。
* **文档收口（只留 3 份活文档）**：归档 `docs/handoff/` 下 11 份过程文件，只保留 `docs/FIX_ROADMAP.md`、`docs/COMPATIBILITY_MATRIX.md`、`README.md` + `THIRD-PARTY-NOTICES.md`。
* **补齐 CI**：`.github/workflows/ci.yml` 增加 `Debug` 构建、`net8.0` 测试、`web/` `pnpm build` 与 Release 打包；评估开启 `TreatWarningsAsErrors`。

## 7. KI-01 ~ KI-10 独立核验矩阵

| KI | 判定 | 核验结论与依据 |
| --- | --- | --- |
| **KI-01**（亮度键接管） | **部分成立** | T7 双模式与 `HotkeyConfig` 已落地，但 `WmiAcpiKeyEventSource.cs:202-232` 把 `0x80043001` 超时判 `-1` 触发 2s–30s 退避（B-03），真机双模式待复验。 |
| **KI-02**（默认 `ActiveSoftware`） | **成立** | `LightingState.cs:6` 默认 `ActiveSoftware`，`/api/state` 原样暴露且落盘。 |
| **KI-03**（无固件写入路由） | **成立** | `TongfangKeyboard.cs:205-233` 已有预设/静态写接口，但 `TopLapRgbServer.cs` 无对应路由（已在 6.2 节定契约）。 |
| **KI-04**（无分区输出实现） | **成立** | 驱动目录仅有 `ITongfangZoneSink` 接口，无实现类。 |
| **KI-05**（休眠唤醒恢复） | **需本地核实** | MRT 已接 `Suspend`/`Resume` 1.5s 重探测，但存在无锁竞态与漏传 `ec:`（B-12）；独立版缺失该逻辑。 |
| **KI-06**（信号源不可用无提示） | **成立** | 源为 `null` 时静默清黑，`/api/state` 未暴露可用性（已在 6.2 节定契约）。 |
| **KI-07**（强杀自愈与租约） | **部分成立** | 核心闭环扎实，但存在 `DeleteOnClose` 竞态与剩余超时未算（B-09），以及 `HidChannel` 需公开 `IsAbandoned` 墓碑与复用缓冲（B-08）。 |
| **KI-08**（旧灯效门控死锁） | **成立** | `TopLapRgbHostService.cs:61, 92, 278-281` 先置 `false` 再探测，失败或关浏览器时门控死锁/反转。 |
| **KI-09**（Web 虚拟预览不同步） | **成立** | `Header.svelte:24-37` 未消费 `firmware.supported=false`，且叠加前端遮罩 `Set` bug 与后端变更不回推。 |
| **KI-10**（DXGI 常驻与全帧 readback） | **成立** | `TopLapRgbHostService.cs:84` 与 `Program.cs:10` 无条件常驻，全帧 `CopyResource` + `Map` 且仅点采样 36 像素（B-02）。 |

## 8. 四阶段可执行修复与重构路线图

### 阶段 1：止血与必现 Bug（立改，收益最高）

* [ ] **B-01**：`FrameDemand` 仅控 WS 广播（MRT 先核实 `LegacyLightingGate` 时机）；Kestrel 改 `CreateSlimBuilder()` + 按需懒启动。
* [ ] **前端 P0/P1**：`store.svelte.ts:668-696` 遮罩增删改为重赋 `new Set(l.mask)` 或 `SvelteSet<number>`；去掉 `importJson`/`resetDefaults` 多余 `suppressSave = true`。
* [ ] **B-03 / B-04**：`WmiAcpiKeyEventSource` 忽略 `0x80043001` 超时；`RawInputKeyboard.WindowProc` 处理 `WM_DESTROY` 调 `PostQuitMessage(0)`。
* [ ] **B-06 / B-13 / B-14**：`ApplyState` 保护后端 `PowerEnv`/`HwCap` 并钳位 `Dc*`；修 `TopLapRgbServer` 锁内 sync-over-async、`localhost` 403、端口后缀、`FixedTimeEquals`、`Cache-Control: no-store`、`/ws` 校验（前端 `api.ts` 同步带 `?token=`）；合并 3 份重复 `JsonOpts`。
* [ ] **B-19 / 布局修正**：消除 `Host`/`Playground` 重复嵌入 `wwwroot/` 与重复 `FrameworkReference`；修复 `generic-ansi-102.json:326-384, 464-514` 错位 `label`。

### 阶段 2：真降耗与真稳定（改后需本地 Windows 真机复测）

* [ ] **B-02**：接宿主现成 `ScreenAmbientCapture.cs`（GDI 极小区域均值）作默认屏幕源并按需启停；DXGI 改可选高速通道（后台异步初始化 + HDR 跳过 + `ACCESS_LOST` 重建 + 释放竞态修复）。
* [ ] **B-11**：`WasapiLoopbackAudioSource` 按需启停 + `MMDevice` 字段随 `Dispose()` 释放 + 切设备重连。
* [ ] **B-05**：`TopLapRgbRuntime` 拆双锁零嵌套（`_gate` 纯内存 / `_hwGate` 纯 HID）+ `Channel<LightingState>` 异步合并落盘 + 固定间隔累加对齐（默认 **15 FPS**，`15/24/30/自定义`）+ 空闲降频至 `250ms–500ms` + `SequenceEqual` 帧脏检测。
* [ ] **B-07 / B-08 / B-09 / B-10**：`HidChannel` 公开永久墓碑 `IsAbandoned`（`Open()` 遇 `true` 直接返回 `false`）+ `lock (_io)` 复用原生缓冲/`OVERLAPPED`/`Event`（遇 `Unreclaimed` 清零放弃）；`TongfangDeviceLease` 去 `DeleteOnClose` + 剩余超时；`0x88` 无效解析退避隔离；`WM_DEVICECHANGE` 退避重建新实例。
* [ ] **B-12**：MRT `Initialize`/`Shutdown`/`ReacquireHardwareAfterResume` 统一加锁、补传 `ec:`、理顺 **KI-08** 旧灯效门控、缓存遥测模式。

### 阶段 3：瘦身前端依赖、补全控制台契约与收敛 9 类灯效

* [ ] 移除冗余 Tailwind / Iconify / Coloris；`KeyboardCanvas` 按帧号重绘、`paint` 模式不绕过合成帧。
* [ ] 落地 6.2 节 3 条冻结契约：`/ws` 首字节帧类型回推状态与告警；`Header` 区分虚拟预览/硬件在线/故障；设置页接通热键与固件预设交互。
* [ ] 按 4.3 节收敛 9 类核心原语并在 `EffectCatalog` 留 `ILightEffect` 扩展点；修复 `ScreenAmbientEffect` `Vector3` 线性平滑、`Reactive`/`Ripple` 脉冲回收、`AudioViz` 对数分频、`ZoneDownsampler` 按 `LedPoint.Zone` + 线性光；独立版无源时隐藏 `SysTelemetry`。
* [ ] 按需推进未完工的 `HomeView` / `AboutView`（或视信息密度将“关于”并入“设置”精简为 3 页）。

### 阶段 4：独立版日用化与社区生态

* [ ] `Core` 抽 `ILightingDevice` / `ISoftwareLightingStream` 解耦 `Host`；落地 `devices.json` + `profiles/<model>.json` + `toplaprgb diag` HID 诊断 CLI。
* [ ] 独立版转为 `WinExe` + WinForms `NotifyIcon` 轻量托盘壳（静默自启、单实例 Mutex、完整状态持久化、休眠恢复、滚动日志与诊断导出）。
* [ ] 文档收口为 `FIX_ROADMAP.md` + `COMPATIBILITY_MATRIX.md` + `README.md` + `THIRD-PARTY-NOTICES.md`；CI 补 `Debug`、`net8.0` 与 `web/` 构建校验；审视并清理 `tools/ElevatedKill/`。

## 9. 未验证边界（需本地 Windows 环境核实）

* 当前沙箱为 Linux 环境，未执行 `dotnet build/test`（`net10.0-windows`/`net8.0-windows`）、`pnpm build` 与产物体积/内存实测。
* 以下项目必须由本地 Windows 真机 + 物理键盘验证：
  * `WmiAcpiKeyEventSource` `NextEvent` 超时抛出 `0x80043001` 的实机日志与双模式 Fn 亮度键表现（KI-01）。
  * `ScreenAmbientCapture`（GDI）/ `DxgiScreenSampleSource` 改造前后 GPU 3D 占用、HDR 桌面与切分辨率恢复（KI-10）。
  * 真实休眠/唤醒后 HID 句柄恢复与 `ReacquireHardwareAfterResume`（KI-05）。
  * 浏览器 DevTools 实测 `mask` 连续点击/拖拽保存（P0）、`localhost` 访问与 WS 断连重连。
  * MRT 中 `KeyboardRgb` 读取 `LegacyLightingGate.DisableLegacyKeyboardRendering` 的确切时机（B-01 前提）。
  * 4 区 / 1 区键盘真机行为（当前无 `ITongfangZoneSink` 实现）。