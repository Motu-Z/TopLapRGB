# TopLapRGB 单键 RGB 灯效与参数契约规范

> **文档定位**：本文档是 **TopLapRGB** 内置灯效的**唯一设计与参数契约基准**，用于约束后续后端（`TopLapRgb.Core` / `Host`）与前端（`web/`）实现。
>
> **执行铁律**：本文档用于**守住边界与防止跑题**，而不是扼杀表现力与创造力。
>
> * 在不越界、不制造死参数、不破坏差异化定位的前提下，鼓励前后端在视觉质感、曲线细节、插值算法与动效表现上发挥创造力；
> * 标明「禁止 / 已删除」的坏设计与参数**禁止回加**；
> * 新增用户可见参数或改变契约口径时，须先更新本文档。

## 1. 全局硬性约束

### 1.1 产品定位与设备边界

* **唯一基准**：以 **单键 RGB（per-key）键盘** 为设计与验收基准。
* **两套并行、共用底层（差异化实现）**：非 per-key 设备（单区 / 四区 / Logo / 灯带 / 原厂直控）**不再与高自定义键盘混合**：
  * **共用底层**：复用 `LightingEngine` 渲染管线、`ZoneDownsampler`、驱动接口与颜色/帧率基础能力。
  * **差异化表现层**：
    * **单区 / 四区键盘**：走独立的精简灯效列表与 UI 面板（不混入 per-key 图层栈、逐键涂色与选区遮罩），仅开放无需单键几何坐标的基础灯效（`static-solid`、`static-gradient`、`breathing`、`rainbow`、`flow`、`wave`、`screen-ambient`、`audio-viz`），并**隐藏**依赖二维坐标的子样式（如 `flow` 的 `wisp`、`wave` 的 `bars`/`cliff`、`rainbow` 的 `rotate`/`expand`）及坐标参数（扩散半径、扇叶、水波干涉、射线等）。
    * **Logo / 灯带 / 原厂直控设备**：走独立极简面板（仅暴露硬件真实支持的颜色 / 亮度 / 速度 / 原厂模式），不进入 per-key 图层栈与复杂参数区。

### 1.2 帧率与功耗规范

| 项目 | 锁定值 | 约束说明 |
| --- | --- | --- |
| 默认目标帧率 `TargetFps` | **`15 fps`** | 开箱默认值 |
| 前端预设按钮 `FPS_PRESETS` | **`15 / 24 / 30 / 自定义`** | 简略与详细菜单口径统一，**不直接显示 `60` 按钮** |
| 自定义帧率范围 | **`1 ~ 60 fps`** | `60` 仅作为滑块与后端 `Clamp` 上限 |
| 电池省电默认 `DcMaxFps` | **`12 fps`** | 可调范围 `1 ~ 30` |
| 待机节能默认 `IdleEcoMaxFps` | **`12 fps`** | 可调范围 `1 ~ 30` |
| 时间基准 | **真实 `dt`（秒）** | 切换 `12 / 15 / 24 / 30 / 60` 只变流畅度，**不变快慢** |

### 1.3 色彩、底色与调色盘规范

* **调色盘上限**：全局唯一常量 `Fx.MaxPaletteColors = 7`（后端内部数组与前端 UI 统一为 `7`，禁止混用 `7/8`）。
* **色彩模式 `colorMode`**：统一枚举 `single`（单色）/ `dual`（双色）/ `multi`（多彩，最多 7 色）。
  * 仅在 `colorMode = single` 或 `dual` 时显示 `color`；
  * 仅在 `colorMode = dual` 时显示 `color2`；
  * 仅在 `colorMode = multi` 时显示 `palette` 与 `paletteLoop`（`loop` 首尾循环 / `bounce` 折返平滑）；
  * 凡支持 `multi` 的灯效，**必须**实现并读取 `paletteLoop`；
  * **`rainbow` 独立色彩来源 `colorSource`**：使用独立枚举 `hsv`（经典 HSV 光谱）/ `palette`（自定义 2–7 色盘），默认 `hsv`；仅在 `colorSource = palette` 时显示 `palette` 与 `paletteLoop`。
