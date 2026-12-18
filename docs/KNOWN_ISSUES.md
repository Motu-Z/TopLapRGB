# 已知问题与后续规划

> **更新日期**：2026-12-18  
> **状态标记**：`Open`（待处理）· `WIP`（进行中）· `Fixed`（已修复）· `Blocked`（受阻 / 待真机验证）。  
> 本页只列当前仍有效的条目；完整根因代码定位、修复契约与四阶段排期见 [`MASTER_BLUEPRINT.md`](./MASTER_BLUEPRINT.md)。已解决问题记入 `CHANGELOG.md`。

## 已知问题（KI-01 ~ KI-16）

| ID | 状态 | 对应审查编号 | 现象与已核验根因 | 处理方向 |
| --- | --- | --- | --- | --- |
| KI-01 | Blocked | B-03 | 软件接管期间用亮度快捷键会退回固件接管。已落地配置驱动热键（默认 177/178、25% 档）；`WmiAcpiKeyEventSource.WaitNext` 已识别 `0x80043001` 超时并返回 0，不再触发指数退避丢键。 | 待双模式真机复验 Fn 亮度键（含 F6/F7 固件接管行为）。 |
| KI-02 | Fixed | B-01 | 关浏览器 1.5s 后停写并交还固件的 `FrameDemand` 耦合已修复（2026-12-18）：`FrameDemand` 现仅控制 WS 帧广播，硬件输出只跟随 RunMode/Idle/Suspend/故障；`LightingState` 默认 `ActiveSoftware` 原样暴露；状态落盘已改为异步合并写入。真机确认关浏览器后灯效持续稳定、无闪烁；默认 RunMode 定为软件接管（`ActiveSoftware`），无需策略改动。 | 已闭环。 |
| KI-03 | WIP | 蓝图 §6.2 | 已新增 `POST /api/firmware/preset`（调用 `TongfangKeyboard.SwitchPreset`，不可用/未知预设/持久化不支持返回明确错误码）并接入设置页固件预设下拉；契约测试通过。真机确认可切入固件模式，但不显示固件可用灯效、也不能修改。 | 补齐固件灯效浏览 / 切换 / 保存（TF-04）；真机复验预设写入与持久化。 |
| KI-04 | Open | — | 4zone / 1zone 键盘缺少 `ITongfangZoneSink` 实际实现。 | 按协议补齐区域写通道并真机验证。 |
| KI-05 | Blocked | B-12 | 真实系统休眠/唤醒未真机验证（本机已禁用睡眠与休眠，仅锁屏通过；唤醒后 HID 句柄恢复情况未知）；MRT `ReacquireHardwareAfterResume` 存在无锁竞态、漏传 `ec: new AcpiDriverEcReader()`，独立版缺失休眠恢复逻辑。 | 宿主生命周期统一加锁并补传 `ec:`；独立版阶段 4 补齐 `PowerModeChanged` 恢复，再做真机休眠实测。 |
| KI-06 | Fixed | 蓝图 §6.2 | `/api/state` 已增设 `capabilities`（音频/抓屏/遥测源与固件读/持久化可用性）；设置页显示各源状态，独立版缺少对应数据源时灯效列表自动隐藏不可用效果并提示。 | 已闭环；契约测试通过。
| KI-07 | Open | B-08, B-09 | 强杀进程自愈与租约闭环已落地，但仍有一处边界缺陷：① 已完成（2026-12-18）`HidChannel` 公开永久墓碑 `IsAbandoned`（`Open()` 早退）并在 `lock (_io)` 复用原生缓冲 / 事件 / `OVERLAPPED`，未回收 IRP 放弃所有权；② `TongfangDeviceLease` 的 `DeleteOnClose` 易引发 `STATUS_DELETE_PENDING` 竞态且循环透传完整超时。 | 剩余按 `B-09` 加固租约；若固件已被强杀拖成“未知 USB 设备”，软件无法恢复，仍需长按电源键 20~30s 断电泄放。 |
| KI-08 | Fixed | B-12 | 已修复（2026-12-18，真机验证通过）。根因不是旧流抢写：Windows `IOCTL_HID_GET_FEATURE` 对该键盘 9 字节 Feature 报告返回 `returned=8`（payload 长度，首字节 report ID 不回写），`HidChannel.FeatureIo` 既未清零输出缓冲区（残留首字节 `0x98`），又按 `returned < outLength` 判短读失败，导致握手在任意进程内都失败。已改 `HidChannel` 先清零输出缓冲、接受 `returned∈(0,outLength]` 并拷贝整块缓冲；MRT 探测前置旧流门控 true + 150ms 静默（失败恢复 false）保留。真机日志 `逐键 HID 固件 0x22`，`/api/state` `hwCap=PerKey`、`runMode=ActiveSoftware`、`firmware.supported=true`，WS 断开后无交还、硬件保持。 | 已闭环；注意既有 `TongfangHardwareTests` 在 `Keyboard==null` 时只断言 `FirmwareSupported=false`，会掩盖握手失败，后续可改为强制断言成功。 |
| KI-09 | Fixed | 前端 P0/P1 | 遮罩原生 `Set` 失联与 `importJson`/`resetDefaults` 多余 `suppressSave` 已修复；`Header` 现消费 `firmware.supported`/`hardwareAttached`/`hardwareFaulted`/`leaseWarning`/`sync`，区分虚拟预览、硬件在线与硬件故障；`/ws` 首字节 `0x01`/`0x02` 区分像素帧与 `state-dirty`/`hw-event` 事件，前端增量拉取状态并显示告警；设置页接入热键配置与固件预设。真机复验：`localhost` 打开正常，WS 断连重连不卡死，键位预览刷新正常。 | 已闭环；剩余交互问题见 KI-12 ~ KI-16。 |
| KI-10 | Fixed | B-02 | 默认创建点（Playground 与 MRT 宿主）已改用按需 `GdiScreenSampleSource`（96×54 缩略、9×4 区域均值、100ms 节流、无后台线程，2026-12-18）；`DxgiScreenSampleSource` 保留但不再默认创建，未开屏效无抓屏开销。真机确认 MRT GPU 3D 占用已降至 0.1%~2%（含屏幕同步灯效开启）。 | GPU 占用已闭环；屏幕同步灯效画质粗糙为 96×54 GDI 采样精度所限，改进归入 DXGI 高速通道（B-02：异步初始化、HDR 退避、`ACCESS_LOST` 重建）。 |
| KI-11 | Fixed | B-12 后续 | 已修复并真机验证（2026-12-18）：MRT 宿主挂载 TopLapRGB（逐键 HID 固件 0x22）后，`MechrevoService.SetLightEffect` 的键盘主题（`"Keyboard/"` 前缀）与 `KeyboardRgb.StartMode` 均在 `LegacyLightingGate.DisableLegacyKeyboardRendering` 为真时早退；前者静默返回 `true`，后者不建旧帧线程。复验日志（16:04 起）挂载后 `SetLightEffect(Keyboard/Ctrl`、`[hid-fx] start(mode=39)`、`SetEffectALL`/`nv_save:SAVE` 均为 0，`/api/state` 为 `runMode=ActiveSoftware`、`hwCap=PerKey`、`firmware.supported/canRead/canWritePersist=true`；非键盘灯区（`HidLightbar_Logo`）重放正常。 | 已闭环；遗留：`RestartMode` 的 `StopEffectInternal(false)` 前置停帧副作用仍在（早退发生在 `StartMode` 入口），归入后续仲裁器收口（B3）。 |
| KI-12 | Open | 前端 P1 | 真机：亮度快捷键改值后键位预览刷新，但右侧亮度条不回显新值——亮度值到前端状态的一路回显缺失。 | 定位亮度键事件到 `LightingState.brightness` 的同步链，补状态回显（与键位刷新共用一次状态拉取）。 |
| KI-13 | WIP | 前端 P1 | 真机：切换灯效后用户手调的参数丢失，需再次手改。根因 `store.svelte.ts:746` `applyEffectToSelected` 换效果时执行 `l.params = defaultParams(fx)`，并清空涂色与蒙版；`resetLayer`（`:793`）等路径同样重置。 | 已定取舍：按 `fxId` 在 store 内缓存各灯效上次调好的参数，切回时自动恢复；仅会话内缓存，不新增持久化。施工单见 `.tmp/PROMPT_PER_EFFECT_PARAM_CACHE-20261218.md`（不入库）。 |
| KI-14 | Open | 前端 / 电源 | 真机：电池模式下接上电源后不自动退出，仍停留在电池态。 | 核对 `powerEnv` 电源状态变更事件与前端订阅，接通电源时刷新电源环境并恢复对应灯效策略。 |
| KI-15 | Open | 体验优化 | 真机：无操作自动熄灯停下过于突兀；期望渐暗过渡 + 可选时长。非 bug，属体验需求。 | 在空闲熄灯路径引入渐暗过渡与可配置时长；与空闲交还策略（`persist=false`，待定）一并评估。 |
| KI-16 | Open | 前端 P1 | 真机：「混合与选区 → 分区 → 画布编辑遮罩」（键位预览模块的选区遮罩）可用，但「按键涂色」不可用，即使在静态灯效下也不生效。 | 定位键位预览模块涂色入口与 `LayerState.keyColors` / `static` 逐键样式链路，修复涂色写入与渲染。 |

