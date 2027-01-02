# AULA WIN 60 SE（PhotonLink）协议要点

本文记录外接键盘 AULA WIN 60 SE 的已实测协议事实，供驱动实现与后续维护对照。当前驱动状态为 `experimental`，验证范围见 [`COMPATIBILITY_MATRIX.md`](./COMPATIBILITY_MATRIX.md)。

## 1. 设备与接口

| 项目 | 实测值 |
| --- | --- |
| USB 标识 | `38A6:291A` |
| 灯控接口 | `MI_02`，Usage Page `0xFF00`，Usage `0x0001` |
| HID 报告 | 输入 / 输出报告均为 65 字节（Report ID 0 + 64 字节载荷），Feature 报告长度 0 |
| 驱动设备键 | `hid:38A6:291A:FF00:2` |
| 连接方式 | USB 有线 |
| 协议版本回读 | `1.0.0.0` |

单会话使用固定 `pid`（1..254）。发往设备的 65 字节报告为 `[0x00][64 字节载荷]`，载荷前 5 字节固定为 `[pid, cmd, sub, p3, p4]`，其余为参数或数据。响应载荷同样以 `[pid, cmd, sub, ...]` 开头；`pid=0xFF` 为主动上报，等待响应时应忽略。单次请求超时 1000 ms，超时最多重试 3 次。

## 2. 只读握手

驱动打开设备时只发送以下读取请求，不写入灯光状态：

| 请求 | 含义 | 实测解析 |
| --- | --- | --- |
| `[pid, 1, 1, 0, 0]` | 系统信息 | 响应 `r[43]` 为运行模式（`1` 正常，`0` Boot），`r[49]` 行数 5，`r[50]` 列数 14 |
| `[pid, 5, 1, 0, 0]` | 灯区列表 | `r[3]` 为灯区数，当前 1；`r[4..9]` 为主灯区（`area=0`, `powerCount=1`, `row=5`, `col=14`, `baseEffectCount=20`, `effectLayerCount=0`） |
| `[pid, 5, 2, area, row]` | 物理布局 | 响应 `r[5+col]` 为该格方向位掩码，0 表示无灯 |
| `[pid, 6, 1, area, 0]` | GLOBAL 全局开关 | `r[5..8]` 为 32 位大端 `flags`（`powerSwitch1 = 0x2`），`r[9..10]` 为 16 位大端 `sleepTime`（分钟）；默认 `flags=0x00000002`, `sleepTime=0` |
| `[pid, 6, 2, area, 0]` | BASE_LAYER 基础层 | `r[5]=lightSwitch`、`r[6]=mode`、`r[7]=direction`、`r[8]=brightness`、`r[9]=speed`；默认 `lightSwitch=1, mode=2, direction=0, brightness=100, speed=100` |

实机物理布局为 5 行 × 14 列，所有有灯格只有 `DOWN=0x02` 一位：

- 第 0、1 行各 14 格有灯；
- 第 2 行缺第 12 列，共 13 格；
- 第 3 行缺第 1、12 列，共 12 格；
- 第 4 行缺第 3、9 列，共 12 格（`02 02 02 00 02 02 02 02 02 00 02 02 02 02`）。

合计 65 颗物理 LED。驱动按物理布局回读结果展开每格内的方向位，不硬编码方向位数量。

## 3. 键位映射

键位表读取请求为 `[pid, 3, 1, profile, row]`（`profile=0`）。每列对应一个 16 位小端位域；`0000` 一类空位无灯，`0xF87F`（字节序 `7FF8`）表示空格延伸格，`0x102C`（字节序 `2C10`）为空格主格。第 4 行实测为：

`E010 E310 E210 0010 7FF8 7FF8 2C10 7FF8 7FF8 0010 E610 6510 E410 01F1`

65 个灯位 id 与矩阵格的对应关系见 `AulaKeyMap`：