* **底色与暗部合成（图层透明 vs 硬件熄灯）**：
  * **图层内 `bgColor` 默认不铺底色（全透明 `#00000000`）**：单图层自身未点亮区域保持透明，叠在其他图层上方时不会遮挡下层；
  * **最底层合成后清屏/输出语义**：在 `LightingEngine` 合成全部可见图层之前，累积缓冲清零（无光）；合成完毕输出至物理键盘时，**未被任何图层点亮（透明）的键位统一按不透明纯黑 `#000000`（熄灯）输出**，避免透明 Alpha 行为依赖宿主实现；
  * 统一走 **线性光 + `bgColor.A` 合成模型**，禁止前景硬写 `A = 255` 覆盖底色；
  * `Add` / `Screen` / `Multiply` 在透明底叠加时必须正确输出合成 Alpha；
  * 凡有明暗起伏的灯效，暗部下限统一由 `minBright` 控制，**禁止硬编码暗部地板**（如 `0.28f`）。

### 1.4 坐标系与空间尺度规范

* **坐标约定**：`Y = 0` 为键盘顶部，`Y = 1` 为底部（火焰必须自底向上燃，火星向上飘）。
* **键宽尺度**：所有扩散半径、光环宽度、扫光宽度、拖尾长度以 **键距（`keyUnit`，约 104 键宽度的 `1/22`）** 为语义单位定义滑块与默认值，并结合 `ctx.Aspect` 修正横向拉伸，避免圆形变扁或半径缩成半个键。
* **相位与调制分离**：公共层必须区分「单调周期相位（`0 → 1`）」与「往返调制包络（`0 → 1 → 0`）」。
* **方向与反转解耦**：有 360° `direction` 的样式才暴露 `direction`；仅在无 `direction` 或确实需要反向播放的样式下暴露 `reverse`。

### 1.5 参数区与兼容性铁律

* **渐进式披露**：每张灯效卡片的参数严格分两层：
  * **常用区（默认展开）**：3–5 个肉眼立竿见影的核心参数；
  * **进阶区（默认折叠）**：微调参数（底色、谷底亮度、宽度/半径、拖尾、占空比、平滑/衰减、中心点等）。
* **零死参数**：声明的参数必须被真实消费并产生可见变化；当前样式不生效的参数**必须配 `visibleWhen` 隐藏**，不得灰置占位。
* **非法值回退**：`GetEnum` / `GetFloat` 遇非法值回退到 schema 的 `Default`（禁止静默返 `0`）；`FromHex` 不静默返黑；未知灯效 ID 输出告警而非静默回落。
* **无向后兼容包袱**：当前允许直接重命名、合并或删除冗余参数与旧灯效 ID。

### 1.6 前端统一参数单位与默认值基准

> **口径分离原则**：后端各灯效算法内部**可以使用不同的数学系数与私有缩放**，但**映射到前端契约层时，同类参数必须统一量纲、显示格式与默认值**，避免同一概念在不同灯效里一会儿 `0~1`、一会儿 `0~100`、默认值五花八门。