## 审查新增重点条目索引

以下缺陷已在 [`MASTER_BLUEPRINT.md`](./MASTER_BLUEPRINT.md) §2–§4 完整记录，施工时一并收口：

* **B-04**（已修复 2026-12-18）：`RawInputKeyboard.cs` 缺 `WM_DESTROY -> PostQuitMessage(0)`，`Dispose()` 固定卡 1s 并泄漏线程；已补 `WM_DESTROY` 处理并加退出耗时单测。
* **B-05**（运行时部分已完成 2026-12-18）：`TopLapRgbRuntime` 已拆双锁零嵌套（`_gate` 纯内存态 / `_hwGate` 纯硬件启停与帧写入）、改按帧间隔动态等待并固定间隔累加对齐、空闲熄屏后降频至 250ms 轮询、`StateChanged` / `FrameRendered` / 日志回调移出锁外；已完成 `Channel<LightingState>` 异步合并落盘、`SequenceEqual` 帧脏检测与强制下发时机、WS 新客户端缓存首帧；剩余仅低频保活。
* **B-07 / B-08 / B-10**（已完成 2026-12-18）：`TongfangKeyboard` 暴露 `IsChannelAbandoned` 并在通道永久墓碑时拒绝一切写尝试；`TopLapRgbRuntime` 支持注入 `HardwareRecoverer`，写失败后按 2s→4s→8s→16s→30s 退避重建全新实例（最多 5 次，Playground 已接入重探测）；`HidChannel` 在 `lock (_io)` 复用原生缓冲 / 事件 / `OVERLAPPED`，每次 IO 前 `ResetEvent` 并清零 `OVERLAPPED`，`Unreclaimed` 时放弃所有权并保持墓碑；0x88 无效解析连续 3 次后进入 2s 起步、上限 30s 退避，窗口内无 HID IO。`WM_DEVICECHANGE` 热插拔即时触发列为后续项（当前依赖退避轮询重建）。
* **B-16 / B-17 / B-18**（已完成 2026-12-18）：`HidChannel` 探测受写保护接口先读写打开、失败回退 0 访问仅查元数据，修正 32 位 Unicode 详情结构体 `cbSize`，取消失败记录 Win32 错误码并保留 `Unreclaimed` 泄漏语义；MRT 宿主 `TopLapRgbHostService.InitializeAsync` 异步等待服务器启动（`Thread.Sleep(150)` 为旧灯效停流等待保留）；`ElevatedKill` 增加进程名白名单与参数校验；通用宿主接入约定见 [`HOST_INTEGRATION_GUIDE.md`](./HOST_INTEGRATION_GUIDE.md)。
* **B-06 / B-13 / B-14**：B-06、B-14 已修复（2026-12-18）；B-13 已全部完成（2026-12-18）：锁内 sync-over-async、`localhost` 放行、端口严格比较、`FixedTimeEquals`、`GET /` no-store、`/ws` 同源 Origin + `?token=` 校验（前端 `api.ts` 已配合）。
* **B-15**（低风险减负已完成 2026-12-18）：`TopLapRgbServer` 改用 `WebApplication.CreateSlimBuilder()`，保留 `UseWebSockets`、路由与静态资源端点，仍仅监听 `IPAddress.Loopback:0`；`StartAsync` 立即启动并提供 `Url` 的宿主契约未变，Kestrel 完全懒启动需单独评估 MRT/Playground 依赖，列为后续项。
* **B-11**（已完成 2026-12-18）：`LightEffect.RequiresAudio` 默认 `false`，仅 `AudioVizEffect` 为 `true`；`LightingEngine.AudioConsumersActive` 按可见图层统计音频消费；`TopLapRgbRuntime` 经 `IAudioCaptureControl` 启停音频采集，`WasapiLoopbackAudioSource` 支持暂停/恢复清缓冲与 3 秒低频默认设备变化重建。
* **B-19**：工程部分已修复（2026-12-18）——删除 `Playground.csproj` 重复 `FrameworkReference` 与重复 `wwwroot` 嵌入，资源仅在 `Host.dll` 嵌入一份；`Host` 反向引用 `Playground` 的依赖倒挂仍待后续收归。
* **布局/灯效**（已修复 2026-12-18）：`generic-ansi-102.json` 两行字母键 `label` 错位已修正（`id`/坐标不变）；`ScreenAmbientEffect` 改为浮点累计平滑；`ZoneDownsampler` 按 `LedPoint.Zone` 分桶并在线性光下平均；`Reactive`/`Ripple` 脉冲计数随过期递减并在释放/超时后归零；`AudioViz` 按 40Hz–16kHz 对数频段边界映射柱位。

