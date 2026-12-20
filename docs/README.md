# TopLapRGB 文档索引

> **更新日期**：2026-12-20
> **维护原则**：`docs/` 公开部分只保留当前有效、面向社区的文档；审查结论、已知问题与过程稿属本地维护，由 `.gitignore` 忽略、不入库。历史交接与过期架构稿归档在 `docs/archive/`。

## 公开文档（`docs/`，入库）

| 文档 | 用途 |
| --- | --- |
| [COMPATIBILITY_MATRIX.md](./COMPATIBILITY_MATRIX.md) | 设备兼容矩阵、白名单安全规则与社区适配提报流程 |
| [DEVICE_ADAPTER_GUIDE.md](./DEVICE_ADAPTER_GUIDE.md) | 新机型与驱动适配指南 |
| [HOST_INTEGRATION_GUIDE.md](./HOST_INTEGRATION_GUIDE.md) | 外部宿主接入约定与状态契约说明 |
| [KNOWN_LIMITATIONS.md](./KNOWN_LIMITATIONS.md) | 面向用户与贡献者的已知限制与规划 |
| [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md) | 第三方依赖与参考实现许可证说明 |

## 架构文档

- [codebase/ARCHITECTURE.md](./codebase/ARCHITECTURE.md)：当前分层、依赖方向、启动/退出链与数据所有权（唯一现行架构文档）。

## 本地文档（本地维护，不入库）

| 文档 | 用途 |
| --- | --- |
| `MASTER_BLUEPRINT.md` | 全面审查结论、修复方案、低占用规格、核心原语与冻结契约；唯一权威总文档 |
| `KNOWN_ISSUES.md` | 当前已知问题与后续规划，含根因定位与施工状态 |
| `codebase/` 其余 6 份 | `STACK.md`、`STRUCTURE.md`、`CONVENTIONS.md`、`INTEGRATIONS.md`、`TESTING.md`、`CONCERNS.md`（早期分拆稿，仅供追溯） |

## 根目录与 `.github/` 配套文档

- [../README.md](../README.md)：项目介绍与下载入口
- [../CONTRIBUTING.md](../CONTRIBUTING.md)：构建、测试、提交与适配规范
- [../CHANGELOG.md](../CHANGELOG.md)：版本更新日志
- [../NOTICE](../NOTICE)：Apache-2.0 版权与参考声明
- [../.github/workflows/ci.yml](../.github/workflows/ci.yml)：CI 构建与测试工作流
- [../.github/ISSUE_TEMPLATE/](../.github/ISSUE_TEMPLATE/)：问题反馈与新机型适配模板
- `AGENTS.md`：本地开发与 AI 协作入口（已 `.gitignore`，不入库）

## 归档目录（`docs/archive/`）

详见 [archive/README.md](./archive/README.md)：历史交接稿、旧版架构与过程评审（原文保留，不入库）。
