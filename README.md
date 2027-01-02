<div align="center">

# TopLapRGB

一个灯效控制台。

<br>

<a href="https://github.com/Motu-Z/TopLapRGB/releases"><img alt="Release" src="https://img.shields.io/github/v/release/Motu-Z/TopLapRGB?style=flat-square"></a>
<a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-Apache_2.0-blue?style=flat-square"></a>
<img alt="Platform" src="https://img.shields.io/badge/platform-Windows_x64-0078d4?style=flat-square">
<a href="https://github.com/delip/declauded"><img alt="Declauded" src="https://raw.githubusercontent.com/delip/declauded/main/declauded.svg"></a>

<br>

**中文** | [English](README.en.md)

</div>

<p align="center">
  <img src="docs/assets/console-zh.webp" alt="TopLapRGB 控制台预览" width="860">
</p>

“轻量”与“美观”，这样的词太廉价了，不如请你亲自来看看。

这个项目致力于成为一套面向笔记本键盘及其他灯光设备的一站式控制设施。我们希望你可以随意修改设备灯光、把想要的灯效呈现出来；也可以按自己的喜好重做前端界面与交互，或者干脆把它集成进自己的项目里。

项目仍在紧锣密鼓地施工中，请多给它一点耐心——和信心。如果你的设备还没适配，欢迎按模板提交反馈，或自行适配后提交 PR。

如果它帮到了你，或者你正好喜欢它（当然，不喜欢也可以），请为它点一个免费的 Star，谢谢！

## 开始

当前仅支持 **Windows x64**，且处于早期阶段。从 [Releases](https://github.com/Motu-Z/TopLapRGB/releases) 下载：

- `TopLapRGB-vX.Y.Z-win-x64.zip` — 主程序（NativeAOT 单文件，无需安装 .NET 运行时）
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip` — 只读诊断工具（仅在有变更的版本随附）

## 支持

| 状态       | 设备                                                                 |
| ---------- | -------------------------------------------------------------------- |
| **已验证** | 同方系部分逐键 HID 键盘、`0x1A` EC Logo、`048D:7001` ITE 灯带 / Logo、AULA WIN 60 SE |
| **实验性** | 标准 HID LampArray、LANGTU T98、RK R98 RGB 2.0（有线 / 2.4G） |

具体标识、DMI 匹配规则与已知限制见 [兼容矩阵](docs/COMPATIBILITY_MATRIX.md)。

## 文档

| 主题       | 链接                                                                                                                                                        |
| ---------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 兼容与状态 | [兼容矩阵](docs/COMPATIBILITY_MATRIX.md)                                                                                                                    |
| 开发与扩展 | [架构说明](docs/ARCHITECTURE.md) · [设备适配](docs/DEVICE_ADAPTER_GUIDE.md) · [布局规范](docs/LAYOUT_GUIDE.md) · [宿主集成](docs/HOST_INTEGRATION_GUIDE.md) |
| 项目信息   | [更新日志](CHANGELOG.md) · [参与贡献](.github/CONTRIBUTING.md) · [外部声明](docs/THIRD_PARTY_NOTICES.md)                                                    |

## 反馈

- 提问与交流：[Discussions](https://github.com/Motu-Z/TopLapRGB/discussions)
- 问题与建议：[Issues](https://github.com/Motu-Z/TopLapRGB/issues)
- 安全与漏洞：[Private advisories](https://github.com/Motu-Z/TopLapRGB/security/advisories/new)
- **申请适配新设备**：运行 `TopLapRgb.Diag --json`，以「新设备适配」模板提交输出报告

## 构建

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Release
```

## 许可

本项目基于 [Apache-2.0](LICENSE) 开源，引用的声明详见 [NOTICE](NOTICE)。[社区承诺](docs/COMMITMENT.md)仅表达立场，不修改或限制上述许可条款。