## 后续规划（TF-01 ~ TF-09）

| ID | 状态 | 需求 | 说明 |
| --- | --- | --- | --- |
| TF-01 | WIP | 接管期间接管亮度与灯效快捷键 | 亮度键已接入（见 KI-01）；其余键位透传/开关待定 |
| TF-02 | Open | 应用级全局快捷键 | 不依赖控制台页面切换灯效/开关/暂停；需冲突检测 |
| TF-03 | Open | 扩展更多机型布局与驱动适配器 | 详见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md) |
| TF-04 | Open | 固件参数编辑器与写入界面 | 同 KI-03 |
| TF-05 | Open | 内嵌 WebView2 控制台 | 本体稳定后推进，替代拉起默认浏览器 |
| TF-06 | Open | 社区机型适配框架与诊断工具 | 落地 `devices.json` + `profiles/<model>.json` + `toplaprgb diag` |
| TF-07 | WIP | Playground 控制台补全与页面推进 | 当前仅控制台页完工，`HomeView`/`AboutView` 为待补完框架（可选将“关于”并入“设置”精简为 3 页） |
| TF-08 | Open | 独立版 `WinExe` 启动器与系统托盘 | 后端 P1 稳定后推进（静默自启、单实例、完整状态持久化、休眠恢复、滚动日志） |
| TF-09 | Open | 9 类核心原语收敛与长尾扩展口 | 从 20 个灯效类收敛至 9 类；小游戏/时钟/外接协议本轮不做，仅在 `EffectCatalog` 留 `ILightEffect` 注册口 |