| 参数语义 | 前端统一单位 / 范围 / 步进 | 前端统一默认值 | 说明 |
| --- | --- | --- | --- |
| 速率 `speed` | **倍率 `0.1 ~ 2.0x`（步进 `0.1x`）** | **`1.0x`** | 唯一口径（后端自行映射到各灯效的 Hz / 周期秒数） |
| 亮度 / 谷底亮度 `brightness` / `minBright` | `0 ~ 100%`（步进 `1%`） | `brightness: 100%` / `minBright: 0%` | 禁止不同灯效有的用 `0~1` 有的用 `0~255` |
| 方向 `direction` | `0 ~ 360°`（整数，步进 `1°`） | **`0°`（从左向右）** | 涉及垂直下落的灯效（如 `rain`）用独立倾角 `angle: -30° ~ +30°`，默认 `0°`；`audio-viz` 柱状/镜像方向例外，默认 `90°` |
| 密度 `density` | `0 ~ 100%`（步进 `5%`） | **`50%`** | 后端按灯效特征换算真实轨道/粒子数 |
| 空间宽度 / 半径 / 拖尾 `width` / `radius` / `trail` | **`keyUnit`（键距，`0.5 ~ 8.0`，步进 `0.1`）** | 扩散 **`2.0`**、爆发 **`3.0`**、拖尾 **`3.0`** | 禁止暴露无物理意义的归一化小数（如 `0.07`） |
| 时间 / 保持 / 余晖 `fade` / `holdTime` | **`s`（秒，步进 `0.1s`）** | **`0.5s` \~ `2.0s`**（按语义） | 直观可读 |
| 色彩模式 `colorMode` | `single / dual / multi` | **`single`**（特殊灯效除外） | `wave`/`vortex`/`lightning` 默认 `dual`；`flow` 与 `audio-viz` 默认 `multi`；`fire` 固定焰色盘；`heatmap` 固定冷→暖色阶 |
| 色彩来源 `colorSource`（仅 `rainbow`） | `hsv / palette` | **`hsv`** | `palette` 时展开 2–7 色调色盘与 `paletteLoop` |
| 底色 `bgColor` | RGBA Hex（含透明度） | **`#00000000`（全透明）** | 默认不铺底色，不遮挡下层；合成后空键按 `#000000` 熄灯输出 |
| 调色盘循环 `paletteLoop` | `loop / bounce` | **`bounce`（折返平滑）** | 与现有源码默认一致，仅 `colorMode = multi` 或 `colorSource = palette` 显示 |
| 中心点 `centerX` / `centerY` | `0 ~ 100%`（步进 `1%`） | **`50% / 50%`** | 键盘几何中心 |

**显式命名/单位例外清单（允许偏离上表）**：

* **`marquee.trail`**：跑马为离散键格推进，拖尾单位为 **格数**（`1 ~ 12`，步进 `1`，默认 `3`），而非 `keyUnit`。
* **`fire.intensity`**：火焰以 **烈度**（`10 ~ 100%`，步进 `5%`，默认 `80%`）合并控制火势与动态速度，不单独暴露 `speed`。
* **`reactive-key.decaySpeed` / `reactive-zone.decaySpeed`**：交互触发类以 **消退速度**（`0.1 ~ 5.0x`，步进 `0.1x`，默认 `1.0x`，上限放宽以支持极快消退）替代 `speed` 语义。

#### 扩展参数默认值附表（闭合 R-4）

| 参数键 | 适用灯效 | 前端单位 / 范围 | 步进 | 默认值 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `spread` | `static-gradient` / `rainbow` | `0 ~ 100%` | `5%` | `35%` | 渐变/彩虹色相跨度（对应源码 `0 ~ 1`） |
| `scale` | `flow` | `0.2 ~ 3.0` | `0.05` | `1.0` | 有机纹理/气丝密度 |
| `saturation` | `rainbow` | `10 ~ 100%` | `5%` | `100%` | 仅 `colorSource = hsv` `[V]` |
| `duty` | `breathing` | `5 ~ 95%` | `5%` | `50%` | 占空比，仅 `style = pulse` `[V]` |
| `bands` | `wave` | `1 ~ 6`（整数） | `1` | `2` | 光带数量（替代原 `wavelength` 归一化系数） |
| `arms` | `vortex` | `1 ~ 4`（整数） | `1` | `2` | 扇叶数，仅 `spiral` / `pinwheel` `[V]` |
| `twist` | `vortex` | `0.1 ~ 2.0` | `0.05` | `0.5` | 螺旋扭曲度，仅 `spiral` `[V]` |
| `angle` | `rain` | `-30° ~ +30°` | `1°` | `0°` | 雨滴微斜倾角 |
| `sparks` | `fire` | `0 ~ 100%` | `5%` | `50%` | 火星粒子密度 |
| `bolts` | `lightning` | `1 ~ 4`（整数） | `1` | `2` | 并发电弧上限（源码键名 `concurrent`） |
| `skyFlash` | `lightning` | `0 ~ 100%` | `5%` | `60%` | 苍穹闪光强度，`0%` 即纯净电弧 |
| `sensitivity` | `heatmap` | `5 ~ 100%` | `5%` | `30%` | 单次按键升温灵敏度 |
| `coolRate` | `heatmap` | `0.5 ~ 30s` | `0.5s` | `8.0s` | 冷却回落时长（对应源码 `decayTime`） |
| `holdTime` | `heatmap` | `0 ~ 10s` | `0.5s` | `1.0s` | 最低温保持时长 |
| `gain` | `audio-viz` | `0.1 ~ 3.0x` | `0.1x` | `1.0x` | 音频输入增益 |
| `noiseFloor` | `audio-viz` | `0 ~ 50%` | `1%` | `5%` | 噪声门限（对应源码 `0 ~ 0.5`） |
| `attack` | `audio-viz` | `0.05 ~ 1.0s` | `0.05s` | `0.1s` | 上升响应时间（与 `gain` 解耦） |
| `release` | `audio-viz` | `0.1 ~ 2.0s` | `0.05s` | `0.4s` | 回落/节拍衰减时间（与 `gain` 解耦） |
| `smoothing` | `screen-ambient` | `0 ~ 95%` | `5%` | `50%` | 帧间颜色平滑系数 |

