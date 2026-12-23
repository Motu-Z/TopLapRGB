# 键盘布局文件规范

本规范定义 `TopLapRGB` 键盘布局文件 `layouts/<id>.json` 的命名、数据结构、坐标约束与提交流程。

## 1. 文件位置与命名

布局文件统一置于 `layouts/` 目录下，文件名与顶层字段 `id` 严格一致，使用小写字母、数字和短横线（`[a-z0-9-]+`）。

| 类别 | `category` | 命名格式 | 示例 |
| --- | --- | --- | --- |
| 笔记本内置键盘 | `laptop` | `<厂商>-<模具/配列>-<键数>[-<变体>]` | `tongfang-gm5-85`、`tongfang-ansi-101`、`tongfang-iso-102` |
| 外接键盘 | `keyboard` | `<品牌>-<型号>[-<变体/配列>]` | `langtu-t98`、`rk-r75-ansi`、`keychron-q1-iso` |
| 通用回退布局 | `keyboard` | `generic-<配列>-<键数>` | `generic-ansi-87`、`generic-ansi-104` |

配列标识符含义：

* `ansi`：一字形横回车，长左 Shift（`\` 位于回车上方）。
* `iso`：倒 L 形大回车，短左 Shift。
* `jis`：日式配列。

键数按实际物理按键总数标注。

## 2. 文件结构与示例

每个布局由单个 JSON 文件描述（UTF-8 无 BOM，LF 换行）。

```json
{
  "id": "example-ansi-2",
  "name": "Example 2-Key ANSI",
  "category": "keyboard",
  "defaultGap": 0.005,
  "width": 1.0,
  "height": 0.4975,
  "coordOrigin": "topLeft",
  "zones": [
    { "id": 0, "name": "main" }
  ],
  "leds": [
    { "index": 0, "id": "A", "label": "A", "x": 0.0, "y": 0.0, "width": 0.4975, "height": 0.4975, "zone": 0 },
    { "index": 1, "id": "B", "label": "B", "x": 0.5025, "y": 0.0, "width": 0.4975, "height": 0.4975, "zone": 0 }
  ]
}
```

## 3. 顶层字段

| 字段 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `id` | `string` | 是 | 全局唯一，匹配 `^[a-z0-9]+(-[a-z0-9]+)*$`，与文件名一致 |
| `name` | `string` | 是 | 界面展示名称，简洁标明品牌/型号、键数与配列 |
| `category` | `string` | 是 | 枚举值：`laptop` 或 `keyboard` |
| `defaultGap` | `number` | 是 | 默认键帽间距（相对 `width` 的比例），标准值为 `0.005` |
| `width` | `number` | 是 | 画布总宽，大于 `0`；标准写法为 `1.0` |
| `height` | `number` | 是 | 画布总高，大于 `0`，应等于所有按键 `y + height` 的最大值 |
| `coordOrigin` | `string` | 是 | 固定为 `"topLeft"`（左上角为 `(0, 0)`，`x` 向右、`y` 向下递增） |
| `unit` | `string` | 否 | 非归一化源文件可标注单位，如 `"mm"` 或 `"u"` |
| `zones` | `array` | 是 | 分区定义数组，见第 5 节 |
| `leds` | `array` | 是 | 按键定义数组，见第 6 节 |

## 4. 坐标与间距约束

* **坐标系**：推荐直接输出 `width: 1.0` 的归一化坐标；若提交毫米或 `1u` 比例坐标，加载器按 `width` 等比归一化。
* **几何约束**：每个按键须满足 `x >= 0`、`y >= 0`、`width > 0`、`height > 0`、`x + width <= layout.width`、`y + height <= layout.height`。
* **无重叠**：任意两颗按键的矩形包围盒不得相交。
* **默认间距**：相邻常规按键间距统一为 `0.005`（宽度的 `0.5%`）；功能区、编辑区、小键盘之间的物理分隔可保留 `0.25u–0.5u` 的额外间距。

## 5. 分区定义（`zones`）

`zones[].name` 使用固定英文键供前端本地化映射。每个布局仅声明实际包含的分区，`id` 语义全局固定：

| `id` | `name` | 归属按键 |
| --- | --- | --- |
| `0` | `main` | 字母、数字、标点、空格、修饰键（`Ctrl` / `Alt` / `Shift` / `Win` / `Fn` / `Menu` / `Copilot`）、`Tab`、`Caps`、`Enter`、`Backspace` |
| `1` | `function` | `Esc`、`F1`–`F12`、`PrtSc`、`Sc`、`ScrLk`、`Pause`、`Ins`、`Del`、`Home`、`End`、`PgUp`、`PgDn` |
| `2` | `arrows` | `Up`、`Down`、`Left`、`Right` |
| `3` | `numpad` | `NumLock`、`Num0`–`Num9`、`NumDot`、`NumDiv`、`NumMul`、`NumMinus`、`NumPlus`、`NumEnter` |

## 6. 按键条目（`leds`）

| 字段 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `index` | `integer` | 是 | 从 `0` 开始连续递增，全局无重复 |
| `id` | `string` | 是 | 布局内唯一的稳定键位标识（PascalCase） |
| `label` | `string` | 是 | 键帽展示文本 |
| `x` / `y` | `number` | 是 | 按键左上角坐标 |
| `width` / `height` | `number` | 是 | 按键宽高 |
| `zone` | `integer` | 是 | 引用 `zones[].id` 中的有效值 |

### 6.1 常用 `id` 命名

* **字母键**：`A`–`Z`
* **主数字键**：`D0`–`D9`
* **符号键**：`Tilde`、`Minus`、`Equal`、`BracketL`、`BracketR`、`Backslash`、`Semicolon`、`Quote`、`Comma`、`Period`、`Slash`
* **左右成对修饰键**：`ShiftL` / `ShiftR`、`CtrlL` / `CtrlR`、`AltL` / `AltR`、`WinL` / `WinR`
* **小键盘键**：`NumLock`、`Num0`–`Num9`、`NumDot`、`NumDiv`、`NumMul`、`NumMinus`、`NumPlus`、`NumEnter`
* **方向键**：`Up`、`Down`、`Left`、`Right`
* **其他功能键**：`Esc`、`F1`–`F12`、`Tab`、`CapsLock`、`Backspace`、`Enter`、`Space`、`Fn`、`Menu`、`Copilot`、`Insert`、`Del`、`Home`、`End`、`PgUp`、`PgDn`、`PrtSc`、`ScrLk`、`Pause`、`ScreenCapture`

### 6.2 `label` 展示规范

统一使用首字母大写形式，不混用全大写，不添加 `L` / `R` 前缀：

| 按键 | `label` | 按键 | `label` |
| --- | --- | --- | --- |
| 字母 | `A`–`Z` | 主数字 | `1 !`、`2 @` … `0 )` |
| 方向键 | `↑`、`↓`、`←`、`→` | 空格 | `Space` |
| 修饰键 | `Ctrl`、`Alt`、`Shift`、`Win`、`Fn`、`Menu`、`Copilot` | 常用控制键 | `Esc`、`Tab`、`Caps`、`Enter`、`Backspace` |
| 编辑/功能 | `Ins`、`Del`、`Home`、`End`、`PgUp`、`PgDn` | 系统键 | `PrtSc`、`ScrLk`、`Pause`、`Sc` |
| 小键盘 | `Num`、`0`–`9`、`.`、`/`、`*`、`-`、`+`、`Enter` | 标点 | `` ` ~ ``、`- _`、`= +`、`[ {`、`] }`、`\ \|` |

