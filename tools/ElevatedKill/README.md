# ElevatedKill

仅用于终止本项目的提权测试实例（`MROToolkit`、`TopLapRGB.Playground`），普通 `taskkill` 无法结束提权进程时使用。

```text
ElevatedKill <pid> [pid ...]
```

- 仅允许进程名为 `MROToolkit` 或 `TopLapRGB.Playground`（不区分大小写）的目标，其余一律拒绝且不调用终止。
- 拒绝非数字参数、非正数 PID 与自身进程；逐个处理，单个失败不影响其他参数。
- 通过整棵进程树终止（`Kill(true)`）结束目标；不引入第三方依赖。