## 2. 最终 5 大类与二级卡片总览

| 一级大类 | 二级卡片 | 数量 |
| --- | --- | --- |
| **静态** | 单色 · 渐变 · 区块 | 3 |
| **动态** | 呼吸 · 彩虹 · 流光 · 波浪 · 漩涡 · 扫描 · 跑马 · 流星 · 滴雨 · 繁星 · 火焰 · 闪电 | 12 |
| **交互** | 单键 · 区块 · 涟漪 · 射线 · 热量 | 5 |
| **联动** | 音频律动 · 屏幕同步 | 2 |
| **自定义** | 逐键涂色等（**无默认值**；支持保存多套与导入导出，走设置内的路径即可；预留自定义动态 / 时间轴 / 关键帧 / 共享预设） | 0+ |

*注：原「系统状态 `sys-telemetry`」从灯效列表中移除，升级为独立「系统状态规则 + 快捷键速览」模块（见第 4 节）。*

## 3. 全量灯效参数契约矩阵

> **标记说明**：`[V]` = 必须绑定 `visibleWhen`；颜色控件联动简写说明：`color`/`color2`/`palette [V]` = `single`/`dual` 显示 `color`，`dual` 显示 `color2`，`multi` 显示 `palette`（及 `paletteLoop`）；所有滑块默认值均遵守第 1.6 节统一口径及附表，并在 **15 fps、75%–104% 键盘** 下开箱可辨认标志性动态。

### 3.1 静态类

| 卡片名称（建议 ID） | 常用区（默认展开） | 进阶区（默认折叠） | 视觉定位与明确禁止 |
| --- | --- | --- | --- |
| **单色** `static-solid` | `color`（主色） | — | 禁止再混入 `KeyColors` 覆盖 |
| **渐变** `static-gradient` | `palette`（2–7 色）、`direction`（0–360°） | `spread`（渐变跨度）、`paletteLoop` | 禁止与单色/区块共用杂揉 `style` |
| **区块** `static-zone` | 分区色配置（内置分区 + 自定义分区；**调色盘最多 7 色**）、`bgColor` | 用户自定义分区管理（**自定义分区上限 9 个**） | **内置分区**固定 4 个且不可删：`主键区`（`main`）、`功能区`（`function`）、`方向键`（`arrows`）、`小键盘`（`numpad`，87/85 键小布局自动隐藏）。**自定义分区**可新建/改名/删除（最多 9 个，超出时引导改用「逐键涂色」），与内置分区同卡并存但视觉标签分层。禁止在此处混合「逐键涂色」UI |

### 3.2 动态类

