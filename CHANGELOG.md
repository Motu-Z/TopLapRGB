# 更新日志

## [0.2.0] - Unreleased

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
