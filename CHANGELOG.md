# 更新日志

## [未发布]

### 新增

- 按键涟漪新增「水波干涉」开关（默认关闭）：开启后各脉冲按带符号波幅叠加并保留线性相长/相消幅值（经 `Fx.Lit` 合成底色，源键高亮保留），扩散形状专注二维圆形/方形/菱形；十字/单行/单列拆分为独立射线灯效
- 原厂直控辅助设备（EC Logo、ITE 灯带/Logo）能力新增可选 `nativeEffects`（效果 ID → 厂商显示名）：灯效面板改为独立原厂效果卡片列表，参数面板仅显示该效果支持的颜色/预置色与速度及 4 档亮度，不再显示软件色模式、样式、叠层或遮罩控件；多设备同名时可用设置页别名区分
- 新增设备可用灯效列表 `supportedEffects`：由服务端按驱动白名单或 `Primary`、`ZoneCount` 折算，再与音频 / 屏幕 / 遥测可用性取交集；前端灯效面板按此过滤，`defaultCoordRect` 缺省回退 `{0,0,1,1}`、`defaultName` 缺省回退设备键
- 设备能力新增 `effectParams`（按灯效声明是否接受颜色 `rgb` / `preset` / `none` 与速度、亮度、方向支持）与 `brightnessSteps`（亮度档位数，`null` 为连续 0..1；辅助设备 4 档对应 0/25/50/75/100，0 为关闭），`/api/state` 仅下发给 `supportedEffects` 内的灯效
- 新增辅助设备原厂效果直控接口 `INativeEffectDevice`：运行时按设备首个可见层把灯效交给驱动以设备原厂效果执行（不逐帧渲染、不做多层/混合/蒙版），`enabled: false`、设备亮度或主亮度为 0 关闭，`linked` 继承主设备首层，空闲熄灯随主设备关闭，固件/交还模式不下发
- 机械革命苍龙/耀世（X6 主板）EC Logo 改为原厂效果直控：支持静态任意 RGB、呼吸 7 种预置色（按最近色匹配）与硬件彩虹，亮度 4 档；进入软件流先快照原状态，交还/休眠/退出恢复
- 新增同方 ITE 7001 / 7000 USB 辅助灯驱动（设备键 `hid:048D:7001:<UsagePage>:<Interface>:lightbar|:logo`、`hid:048D:7000:<UsagePage>:<Interface>:logo`）：灯带支持静态/呼吸/波浪/雨滴/七彩呼吸，字母形 Logo 另支持硬件彩虹，图标形 Logo 仅静态/呼吸，亮度 4 档；按 EC BIOS 项目码与能力字节识别灯带/Logo 形态，灯带与 Logo 共享通道串行写入；写入 `save=0`，交还/退出不写默认值；仅完成假 HID 单元测试，待真机验收
- 全局状态新增主亮度 `masterBrightness`（0–100，默认 100；设备实际亮度 = 设备亮度 × 主亮度）、主设备 `primaryDeviceKey`（缺省取首个键盘设备）与画布纵横比 `syncCanvasAspect`（默认 16:9）；全局热键亮度键与控制台亮度滑块统一调节主亮度
- 设备状态新增 `alias`、`enabled`（默认 `true`）与 `zIndex`；`enabled: false` 保持软件接管并写入全黑帧，不交还固件、不丢弃设备配置；设置页新增「启用设备」开关与「设备亮度」滑块
- 多设备联动落地 `linked`：从设备共享主设备的灯效、参数、混合、不透明度、可见性与亮度键，不共享蒙版与亮度键颜色；主设备离线或未设置时回落自身图层，修改主设备图层或切换主设备即时重应用。`syncMode` 支持 `canvas`，本版按独立设备渲染
- 新增标准 HID LampArray（Usage Page `0x0059`）设备支持：启动时自动枚举并按灯写入颜色，报告 ID / 长度与多灯槽位由设备报告描述符解析
- 新增狼途 LANGTU T98 RGB 外接键盘驱动（`1A2C:8FFF` 2.4G 接收器 / `1A2C:A047` 有线，`usage_page 0xFF02 / usage 0x02`）：自定义模式逐键 RGB 上传（每帧 6 块 × 18 键），支持软件流进入/交还、写入失败隔离与热插拔；协议来自社区逆向资料包，仅完成假 HID 单元测试，待真机验收
- 设置页新增「快捷选单」卡片：顶栏快捷控制支持简略 / 详细 / 自定义三种显示模式与 9 项独立开关，配置保存在本地；首页文案更新为面向笔记本、键盘与其他灯光设备的灯效控制台
- 辅助设备（Logo / 灯带）面板按 `effectParams` 与 `brightnessSteps` 过滤参数：未声明的效果显示全部参数，`color: none` 隐藏颜色、`speed: false` 隐藏速度、`direction: false` 隐藏方向，`color: preset` 时显示预设色点；设备亮度提供 4 档分段（0/25/50/75/100%），并提示仅首个可见层生效
- 控制台多设备时在标题旁提供设备下拉选择；辅助设备保留完整键盘画布与工具，灯效列表保留叠加层入口，应用预设按全部层写入（驱动侧仍仅消费首个可见层）
- 新增机械革命苍龙/耀世（X6 主板）Logo 灯支持（设备键 `ec:tongfang:mro57:logo`，独立设备与租约）：支持静态任意 RGB、呼吸 7 种预置色（按最近色匹配）与硬件彩虹，亮度 4 档，进入软件流先快照原状态、休眠/交还/退出时恢复；`TopLapRgb.Diag` 同步输出 `ec_logo` 只读状态
- 运行期热插拔：HID 到达后自动重枚举并挂载新设备（含标准 HID LampArray 与同方键盘），无需重启；新设备槽位递增 `topologyEpoch` 并广播 `devices-changed`，重复打开的健康设备直接释放，未连接槽位重新挂载不改变拓扑，首个真实设备接管虚拟画布占位槽
- 新增无操作熄灯渐暗过渡：全局状态新增 `idleFadeSeconds`（0–60 秒，默认 2 秒，`0` 为立即熄灯）；无操作达到熄灯时长后先按该时长线性渐暗至全黑，再进入空闲休眠/熄灯；快速控制与设置提供 关闭 / 2s / 5s / 自定义 档位
- 新增开灯渐亮过渡：全局状态新增 `wakeFadeSeconds`（0–60 秒，默认 2 秒，`0` 为关闭）；应用启动、空闲唤醒、切回软件输出、睡眠恢复与设备接管/重新启用时从暗线性渐亮至当前亮度（熄灯渐暗中途唤醒从当前亮度接续）；快速控制与设置提供 关闭 / 2s / 5s / 自定义 档位
- 运行模式「空闲」新增可配置行为：全局状态新增 `idleBehavior`（默认 `Blackout`，保持软件接管并写入全黑帧禁用灯效；可选 `HandBack` 交还固件）；设置页新增空闲模式切换，运行中切换立即生效，全局热键灯效开关遵循同一行为
- 无操作待机新增省电模式：全局状态新增 `idleAction`（`off` / `eco`）、`idleEcoMaxFps`（1–30，默认 12）、`idleEcoBrightnessCap`（0.05–1.0，默认 0.35）与 `idleEcoSpeedScale`（0.2–1.5，默认 0.5）；`eco` 时超时后保持画面，亮度在 `idleFadeSeconds` 内降至上限、帧率与动画速率立即降低，有输入后帧率与动画速率立即恢复、亮度按 `wakeFadeSeconds` 渐亮恢复
- 屏幕采样新增通道偏好 `screenBackendPref`（`Auto` / `DXGI` / `GDI`，默认 `Auto`）：支持运行时切换，`DXGI` 初始化失败自动回退 `GDI`，`/api/state` 的 `capabilities.screenBackend` 动态反映实际通道
- 新增运行时日志级别 `logLevel`（`debug` / `info` / `warn` / `error`，默认 `info`），覆盖运行时、服务端、托盘与状态落盘日志，修改即时生效
- `/api/state` 的 `capabilities` 新增 `acpiKeys`（平台/驱动已知的 ACPI 亮度键码，升序去重，未知时为空数组）；非空且热键配置无绑定时自动生成默认亮度绑定（第 1 个→亮度降低、第 2 个→亮度升高）

