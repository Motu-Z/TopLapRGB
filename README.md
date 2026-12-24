# TopLapRGB

<div align="center">

<a href="https://github.com/Motu-Z/TopLapRGB/releases"><img alt="Release" src="https://img.shields.io/github/v/release/Motu-Z/TopLapRGB"></a>
<a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/License-Apache_2.0-blue.svg"></a>
<img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-0078d4">
<a href="https://github.com/delip/declauded"><img alt="Declauded" src="https://raw.githubusercontent.com/delip/declauded/main/declauded.svg"></a>

<br>

**中文** | [English](README.en.md)

</div>

“轻量”与“美观”，这样的词太廉价了，不如请你亲自来看看。

这个项目致力于成为一套面向笔记本键盘及其他灯光设备的一站式控制设施。我们希望你可以随意修改设备灯光、把想要的灯效呈现出来；也可以按自己的喜好重做前端界面与交互，或者干脆把它集成进自己的项目里。

项目仍在紧锣密鼓地施工中，请多给它一点耐心——和信心。如果你的设备还没适配，欢迎按模板提交反馈，或自行适配后提交 PR。

如果它帮到了你，或者你正好喜欢它（当然，不喜欢也可以），请为它点一个免费的 Star，谢谢！

## 下载与使用

目前仅支持 Windows x64，且处于早期阶段。已验证硬件为同方系（代表：机械革命）部分笔记本键盘；标准 HID LampArray、同方 ITE USB 辅助灯（灯带 / Logo）与狼途 LANGTU T98 外接键盘为实验性支持，详见[兼容矩阵](docs/COMPATIBILITY_MATRIX.md)。

从 [Releases](https://github.com/Motu-Z/TopLapRGB/releases) 下载，按需选择：

- `TopLapRGB-vX.Y.Z-win-x64.zip`：主程序，NativeAOT 单文件，双击即用。推荐。
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`：只读诊断工具，仅反馈新设备适配时下载。

主程序只需 Windows 10 及以上（x64），无需预装 .NET 运行时。

仅在本地 `127.0.0.1` 通信，无账号、无云端、无遥测。

## 功能概览

- 多设备与热插拔：内置键盘、辅助灯（Logo / 灯带）与外接键盘可同时挂载，插拔后自动重枚举
- 内置灯效与图层：多图层叠加与混合、不透明度、亮度抠像、选区蒙版、逐键涂色，以及设备原厂效果直控
- 实时灯效：屏幕同步（DXGI 优先，回退 GDI）、音频律动、系统遥测
- 运行控制：固件原生灯效安全交接、全局与设备亮度、无操作熄灯 / 省电待机、开灯渐亮与熄灯渐暗
- 键位校准：布局选择、逐键校准、本机覆盖与 JSON 补丁 / Markdown 导出
- 桌面体验：全局热键、托盘常驻、设置备份与只读诊断工具

## 文档

- 支持与兼容状态：[`docs/COMPATIBILITY_MATRIX.md`](docs/COMPATIBILITY_MATRIX.md)
- 已知限制与后续规划：[`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md)
- 适配新设备：[`docs/DEVICE_ADAPTER_GUIDE.md`](docs/DEVICE_ADAPTER_GUIDE.md)
- 键盘布局规范：[`docs/LAYOUT_GUIDE.md`](docs/LAYOUT_GUIDE.md)
- 集成到其他宿主：[`docs/HOST_INTEGRATION_GUIDE.md`](docs/HOST_INTEGRATION_GUIDE.md)
- 架构说明：[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)
- 第三方声明：[`docs/THIRD_PARTY_NOTICES.md`](docs/THIRD_PARTY_NOTICES.md)
- 参与贡献：[`CONTRIBUTING.md`](CONTRIBUTING.md)
- 更新日志：[`CHANGELOG.md`](CHANGELOG.md)

## 反馈与新设备支持

- 功能交流与提问请前往 [Discussions](https://github.com/Motu-Z/TopLapRGB/discussions)；问题反馈请通过 [Issues](https://github.com/Motu-Z/TopLapRGB/issues) 按模板提交；安全问题请走 [私密漏洞通道](https://github.com/Motu-Z/TopLapRGB/security/advisories/new)。
- 需要适配未支持的笔记本或外接键盘，可单独下载 `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`，运行 `TopLapRgb.Diag --json` 后按「新设备适配」模板提交 Issue。

## 从源码构建

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Release
```

## 许可

本项目以未修改的 [`LICENSE`](LICENSE)（Apache-2.0）开源，对其他项目的引用详见 [`NOTICE`](NOTICE)。

另附独立的[社区承诺](COMMITMENT.md)，仅表达社区立场，不修改、不限制上述授权条款。
