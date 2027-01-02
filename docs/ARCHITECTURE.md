# 架构与调用流

本文记录当前的分层、启动与退出流程、帧循环和数据归属。

## 1. 分层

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

- `TopLapRgb.Core`：灯效渲染与通用契约（`ILightingDevice`、`IDeviceDriverEntry`、`INativeEffectDevice`、`IFirmwareController`、`FirmwarePreset`、`FirmwareEffectParams`、`IDeviceLeaseProvider`、`HardwareRecoveryResult`）。不依赖硬件、平台或 HTTP。
- `TopLapRgb.Platform.Windows`：RawInput 键盘、全局空闲、电源状态、按需启停的 WASAPI 回环与屏幕采样、系统电源通知、ACPI 热键监听；还有厂商无关的 Win32 HID 共享层（含跨进程单写者设备租约）与标准 HID LampArray 接入。屏幕采样按 `Auto`（WGC → DXGI → GDI）/ `WGC` / `DXGI` / `GDI` 偏好选择通道；当前 NativeAOT 构建未引入 Windows Runtime 投影，WGC 不可用时写日志并回退。
- `TopLapRgb.Drivers.*`：各厂商驱动，实现 `IDeviceDriverEntry` 与 `ILightingDevice`（逐帧渲染）或 `INativeEffectDevice`（原厂效果直控）。VID/PID、帧长、接口过滤、固件编解码和单写者租约留在各自驱动内，不进入 `Core` 与 `Host`。
- `TopLapRgb.Host`：只编排 `ILightingDevice` 与平台信号源，不引用 `Drivers.*`。`TopLapRgbRuntime` 持有帧循环、设备槽位与热插拔监听；`TopLapRgbServer` 是 HTTP/1.1 与 WebSocket 监听壳，可自建运行时（独立版）或挂载外部运行时按需启停，监听基于 `TcpListener` 和 `WebSocket.CreateFromStream`，不依赖 ASP.NET Core；前端资源从 `wwwroot/` 嵌入。
- `TopLapRgb.App`：独立托盘启动器，装配驱动条目和 `TopLapRgbServerOptions`。外部宿主使用同一套契约。产物为 NativeAOT 单文件。

## 2. 启动与退出

**启动顺序**

1. 解析参数和布局：`--layout` 优先，其次按本机 DMI 匹配 `devices/*.json`，再回退驱动默认布局和通用布局。
2. 创建电源、空闲、RawInput 监视器；音频与屏幕信号源按需启停。
3. 逐个调用 `IDeviceDriverEntry.TryOpen()` 探测并追加设备。按灯寻址的附属设备由 `KeyboardLayout.CreateLinearZones` 合成线性区域。
4. 读取 v2 状态文档，组装 `TopLapRgbServerOptions`。
5. 启动服务，端口按首选端口、上次端口、随机探测依次尝试，选定后记入状态。
6. 打开控制台与托盘。传 `--console` 时保留控制台；`--autostart` 登录自启时只驻留托盘，不打开控制台和浏览器。

**退出顺序**

先停服务与帧循环，由运行时交还固件；再兜底交还不在运行时内的设备；最后释放设备、租约和信号源。顺序不能反：先交还的话，运行中的帧循环会重新夺回设备。重复调用安全。

电源事件由系统原生通知监听：`Suspend` 直接熄灯（不交还固件），`Resume` 延迟恢复。

## 3. 帧循环

