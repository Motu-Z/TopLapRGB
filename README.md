<div align="center">

# TopLapRGB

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

## 开始

目前仅支持 Windows x64，仍处于早期阶段。已接入同方系部分笔记本键盘、标准 HID LampArray、Logo / 灯带附属灯与 LANGTU T98 外接键盘；其中同方逐键 HID 键盘、`0x1A` EC Logo 与 `048D:7001` ITE 灯带 / Logo 已真机确认可用，其余设备为实验性支持，具体标识、DMI 匹配与验证范围详见[兼容矩阵](docs/COMPATIBILITY_MATRIX.md)。

从 [Releases](https://github.com/Motu-Z/TopLapRGB/releases) 下载所需内容：

- `TopLapRGB-vX.Y.Z-win-x64.zip`：灯效控制程序，本体（NativeAOT 单文件，无需预装 .NET 运行时）。
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`：只读诊断程序，工具（仅在有变更的版本随附）。

## 文档

- 支持与兼容状态：[`docs/COMPATIBILITY_MATRIX.md`](docs/COMPATIBILITY_MATRIX.md)
- 已知限制与后续规划：[`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md)
- 适配新设备：[`docs/DEVICE_ADAPTER_GUIDE.md`](docs/DEVICE_ADAPTER_GUIDE.md)
- 键盘布局规范：[`docs/LAYOUT_GUIDE.md`](docs/LAYOUT_GUIDE.md)
- 集成到其他宿主：[`docs/HOST_INTEGRATION_GUIDE.md`](docs/HOST_INTEGRATION_GUIDE.md)
- 架构说明：[`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)
- 第三方声明：[`docs/THIRD_PARTY_NOTICES.md`](docs/THIRD_PARTY_NOTICES.md)
- 参与贡献：[`CONTRIBUTING.md`](.github/CONTRIBUTING.md)
- 更新日志：[`CHANGELOG.md`](CHANGELOG.md)

## 反馈

- 功能交流与提问请前往 [Discussions](https://github.com/Motu-Z/TopLapRGB/discussions)；问题反馈请通过 [Issues](https://github.com/Motu-Z/TopLapRGB/issues) 按模板提交；安全问题请走 [私密漏洞通道](https://github.com/Motu-Z/TopLapRGB/security/advisories/new)。
- 需要适配未支持的笔记本或外接键盘，可单独下载 `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`，运行 `TopLapRgb.Diag --json` 后按「新设备适配」模板提交 Issue。

## 构建

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Release
```

## 许可

本项目以 [`Apache-2.0`](LICENSE) 许可证发布，对其他项目的引用详见 [`NOTICE`](NOTICE)。

另附独立的[社区承诺](docs/COMMITMENT.md)，仅表达社区立场，不修改、不限制上述授权条款。