- 空格键五颗灯珠拆成 5 个独立灯位：`SpaceL2`、`SpaceL1`、`Space`、`SpaceR1`、`SpaceR2` 依次对应 `(4, 4)(4, 5)(4, 6)(4, 7)(4, 8)`，可分别上色；
- 其余 60 个键位各对应 1 格，60 + 5 = 65 颗 LED；
- 默认布局文件 `layouts/aula-win60se-split.json` 引用 `layouts/templates/ansi-60.json`，通过 `overrides` 移除模板中的整条 `Space` 并追加 5 个相邻 1.25u 灯位，65 个灯位 id 的顺序与 `AulaKeyMap` 一致。

## 4. 软件推流与交还

进入软件推流（`BeginSoftwareStreaming`）时按顺序执行：

1. 写 GLOBAL（`[pid, 6, 1, 0, 1, flags, sleep]`）：保留握手回读的 `flags` 其余位与 `sleepTime`，仅置 `powerSwitch1=true`；
2. 写 BASE_LAYER（`[pid, 6, 2, 0, 1, 1, 0, 0, 100, 0]`）：切换静态基础层（`lightSwitch=1, mode=0, direction=0, brightness=100, speed=0`）；
3. 以 `cmd=6 sub=5 area=0 op=1` 逐条清空全部 65 颗 LED。

逐帧写入使用 `cmd=6 sub=5 area=0 op=1`，载荷从 `r[5]` 起每颗 LED 占 6 字节：`[row, col, position, r, g, b]`。协议字段最多可容纳 9 组条目（54 字节），但真机实测固件**每条 `SINGLE_LED` 报文只应用第一组条目**（多组时仅首颗生效，回读其余条目保持不变），因此驱动每颗 LED 单独发一条报文，每帧 65 条，实测约 32 ms。颜色为 `LinearRgba.ToPwm()` 量化后的 RGB 字节，无 alpha 通道。真机实测单灯写入纯黑 `(0,0,0)` 会回落到基础层静态色（当前为橙色），因此驱动把熄灭像素与清灯条目统一映射为 `(1,1,1)`（`AulaProtocol.OffPwm`），视觉上保持熄灭。设备级亮度校准：同帧下该设备灯珠 / 白色键帽观感比内置键盘偏低，驱动在 `LinearRgba.ToPwm()` 线性量化后对非零通道乘固定增益 `AulaProtocol.OutputGain = 2.8` 并钳制到 255；纯白仍为 255，纯黑仍映射 `(1,1,1)`，与内置键盘同波浪对比确认亮度观感接近。

交还（`HandBackToFirmware` / `HandBackBestEffort`）时：

1. 若本次打开后从未进入过软件推流，不写硬件直接返回；
2. 先以原始 `(0,0,0)` 逐颗写回 65 条单灯报文，清空逐键覆盖（实测仅写回 BASE_LAYER / GLOBAL 不会替换逐键画面）；
3. 再按握手回读的 GLOBAL 原样写回，最后按原样写回 BASE_LAYER，让基础层固件灯效重新接管；
4. 写入失败时 `HandBackToFirmware` 置故障闭锁并返回 `false`，允许再次尝试交还；`HandBackBestEffort` 不置故障。

任一写入命令失败或超时重试耗尽时，设备置故障闭锁（`Faulted` 粘滞），停止软件流并拒绝后续帧写入；通道已放弃（`IsAbandoned`）时立即失败。

## 5. 其他只读观察（驱动未写入）

- Palette（`cmd=6 sub=6`，`p4=0` 读）：`r[4]=chunks`、`r[5]=idx`，从 `r[6]` 起每色 3 字节，每块最多 19 色。实测 `subMode=1`、`pureCount=9`。
- EffectLayer（`cmd=6 sub=3`）：实测 `mode=0 direction=75 brightness=50 speed=0`。当前驱动不修改 Palette 与 EffectLayer，交还时仅恢复 GLOBAL 与 BASE_LAYER。

## 6. 验证记录