- 单循环每帧取一次音频与屏幕采样，再按设备槽位分发。每设备有独立硬件门和故障退避，按各自目标帧率调度（默认 15 FPS，受 `DeviceCapabilities.MaxFps` 可选上限约束）。
- 状态模型分两层：全局 `AppLifecycle` 只有 `Active` / `Idle`；单设备 `ControlSource` 为 `Software`（逐帧渲染）、`Firmware`（固件原生预设，仅固件能力设备可设）或 `Native`（`INativeEffectDevice` 原生直控）。引擎运行门控由槽位 `ControlSource` 与全局 `Lifecycle` 组合得出：全局手动 `Idle` 时所有可控设备直接熄灯（软件槽位写黑帧、原厂效果直控槽位下发 `Off`），忽略单设备超时覆写；固件槽位与其他设备互不影响；其他灯光即使主键盘切到 `Firmware` 仍按自身状态与原生效果工作（`linked` 时沿用主设备最近一次软件图层配色）。
- 帧内容没变就跳过写入。状态落盘走单消费者通道异步合并，帧循环不碰磁盘。
- 数据源空闲跳过：屏幕同步与音频律动在采样源版本号未变化且内部平滑 / 衰减稳定后不再请求连续渲染，新帧或音频能量到达时由运行时低频轮询立即唤醒。
- 静态场景降频：全部槽位可见层均为静态效果、无进行中渐变且无强制帧时，按 1 秒心跳渲染并只重投递硬件帧；状态、输入、帧需求与设备唤醒会立即打断保持。弱链路设备可在 `Core` 实现 `IFrameWritePolicy` 声明通道容差去重与全帧心跳周期（当前 RK 2.4G 为 4 / 4 秒，全黑帧始终精确下发）。
- 帧预算日志每 5 分钟输出一次：p95 / 平均 / 最大耗时、渲染均耗时、每帧分配字节数，并附带 GC 增量、实际帧率、静态省帧数、取帧延迟、平均写入耗时、写入失败、脏帧跳过与心跳次数。
- 自动超时按各设备有效策略（单设备覆写优先，否则继承全局）分别判定：`timeoutSeconds <= 0` 为从不；熄灯与省电共用 `idleFadeSeconds` 熄灯渐暗与 `wakeFadeSeconds` 唤醒渐亮。熄灯渐暗至全黑后进入 `Blackout`（软件槽位保持软件接管写黑帧，原生直控槽位下发 `Off`）；省电（`eco`）不熄灯，按 `idleEcoMaxFps` / `idleEcoBrightnessCap` / `idleEcoSpeedScale`（默认 8 FPS / 0.30 / 0.8）压低帧率、亮度与速度，唤醒后渐亮恢复。单设备覆写可单独指定超时、行为、熄灯渐暗 / 唤醒渐亮与省电三项上限（仅逐帧软件设备生效）。电池省电（`dcPolicy`）默认上限 8 FPS / 亮度 0.30 / 速度 0.8，可按 `dcMaxFps` / `dcBrightnessCap` / `dcSpeedScale` 细调；`globalSpeedScale`（默认 1，0.1–2.0）与电池省电速度上限取较小值。
- `INativeEffectDevice` 设备不逐帧渲染。状态应用、模式切换、接管、空闲和恢复时组合一次 `NativeEffectRequest`，经硬件门去重下发；写入失败进入既有恢复链。
- HID 到达由运行时持有的监听线程置标志，不依赖 HTTP 服务，按需启动恢复或发现任务。发现与恢复回调经同一设备访问门串行；新设备自动挂载并递增 `topologyEpoch`，广播 `devices-changed`。

## 4. 硬件安全

- 驱动侧保留有界 HID 超时、未回收资源保护与永久放弃墓碑；`HidChannel.Open()` 不得重置墓碑。
- 逐键 HID 进入软件流前记录模式快照；跨进程单写者租约按 `DeviceKey` 哈希派生。
- 启动只回读固件状态与交还基线，不写主键盘逐键通道；原厂效果直控的其他灯光按当前状态下发。交还后须以 `0x88` 回读校验已离开自定义帧码 `0x33`，失败重试一次；自定义帧码 `51` 不视为固件原生预设。
- 退出顺序见上一节，不可颠倒。
- 原厂效果直控的其他灯光设备（EC Logo、EC 灯带、EC 单区键盘、ITE 其他灯光）交还或退出时只停止软件流，不恢复进入前的寄存器快照，保持最后下发的效果。

## 5. 数据归属

