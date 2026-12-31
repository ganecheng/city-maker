# city-maker UI 开发指南

## 技术架构

CS2 UI 引擎为 **Coherent Gameface**，模组 UI 使用 React 18.3.1（游戏运行时提供，模组仅编译期依赖）+ SCSS Modules，通过 `cs2/api` 的 ValueBinding/TriggerBinding 与 C# 通信，通过 `cs2/ui` 使用游戏原生组件。

当前界面分工：

- **参数设置**：使用 `ModSetting` 注册到游戏原生 **选项（Options）** 菜单，由游戏渲染滑条/开关/按钮，见 `CS2MCP.Bridge/CityMakerSettings.cs`。
- **左上角 CM 面板**：只保留状态、进度、开始/停止、失败摘要与少量常用按钮，单行显示状态文字。

## 参数设置（Options 菜单）

`CityMakerSettings : ModSetting` 的关键约定：

- `[FileLocation("ModsSettings/CityMaker/CityMaker")]`。
- `[SettingsUIGroupOrder]` / `[SettingsUIShowGroupName]` 定义分组；属性用 `[SettingsUISection(group)]`
  与 `[SettingsUISlider(min, max, step)]`、`[SettingsUIButton]`、`[SettingsUIConfirmation]`。
- ModSetting `id = 程序集名 + "." + 命名空间 + "." + 类型名`（本模组为 `CityMaker.CS2MCP.Mod`），
  本地化键为 `Options.SECTION[id]`、`Options.GROUP[id.GroupName]`、
  `Options.OPTION[id.Property]`、`Options.OPTION_DESCRIPTION[id.Property]`。
- 界面显示名统一写精确的 `city-maker`（不加大小写转换、不加中文翻译）；
  `Options.SECTION[...]` 与 CM 面板标题/提示均使用该名称。
- CM 面板标题用 `panelTitle { text-transform: none }` 覆盖游戏 `Panel` 主题的
  `text-transform: uppercase`，保证显示小写。
- 原生 Options 侧栏条目由游戏全局样式 `.item_pq7 { text-transform: uppercase }` 渲染，
  无法只针对本模组条目覆盖；`Options.SECTION[...]` 的原始值已是 `city-maker`，视觉上的
  全大写是游戏主题行为。
- 本地化词条放在嵌入资源 `CS2MCP.Bridge/Locales/zh-HANS.json` / `en-US.json`，在 `OnLoad`
  中通过 `LocalizationManager.AddSource(localeId, new MemorySource(entries))` 注册。
- 注册顺序：`new CityMakerSettings(this)` → 注册本地化 → `RegisterInOptionsUI()` →
  `AssetDatabase.global.LoadSettings(Name, instance, defaults)` → 从 `config.json` 同步 →
  `ApplyAndSave()`。
- `Apply()` 中把设置写回 `CityMakerConfig` 并保存 `ModsData/CityMaker/config.json`；
  规划器与 HTTP 接口仍读取该文件。

## 可用原生组件（`cs2/ui` 运行时导出）

| 组件 | 用途 | 关键属性 |
|------|------|---------|
| `Panel` | 可拖拽面板容器（内部已包 Scrollable） | `header` / `onClose` / `draggable` / `initialPosition`（0–1 归一化坐标） |
| `PanelSectionRow` | 信息行（左/右） | `left` / `right` / `className` |
| `PanelFoldout` | 可折叠分区 | `header` / `initialExpanded` |
| `Button` | 通用按钮/开关 | `variant`（`"round"` / `"primary"` / `"flat"` / `"default"`） / `selected` / `disabled` / `onSelect` / `tooltipLabel` |
| `Tooltip` | 悬浮提示 | `tooltip` / `direction` |
| `Scrollable` | 可滚动容器 | `vertical` / `horizontal` |

> 注意：`InfoRow` / `InfoSectionFoldout` 只是 TS 类型别名，`cs2/ui` 运行时并不导出；
> 应使用 `PanelSectionRow` / `PanelFoldout`。`Panel` 已自带滚动，不要重复嵌套 `Scrollable`。
> `variant="round"` 的 `Button` 是透明样式，需要自定义背景/边框。

### 自定义面板中的开关（如需）

`cs2/ui` 无独立 Toggle/Checkbox 运行时导出；原生复选框可从 game-ui 模块获取：

```tsx
const Checkbox = getModule(
  "game-ui/common/input/toggle/checkbox/checkbox.tsx",
  "Checkbox",
);
```

当前参数开关都在原生 Options 菜单中，由 `ModSetting` 自动渲染，无需在 CM 面板自绘。

## 样式约定

- 使用 `rem` 与游戏 CSS 变量：`--fontSizeM/S/L/XL`、`--fontScale`、`--textColor`、
  `--menuText1Normal`、`--accentColorNormal`、`--accentColorLight`、`--panelColorNormal`。
- 状态文字单行：`white-space: nowrap`、`overflow: hidden`、`coh-font-fit-mode: shrink`，
  完整内容放入 `Tooltip`。
- `sass` 锁定 **1.78.0**：更高版本会生成 CSS Color 4 语法，Gameface 无法解析。
- 编译不通过 bundler CSS 处理；Gameface 不支持/不可靠的写法：
  - `grid-template-columns: 1fr`（改用纵向 flex）
  - `word-break`
  - `inset`
  - `flex-flow`
  - 含 `var(...)` 的简写属性（如 `border-color: var(...)`、`background: var(...)`），
    需写长属性（`border-top-color` 或 `background-color`）

## 当前 CM 面板结构

- `ui/src/mods/cityMakerTopLeft.tsx`：CM 入口按钮（`Button variant="floating"`，
  使用游戏原生 `--floatingToggleSize=40rem` / `--floatingToggleBorderRadius=6rem`
  的圆角矩形图标样式）+ `Panel`；内容为阶段/进度行、进度条、成功/失败、已建路段、
  单行消息（Tooltip）、开始生成/停止按钮、Options 提示、失败摘要 `PanelFoldout`
  （最多 3 条）；发生拆除时额外显示一行“已拆道路”计数，数据来自账本/状态的
  `demolished` 字段；账本损坏（`ledgerCorrupt`）或保存失败（`ledgerSaveError`）时显示
  错误提示并禁用开始按钮；配置隔离/恢复问题（`configIssue`）也会在面板显示提示。
- 状态推送：`CityMakerUISystem` 使用 `PanelStateJson()` 精简快照（不含 `plan`，失败
  只带前 3 条），状态变化时立即推送，任务运行中每 6 帧（约 10 Hz）节流推送；
  `StatusJson()` 的完整快照仅供 HTTP `/citymaker/*` 接口使用。
- `ui/src/mods/cityMakerTopLeft.module.scss`：上述 rem 与游戏变量样式。
- `CS2MCP.Bridge/CityMakerUISystem.cs`：只暴露 `panelState` 值绑定与 `start` / `stop`
  触发，不再承载配置表单。

## 参考项目

| 项目 | 说明 |
|------|------|
| [greenfield-mod-template](https://github.com/CitiesSkylinesModding/greenfield-mod-template) | MIT-0 现代模组模板，C# + React UI + 测试链，最佳实践参考 |
| [RoadBuilder-CSII](https://github.com/JadHajjar/RoadBuilder-CSII) | 复杂多面板 UI 设计参考 |
| [Carto](https://github.com/taipei-native/Carto) | 集成到游戏 Options 菜单的方案 |
| [HallOfFame](https://github.com/toverux/HallOfFame) | 基于 greenfield 模板，bun 构建 |