| 卡片名称（建议 ID） | 常用区（默认展开） | 进阶区（默认折叠） | 视觉定位、差异边界与明确禁止 |
| --- | --- | --- | --- |
| **呼吸** `breathing` | `style`（`sync` 同步 / `stagger` 交错 / `pulse` 随机）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed` | `minBright`、`bgColor`、`duty`（仅 `pulse` `[V]`）、`paletteLoop` `[V]` | **已删除独立 `strobe` 灯效**；删除无明显区分的 `waveform`；原「奇偶交替」改名「交错」；`dual` 必须为**随呼吸在双色间交替**，禁止做左右静态渐变 |
| **彩虹** `rainbow` | `style`（`sync` 同步 / `linear` 线性 / `rotate` 旋转 / `expand` 扩散）、`colorSource`（`hsv` 经典光谱 / `palette` 自定义色盘，默认 `hsv`）、`palette`（仅 `palette` `[V]`）、`speed`、`direction`（仅 `linear` `[V]`）/ `reverse`（非 `linear` `[V]`） | `spread`（非 `sync` `[V]`）、`saturation`（仅 `hsv` `[V]`）、`brightness`、`paletteLoop`（仅 `palette` `[V]`） | **满亮色相主导**（区别于波浪的明暗起伏与流光的有机飘荡）；`expand` 为无暗槽的连续色环铺开；禁止在 `linear` 下同时暴露 `direction` 与 `reverse`；`rotate` 必须使用真实 `atan2` 角度旋转 |
| **流光** `flow` | `style`（`cloud` 云雾 / `drift` 游走 / `wisp` 剑气 / 可扩展其他有机流光形态）、`colorMode`（默认 `multi`）、`color`/`color2`/`palette` `[V]`、`speed` | `scale`（纹理/气丝密度）、`minBright`、`bgColor`、`paletteLoop` `[V]` | **原「极光」，定位为「非规则有机流动与意境飘荡」**：`cloud` 柔边二维云雾漫染；`drift` 大块光斑缓慢交融游走；`wisp` 支持类似剑气/余芒/流丝的随机位置激发、带弧度飘荡拖尾与渐隐消散；修复 `minBright` 忽略问题 |
| **波浪** `wave` | `style`（`linear` 单向 / `mirror` 镜像 / `bars` 柱状 / `cliff` 海浪）、`colorMode`（默认 `dual`）、`color`/`color2`/`palette` `[V]`、`direction`、`speed` | `bands`（光带数）、`minBright`、`bgColor`、`paletteLoop` `[V]` | **规则周期的几何光带**（波峰波谷清晰）；禁止硬编码 `0.28f` 暗部地板；修复 `bars` 在 `90°/270°` 投影退化；删除无明显差异的 `waveform` |
| **漩涡** `vortex` | `style`（`spiral` 螺旋 / `pinwheel` 风车 / `radar` 雷达 / `rings` 圆环）、`colorMode`（默认 `dual`）、`color`/`color2`/`palette` `[V]`、`speed`、`reverse` | `arms`（仅 `spiral`/`pinwheel` `[V]`）、`twist`（仅 `spiral` `[V]`）、`centerX`/`centerY`、`minBright`、`bgColor`、`paletteLoop` `[V]` | `rings` 必须为**暗底上带明暗间隔的同心光环**（由 `minBright` 控制暗槽，区别于彩虹 `expand`）；修复 `radar` 多彩 `(int)r` 硬跳色与忽略 `minBright`；拉大 `arms`/`twist` 尺度保证 15fps 下辨识度与连贯性 |
| **扫描** `scan` | `style`（`oneway` 单向 / `bounce` 往返 / `collide` 对撞）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`direction`、`speed` | `width`（扫光宽度，按 `keyUnit`）、`minBright`、`bgColor`、`paletteLoop` `[V]` | **连续软边几何光束**（区别于跑马的离散键格跳转）；修复 `oneway` 误用往返包络（必须单调 `0→1`）；修复 `collide` 峰值导数为 0 停顿 |
| **跑马** `marquee` | `style`（`row` 行序 / `snake` 蛇行 / `interleave` 交错 / `border` 外框）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed`、`reverse` | `trail`（拖尾长度，按**格数**）、`bgColor`、`paletteLoop` `[V]` | **离散灯珠顺序点亮**（严格按按键索引/外框逐格推进）；禁止在 `Render` 内分配环形索引缓冲 |
| **流星** `meteor` | `style`（`random` 随机 / `volley` 齐射）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`direction`、`speed`、`density` | `trail`（拖尾长度，按 `keyUnit`）、`bgColor`、`paletteLoop` `[V]` | **稀疏、高速、任意方向、锐利高亮头部 + 长渐隐拖尾**；修复水平模式 `lane` 越界/黑屏；修复 `volley` 初始/重置未对齐；底层与 `rain` 共用 `LanePool` |
| **滴雨** `rain` | `style`（`drop` 细雨 / `splash` 溅落 / `downpour` 倾泻）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed`、`density` | `trail`（**必须真实消费**，按 `keyUnit`）、`angle`（仅微斜倾角 `±30°`）、`reverse`（反向播放，默认关；允许 `rain` 暴露）、`bgColor`、`paletteLoop` `[V]` | **垂直下落感与触底变化**：`drop` 短促轻盈散落；`splash` 落至底行激起 1–2 键宽小水花消散；`downpour` 高密度成片倾泻感；修复原 `slant` 在 `90°` 退化 |
| **繁星** `sparkle` | `style`（`twinkle` 闪烁 / `firefly` 萤火 / `burst` 爆发）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed`、`density` | `fade`（余晖时长 `s`，修复 `firefly` 忽略）、`radius`（仅 `burst` `[V]`，默认 **`3.0` 键距**）、`bgColor`、`paletteLoop` `[V]` | 修复 `burst` 默认扩散不足 1 键宽导致的“像原地闪烁”问题 |
| **火焰** `fire` | `style`（`rising` 升腾 / `ember` 余烬）、`palette`（焰色盘，最多 7 色）、`intensity`（烈度，例外参数） | `sparks`（火星密度）、`bgColor`（支持透明合成） | 修复 P0 火焰上下颠倒与火星位置错位；禁止 `A=255` 盖掉底色 |
| **闪电** `lightning` | `style`（`storm` 雷暴 / `sheet` 云闪）、`colorMode`（默认 `dual`）、`color`/`color2`/`palette` `[V]`、`speed`、`skyFlash`（苍穹闪光，**`0%` 即纯净电弧**） | `bolts`（并发上限）、`width`（电弧宽度，按 `keyUnit`）、`bgColor`、`paletteLoop` `[V]` | **已删除冗余 `arc` 样式**；后端 `LightningEffect.cs` 需补齐 `S.Loop()`；修复 `activeSlots` 中途突变断电弧；统一电弧与云闪的 `ctx.Aspect` 比例 |

