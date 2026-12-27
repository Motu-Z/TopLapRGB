# 更新日志

## [Unreleased]

## [0.3.2] - 2026-12-27

### 变更

- 宿主独立窗口记忆位置、尺寸与最大化状态，写入本地状态配置（退出/隐藏前保存）；启动时优先用启动参数贴近目标位置并在出窗后高频校正、命中即停，减弱打开时的位置闪动；还原按当前显示器工作区与 DPI 校正，最小尺寸 420 × 600 DIP（按 DPI 缩放），拒绝最小化坐标与非法尺寸，外接屏移除后自动回到可见工作区；前端 `#app` / `body` 同步 420px 最小宽度兜底

### 新增

- 控制台左上角改为内联设备切换器：只列出已适配设备，按键盘（每把单独一项，四区 / 单区键盘显示完整键盘轮廓并按分区或整盘着色，隐藏不支持的触发测试、选区遮罩与蒙版操作条）与「辅助灯光」合并视图（仅存在 Logo、灯条等非键盘设备时出现）分组，菜单底部预留「全部画布（跨设备 2D 联动）」位置
- 设置 → 设备下方新增默认折叠的「已检测但未适配」列表：列出未被驱动适配的外接 HID 键盘（排除鼠标、触控板等无关设备），显示名称与 VID:PID，并注明未适配、无法自动确认是否支持灯效
- 控制台新增「辅助灯光」合并视图：在同一界面用紧凑卡片排开所有非键盘附属灯，统一调节各自支持的跟随 / 独立、开关、亮度、灯效、配色与速度；卡片采用线条图标容器、顶部细色带与小色点表示当前颜色，不做实时发光渲染
- 附属灯跟随策略：先看颜色再看效果，主键盘为多色 / 彩虹 / 渐变且附属灯支持混色循环时一律下发一次原生混色循环效果（不论主效果是呼吸还是静态，由硬件自己流畅渲染）；双色模式下次色仅作暗部修饰的灯效（漩涡、波浪）按主色跟随，次色作为独立可见色参与的灯效才走混色循环；单色时才按效果直接同步（双方都支持的原生效果直接下发一次）；不支持混色时取主色（多色取饱和度最高的一色，不做平均）按动静类型下发原生效果（静态源→静态、动态源→呼吸，不使用固定七彩），仅在切换效果或配色变化时重发
- 四区 / 单区键盘在预览框按完整键盘轮廓绘制，并按分区或整盘同步着色

### 变更

- 重排控制台主舞台与响应式布局：宽屏主编辑区与属性栏双栏并保持属性栏吸顶；中屏属性栏落到主舞台下方后内部切换为两列均衡布局，附加区跨满收底；窄屏全部单列，切换器名称超长省略、弹出菜单不越界；辅助灯光卡片宽屏两列并限制最大宽度
- 设备默认名称在缺少 Windows 产品名时回退为简洁硬件标识（EC Logo、Keyboard、Lightbar、USB Logo、LANGTU Keyboard），不再使用泛化称呼或内部型号代号
- 移除已无实际差异的「跟随兼容方式」设置项及其配置字段，附属灯跟随统一按主色与动静类型映射原生效果
- 没有键盘、仅有附属灯时主舞台显示轻量空状态提示，辅助灯光视图照常可用
- 右侧属性栏移除默认折叠的设备重复面板与三按钮跟随横幅，多键盘跟随时仅在顶部保留一条轻量跟随提示
- 清理控制台与属性栏相关的重复样式、重复关键帧与不必要的 `!important`，收紧主区域留白

### 修复

- 跟随主控的辅助灯在多色 / 彩虹模式下只亮红灯且界面色点与真灯不一致：移除帧循环里的周期写入（曾导致 Logo 呈幻灯片式跳动并卡死帧循环），改为仅在状态变化时下发一次；多色跟随不再取平均色（易发灰），改为优先下发原生混色循环，不支持时取饱和度最高的一色，界面色点使用后端实际下发颜色；辅助灯卡片色带与色点在实际下发混色循环时显示彩虹渐变，不再固定显示单一颜色
- 暗色模式下提示条出现纯白底：提示条样式改用主题变量；切换跟随 / 独立与设备开关等常规操作不再弹出回执提示
- 高负载下键盘灯效细碎抖动与掉帧：帧循环改为独立线程配合高精度定时器按固定节拍调度，帧尾按实际完成时间计算下一帧等待；每台设备的写帧、进入软件流、空闲唤醒与周期回读迁移到独立输出线程，只发送最新帧，慢写或 HID 超时不再拖慢渲染节拍
- 高负载下帧循环排查增强：关闭进程级 Windows 能效节流（不限制执行速度、不忽略高精度定时器请求，不改 CPU 亲和性）；单帧间隔超过目标 2 倍时限频记录异常日志，注明是唤醒晚了、渲染/回调耗时高还是输出队列积压
- 退出后固件灯效接管失败：空闲熄灯状态退出时同样交还固件；交还失败时保留可重试状态并自动以兜底写入恢复固件灯效；退出交还流程串行执行，只在常规与兜底均失败时记录未确认

## [0.3.0] - 2026-12-26

### 新增

- 多设备支持与联动：可同时接入多台设备，支持设备别名、单独启停与亮度、主亮度统一调节，从设备跟随主设备共享灯效；外设插入后自动识别，无需重启
- 新设备适配（实验性支持）：标准 HID LampArray、狼途 LANGTU T98 外接键盘、同方 ITE 7001/7000 USB 灯带与 Logo、机械革命苍龙/耀世（X6 主板）EC Logo；辅助灯与 Logo 由原厂效果直控，支持静态、呼吸、彩虹等效果与 4 档亮度
- 逐键涂色独立为单独灯效，并新增命名涂色方案管理：可保存多套方案，支持应用、叠加、导入、导出与删除
- 按键涟漪新增「水波干涉」开关（默认关闭），十字/单行/单列扩散拆分为独立「射线」灯效
- 无操作熄灯渐暗、开灯渐亮过渡，空闲熄灯行为可选（熄灯或交还固件），待机省电模式
- 屏幕采样通道偏好（自动 / DXGI / GDI）、运行时日志级别设置；按设备上报的亮度键自动生成默认亮度热键绑定
- 顶栏快捷控制支持简略 / 详细 / 自定义显示模式与独立开关；设置页重组为 8 个分类

### 变更

- 内置灯效目录收敛与重做：统一速度、调色盘（3–7 色）与参数口径，新增云雾/矩阵流光、扫描扇形光束等样式，移除过时灯效与参数，校准动画节奏与观感
- 设备名称优先使用 Windows 读到的产品名；同方固件预设与辅助设备原厂效果按厂商名称显示
- 灯效面板按设备能力自动适配，单区/四区/Logo/灯带与原厂直控设备使用精简面板；帧率预设改为 15 / 24 / 30 / 自定义
- 独立版控制台窗口默认最大化打开；托盘全局亮度改为调节主亮度

### 修复

- 修正颜色输出 gamma 方向，解决部分颜色泛白；修复按键涟漪连按叠亮发白、波浪与漩涡周期跳变
- 修复音频律动闪烁被平滑拖慢、增益与响应不明显，以及火焰默认观感偏慢的问题
- 修复退出时灯效恢复不正确的问题
- 按 Intel NUC Software Studio 官方键位数据校准 `tongfang-gm5-ansi-85` 布局；修复键位校准补丁导出与自定义布局导入校验
- 修复 `devices.json` 布局匹配接口号缺省时漏匹配的问题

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
