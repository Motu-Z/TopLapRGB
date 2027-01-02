# 键盘布局文件规范

本规范定义 `TopLapRGB` 键盘布局的三层结构：`layouts/templates/<template>.json`（u 单位基础模板）、`layouts/<id>.json`（布局定义）与 `devices/<vendor>.json`（设备与布局映射）。

## 1. 三层结构

| 层级 | 位置 | 职责 |
| --- | --- | --- |
| 基础模板 | `layouts/templates/<template>.json` | 以标准键距 `1u` 为单位的物理键位（`x` / `y` / `w` / `h`）与语义 `id`；定义 `gap` 与 `zones` |
| 布局定义 | `layouts/<id>.json` | 通过 `template` 引用模板，可用 `overrides` 做增删改，并携带驱动扩展字段 |
| 设备映射 | `devices/<vendor>.json` | 声明 VID / PID / DMI 与 `profile`（布局 id）对应关系，详见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md) |

加载 `layouts/<id>.json` 时，`KeyboardLayout.LoadFile` 读取同目录 `templates/<template>.json` 合并 `overrides`，再按按键包围盒归一化为 `0..1` 坐标。前端与驱动看到的 `KeyboardLayout` 语义不变（`leds[].x` / `y` 为中心点，`width` / `height` 分别相对画布宽高归一化）。旧格式 `leds` / `rows` 仍可继续加载。

## 2. 文件位置与命名

布局定义置于 `layouts/`，模板置于 `layouts/templates/`，文件名与顶层 `id` 严格一致，使用小写字母、数字和短横线（`[a-z0-9-]+`）。

| 类别 | `category` | 命名格式 | 示例 |
| --- | --- | --- | --- |
| 笔记本内置键盘 | `laptop` | `<厂商>-<模具/配列>-<键数>[-<变体>]` | `tongfang-gm5-ansi-85`、`tongfang-ansi-101` |
| 外接键盘 | `keyboard` | `<品牌>-<型号>[-<变体/配列>]` | `langtu-t98`、`rk-r98-ansi`、`aula-win60se-split` |
| 通用回退布局 | `keyboard` | `generic-<配列>-<键数>` | `generic-ansi-87`、`generic-ansi-104` |

模板 id 按配列族命名，例如 `ansi-104`、`ansi-87`、`ansi-98`、`ansi-60`、`laptop-ansi-101`、`laptop-ansi-85`。`ansi-98` 对应市售 98 键紧凑配列族；RK R98 实际有 99 个物理键（功能行含 `Insert`），因此模板展示名按实际键数标为 99 键，id 仍沿用配列族名。

配列标识符含义：