### 3.3 交互类

> 底层可共用脉冲/扩散渲染池，但前端拆为 5 张独立卡片，**各卡只暴露自己真正需要的参数**。

| 卡片名称（建议 ID） | 常用区（默认展开） | 进阶区（默认折叠） | 视觉定位与明确禁止 |
| --- | --- | --- | --- |
| **单键** `reactive-key` | `colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`decaySpeed`（消退速度，支持瞬时快消） | `holdPressed`（按住常亮）、`bgColor`、`paletteLoop` `[V]` | 禁止出现扩散半径/形状参数；解耦 `PulseFx` 的 `ExpDecayK=5f` 限制 |
| **区块** `reactive-zone` | `mode`（`neighbor` 邻近扩散 / `zone` 所属分区）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`decaySpeed` | `radius`（仅 `neighbor` `[V]`，默认 **`2.0` 键距**）、`shape`（仅 `neighbor` `[V]`）、`holdPressed`、`bgColor`、`paletteLoop` `[V]` | 默认半径禁止小于 1 键距 |
| **涟漪** `ripple` | `colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed`、`interference`（水波干涉开关） | `shape`（仅 **二维形状：`circle` 圆 / `square` 方 / `diamond` 菱形**）、`width`（环宽，按 `keyUnit`）、`bgColor`、`paletteLoop` `[V]` | **专注二维水波纹**；禁止混入单行/单列/十字；修复干涉模式丢掉源键高亮、平方压暗及绕过 `Fx.Lit`；缓冲预分配移出 `Render` |
| **射线** `beam` | `style`（`cross` 十字 / `row` 单行 / `col` 单列）、`colorMode`（默认 `single`）、`color`/`color2`/`palette` `[V]`、`speed` | `trail`（拖尾长度，按 `keyUnit`）、`width`（光束宽度，按 `keyUnit`）、`bgColor`、`paletteLoop` `[V]` | **从「涟漪」拆出，专注一维直线光束发射**，从触发键瞬间射向边缘并拖尾消退 |
| **热量** `heatmap` | `palette`（冷→暖色阶，最多 7 色）、`sensitivity`（升温灵敏度）、`coolRate`（**新增：冷却时长**） | `holdTime`（**新增：最低温保持时长 `s`**）、`bgColor` | 禁止 `A=255` 盖掉底色；缓冲预分配移出 `Render` |

### 3.4 联动类

| 卡片名称（建议 ID） | 常用区（默认展开） | 进阶区（默认折叠） | 明确禁止 / 移除 |
| --- | --- | --- | --- |
| **音频律动** `audio-viz` | `style`（`bars` 柱状 / `mirror` 镜像 / `beat` 节拍 / `wave` 波浪）、`colorMode`（默认 `multi`）、`color`/`color2`/`palette` `[V]`、`gain` | `noiseFloor`（噪声门限）、`attack`/`release`（**解耦增益与 `beat` 衰减**）、`direction`（仅 `bars` / `mirror` `[V]`，默认 **`90°`**）、`bgColor`、`paletteLoop` `[V]` | 禁止在 `beat`/`wave` 暴露无效 `direction`（已核对 `AudioVizEffect.cs` 仅 `bars`/`mirror` 读取方向） |
| **屏幕同步** `screen-ambient` | `style`（`edge` 屏幕边缘 / `average` 全屏主色 / `focus` 区域聚焦）、`smoothing`、`brightness` | `ignoreBlackBars`（修复 `edge` 忽略）、`bgColor` | 禁止 `A=255` 盖掉底色；缓冲预分配移出 `Render`；**抓屏与屏幕采样按需开启**：启动默认只做轻量能力探测，仅当可见且实际生效的屏幕灯效存在时才启动抓屏/分配采样缓冲，切走、隐藏或停止软件输出后关闭并释放 |

### 3.5 自定义类

| 卡片名称（建议 ID） | 当前能力与契约 | 未来预留 |
| --- | --- | --- |
| **逐键涂色** `custom-paint` | **没有内置默认值**（初始为空，需用户自行创建或导入）。当前为静态逐键涂色，应支持**保存多套为独立灯效**（每套有独立 ID、名称、完整 `keyColors` 表，可像普通灯效一样选用/叠图层/删除）及导入导出（复用设置内路径） | 预留自定义动态灯效、时间轴/关键帧、共享预设等 |

## 4. 系统状态（外置规则层 + 快捷键速览）

不再保留原 `sys-telemetry` 独立内置灯效卡片，改由独立的 **「系统状态规则与速览」** 模块承接：

* **可扩展数据源**：内置基础遥测 + 预留外部数据源接入（如 HWiNFO 传感器项）。
* **两类动作**：
  1. **阈值 / 持续规则**：当传感器满足条件（如 CPU 温度 ≥ 85°C、低电量 ≤ 20%）时，自动切换或叠加**已有任意灯效**；支持连续值映射（未来将负载/温度映射到目标灯效的亮度、速度或色阶位置）。
  2. **快捷键速览**：用户可为指定的传感器绑定全局快捷键，一键快速读取系统状态：
     * **临时速览**（按住显示，或点按显示 N 秒后自动恢复）；
     * **持续切换**（切到绑定传感器状态的灯效，再按切回）。
* **冲突仲裁与状态恢复语义（闭合 R-8）**：
  * **优先级**：**用户主动触发的快捷键速览 > 自动阈值 / 持续规则 > 当前常规灯效**。报警规则激活期间按下快捷键速览时，临时展示目标传感器；速览结束（松开或倒计时到期）后，若报警规则仍处于触发态，则恢复到报警灯效，否则恢复到原常规灯效。
  * **手动打断语义**：「点按显示 N 秒」倒计时期间，若用户**手动切换了其他灯效**，立即取消本次倒计时与自动恢复，以用户最新选择为准。
* **硬性禁令**：禁止硬编码 `"Caps"` / `"CapsLock"` / `"Esc"` 等作为状态指示键位。

## 5. 图层合成与状态过渡契约

* **混合模式 `blend`**：`normal`（正常）/ `add`（叠加）/ `screen`（滤色）/ `multiply`（正片叠底），统一在线性 RGB 空间计算。
* **不透明度 `opacity`**：前端统一 `0 ~ 100%`（默认 `100%`；新增叠加层默认 `75%`）。
* **亮度抠像 `lumaKey`**：开关（默认关）；用于过滤暗底，需确保不会过度抠掉低亮度高饱和色（如纯蓝/深紫）。
* **透明底与最终熄灯输出**：
  * 图层内部 `bgColor` 默认全透明 `#00000000`（不铺底色），任何前景层的 `Add` / `Screen` / `Multiply` 叠加到透明底时，输出 Alpha 必须正确合并，避免整层发光消失；
  * 全部图层合成前累积缓冲清零；输出至物理键盘时，所有图层均未点亮的透明区域统一按 `#000000`（不透明黑 = 熄灯）输出（与 `LightingEngine.cs` 现行实现一致）；前端预览底色可透出键帽暗灰底色以直观表达「未铺底」。