## 真机验收与决策记录（2026-12-18）

本轮真机验收结论与产品取舍，作为后续施工与验收依据：

* **默认运行模式**：保持软件接管（`ActiveSoftware`），KI-02 的默认策略评估项关闭。
* **关浏览器后灯效**：持续稳定、无闪烁；`localhost` 访问与 WS 断连重连均正常。
* **亮度键接管**：改值生效，键位预览刷新；亮度条不回显列为 KI-12。
* **固件模式**：可切入，但当前不显示可用固件灯效、不可修改；从"空壳"升级为待建功能——后续需支持固件灯效的浏览 / 切换 / 保存。长期目标是把软件灯效写入固件持久化（社区已有实现，见参考项目）。
* **固件/空闲效果一致性**：空闲与固件当前效果一致，但与固件持久区写入值不同，经核验为设计如此（交还 `persist=false` 只让出当前控制权，不改持久配置）。是否改为一致**待定**，保持现状。
* **参考项目**：`Mechrevo-control-center-linux`（群友项目，已获授权，可按授权直接借鉴实现；实现语言为 Go，与本项目 C#/TS 不同，主要借鉴实现思路与机制）。Release 0.2.0-62 的 `SetEffect(..., save=true)` 固件色槽持久化、`PreviewWelcomeEffect` 临时预览后恢复、Fn+F4 / 物理键位映射 / 涟漪扫描码可借鉴。
* **屏幕同步灯效**：GPU 占用问题已解决（0.1%~2%），但 GDI 96×54 采样画质粗糙，后续按 B-02 DXGI 高速通道重做。
* **未验证项**：真实睡眠/唤醒（本机禁用，仅锁屏通过）、4 区 / 1 区键盘行为、F6/F7 固件接管（KI-01）、双模式 Fn 亮度键。
