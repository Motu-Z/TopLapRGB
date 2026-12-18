# 第三方组件与参考实现合规声明

> **更新日期**：2026-12-18  
> **说明**：本文件为 `TopLapRGB`（`Apache-2.0`）的许可证合规清单。引入任何第三方包或借鉴参考实现代码时，请同步更新本表。

## 1. 运行时与前端依赖（待发版前核对具体版本号与原文 LICENSE）

* `NAudio`（音频环回采集）— 待补充精确版本号与 LICENSE 文本
* `Vortice`（可选 DXGI/D3D11 抓屏）— 待补充精确版本号与 LICENSE 文本
* `Svelte 5`（前端控制台框架）— 待补充精确版本号与 LICENSE 文本
* *注*：Tailwind / Iconify / Coloris 计划在蓝图阶段 3 精简移除，移除后无需保留。

## 2. 参考实现复用与合规边界

| 来源项目 / 文件 | 许可证 | 合规状态 | 允许的使用方式 |
| --- | --- | --- | --- |
| `BetterRGB`（`color_math.c`、`better_rgb.c`：sRGB↔线性光、白平衡、96×54 GDI 缩略抓屏、自适应帧率） | MIT | ✅ 可复用 | 可直接移植/抄写，**须保留原版权与 MIT 声明**。 |
| `Mechrevo-control-center-linux-main`（`keyboardd` 多 PID 表、物理布局 JSON、30s 电源防误判窗口） | 已获作者许可 | ✅ 可复用 | 可借鉴与移植，建议在致谢中标明来源。 |
| `FastLED`（`Fire2012` 火焰扩散算法） | 开源经典算法 | ✅ 可复用 | 保留算法出处说明。 |
| `MechrevoKeyboardLighting-ROG-decompiled`（`移植规格.md`、`spec_data.json`） | PE 反汇编（无许可） | ⚠️ 仅参考思路 | **严禁复制汇编/二进制**；仅按伪算法描述自行用 C# 重写。 |
| `MechrevoKeyboardLighting-decompiled`（`v3.1.2.decompiled.cs`） | 反编译（无许可） | 🚫 禁抄源码 | **严禁复制 `.cs` 源码**；仅可借鉴 `TaskbarCreated` 恢复托盘、电源消息延迟重连、对数频带快起慢落等通用思路。 |
| Linux 内核 EC 驱动（`mechrevo_canglong16x.c`） | GPL-2.0 | 🚫 严禁抄入 | **严禁将任何代码抄入 Apache-2.0 项目**；仅作硬件寄存器语义参考。 |