- `LightingStateDocument` 由服务端保存，包含 `global` 与按设备的 `devices` 配置，原子落盘。`global` 持久化 `lifecycle`（`Active` / `Idle`）与策略开关，包括自动超时省电的 `idleEcoMaxFps` / `idleEcoBrightnessCap` / `idleEcoSpeedScale`，不再保存 `runMode` 与 `targetFps`；保留 `globalSpeedScale`、`syncCanvasAspect` 与电池省电细调 `dcMaxFps` / `dcBrightnessCap` / `dcSpeedScale`；`targetFps` 与 `controlSource` 下放各设备条目。读取旧版 v2 文件时，若 `global` 缺少 `lifecycle` 视为旧格式：`runMode: "Idle"` 迁移为 `Idle`，`runMode: "FirmwareNative"` 按设备实际能力迁移为 `controlSource`（固件键盘 `Firmware` / 原生其他灯光 `Native` / 其余 `Software`），`global.targetFps` 迁移为各设备 `targetFps`，回写统一新格式；设备条目可选 `idleOverride` 覆写全局自动空闲策略（`{ timeoutSeconds, behavior: Blackout | Eco, idleFadeSeconds?, wakeFadeSeconds?, idleEcoMaxFps?, idleEcoBrightnessCap?, idleEcoSpeedScale? }`，缺省或 `null` 跟随全局，`timeoutSeconds: 0` 表示从不，渐暗 / 渐亮与省电上限缺省继承全局）；旧状态里 `behavior: "None"` 迁移为超时 0，`HandBack` 迁移为 `Blackout`，全局 `idleBehavior` 字段忽略；全局手动 `Idle` 仍忽略覆写统一熄灯。完全无法解析的旧文件或坏节点仍回退默认 / 跳过该节点。
- `global.screen` 保存屏幕同步目标 `{ mode: fullscreen | window | roi, roi?, windowHandle?, windowTitle? }`：缺省或旧配置按全屏处理；`window` 无句柄时跟随前台活动窗口（有句柄时兼容指定窗口），ROI 为归一化 `0..1` 矩形并裁剪到显示范围内；窗口最小化、关闭或越界时输出黑帧并在恢复后继续采样。采样源以版本号标记变化，无后台线程的 GDI 由灯效低频轮询刷新，切换目标会立即递增版本并重新采样。
- 布局数据分三层随包分发：`layouts/templates/*.json` 为 `u` 单位基础模板，`layouts/*.json` 为引用模板的布局定义（可叠加 `overrides` 与驱动扩展字段），`devices/*.json` 为设备与 `profile` 映射。加载时按模板键位包围盒归一化为 `0..1` 坐标，规范见 [`LAYOUT_GUIDE.md`](./LAYOUT_GUIDE.md)。
- 键组（Key Groups / Zones）跨布局复用：`global.keyGroups` 持久化自定义键组 `{ id, name, keyIds }`，`keyIds` 存布局语义按键 `id` 而非索引；内置键组不落盘，由当前布局的 `zone` 动态衍生（`main` / `function` / `arrows` / `numpad`，缺失分区自动隐藏，`KeyGroupSet.Resolve` 跳过空分区并忽略不存在的按键 id）。读取和 `POST /api/state/global` 时经 `KeyGroupRules.Normalize` 校验：丢弃空名 / 空键组，按键 id 去重，重名追加 ` (2)`，非法或冲突 id 重新生成，上限 32 个；缺省 `keyGroups` 的旧状态视为空。运行期由 `LightingEngine` 解析 `KeyGroupSet` 并经 `LightEffect.AttachKeyGroups` 注入各图层特效，图层 `mask` 可直接引用键组解析出的索引。`static-zone` 新增 `groupColors` 参数（`id=#RRGGBB;id2=#RRGGBB`）按命名键组（含内置键组）上色，同名后者覆盖、非法 id 或颜色忽略；未配置时仍按旧 `palette` + 分区逻辑渲染。`reactive-zone` 的 `zone` 模式同样优先点亮自定义键组（多个重叠键组按先定义优先，按键只归属第一个包含它的组），未命中时回退内置 `zone`。前端旧版 `tlr.customZones` 索引型本地数据在服务端无键组时迁移为语义键组并清除旧存储。
- 每个设备槽位另存一份 `LightingState` 供引擎使用，并维护独立的 `SoftwareOutputDesired`（是否由软件逐帧输出）。设备亮度与全局主亮度合成；`syncMode: linked`（兼容别名 `follow`，归一化写入 `linked`）的从设备共享主设备图层（不含蒙版与亮度键颜色），主设备离线时回落自身图层。`enabled: false` 保持软件接管并提交全黑帧。
- 多设备联动画布仅键盘参与（其他灯光与 `INativeEffectDevice` 不进入空间画布）。主控键盘与至少一台 `linked` 键盘组成共享画布，各设备用 `coordRect { x, y, w, h }` 定位（缺省、非有限或 `w/h <= 0` 回落 `(0,0,1,1)`，坐标与尺寸归一化裁剪到 `0..16`）。取参与设备矩形并集 `[minX, minY] ~ [maxX, maxY]`，`spanX = maxX - minX`、`spanY = maxY - minY`，每个 LED 由本地归一化坐标映射为 `X' = (rect.x + led.x * rect.w - minX) / spanX`、`Y' = (rect.y + led.y * rect.h - minY) / spanY`，`Width/Height` 同比缩放；共享画布宽高比取 `primary.Layout.AspectRatio * (spanX / spanY) * (primaryRect.h / primaryRect.w)`。映射写入引擎预分配的 `LedPoint[]`，仅在配置变化时重算并按布局键触发图层重新附加，渲染热路径零额外分配；从设备图层由主控解析、各自引擎在共享映射坐标上采样，`wave` / `rainbow` / `flow` / `static-gradient` 等空间光效跨设备接缝连续。全部参与设备保持默认 `(0,0,1,1)`（或没有 `linked` 键盘）时清空映射，渲染与旧版完全一致；`independent` 设备始终按自身局部坐标渲染、不受共享画布影响。`zIndex` 仅决定画布预览的叠放顺序，不参与光效采样。
- `/api/state` 的能力字段另含 `screenWgcAvailable` / `screenWgcReason` / `screenDxgiAvailable` / `screenDxgiReason`；`GET /api/screen/windows` 按需枚举可见顶层窗口（过滤无标题、最小化与系统壳窗口）。
- `/api/state` 下发设备能力时，`EffectSupport.Resolve` 填充默认画布区域与默认名称，计算 `supportedEffects`，`effectParams` 只保留支持项，`brightnessSteps`、`nativeEffects` 与可选 `maxFps` 原样下发。默认名称优先取系统设备名，读不到时用设备形态泛名。

