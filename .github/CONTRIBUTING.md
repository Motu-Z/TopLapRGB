# 贡献指南

感谢你参与 TopLapRGB。开始前可以先看一眼 [`docs/COMPATIBILITY_MATRIX.md`](../docs/COMPATIBILITY_MATRIX.md) 和 [`docs/KNOWN_LIMITATIONS.md`](../docs/KNOWN_LIMITATIONS.md)。

## 提交与 PR 规范

提交信息采用 Conventional Commits：

```text
<类型>(<范围>): <描述>
```

常用类型：`feat` 新功能、`fix` 修复、`docs` 文档、`refactor` 重构、`test` 测试、`chore` 杂项。范围可选（如 `drivers`、`host`、`web`）。

- 维护者日常改动直接提交到 `main`；外部贡献请从 `main` 新建分支（建议 `<类型>/<简述>`），通过 PR 合入。
- PR 正文使用 `Refs #n` 关联对应 Issue。
- 涉及第三方代码或参考实现时，请遵守 [`docs/THIRD_PARTY_NOTICES.md`](../docs/THIRD_PARTY_NOTICES.md) 中的许可要求。

## 本地构建与前端联调

需要 `.NET 10 SDK` 与 `Node.js` / `pnpm`（`corepack enable`）。

`web/` 是独立的 Vite + Svelte 前端。修改 `web/` 后需要重新构建产物（当前输出到 `src/TopLapRgb.Host/wwwroot/`，由 `TopLapRgb.Host` 嵌入）并一并提交：

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Debug
```

前端联调请直接访问 `TopLapRGB.exe --console` 输出的本地 `127.0.0.1` 地址（追加 `?embed=1` 可跳过首页）。不要另起前端 dev server，服务端仅信任同端口同源请求。

## 验证要求

提交前请确认：

- Debug 与 Release 构建均 0 警告、0 错误。
- `dotnet test TopLapRGB.sln` 全部通过（未设置 `TOPLAPRGB_HW_TEST=1` 时，真机硬件测试会自动跳过）。
- 涉及硬件读写路径的改动，请在 PR 中附真机验证或回读结果。

## 适配新设备

想为未支持的笔记本或外接键盘补充适配，请先查阅 [`docs/DEVICE_ADAPTER_GUIDE.md`](../docs/DEVICE_ADAPTER_GUIDE.md)。如果只是提供设备信息，请使用独立工具 `TopLapRgb.Diag --json` 采集后提交「新设备适配」Issue。

## 版本与发版

版本号遵循 SemVer，由 Git tag（`vX.Y.Z`）驱动，GitHub Actions 会自动构建、打包并生成 Release。日常 PR 合入后由维护者统一整理 `CHANGELOG.md` 并安排发版。