### 变更

- `reactive-key` / `reactive-zone` 的 `decaySpeed`（消退速度）上限由 `2.0x` 放宽至 `5.0x`（最快寿命约 0.18–0.2 秒）；`screen-ambient`（屏幕同步）移除 `saturation` 与 `minBrightness` 参数，`brightness` 范围放开为 `0~100%`，调至 0 时回落 `bgColor`
- 内置灯效目录与参数契约重构（P0–P3 后端）：灯效收敛为 3 静态 / 12 动态 / 5 交互 / 2 联动共 22 项 + `custom-paint`（单色/渐变/区块、流光、彩虹、射线、单键/区块触发等独立卡片；删除 `strobe`、`sys-telemetry`、旧 `aurora`/`color-cycle`/`reactive` 等旧入口）；`speed` 统一 `0.1~2.0x`（默认 `1.0`）、`paletteLoop` 默认 `bounce`、调色盘上限统一 7 色、`bgColor` 默认全透明并在合成输出硬件时转为纯黑熄灯；参数非法值回退 schema 默认值；电池省电默认 `DcMaxFps` 与待机省电默认 `IdleEcoMaxFps` 统一为 12 fps；未知灯效 ID 记录告警而非静默回落
- 设备默认名优先取 Windows 读到的 HID 产品名（`ProductString`），缺失时依次取系统 `FriendlyName` 与 `DeviceDesc`（过滤 `HID-compliant device`、`USB Input Device` 等无信息量系统泛称），均不可用时回落设备形态泛名（笔记本键盘 / 笔记本 Logo / 笔记本灯带 / 外置键盘 / `LampArray (N)`），不再拼接厂商名或硬编码机型名
- 同方键盘固件预设显示名按厂商原名校准为：单色 / 呼吸 / 波浪 / 单点 / 彩虹 / 涟漪 / 跑马 / 雨滴 / 极光 / 烟火 / 游戏 / 自定义（修正原码 6「火焰」实为涟漪、码 17「星空」实为烟火、码 5「同步闪烁」实为彩虹等错名；码 51 保持可选自定义帧预设身份与协议不变）；英文界面同步显示对应英文预设名。EC Logo 原厂效果显示名改为「单色 / 呼吸 / 混色」，ITE 灯带 / 字母 Logo 改为「单色 / 呼吸 / 波浪 / 涟漪 / 七彩跑马」、图标 Logo 为「单色 / 呼吸」，英文白名单效果 ID 不变
- 顶栏快捷控制保留「更多设置」入口；熄灯渐暗 / 开灯渐亮仅在启用无操作熄灯时显示
- 前端同步全局 `idleAction` / `idleEco*` / `screenBackendPref` / `logLevel` 与 `capabilities.acpiKeys`，修改其他设置时不再重置这些服务端字段
- 视觉与动效调整：放慢全局过渡节奏，切页与设置页签改为纯透明度淡入，首页 Logo 与轨道环入场更舒缓，调色盘色点放大，颜色输入 Alpha 并入数字输入框
- 调色盘圆形色盘放大至 32px（槽高 44px），补充悬停状态环、按下反馈与 MD3 阴影，保持单行不换行
- 独立版控制台独立窗口默认最大化打开：改为窗口出现后主动最大化（保留窗口边框与最小化 / 还原），不再依赖浏览器已有进程时会忽略的 `--start-maximized`；再次打开或托盘唤回已最大化窗口时保持最大化状态
- 设置页重组为 8 个分类（常规与启动 / 输出与电源 / 设备与联动 / 输入与热键 / 光源与采样 / 固件与预设 / 配置与诊断 / 关于）：新增主控切换、设备别名、跟随 / 独立联动、设备启停与 4 档亮度、全局快捷键录制、真实布局列表以及关于页开发者与开源致谢区块
- 控制台预览区新增灯带 16 段与 Logo 单区实时取帧预览、固件 / 空闲状态卡片与设备停用提示；Inspector 新增设备区、跟随主控横幅与只读态
- 同方设备租约名改为按规范 `DeviceKey` 哈希派生，不同设备互不阻塞，不再共用厂商级单实例名；租约同时支持 ITE 辅助灯规范键（`048D:7001` / `048D:7000`，可带 `:lightbar` / `:logo` 后缀）
- EC Logo 不再软件逐帧渲染单色满亮度，改由驱动按设备首个可见层切换原厂效果（静态 / 呼吸 / 硬件彩虹）并按亮度档调节；辅助设备统一按 `enabled`、设备亮度、首个可见层 `effect` 与 `params` 解释状态
- 设备能力模型改为扁平 `DeviceCapabilities`：`Primary` / `ZoneCount` / `FormFactor`（取代 `Role`）/ `IsBuiltIn` / `SupportsLayers` / `SupportsMask` / `DefaultCoordRect` / `DefaultName` / `SupportedEffects` 及校准、固件、空闲控制能力，`HwCapability` 新增 `None`；驱动入口可一次返回多个设备
- 状态文件升级为 `version: 2`（`global` / `devices` 结构）：启动时自动迁移旧版 `layoutId` / `state` / `hotkeys` 文档，状态与热键保存统一走临时文件原子替换
- 调色盘（多彩模式）最多支持颜色数由 8 下调为 7
- 热键默认配置不再写死 `177/178` 两项亮度键，改由能力上报的 ACPI 键码生成默认绑定；无能力上报时初始绑定为空
- 托盘全局亮度档位改为调节 `global.masterBrightness`（不再写设备亮度），运行模式菜单改走全局状态更新
- 多设备运行时：`GET /api/state` 改为返回全局与按设备状态（含 `topologyEpoch` 与设备列表），新增 `POST /api/state/global` 与 `POST /api/devices/{key}/state`（删除 `POST /api/state`）；`/api/firmware/*`、`/api/calibration/*` 接受 `deviceKey`；WebSocket 帧携带设备下标与拓扑 epoch，并新增 `devices-changed` / `device-state` 事件
- 布局 JSON 的 `mirrors` 支持一对多（`"5": 29` 或 `"5": [29, 53]`），`tongfang-gm5-ansi-85` 补齐 `ShiftL` 第 3 颗灯珠（槽位 `53`）
- 「设置 → 常规」的采样源显示改为读取后端实际后端（`DXGI` / `GDI` / `None`），不再固定显示 `DXGI / GDI`

