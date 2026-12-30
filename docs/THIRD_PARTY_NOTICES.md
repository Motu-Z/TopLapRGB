# 第三方组件与许可声明

`TopLapRGB` 以 [Apache-2.0](../LICENSE) 开源。本文件列出项目运行时与前端依赖的第三方组件，以及代码层面实际改写引用的开源实现与许可原文。

## 运行时与前端依赖

| 组件 | 版本 | 许可证 | 用途 |
| --- | --- | --- | --- |
| [Vortice.Direct3D11 / Vortice.DXGI](https://github.com/amerkoleci/Vortice.Windows) | 3.6.2 | MIT | 底层图形接口依赖 |
| [Svelte](https://github.com/sveltejs/svelte) | 5.61.1 | MIT | 前端控制台框架 |
| [svelte-awesome-color-picker](https://github.com/Ennoriel/svelte-awesome-color-picker) | 4.1.3 | MIT | 取色器组件 |

许可证原文随 NuGet / npm 包内 `LICENSE` 文件分发，亦可在上述上游仓库查阅。

NativeAOT 发布时 `SharpGen.Runtime` 会产生 1 条 `IL2104` 裁剪告警，属于已知第三方告警，DXGI 屏幕采样实测正常；项目不对该告警做全局抑制。

## 代码改写与算法参考

| 来源项目 | 许可证 | 说明 |
| --- | --- | --- |
| [BetterRGB](https://github.com/EpicYamo/BetterRGB) / [ITE8291 Adaptive](https://github.com/ZavierChen/BetterRGB-ITE8291-Adaptive) | MIT | 颜色数学（sRGB 与线性光转换、白平衡）、96×54 GDI 缩略抓屏与自适应帧率实现的参考 |
| [FastLED](https://github.com/FastLED/FastLED) | MIT | `Fire2012` 火焰扩散的经典算法 |

## MIT License

上述代码改写与算法参考项目均采用 MIT 许可，版权声明：

- BetterRGB — Copyright (c) 2026 Arda Aycan
- FastLED — Copyright (c) 2013 FastLED

```text
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
