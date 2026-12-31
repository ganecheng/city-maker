# CityMaker UI 开发指南

## 技术架构

CS2 UI 引擎为 **Coherent Gameface**（Chromium 内核），模组 UI 使用 React 18.3.1（游戏运行时提供，模组仅编译期依赖）+ SCSS Modules，通过 `cs2/api` 的 ValueBinding/TriggerBinding 与 C# 通信，通过 `cs2/ui` 使用游戏原生组件。

## 可用原生组件（`cs2/ui`）

| 组件 | 用途 | 关键属性 |
|------|------|---------|
| `Panel` | 可拖拽面板容器 | `header` / `onClose` / `draggable` |
| `Button` | 通用按钮/开关 | `variant`("flat"\|"primary"\|"round"\|"default"…) / `selected` / `onSelect` / `tooltipLabel` |
| `FloatingButton` | 浮动图标按钮 | `src` / `tinted` |
| `Dropdown` / `DropdownItem` | 下拉选择 | `content` / `value` / `selected` / `onChange` |
| `InfoRow` | 信息行（左/中/右三列） | `left` / `center` / `right` / `tooltip` |
| `InfoSectionFoldout` | 可折叠分区 | `header` / `initialExpanded` |
| `Scrollable` | 可滚动容器 | `vertical` / `horizontal` |
| `Tooltip` | 悬浮提示 | `tooltip` / `direction` |
| `ConfirmationDialog` | 确认对话框 | `title` / `message` / `onConfirm` / `onCancel` |

### 开关实现

`cs2/ui` 无独立 Toggle/Checkbox 组件。使用 `Button` + `selected`：

```tsx
<Button
  variant="flat"
  selected={draftConfig.allowSteepCorridor}
  onSelect={() => updateConfigBool("allowSteepCorridor", !draftConfig.allowSteepCorridor)}
  tooltipLabel="允许隧道走廊跨度包含陡坡"
>
  允许隧道走廊跨陡坡
</Button>
```

> `ToggleField`（`cs2/bindings` 中 `WidgetType.ToggleField`）仅用于游戏原生 Options 菜单，不适合自定义浮动面板。

## 改进清单

| 当前 | 目标 |
|------|------|
| `<button>` | `Button`（原生风格、音效、手柄） |
| `<div>` 面板 | `Panel`（可拖拽、标题栏、关闭按钮） |
| `<details>` | `InfoSectionFoldout` |
| `<div>` 状态行 | `InfoRow` |
| `overflow-y: auto` | `Scrollable` |
| `<input type="checkbox">` | `Button` + `selected` |
| `title` 属性 | `Tooltip` 组件 |
| SCSS `rem` 单位 | `px`（Gameface 中 `rem` 行为不确定） |
| sass 未锁定 | 锁定 1.78（防 CSS Color 4 不兼容） |

## 重构示例

```tsx
// 按钮
<Button variant="round" onSelect={() => setOpen(v => !v)} tooltipLabel="CityMaker">CM</Button>

// 面板
<Panel header="CityMaker 自动路网" onClose={() => setOpen(false)} draggable>
  <Scrollable vertical>{/* ... */}</Scrollable>
</Panel>

// 状态行
<InfoRow left={label} right={`${state.processed} / ${state.total}`} />

// 开关
<Button variant="flat" selected={enabled} onSelect={() => toggle()}>允许隧道走廊跨陡坡</Button>

// 折叠区
<InfoSectionFoldout header="参数设置" initialExpanded>{/* ... */}</InfoSectionFoldout>
```

```scss
// rem → px
.cmButton { width: 44px; height: 44px; font-size: 16px; }
```

## 注意事项

- Sass 锁定 1.78：更高版本生成 CSS Color 4 语法，Gameface 无法解析
- React 锁定 18.3.1：游戏运行时提供 React
- SCSS 直接编译：不通过 bundler CSS 处理（会重写 Gameface 不支持的 `inset`/`flex-flow`）

## 参考项目

| 项目 | 说明 |
|------|------|
| [greenfield-mod-template](https://github.com/CitiesSkylinesModding/greenfield-mod-template) | MIT-0 现代模组模板，C# + React UI + 测试链，最佳实践参考 |
| [RoadBuilder-CSII](https://github.com/JadHajjar/RoadBuilder-CSII) | 复杂多面板 UI 设计参考 |
| [Carto](https://github.com/taipei-native/Carto) | 集成到游戏 Options 菜单的方案 |
| [HallOfFame](https://github.com/toverux/HallOfFame) | 基于 greenfield 模板，bun 构建 |
