# city-maker

Cities: Skylines II 模组：自动在全图生成道路，遇到高速公路、铁路、输电线、河流时自动
下穿隧道，并自动连接路口。

当前状态：Phase 0（基座搭建与首次实机验证）。

## 目录结构

- `CS2MCP.Bridge/`：游戏内 C# 模组（fork 自 CS2MCP，Apache-2.0），新增 CityMaker 功能
- `mcp-server/`：CS2MCP 的 MCP 服务端（Node.js + TypeScript）
- `ui/`：CityMaker 游戏内面板（React + TypeScript + webpack，基于官方 UI 模板）
- `tests/`：CS2MCP 自带测试与回归脚本
- `docs/research.md`：可行性调研、需求对齐、工具链说明
- `scripts/build.ps1`：一键构建脚本（C# mod、UI、MCP 服务端）

## 构建与部署

前置条件：.NET SDK 8+、Node.js 18+。本机 SDK 在 `D:\DevTools\dotnet-sdk`（不在
PATH 上时由脚本自动探测）。

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

- C# 模组构建后自动部署到
  `%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\CityMaker`
- UI 构建输出到同一目录（需 `CSII_USERDATAPATH`，脚本会自动补默认值）
- 只编译不部署：`-NoDeploy`；跳过 UI：`-SkipUi`；跳过 MCP 服务端：`-SkipMcp`
- 停用模组：把 `Mods\CityMaker` 重命名为 `.CityMaker`

## 启动游戏调试

```powershell
powershell -ExecutionPolicy Bypass -File scripts\launch-game.ps1 -Wait
```

直接启动 `Cities2.exe`（设置 `SteamAppId=949230`、`SteamGameId=949230`，默认
`-disableModding -disableCodeModding-` 只加载本地 Mod），绕开 Steam 启动选项与
Paradox Launcher。Steam 未运行时会自动 `-silent` 启动，并等到日志出现新的
`System startup time` 与 `[Logged On` 才启动游戏。

调试档（借鉴 `D:\GitHub\placemaker\tools\suite`）：启动前把 `Settings.coc`、
`launcher-settings.json` 备份到 `.qwen/dev-run/settings-backup/`，本次运行改为
1600x900 窗口、关边缘滚动、关 vsync、关云/景深/运动模糊/LOD 淡入等；`-Wait`
退出时（或 `-RestoreOnly`）自动恢复用户原设置。有别的 Cities2.exe 或
Paradox Launcher 在跑时直接拒绝，不碰用户会话。退出后日志留在
`.qwen/dev-run/last-exit/`。

参数：`-AllMods` 加载整套播放集；`-DevMode` 追加 `-developerMode`；
`-KeepSettings` 不改用户显示/画质设置；`-RestoreOnly` 只恢复设置备份。

## 文档

- 设计、技术可行性与已确认需求：`docs/research.md`
- 后续待办与优先级路线图：`docs/roadmap.md`
- MCP 工具说明（继承自 CS2MCP）：`README-CS2MCP.md`

## 许可与致谢

- 本项目：MIT（见 `LICENSE`）
- 继承自 CS2MCP（Apache-2.0，见 `LICENSE-CS2MCP`），详见 `NOTICE`
- 隧道规划算法参考 CS2-NetworkTools（MIT，Copyright (c) 2025 Luca Rager）
