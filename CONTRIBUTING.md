# 贡献说明

## 提交规范

提交信息采用 Conventional Commits：

```
<类型>(<范围>): <描述>
```

常用类型：`feat` 新功能、`fix` 修复、`docs` 文档、`refactor` 重构、`test` 测试、`chore` 杂项。范围可选，如 `drivers`、`host`、`web`。示例：`refactor(drivers): 同方驱动归入 Drivers 子目录`。

## 分支与流程

- 从 `main` 建特性分支，命名 `<类型>/<简述>`。
- PR 正文用 `Refs #n` 关联问题，不自动关闭。

## 前端构建

`web/` 是独立 Vite + Svelte 前端。修改 `web/` 后必须重新构建并提交产物（当前产物位于 `src/TopLapRgb.Playground/wwwroot/`，计划按蓝图 `B-19` 收归单一嵌入归属后同步更新）：

```bash
cd web && corepack pnpm build && cd ..
dotnet build TopLapRGB.sln -c Debug
```

前端联调用 Playground 输出的本地地址（支持 `127.0.0.1`），`?embed=1` 跳过首页。不要给前端另起 dev server：服务端只信任同端口来源。

## 验证要求

提交前确认 Debug 与 Release 均 0 警告 0 错误，`dotnet test TopLapRGB.sln` 全过。涉及硬件路径的改动请附真机回读结果；涉及第三方代码或参考实现借鉴时同步更新 [`docs/THIRD_PARTY_NOTICES.md`](docs/THIRD_PARTY_NOTICES.md)。

## 新机型适配

参见 [`docs/DEVICE_ADAPTER_GUIDE.md`](docs/DEVICE_ADAPTER_GUIDE.md)（文档中已如实标注当前耦合现状与阶段 4 解耦目标）。

## 版本规则

版本号遵循 SemVer（`MAJOR.MINOR.PATCH`），当前处于 `0.x` 未发布阶段，正式发布前不打 tag。
