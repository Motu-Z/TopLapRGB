# TopLapRGB

<!-- 徽章位置：Release / CI / License / Platform -->

“轻量”与“美观”，这样的词太廉价了，不如请你亲自来看看。

<!-- 展示图片位置：桌面宽屏与窄屏截图 -->

这个项目致力于成为一套面向笔记本键盘及其他灯光设备的一站式控制设施。我们希望你可以随意修改设备灯光、把想要的灯效呈现出来；也可以按自己的喜好重做前端界面与交互，或者干脆把它集成进自己的项目里。

项目仍在紧锣密鼓地施工中，请多给它一点耐心——和信心。如果你的设备还没适配，欢迎按模板提交反馈，或自行适配后提交 PR。

如果它帮到了你，或者你正好喜欢它（当然，不喜欢也可以），请为它点一个免费的 Star，谢谢！

## 下载与使用

目前仅支持 Windows x64，且处于早期阶段。硬件已验证范围为同方系（代表：机械革命）部分笔记本键盘，其他品牌及外接键盘正按设备档案逐步拓展。

从 [Releases](https://github.com/Motu-Z/TopLapRGB/releases) 下载，按需选择：

- `TopLapRGB-vX.Y.Z-win-x64.zip`：主程序，自带运行时，双击即用，体积较大。推荐。
- `TopLapRGB-vX.Y.Z-win-x64-fd.zip`：主程序，体积较小，需预装运行时。
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`：只读诊断工具，仅反馈新设备适配时下载。

两个主程序包功能一致。自带运行时版只需 Windows 10 及以上（x64）；框架依赖版（`fd`）还需安装 **.NET 10 Desktop Runtime** 与 **.NET 10 ASP.NET Core Runtime**。

仅在本地 `127.0.0.1` 通信，无账号、无云端、无遥测。

## 文档

- 支持与兼容状态：[`docs/COMPATIBILITY_MATRIX.md`](docs/COMPATIBILITY_MATRIX.md)
- 已知限制与后续规划：[`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md)
- 适配新设备：[`docs/DEVICE_ADAPTER_GUIDE.md`](docs/DEVICE_ADAPTER_GUIDE.md)
- 键盘布局规范：[`docs/LAYOUT_GUIDE.md`](docs/LAYOUT_GUIDE.md)
- 集成到其他宿主：[`docs/HOST_INTEGRATION_GUIDE.md`](docs/HOST_INTEGRATION_GUIDE.md)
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

本项目以 [`LICENSE`](LICENSE)（Apache-2.0）开源，对其他项目的引用详见 [`NOTICE`](NOTICE)。