* `ansi`：一字形横回车，长左 Shift（`\` 位于回车上方）。
* `iso`：倒 L 形大回车，短左 Shift。
* `jis`：日式配列。

键数按实际物理按键总数标注。

## 3. u 单位基础模板

模板为单个 JSON 文件（UTF-8 无 BOM，LF）：

```json
{
  "format": "toplaprgb.layout-template",
  "version": 1,
  "id": "example-ansi-2",
  "name": "Example 2-Key ANSI",
  "category": "keyboard",
  "gap": 0.005,
  "zones": [
    { "id": 0, "name": "main" }
  ],
  "keys": [
    { "id": "A", "label": "A", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 },
    { "id": "B", "label": "B", "x": 1, "y": 0, "w": 1, "h": 1, "zone": 0 }
  ]
}
```

| 字段 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `format` | `string` | 是 | 固定 `"toplaprgb.layout-template"` |
| `version` | `integer` | 是 | 当前为 `1` |
| `id` | `string` | 是 | 与文件名一致，仅允许字母、数字、`-`、`_` |
| `name` | `string` | 否 | 缺省取 `id` |
| `category` | `string` | 否 | `keyboard` 或 `laptop`，缺省 `keyboard` |
| `gap` | `number` | 否 | 归一化间距，取值 `(0, 0.5)`，缺省 `0.005` |
| `zones` | `array` | 否 | 分区定义；缺省为 4 个默认分区。`id` 语义见第 5 节 |
| `keys` | `array` | 是 | 非空按键列表，每个按键含 `id`、`label`、`x`、`y`、`w`、`h`、`zone` |

字段约束：

* `keys[].id` 模板内唯一（不区分大小写），缺失或重复在加载时以中文报错。
* `w` / `h` 必须为正数；`x` / `y` 可为负值，归一化前按全部按键包围盒平移到原点。
* `label` 缺省取 `id`；`zone` 缺省 `-1`（由 `FromNormalized` 按坐标推断），否则须在 `zones` 范围内。
* 归一化规则：取全部按键包围盒 `widthU × heightU`，`unit = 1 / widthU`；每个键在归一化空间按 `x - minX` / `y - minY` 定位，位于包围盒左 / 右 / 上 / 下外缘的边不缩进，其余内边各缩进 `gap / 2`；归一化画布 `width = 1`、`height = heightU * unit`（即模板宽高比）。

## 4. 布局定义

布局定义引用模板并可选叠加 `overrides` 与驱动扩展字段：

```json
{
  "format": "toplaprgb.layout",
  "version": 2,
  "id": "langtu-t98",
  "name": "LANGTU T98 RGB (ANSI)",
  "category": "keyboard",
  "template": "ansi-104",
  "overrides": {
    "remove": ["Home", "WinR"],
    "rename": [
      { "from": "Menu", "to": "Fn", "label": "Fn" }
    ]
  }
}
```

`langtu-t98` 的型号名中的「98」不是键数：协议映射 104 个 `key_index`（31、96 留空），实际 102 个物理灯位；因此以 `ansi-104` 为模板通过 `overrides` 差分化表达，避免复制一份几乎相同的几何。

| 字段 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `format` | `string` | 是 | 固定 `"toplaprgb.layout"` |
| `version` | `integer` | 是 | 当前为 `2` |
| `id` | `string` | 是 | 与文件名一致 |
| `name` | `string` | 是 | 界面展示名称 |
| `category` | `string` | 否 | `laptop` 或 `keyboard` |
| `template` | `string` | 是 | 引用的模板 id；不得与 `leds` 同时声明 |
| `overrides` | `object` | 否 | 见第 4.1 节 |
| `zones` | `array` | 否 | 定义侧不再重复声明，分区取自模板 |
| `slot_overrides` / `mirrors` / `unlit` | — | 否 | 驱动扩展字段，见第 8 节 |

### 4.1 `overrides`

按固定顺序执行：`remove` → `rename` → `move` → `resize` → `add`。所有引用按键的操作均按 `id`（不区分大小写）查找。

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `remove` | `string[]` | 要移除的按键 `id` |
| `rename` | `object[]` | `{ "from": id, "to"?: id, "label"?: string, "zone"?: int }`，至少指定 `to` / `label` / `zone` 之一；`from` 须存在，`to` 不得与现有 `id` 冲突 |
| `move` | `object[]` | `{ "id": id, "x"?: number, "y"?: number }`，坐标单位为 `u`，至少指定一项 |
| `resize` | `object[]` | `{ "id": id, "w"?: number, "h"?: number }`，宽高必须为正数 |
| `add` | `object[]` | `{ "id": id, "label"?: string, "x": number, "y": number, "w": number, "h": number, "zone"?: int }`，`id` 不得已存在 |

加载报错为中文并带文件上下文：引用的模板不存在或模板 `id` 不一致、同时声明 `template` 与 `leds`、`overrides` 出现未知字段或非数组、目标按键不存在（“引用了不存在的按键”）、`rename` / `move` / `resize` 未指定任何字段、`add` / `rename` 目标 `id` 已存在、宽高非正、`zone` 越界、`gap` 过大导致按键无有效宽高。

### 4.2 旧格式兼容

`layouts/<id>.json` 若无 `template` 字段，按旧格式解析：

| 字段 | 类型 | 必填 | 约束与说明 |
| --- | --- | --- | --- |
| `id` | `string` | 是 | 全局唯一，匹配 `^[a-z0-9]+(-[a-z0-9]+)*$`，与文件名一致 |
| `name` | `string` | 是 | 界面展示名称 |
| `category` | `string` | 是 | `laptop` 或 `keyboard` |
| `defaultGap` | `number` | 是 | 标准值为 `0.005` |
| `width` / `height` | `number` | 是 | 画布总宽高，大于 `0` |
| `coordOrigin` | `string` | 是 | 固定为 `"topLeft"` |
| `zones` | `array` | 是 | 分区定义 |
| `leds` | `array` | 是 | 按键数组（或使用 `rows`），每键含 `index` / `id` / `label` / `x` / `y` / `width` / `height` / `zone` |

旧格式约束：`x >= 0`、`y >= 0`、`width > 0`、`height > 0`、`x + width <= layout.width`、`y + height <= layout.height`；任意两键矩形不得相交；`index` 从 `0` 连续递增无重复。新布局推荐使用模板 + 定义。

## 5. 分区定义（`zones`）

`zones[].name` 使用固定英文键供前端本地化映射。每个模板声明实际包含的分区，`id` 语义全局固定：

| `id` | `name` | 归属按键 |
| --- | --- | --- |
| `0` | `main` | 字母、数字、标点、空格、修饰键（`Ctrl` / `Alt` / `Shift` / `Win` / `Fn` / `Menu` / `Copilot`）、`Tab`、`Caps`、`Enter`、`Backspace` |
| `1` | `function` | `Esc`、`F1`–`F12`、`PrtSc`、`Sc`、`ScrLk`、`Pause`、`Insert`、`Del`、`Home`、`End`、`PgUp`、`PgDn` |
| `2` | `arrows` | `Up`、`Down`、`Left`、`Right` |
| `3` | `numpad` | `NumLock`、`Num0`–`Num9`、`NumDot`、`NumDiv`、`NumMul`、`NumMinus`、`NumPlus`、`NumEnter` |

## 6. 按键 `id` 与 `label` 规范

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

### 6.3 与硬件协议的关系

归一化后的 `leds[].index` 仅表示布局内的逻辑顺序（由模板键顺序与 `overrides` 合并结果决定），与设备驱动的硬件 LED 偏移相互独立。实际点亮映射由对应驱动按 `id` 绑定；新增 `id` 需在驱动侧核对真实硬件偏移后方可标为已验证。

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

以下字段由具体驱动解释，缺省时使用驱动基线映射；提交含这些字段的布局时应在 `devices/<vendor>.json` 限定对应机型，避免不同模具混用：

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

## 9. 工具

* **KLE 导入**：`python tools/kle_to_template.py <输入.json> --id <模板id> --name "<名称>" --out layouts/templates/<模板id>.json`。将 Keyboard Layout Editor 导出的 JSON 转为 `u` 模板，并在标准输出（写文件时为标准错误）打印检查摘要：键数、包围盒、重复 `id`、缺失 `id`（已回退 `KeyNNN`）。可选参数 `--category`、`--gap`、`--numpad-x`。
* **布局预览**：浏览器打开 `tools/LayoutPreview.html`，可同时拖入模板与布局定义文件（或旧格式布局），自动按 `template + overrides` 合并预览轮廓、分区与逐键位置。输出归一化 JSON 时会先去除模板合并元数据。
* **校键衔接**：`tools/KeySlotFinder` 与 `tools/TopLapRgb.Diag` 从 `devices/*.json` 读取映射并加载 `layouts/<id>.json`（支持模板定义）；Diag 的布局校验对模板解析后的结果按归一化中心点折算包围盒检查越界。

## 10. 贡献流程与校验清单

1. 从 `layouts/templates/` 选最接近的模板；差异较大时用 KLE 脚本生成新模板，或在 `layouts/<id>.json` 用 `overrides` 增减/调整键位。
2. 新建 `layouts/<id>.json` 布局定义，按第 2 节命名，填写 `name`、`category`、`template`、`overrides` 及驱动扩展字段。
3. 用 `tools/LayoutPreview.html` 拖入模板与定义文件预览；在应用设置页切换至新布局复核实际效果；若涉及新设备协议或新增键位 `id`，同步附带 `TopLapRgb.Diag --json` 输出。
4. 在 `devices/<vendor>.json` 登记设备条目与 `profile`（见 [`DEVICE_ADAPTER_GUIDE.md`](./DEVICE_ADAPTER_GUIDE.md)）。
5. 通过下方检查项后提交 Pull Request。

### 提交前检查清单

* \[ \] 模板位于 `layouts/templates/<id>.json`，`format` / `version` / `id` 正确，键 `id` 无重复
* \[ \] 布局定义位于 `layouts/<id>.json`，且与顶层 `id` 一致
* \[ \] 布局定义引用的 `template` 存在且 `id` 一致，`overrides` 不含未知字段、不引用不存在的按键
* \[ \] 文件编码为 UTF-8 无 BOM，换行符为 LF，JSON 语法有效
* \[ \] 合并后 `index` 从 `0` 连续递增无重复，`id` 无重复
* \[ \] 所有按键无重叠，外框与归一化后的 `width` / `height` 吻合
* \[ \] `zones` 仅使用第 5 节定义的 `id` 与英文键名
* \[ \] `label` 符合第 6.2 节统一格式
* \[ \] PR 说明中已标注是否经真机逐键测试（及新增键位 `id` 的映射状态）