* **选区遮罩**：未设遮罩 = 全键生效；遮罩只影响该图层，不污染下层。
* **独立逐键涂色图层**：作为 `custom-paint` 图层叠在动态灯效上时，仅对已涂色键位生效（未涂色键位保持透明，透出下层）。
* **过渡礼仪**：切换灯效/场景时建议预留短交叉淡入淡出（非硬切）；窗口失焦或暂停时必须释放按住态防粘键。

## 6. 世界观与未来灵魂方向（扩展池，非本轮必改）

> 以下方向用于保持产品长期创造力与辨识度，**不强塞进当前 MVP 必改清单**：

* **物理共鸣（动态 × 交互融合）**：让打字节奏轻轻拨动当前灯效——例如打字时激起**滴雨**在指尖溅水、敲得越快**火焰**越旺或**流光/剑气**迸发越密，停手数秒后归于静谧。
* **光有情绪与昼夜节律**：清晨冷白薄雾、午后通透日光、深夜低亮暗紫微光，搭配平滑过渡，让键盘随时间自然呼吸。
* **场景配方生态（「自定义」终极形态）**：除逐键涂色外，未来支持把 **氛围底纹（静态/流光/火焰）+ 交互（单键/涟漪/射线）+ 系统状态规则** 打包成一张**带名字与封面预览的「场景」**，一键切换与分享。