### 修复

- ITE 原厂直控收到白名单外效果时不再静默变为静态单色，改为记录一次告警日志后安全回落单色
- 修复独立版退出时先交还固件、后停止帧循环导致退出灯效被重新夺回或恢复不正确的问题；退出清理改为先停服务（停帧循环并交还硬件）再兜底交还
- `devices.json` 布局匹配中缺省 `interface_number` 改为通配（此前默认按 `0` 处理导致指定接口号时漏匹配）
- 修正驱动出口 `LinearRgba.ToPwm()` 的 gamma 方向：此前误用 `Pow(c, 1/2.2)` 抵消了 sRGB→线性转换，把约等于原始 sRGB 的字节直接送给线性 PWM 背光，导致部分颜色泛白；改为直接线性光强量化（`c * 255`），前端预览与物理键盘颜色趋于一致
- 修复多项灯效观感缺陷：射线宽度滑块不生效与纵向拖尾断续缩水；流星半数轨道长期不亮、齐射波前错位及流星/雨滴拖尾末端亮度硬截断；彩虹旋转与静态渐变的跨度参数存在死区或零点跳变；音频柱状提前饱和与波浪静音微亮（静音回落至底色）；闪电调低并发上限当场截断正在闪烁的电弧、云闪改为随落雷位置衰减而非全键盘均亮；波浪柱状从顶部下垂与多彩色盘相位错位；同层重叠光点互相压暗改为线性光叠加；不透明度为 0% 的屏幕/音频图层不再触发抓屏或音频采集
- 按 Intel NUC Software Studio 官方 `KeyMapUS` / `GetKeySpan` 精确校准 `tongfang-gm5-ansi-85` 布局：补齐 10 项 `slot_overrides`（`Insert` 333、`ScrLk` 357、`CtrlR` 289、`Home` 377、`PgUp` 373、`PgDn` 369、`End` 365、`ShiftR` 317、`Up` 341、`Down` 337）与 `Enter` 镜像 345→321，修正导航键与右 Shift 错位；视觉键宽按官方 1u 比例重算，各键宽严格匹配官方 `GetKeySpan`
- 修复键位校准导出补丁丢失原布局 `mirrors`、包含未变更键位、已确认绑定键仍出现在 `unlit_keys` 的问题；补丁改为仅导出差异项，冲突检测只比较当前布局 `leds` 内实际按键
- 自定义布局导入返回具体校验原因，并区分完整布局 JSON 与 `slot_overrides` 补丁 JSON；校准界面补充 `Fn` 键由 EC 内部拦截、物理按下无事件属正常现象的说明
- 辅助设备（原厂效果直控）的预设色高亮改为按最近色匹配，与驱动行为一致
- 颜色选择器恢复 HEX 模式下的透明通道输入，并收窄透明通道输入框宽度
- 顶栏快捷控制面板在所有快捷项均被关闭时不再显示空面板
- 恢复辅助设备完整参数面板、控制台键盘画布与叠加层入口，移除紧凑预览条及对 `addOverlayLayer` / 预设应用的限制