- 单元测试：`AulaDriverTests` 覆盖协议帧匹配、主动上报过滤、握手只读、超时轮询、通道放弃、逐颗单灯写入、空格五段独立映射、故障闭锁与交还恢复。
- 构建与测试：Debug / Release 构建 0 警告 0 错误；`dotnet test TopLapRGB.sln -c Release` 全部通过（真机用例未设置环境变量时自动跳过）。
- 真机逐键验证（2027-01-02）：修正为逐颗 `SINGLE_LED` 后，按行从左到右完成 61 键逐键点亮，人工确认键位与顺序全部正确。
- 空格五段验证：布局 `aula-win60se-split` 将空格拆成 5 个独立灯位，`AulaHardwareTests` 与本地彩条检查写入空格五段自左向右红 / 黄 / 绿 / 青 / 蓝；连续显示 20 秒后人工确认五段各自独立、颜色与顺序正确。
- 真机硬件用例（`TOPLAPRGB_HW_TEST=1`，2027-01-02）：打开 → 只读握手 → 进入软件流 → 写入 Esc 红 / Fn 蓝 / 空格五段彩条 → 全黑帧 → 交还恢复，全部返回成功。
- 测试前后只读回读一致：GLOBAL `flags=0x00000002 sleepTime=0`，BASE_LAYER `lightSwitch=1 mode=2 direction=0 brightness=100 speed=100`，Palette 与 EffectLayer 未变化；键盘恢复测试前的动态灯效。

- 亮度与图案切换目视验证：全键盘红色全亮度 4 秒 → 低亮度 4 秒（明显变暗）→ 仅空格五段红→蓝渐变 4 秒 → 黑帧并交还固件，人工确认亮度变化与渐变正常。
- 交还恢复修正：真机发现仅写回 BASE_LAYER / GLOBAL 后画面仍停留在最后一帧逐键颜色；改为交还时先逐颗写入原始 `(0,0,0)` 清空逐键覆盖，再按 GLOBAL → BASE_LAYER 写回原值后，写入空格彩条再交还，键盘恢复原始红色波浪灯效。
- 熄灭像素验证：驱动将纯黑映射为 `(1,1,1)` 后，空格五段红→蓝渐变连续显示 10 秒，其余键保持近黑/熄灭，不再回落为基础层橙色。

- 生命周期验证（2027-01-02）：
  - 交还恢复：省略逐键清空时画面停在最后一帧，修正为交还前写入原始 `(0,0,0)` 后恢复正常；
  - USB 重插：重新枚举成功，重写 10 秒空格彩条并交还，恢复红色波浪灯效；
  - 睡眠唤醒：唤醒后重新打开、写入彩条并交还成功，GLOBAL / BASE_LAYER 与睡眠前一致；
  - TopLapRGB 应用：界面识别到 `WIN 60 SE` 并加载 `aula-win60se-split` 的 65 灯位布局，关闭应用后恢复原灯效；
  - 亮度确认：全键盘纯白 `#FFFFFF`（100% 亮度）正常，最大亮度略低于内置键盘，判断为硬件差异；驱动按项目约定使用 `LinearRgba.ToPwm()` 量化输出。

- 内置键盘同步验证（2027-01-02，以管理员身份启动 TLR）：
  - 写入前只读备份内置键盘 `048D:600B` 初始灯效：固件 `0x22`、预设 `fw-2`（呼吸）、亮度 100、速度 5、默认 7 色，保存到本地备份 JSON；
  - 共享画布联动模式已验证跨设备空间连续；随后按验收需求改为两台独立应用同一灯效参数，波浪灯效颜色与节奏同步确认；
  - 外接键盘增加 2.8 倍输出增益后亮键亮度与内置键盘观感接近并确认；
  - 退出 TLR 后内置键盘只读回读与备份一致（`fw-2` 呼吸、亮度 100、速度 5、默认 7 色），外接键盘恢复原始灯效。

### 已知限制

- 固件内置灯效与亮度 / 速度参数（当前驱动未暴露控制，仅写逐键帧与静态基础层）。

以上项目完成前，设备状态保持 `experimental`。