### 6.3 与硬件协议的边界

`leds[].index` 仅表示布局内的逻辑顺序，与设备驱动的硬件 LED 偏移相互独立。实际点亮映射由对应驱动按 `id` 绑定；新增 `id` 需在驱动侧核对真实硬件偏移后方可标为已验证。

## 7. 标准 ANSI `1u` 键宽参考

主键盘区单行总宽为 `15u`：

| 行 | 键宽分布（单位 `u`） | 合计 |
| --- | --- | --- |
| 数字行 | `` ` `` `1` + `1`–`=` `12×1` + `Backspace` `2` | `15u` |
| Q 行 | `Tab` `1.5` + `Q`–`]` `12×1` + `\` `1.5` | `15u` |
| A 行 | `Caps` `1.75` + `A`–`'` `11×1` + `Enter` `2.25` | `15u` |
| Z 行 | `ShiftL` `2.25` + `Z`–`/` `10×1` + `ShiftR` `2.75` | `15u` |
| 底行 | `CtrlL` `1.25` + `WinL` `1.25` + `AltL` `1.25` + `Space` `6.25` + `AltR` `1.25` + `WinR`/`Fn` `1.25` + `Menu` `1.25` + `CtrlR` `1.25` | `15u` |

## 8. 可选驱动扩展字段

以下字段由具体驱动解释，缺省时使用驱动基线映射；提交含这些字段的布局时应在 `devices.json` 限定对应机型，避免不同模具混用：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `slot_overrides` | `object` | 键位 `id` 到硬件槽位偏移的覆盖映射，例如 `{ "Home": 377 }` |
| `mirrors` | `object` | 源槽位到镜像目标槽位的映射；值可为单个整数或整数数组，例如 `"5": 29` 等价于 `"5": [29]`，一对多写作 `"5": [29, 53]` |
| `unlit` | `string[]` | 该布局无灯位或需从驱动映射中排除的键位 `id` |

示例：

```json
{
  "slot_overrides": { "Home": 377, "Down": 337 },
  "mirrors": { "5": [29, 53], "345": 321 },
  "unlit": ["ISO_Backslash"]
}
```

## 9. 贡献流程与校验清单

1. 复制 `layouts/` 中最接近的布局文件并按第 1 节重命名。
2. 调整 `name`、`category`、`zones` 与各按键的坐标、`id`、`label`、`zone`。
3. 用浏览器打开 `tools/LayoutPreview.html` 拖入布局文件预览轮廓、分区与逐键位置；在应用设置页切换至新布局复核实际效果；若涉及新设备协议或新增键位 `id`，同步附带 `TopLapRgb.Diag --json` 输出。
4. 通过下方检查项后提交 Pull Request。

### 提交前检查清单

* \[ \] 文件路径为 `layouts/<id>.json`，且与顶层 `id` 一致
* \[ \] 文件编码为 UTF-8 无 BOM，换行符为 LF，JSON 语法有效
* \[ \] `index` 从 `0` 连续递增无重复，`id` 无重复
* \[ \] 所有按键无重叠，外边界与 `width` / `height` 吻合
* \[ \] `zones` 仅使用第 5 节定义的 `id` 与英文键名
* \[ \] `label` 符合第 6.2 节统一格式
* \[ \] PR 说明中已标注是否经真机逐键测试（及新增键位 `id` 的映射状态）