## [0.2.6] - 2026-12-23

### 新增

- 键位校准支持选择内置布局或导入自定义布局 JSON，按布局 `(y, x)` 左上→右下逐键确认，记录槽位冲突、重复绑定与未亮键；确认结果可一键「应用到本机」（按设备键隔离写入 `%LOCALAPPDATA%\TopLapRgb\key-overrides\*.json`）立即生效，并支持一键「恢复默认映射」与导出布局 JSON 补丁
- 设置页「配置与诊断」将键位校准独立为卡片；诊断快照补齐应用版本、设备信息、服务端口与图层摘要，移除冗长浏览器标识
- `KeySlotFinder` 新增可选 `--layout <path>`，支持按布局 `(y, x)` 顺序或指定键名输出原始槽位探测结果

### 变更

- 键位校准弹窗精简文案与操作层级：外观检查仅保留「全部正常 / 单键验证 / 逐键校准」，键盘图可点击任意按键进行单键点亮验证，支持槽位步进与候选槽位输入
- 设置页配置备份操作改为「导入配置 / 导出配置」，诊断内容改为卡片内安静折叠查看
- 发布包改为 NativeAOT 单文件 `TopLapRGB.exe`，无需预装 .NET 运行时；不再提供框架依赖版（`fd`）
- 屏幕采样与音频采集改为按需启停：启动时仅轻量探测可用性，仅在软件输出模式且存在对应可见图层时创建采集资源，离开后延迟 20 秒释放
- 睡眠唤醒监听改用系统原生电源通知接口，托盘与 `--console` 模式统一覆盖，移除 `Microsoft.Win32.SystemEvents` 依赖
- 跨进程设备租约统一走标准 HID 键 `hid:048D:<PID>:FF03:<Interface>`，不再兼容旧版 MRT 租约名与旧格式恢复标记
- `KeySlotFinder` 取消默认的 `unknown-only` 模式，需显式指定 `--all`、`--verify` 或 `--layout`
- `TopLapRgb.Diag` 的 LampArray 采集补充副作用说明与超限告警，驱动探测分支改为按驱动挂件统一分派
- 独立窗口改回交由浏览器原生记忆位置与大小，移除独立浏览器数据目录及强制移位逻辑