## 7. 给后端 AI 与前端 AI 的防跑偏红线

### 后端 AI 红线

1. 必须先建立 `Fx.MaxPaletteColors = 7` 单一常量，消除所有硬编码 `7`/`8`。
2. `AttachLayout` 必须幂等且承担全部数组/缓冲分配；`Render` 热路径零堆分配。
3. `ApplyState` 仅在布局实际变更时调用 `AttachLayout`，单纯改参数不重建网格。
4. 不得在公共层把 `MinCap`/`OneZone`/`FourZone`/Logo/灯带特化塞进灯效内部实现（通过外层两套并行体验层与 `ZoneDownsampler` 隔离）。
5. **内部计算可自定义，暴露给前端契约的参数必须遵守第 1.6 节统一单位、范围与默认值（含 `speed: 0.1~2.0x / 1.0x` 与 `paletteLoop: bounce`）**。
6. 所有新旧默认参数变更必须同步覆盖 `LightingEngine`、`LightingState`、`HotkeyConfig`、`TopLapRgbRuntime`。

### 前端 AI 红线

1. 严格使用第 2 节的 **5 大类与二级卡片名称**（含拆出的 **射线 `beam`**），禁止重新暴露旧分类或工程分类词。
2. 帧率预设严格渲染 **`15 / 24 / 30 / 自定义`**（滑块 `1~60`），**禁止显示 `60` 预设按钮**。
3. 严格按「常用区（展开）/ 进阶区（折叠）」渲染参数，且无条件尊重 `visibleWhen`（含 `audio-viz.direction` 仅 `bars`/`mirror`、`rainbow.saturation` 仅 `hsv`）。
4. **禁止**把非 per-key 设备（单区 / 四区 / Logo / 灯带 / 原厂直控）混入 per-key 的完整参数区、图层栈与逐键涂色 UI；必须走独立精简面板并隐藏依赖单键坐标的子样式。
5. **自定义类不设内置默认值**，未创建/导入时显示干净的空状态与新建/导入入口。
6. `meta.ts` 中调色盘上限（7）、自定义分区上限（9）、默认值、单位展示、预设按钮必须与后端 schema 及第 1.6 节单一口径对齐，禁止各写一套。