# TopLapRGB 文档索引

> **更新日期**：2026-12-27
> **维护原则**：本目录只保留当前有效、面向社区的文档；审查结论、过程稿与历史交接不入库。

## 公开文档（`docs/`，入库）

| 文档 | 用途 |
| --- | --- |
| [COMPATIBILITY_MATRIX.md](./COMPATIBILITY_MATRIX.md) | 设备兼容矩阵、白名单安全规则与社区适配提报流程 |
| [DEVICE_ADAPTER_GUIDE.md](./DEVICE_ADAPTER_GUIDE.md) | 新机型与驱动适配指南 |
| [HOST_INTEGRATION_GUIDE.md](./HOST_INTEGRATION_GUIDE.md) | 外部宿主接入约定与状态契约说明 |
| [LAYOUT_GUIDE.md](./LAYOUT_GUIDE.md) | 键盘布局文件命名、结构、坐标约束与提交流程 |
| [RK_R98_PROTOCOL.md](./RK_R98_PROTOCOL.md) | RK R98 RGB 2.0（G5KB）有线 Feature Report 与 2.4G 无线报告协议、键位映射与逐键写入说明 |
| [KNOWN_LIMITATIONS.md](./KNOWN_LIMITATIONS.md) | 面向用户与贡献者的已知限制与规划 |
| [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md) | 第三方依赖与参考实现许可证说明 |

## 架构文档

- [ARCHITECTURE.md](./ARCHITECTURE.md)：当前分层、依赖方向、启动/退出链与数据所有权（唯一现行架构文档）。

## 根目录与 `.github/` 配套文档

- [../README.md](../README.md)：项目介绍与下载入口
- [../CONTRIBUTING.md](../CONTRIBUTING.md)：构建、测试、提交与适配规范
- [../CHANGELOG.md](../CHANGELOG.md)：版本更新日志
- [../NOTICE](../NOTICE)：Apache-2.0 版权与参考声明
- [../.github/workflows/ci.yml](../.github/workflows/ci.yml)：CI 构建与测试工作流
- [../.github/ISSUE_TEMPLATE/](../.github/ISSUE_TEMPLATE/)：问题反馈与新机型适配模板