### 修复

- 修正 `TongfangKeyMap` 的 `Enter` / `Backslash` 槽位（`Enter` 345、`Backslash` 349）并移除 349→345 镜像，避免物理 Backslash 键随 Enter 误亮；`KeySlotFinder` 与键位校准参考镜像集合同步为 `[29, 317]`
- 修复键位校准弹窗内容变长后顶部超出视口、右上角「退出」被顶部导航栏遮挡无法点击的问题；弹窗现限制在视口内，头部与底部操作栏固定，仅中间内容滚动

## [0.2.5] - 2026-12-23

### 新增

- 独立窗口模式会记住上次的窗口位置与大小，下次打开自动恢复；副屏移除后窗口自动回到可见区域

### 修复

- 修复关闭独立窗口后再次打开时未恢复上次窗口位置与大小的问题
- 修复画面静止一段时间后控制台连接意外断开的问题
- 修复长时间无操作时无法自动熄灯的问题
- 修复键盘断连后未能自动重连、退出时灯效未正确恢复的问题
- 修复全局热键偶发失效，以及托盘图标主题刷新与退出异常
- 修复默认配色循环选项非法导致的显示异常，并拦截异常参数造成的灯效渲染错误
- 修复退出时控制页面可能收不到通知就断连的问题，页面现在会提示程序已退出
- 修复权限不同的两个实例同时启动时，第二个实例可能卡住或无响应的问题
- 修复重复启动会误激活标题含程序名的其他网页窗口的问题

### 变更

- 屏幕采样改为优先使用 DXGI，初始化失败或首帧超时时自动回退 GDI；设置页采样方式文案同步更新

## [0.2.4] - 2026-12-22

### 新增

- 控制台新增交互式键位校准：分色自检、盲测扫槽、未亮键补报，并支持按键名或槽位号精确点亮验证，退出后自动恢复灯效
- `TopLapRgbServer` 新增 `/api/calibration/{start,step,export,stop}` 与 `cal_event` WebSocket 事件
- `KeySlotFinder` 新增 `--all` 全槽位扫描（默认仍为 `unknown-only`）与 `--verify <键名|offset>` 按指令点亮验证
- `TopLapRgb.Diag` 新增 `--save`：将报告保存到桌面
- `TopLapRgb.Diag` 新增 `bcd_device` 与只读 HID LampArray 描述采集（Feature Report 布局与多灯槽位数、阵列属性、只读 `AutonomousMode`、逐灯位置/用途/电平与汇总），不发送颜色或自主模式写入
- 两个诊断工具均采集 DMI 主板、系统型号与 BIOS 版本，并输出可直接提交 Issue 的 Markdown 报告
- 键位校准报告附机器可读 JSON 补丁段，便于直接应用实测槽位映射
- `devices.json` 的 `dmi_boards` 支持通配符匹配，同系列机型无需逐一登记主板型号

### 变更

- Windows 平台 ACPI 事件监听与音频环回采集改用 NativeAOT 兼容的源生成互操作，移除动态 WMI 与 NAudio 依赖
- `048D:600B` 键盘 HID 读写改为单线程串行：相同静态帧跳过重复下发；写入结果不确定时停止盲重试并等待回读对账；断连后关闭句柄并按 1s→2s→4s→10s 退避重开；空闲熄灯后回读校验、失败回滚；输入监听失效或设备数为 0 时暂停空闲熄灯并立即唤醒键盘
- 设备回读、电源边沿观察与对账策略移入驱动内部，宿主仅通过通用能力接口处理空闲熄灯与维护结果

