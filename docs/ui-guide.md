# city-maker UI 开发指南

## 技术架构

- CS2 UI 为 **Coherent Gameface**；模组 UI 使用游戏提供的 React 18.3.1 +
  SCSS Modules，通过 `cs2/api` 的 ValueBinding/TriggerBinding 与 C# 通信，通过
  `cs2/ui` 使用原生组件。
- 参数设置由 `ModSetting` 渲染到 **选项 → city-maker**；CM 面板只做状态与操作。
- UI 模块通过 `CityMaker` 组读取 `panelState`，发送 `start` / `stop` 触发。

## Options 与本地化

- `CityMakerSettings : ModSetting`：`[FileLocation("ModsSettings/CityMaker/CityMaker")]`，
  四组参数 + “重置为默认参数”。
- ModSetting id 为 `CityMaker.CS2MCP.Mod`；本地化键为 `Options.SECTION[id]`、
  `Options.GROUP[id.GroupName]`、`Options.OPTION[id.Property]`、
  `Options.OPTION_DESCRIPTION[id.Property]`。
- 显示名统一写 `city-maker`（不加大小写转换、不加中文翻译）。Options 侧栏全局样式
  `.item_pq7 { text-transform: uppercase }` 会让原生条目视觉上全大写，模组侧无需覆盖。
- 中英文案位于嵌入资源 `CS2MCP.Bridge/Locales/zh-HANS.json` / `en-US.json`，在 `OnLoad`
  中通过 `MemorySource` 注册。
- 注册顺序：创建设置 → 注册本地化 → `RegisterInOptionsUI()` →
  `AssetDatabase.global.LoadSettings` → 从 `config.json` 同步 → `ApplyAndSave()`。
- `Apply()` 将设置写回 `ModsData/CityMaker/config.json`；规划器与 HTTP 接口读取该文件。

## 原生组件（`cs2/ui` 运行时导出）

| 组件 | 用途 | 常用属性 |
| ---- | ---- | -------- |
| `Panel` | 可拖拽面板（内部自带滚动） | `header` / `onClose` / `draggable` / `initialPosition`（0–1 归一化） |
| `PanelSectionRow` | 左右信息行 | `left` / `right` / `className` |
| `PanelFoldout` | 折叠分区 | `header` / `initialExpanded` |
| `Button` | 按钮 | `variant`（`round`/`floating`/`primary`/`flat`/`default`）、`disabled`、`onSelect`、`tooltipLabel` |
| `Tooltip` | 悬停提示 | `tooltip` / `direction` |

- `InfoRow` / `InfoSectionFoldout` 仅是 TS 类型别名，运行时不存在；使用
  `PanelSectionRow` / `PanelFoldout`。不要重复嵌套 `Scrollable`。
- `variant="round"` 为透明样式；`variant="floating"` 是游戏原生 40rem、6rem 圆角的
  图标按钮。
- 如需复选框，可从 game-ui 获取 `Checkbox`：
  `getModule("game-ui/common/input/toggle/checkbox/checkbox.tsx", "Checkbox")`；
  当前参数开关均在 Options 中，无需自绘。

## 样式约定

- 使用 `rem` 与游戏变量：`--fontSizeM/S/L/XL`、`--fontScale`、`--textColor`、
  `--menuText1Normal`、`--accentColorNormal`、`--panelColorNormal`。
- 单行状态：`white-space: nowrap`、`overflow: hidden`、`coh-font-fit-mode: shrink`，
  完整文本放入 `Tooltip`。
- `sass` 锁定 **1.78.0**；高版本会生成 Gameface 无法解析的 CSS Color 4 语法。
- Gameface 避免使用：`grid-template-columns: 1fr`、`word-break`、`inset`、
  `flex-flow`、含 `var(...)` 的简写属性（改长属性，如 `background-color`）。
- CM 面板借鉴 Bootstrap 的视觉风格（本地 SCSS 的 4/8/12rem 间距、6rem 圆角、
  card/alert/progress/button 层次），不引入 Bootstrap 依赖或全局样式。

## 当前面板结构

- `ui/src/mods/cityMakerTopLeft.tsx`：`Button variant="floating"` 入口（始终显示）+
  `Panel`；顶部“道路 / 公共服务”双 Tab（`Button variant="flat"` + `selected`）。
  道路 Tab：状态卡片（阶段/进度、成功/失败、已建路段、已拆道路、单行消息；消息与
  阶段名重复时不显示）、异常 alert（`ledgerCorrupt` / `ledgerDirty` / `ledgerSaveError`
  / `configIssue`）、未生成时的单一“开始生成”按钮与失败摘要（前 3 条）；`ledger > 0`
  后隐藏“开始生成”按钮。公共服务 Tab：公共服务状态卡片（阶段/进度、成功/失败、
  已建公共服务、单行消息）、相同异常 alert、道路已生成且公共服务未生成时的“开始生成
  公共服务”按钮、说明提示与失败摘要；`services.generated` 后隐藏按钮只查看结果。
  账本异常时禁用开始按钮。
- `CS2MCP.Bridge/CityMakerUISystem.cs`：`PanelStateJson()` 精简快照（不含 `plan`，
  含 `services` 嵌套状态），空闲时按状态版本推送、运行中约 10 Hz 节流；完整
  `StatusJson()` 仅供 HTTP 接口。UI 触发绑定为 `start`（道路）与 `startServices`
  （公共服务）。