## 6. 前端与诊断

前端源码在 `web/`，构建输出到 `src/TopLapRgb.Host/wwwroot/`。接口包括 `GET /api/state`、`GET /api/screen/windows`、`POST /api/state/global`、`POST /api/devices/{key}/state`、`/api/trigger`、`/api/firmware/*`、`/api/calibration/*`、`/api/hotkeys`、`/api/startup`、`/api/logs/open`、`/api/version`，以及 `/ws`（`0x01` 像素帧头含 `devIdx` 与 `topologyEpoch`，`0x02` 事件含 `devices-changed` 与 `device-state`）。固件自定义槽位用 `FirmwarePreset.IsCustom` 标识，不写死协议预设 ID。`FirmwarePreset` 下发颜色行为、可改色、速度与方向能力，`FirmwareState.CurrentParams` 给出当前生效参数；前端按所选预设能力动态显隐控件，`POST /api/firmware/preset` 在 `presetId` / `persist` 之外可选传 `brightness`、`speed`、`direction`、`colors`（最多 7 色）。`POST /api/firmware/save` 在 `persist` / `deviceKey` 之外可选传 `keyColors`（按布局 LED 顺序逐键颜色数组，元素为十六进制字符串或 `{r,g,b}` 对象，数量必须与设备 LED 数一致，否则返回 400 `invalid_request` 且不写硬件）；不传时沿用当前软件帧快照，兼容旧调用。固件配置集中在设置 → 固件与预设：顶部展示连接、回读与写闪存状态，下方以卡片网格列出固件预设（常规预设展示预设名、配色、亮度 / 4 档速度 / 方向等静态摘要与「由键盘固件直接渲染，请以实灯为准」提示，不模拟硬件动画）；选中自定义槽位时复用键盘画布逐键涂色，并可临时预览或写入固件。设置 → 设备与联动在检测到至少 2 台非原生键盘时显示克制的多设备画布布局编辑器：以 `DeviceIcon` 缩略框展示各键盘及 `主控` / `跟随` / `独立` 状态，支持 Pointer Events 直接拖动（吸附网格与相邻设备边缘）及 `并排` / `叠放` / `重置` 快捷布局，拖动结束时立即写回 `coordRect` 并复用既有状态保存；单键盘时设置页与设备菜单均不渲染任何画布入口或提示，设备菜单中的画布行仅在 ≥2 台键盘时出现并跳转到设置。控制台保持纯软件工作台，键盘处于 `Firmware` 控制源时仅提示当前由固件直控，并提供恢复软件控制与前往固件设置的入口。

`tools/TopLapRgb.Diag` 输出厂商无关的设备枚举与候选驱动字段；具体厂商探测以可选挂件形式接入。

## 7. 测试边界

单元测试用假设备、假 HID 通道和假 EC 寄存器覆盖运行时生命周期、拓扑变化、原厂效果下发、失败隔离与驱动协议，不依赖真实硬件。真机用例用环境变量单独启用。

依赖隔离由 `.csproj` 引用图、编译器和 `ArchitectureGuardTests` 静态护栏保证。宿主接入方式见 [宿主接入约定](./HOST_INTEGRATION_GUIDE.md)。