### 修复

- 修正 WMI ACPI 事件监听：改用 CsWin32 生成的标准 COM 接口修正 `IWbemServices` vtable 错位，释放会话 COM 引用，修正 `WBEM_S_TIMEDOUT` 超时判断，并将 `CoInitializeSecurity` 移至首次 COM 调用前
- 修复键位校准期间触发空闲熄灯导致左侧两列熄灭、退出校准后灯效不自动恢复的问题
- 补齐 WASAPI 环回采集的接口空指针校验与启动失败处理，移除退出时第二段无超时线程等待
- 修正 `Enter` 与 `Backslash` 的键位映射，两个物理按键不再随相邻键误亮
- 调整按键涟漪默认环宽与起点高亮，避免 15 FPS 下跳键漏亮
- 修正按键识别：左右 Shift/Ctrl/Alt 与小键盘不再串键或失效，Pause 键状态正确复位

## [0.2.3] - 2026-12-22

### 新增

- 新增可选设置 `openInAppWindow`（默认 `true`）：打开控制台网页时优先以 Edge/Chrome `--app` 独立无地址栏小窗启动，未安装或启动失败时静默回退至系统默认浏览器
- 新增可选设置 `preferredPort`（默认 `0` 自动，允许 `0` 或 `1024–65535`）与 `lastUsedPort` 自动记忆：启动按 `preferredPort` > `lastUsedPort` > `18000–48000` 随机探测的顺序选端口；被占用或无权限时记录警告并自动回退，且仅更新 `lastUsedPort` 而不覆盖 `preferredPort`，实际端口与 `portFallback` 状态同步返回给前端
- 新增 Intel NUC X15（LAPKC71F，`048D:6006`）最小支持：`devices.json` 登记实验性条目，`TongfangKeyMap` 补入 `Menu` 槽位并修正右 Shift 镜像槽位（`Insert` / `ScrLk` / `CtrlR` 仍待真机逐槽确认）
- `devices.json` 的 `048D:600B` 条目补入机械革命苍龙与耀世系列部分主板型号（`MECHREVO CANGLONG Series-X6xR55xY`、`MECHREVO CANGLONG Series-X6FR55xx`、`MECHREVO YAOSHI Series-X6ARxxx`、`MECHREVO YAOSHI Series-X6AR55xY`），运行时按 DMI 自动匹配 `tongfang-ansi-101`
- 新增 Web 应用清单 `manifest.webmanifest`（Host 同步支持 `application/manifest+json` MIME），支持通过浏览器安装为独立窗口应用

### 变更

- 运行时启动按本机 DMI 主板标识从 `devices.json` 自动选择布局 profile（`--layout` 参数优先），发布包随附 `devices.json`
- 首页 Hero 文案变更为 TLR · V<版本> + 自由的笔记本灯光控制器 / Unbound lighting for laptops
- 控制台自定义帧率上限降至 60 FPS、电池省电模式最大帧率上限降至 30 FPS（前后端钳制同步）
- 设置页各行统一为「左侧标题/说明 + 右侧对齐控件」，数字输入统一为内嵌单位胶囊样式，颜色输入的 HEX 与 Alpha 行宽度对齐
- 补齐全站界面文案的中英文对照与灯效参数术语
- 音频采集依赖由 `NAudio` 元包改为仅引用 `NAudio.Wasapi`，不再携带 `NAudio.WinForms` / `Midi` / `Asio` / `WinMM` 等无关程序集；显式声明 `Microsoft.Win32.SystemEvents` 以保证电源状态监听不受影响
- `TopLapRgb.Host` 移除 `Microsoft.AspNetCore.App` 与 `Microsoft.Extensions.Hosting` 依赖，改为基于 `TcpListener(IPAddress.Loopback, port)` + `WebSocket.CreateFromStream` 的轻量 HTTP/1.1 + WebSocket 宿主，保留全部路由、JSON 契约、状态码、`X-Token` / `?token=` 常量时间校验与同端口 `Origin` 校验
- `KeyboardLayout`、`TongfangModeMarker` / `TongfangRestoreMarkerStore`、`LightingJson`、`HotkeyConfig`、`TopLapRgbServer` 全部迁移至 `System.Text.Json` Source Generator（`KeyboardLayoutJsonContext`、`TongfangJsonContext`、`HostJsonContext`），移除反射式匿名对象与默认选项序列化

### 修复

- 修复快捷控制面板滚动时裁切顶部选项的问题

## [0.2.2] - 2026-12-21

### 新增

- `devices.json` 为 `048D:600B` 补入可选 `dmi_boards` 字段（匹配 `MECHREVO CANGLONG Series-X6xR55xY`）。GM5 同模具存在单键（如 NUC X15）与四分区（如 Umi Pro 3）两种规格，四分区通道（`048D:CE00` / `FF12`）留待之后的更新，当前不登记该规格
- `RawInputKeyboard` 新增线程安全 `ClearPressed()` 方法，在 `TopLapRgbRuntime` 的 `ReleaseAll`、休眠/唤醒与硬件恢复路径调用，防止漏收 `RI_KEY_BREAK` 后按键永久卡死
- `TongfangKeyMap` 标注 `tongfang-gm5-ansi-85` 独有 4 键（`Insert`、`ScrLk`、`Menu`、`CtrlR`）TODO，待真机逐槽确认 `hid_offset` 后补齐

### 变更

- `TopLapRgb.App` 彻底移除 `System.Windows.Forms` 与 `System.Drawing` 依赖（去掉 `<UseWindowsForms>true</UseWindowsForms>`）：托盘改用隐藏顶层窗口（`RegisterClassExW` + `CreateWindowExW`）与 `Shell_NotifyIconW` / `RegisterWindowMessageW("TaskbarCreated")` / `WM_DPICHANGED` / `WM_SETTINGCHANGE` / `WM_DISPLAYCHANGE` / `WM_THEMECHANGED`，图标加载改用 `CreateIconFromResourceEx` 返回原生 `HICON`（支持 ICO/PNG 帧），`Program.cs` 改用 `SetProcessDpiAwarenessContext` 与标准 `GetMessageW` / `TranslateMessage` / `DispatchMessageW` 消息循环，退出通过 `PostMessageW` 投递回托盘线程并严格执行 `NIM_DELETE` / `DestroyIcon` / `DestroyWindow` / `UnregisterClassW` / `PostQuitMessage(0)` 清理
- `tools/` 可分发工具（`TopLapRgb.Diag` `1.0.0`、`KeySlotFinder` `0.1.0`）改为独立版本号并设置 `<VersionFromGit>false</VersionFromGit>`，不再继承主项目 Git tag；`.github/workflows/release.yml` 发布 `TopLapRgb.Diag` 时改用其自身 csproj 版本号命名压缩包
- `RippleEffect` 容量由 32 扩至 64，默认环宽由 `0.05` 放宽至 `0.06`（最小有效宽度保护 `0.02`），改为高斯软波前 + 略缓内侧余晖尾巴，并在 `age < 0.08s` 补充源按键短脉冲高亮
- `AudioVizEffect` 的 `beat` 样式改用预计算 256 项对数频段查找表消除每键 `BandAtLogPosition` 循环与 `MathF.Pow` 开销，并对 `dt` 限幅至 `[0, 0.25]`
- 周期性灯效（`ColorCycle`、`Wave`、`Vortex`、`Marquee`、`Breathing`、`Strobe`、`Aurora`、`Fire`）在 `double` 域做相位取模/折返后再转 `float`，避免长时运行精度退化

### 修复

- `RawInputKeyboard` 去重键由裸 `vk` 改为 `(vk, extended, makeCode)` 组合键，修复左右 Ctrl/Shift/Alt 及主副 Enter 重叠按压互吞的问题
- `TongfangProtocol.SupportedFirmwareVersions` 补入 `0x15`（`[0x12, 0x13, 0x14, 0x15, 0x16, 0x20, 0x22]`），恢复 12 个原厂预设
- 多个灯效 Render 补齐 `Math.Min(frame.Length, leds.Length)` 边界保护

## [0.2.1] - 2026-12-21

### 新增

- 调色盘上限扩至 8 色并内置七色原厂彩虹；控制台预设改为七色彩虹、落日撞色、鲜彩极光、翠绿金橙、冰火对比五套高饱和色板，预览条与色点样式统一
- 音频律动、闪电、涡旋补齐单色 / 双色 / 多彩三态，默认多彩开箱即见彩虹律动
- 闪电新增自然雷暴、纯净电弧、云闪三种样式与苍穹闪光参数；涡旋新增螺旋、雷达、同心环、风车四种样式与反向开关
- 屏幕取色优先尝试 DXGI，启动 1000ms 内无有效帧自动回退 GDI，并记录首帧均亮日志便于排查
- 新增 `KeySlotFinder` 工具：逐个点亮未映射 HID 槽位并记录缺失键位，便于适配新机型时补齐键映射

### 变更

- 频谱分析频段收窄至 55Hz–8kHz，改用指数分布与 bin 峰值 dB 补偿；音频律动增益默认 1.0
- 雨滴与流星轨道扩至 24 列，流星方向按主轴区分垂直 / 水平，避免 0° 与 90° 同向
- 音频律动 beat 样式按色彩模式轮换色板，涡旋样式枚举改用语义化 ID

### 修复

- 修复宽行布局（每行 21 键）下雨滴与流星同列重复命中的问题
- 修复 DXGI 抓帧连续失败无告警、首帧全黑无法定位后端的问题

## [0.2.0] - 2026-12-21

### 新增

- 键盘布局规范文档 `docs/LAYOUT_GUIDE.md`，新增 `generic-ansi-87`、`generic-ansi-104`、`tongfang-gm5-ansi-85` 布局并按规范重算 `tongfang-ansi-101`，默认回退布局改为 `generic-ansi-104`
- 布局分区名统一为 `main` / `function` / `arrows` / `numpad`，控制台按语言显示对应中英文名称
- 布局离线预览与校验工具 `tools/LayoutPreview.html`
- 跑马灯边框样式按几何外框与遮挡关系构建环序，支持方向键下凸并随布局切换重新计算

### 变更

- `TopLapRgbServer` 与 `TopLapRgbServerOptions` 公开签名调整：硬件改由 `ILightingDevice` 注入（`Device` / `HardwareRecoverer` / `InterfacePathFilter`），外部宿主需适配新签名
- 灯效与合成管线改用预乘线性光（`LinearRgba`）：`ILightingDevice.SubmitFrame` / `SaveStaticFrame` 改为接收线性光帧，由驱动出口做一次 Linear→PWM 量化，Web 预览出口做一次 Linear→sRGB 编码
- 底色统一为带 Alpha 的单一 `bgColor` 参数（`#RRGGBBAA`），移除 `bgEnabled`；静态逐键涂色未涂色键与无事件键默认透明不发光
- 衰减曲线统一为平滑 / 线性 / 指数 / 急促四档并保持总时长一致；波形曲线新增心跳（原「缓入缓出」误标修正）与解析导数；扩散形状补齐菱形 / 方形，涟漪 / 按键扩散 / 涡旋按键盘物理长宽比计算距离
- 灯效枚举参数改为英文 canonical ID，控制台按界面语言映射中英文显示名
- `/api/state` 补充 `device` 字段（驱动、设备键值与当前布局），设置页「关于」显示实际设备信息而非固定机型
- `/ws` 发送与关闭增加连接取消令牌与超时保护

### 修复

- 固件自定义画面预设改由 `isCustom` 标记识别，不再显示固定协议 ID
- 修复方波扫描丢方向感、透明边缘合成出黑边/发灰以及 `bgColor` 半透明无法透出下层图层的问题

## [0.1.0] - 2026-12-20

### 新增

- 独立版启动器 `TopLapRGB.exe`，无控制台窗口、托盘常驻，默认用系统浏览器打开控制台（支持 `--no-browser`）
- 托盘左键打开控制台，右键提供全局亮度（0% / 25% / 50% / 75% / 100%）、运行模式（软件 / 固件 / 空闲）与退出，图标与菜单随任务栏明暗切换
- 运行日志写入 `%LOCALAPPDATA%\TopLapRgb\toplaprgb.log`（超过 1 MiB 自动轮转保留一份 `.1`），支持 `--console` 调试输出
- 控制台分为首页、控制台、设置三页，支持自定义下拉与颜色控件、预设导入导出（含版本校验与损坏回退）及诊断快照预览
- 内置多种键盘灯效，支持波形曲线、扩散形状、衰减曲线、暗部亮度与单色 / 双色 / 多色模式，切换灯效时保留各自参数
- 支持逐键涂色会话式编辑，以及将当前画面写入固件（可选保存至闪存）
- 支持亮度热键（默认 ACPI 177 / 178 按 25% 步进）、应用级全局快捷键与 `--console --watch-acpi` 键码采集模式
- 屏幕取色按需走 GDI 采样；音频律动仅在有可见图层时采集，并跟随默认播放设备切换
- 本地服务仅监听 `127.0.0.1` 临时端口，提供同源校验、令牌恒定时间比对与请求体限制
- 支持目标键盘热插拔自动恢复、写入失败退避重连与睡眠唤醒交还 / 恢复
- 独立只读诊断工具 `TopLapRgb.Diag`，支持 `--json` 输出设备枚举与探针信息，单独打包发布
- 外部宿主接入协议与文档（`docs/HOST_INTEGRATION_GUIDE.md`）

### 范围

- 仅支持 Windows x64，当前硬件已验证范围为同方 101 键逐键 HID 机型（VID:PID `048D:600B`）
