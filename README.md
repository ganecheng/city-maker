# city-maker

Cities: Skylines II 模组：一键在全图自动生成分级道路网，遇到高速公路、铁路、输电线、
河流时自动下穿隧道，并自动连接路口。

当前状态：Phase 0–4 收尾完成；全部 13 张内置地图实跑合计 48913 件道路全部成功、0 失败。

## 功能

- **全图分级路网**：主路 800 m（XL Road Divided，8 车道，40 m 宽）、次路 400 m
  （Large Road Divided，6 车道，32 m 宽）、支路 200 m（Large Road，6 车道，32 m 宽）全覆盖。
- **障碍自动下穿**：遇到高速公路、铁路、输电线、河流时，优先用隧道下穿；**近海/大水域边缘**
  （仅部分入水的大水域岸边网格边）也可作为下穿候选，隧道走廊可以穿过大水域边；完整处于
  大水域内部的网格边仍跳过，陡坡、建筑区域自动避让。
- **挡路道路先拆后建**：隧道规划遇到与既有普通道路冲突时不再直接放弃，而是记录要拆的
  挡路道路，生成前用游戏推土机管线先拆除再建隧道；坡道附近冲突的网格边仍自动移除。
- **自动路口**：网格道路在路口自动连接；启用无限资金与全地图/全里程碑/全预制体解锁。
- **安全留距**：坡道端点与隧道洞口距网格路口按路宽取 `max(44, 本路半宽 + 最大路半宽 20 + 12)`（主路 52 m、次/支路 48 m），高速/铁路/输电线额外净距与河岸净距均 8 m，地图边缘留距 600 m，避免路肩重叠与物体重叠。
- **自动暂停与异步规划**：点击开始后先暂停模拟并立即进入“规划中”，规划在后台线程基于
  主线程采集的地形/水域/既有路网快照计算，完成后回到主线程提交；规划失败或异常会恢复
  原速度。面板状态只在状态变化或运行中按 10 Hz 节流推送（不含 API 用的完整规划对象）。
  `/plan/city` 采用 single-flight（相同请求合并为一个任务、最多 4 个排队任务、后台
  计算并发 1），暂停期间可复用城市快照；Start/HTTP 超时会取消后台规划检查点。
- **持久化安全**：`config.json` 与 `ledger-<city>.json` 采用临时文件 + 原子替换 + `.bak`
  备份；主文件损坏时尝试从 `.bak` 恢复并保留损坏文件为 `.corrupt`（无备份的损坏配置会
  隔离为 `.corrupt` 后使用默认值并显示 `configIssue`），账本仍不可读时进入 fail-closed，
  阻止该城市再次生成；账本保存失败会进入 `ledgerSaveError` 并阻止再次生成。
- **CM 面板**：左上角 CM 按钮打开精简面板，只保留状态、进度、开始/停止、失败摘要与
  少量常用按钮；阶段/进度/消息等状态文字尽量单行显示。
- **参数配置**：规划参数已迁移到游戏原生 **选项 → city-maker** 菜单（`ModSetting`
  滑条/开关/重置），确认后写回 `config.json`；`/plan/city` 的查询参数仍可临时覆盖。
- **同城保护**：已经生成过道路的城市不会重复生成（账本存于 `ModsData/CityMaker`），
  需要重来时请重开一张新地图；不提供手动 demolish/重新生成功能。建路前为隧道让路而
  自动拆除的挡路既有道路不弹确认（按新地图流程处理），记录在账本 `demolished` 字段
  并计入面板“已拆道路”。

## 安装

### 从已构建版本安装

将模组文件夹（包含 `CityMaker.dll`、`CityMaker.mjs`、`CityMaker.css` 等）复制到：

```text
%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\CityMaker
```

然后正常启动 Cities: Skylines II（需要启用模组/Modding；不要加 `-disableModding`）。
本机调试脚本 `scripts\launch-game.ps1` 也会自动部署到该目录。

### 从源码构建

前置条件：.NET SDK 8+、Node.js 18+（本机 SDK 位于 `D:\DevTools\dotnet-sdk`，PATH 中
没有时由脚本自动探测），以及已安装的 Cities: Skylines II。

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

- C# 模组（fork 自 CS2MCP）自动部署到 `Mods\CityMaker`
- UI 构建输出到同一目录（基于官方 UI 模板，需要 `CSII_USERDATAPATH`，脚本自动补全）
- 跳过 MCP 服务端：`-SkipMcp`；只编译不部署：`-NoDeploy`；跳过 UI：`-SkipUi`
- 停用模组：把 `Mods\CityMaker` 重命名为 `.CityMaker`
- 开发模式（只加载本地 Mod、调试显示设置备份恢复）见 `scripts\launch-game.ps1`
- 回归测试：`pwsh -NoProfile -ExecutionPolicy Bypass -File tests\bridge-regressions.ps1`
  （覆盖 `GridPlanValidation` 12 项与 P0/P1 网格上限、请求过期/取消回调、异步完成、
  原子写与 `.bak` 恢复 35 项检查；Windows PowerShell 5.1 不支持源码中的 C# 语法，
  请使用 PowerShell 7）

## 使用

1. 进入任意城市或新开一张地图；模组会自动解锁全部地块/里程碑/预制体并开启无限资金。
2. 点击左上角 **CM** 按钮打开精简面板，点击 **开始生成**；如需调整规划参数，先到
   游戏暂停菜单的 **选项 → city-maker** 中设置。
3. 生成过程会自动暂停模拟，完成（通常数秒到十余秒，视地图与机器而定）后自动恢复。
4. 面板会显示：
   - 阶段与进度（单行）：规划中 / 批量提交中 / 原生回退中 / 已完成 等，以及
     `processed / total` 进度条
   - 成功/失败件数、已建路段数
   - 单行消息（悬停可看完整文本）
   - 失败摘要折叠区（最多显示前 3 条）
5. 同一城市生成过后再次点击“开始生成”会被拒绝；需要重来请新开地图。

## 参数配置

配置文件位置：

```text
%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\ModsData\CityMaker\config.json
```

- 首次进入城市时自动生成默认配置；推荐在游戏 **选项 → city-maker**
  中通过原生滑条/开关调整（包含“重置为默认参数”按钮），修改并保存后写回 `config.json`。
- 也可直接编辑 `config.json`；模组在下次规划及启动加载 Options 时会读取该文件。
- `/plan/city` 的查询参数（如 `maxTerrainSlope=0.16`）会覆盖本次调用的配置值。
- 参数会做范围校验：`primary`/`secondary`/`local` 的非零值最小为 200 m（0 表示关闭该级）；
  全图网格硬上限为 100 线/轴、15000 边、30000 个零件，超限时 `/plan/city` 返回 400 并提示
  增大间距或 `edgeMargin`；未知字段会被忽略。
- 配置当前为 v10：旧版 `config.json` 会自动迁移（v1 开启 `allowSteepCorridor`；v2 的默认
  `maxWaterWidth=180` / `edgeMargin=125` 升为 `300` / `800`；v3 的默认 `maxWaterWidth=300`
  升为 `400`；v4 的默认 `edgeMargin=800` 降为 `600`；v5 的默认
  `primary/secondary/local=500/250/125` 升为 `1000/500/250`；v6 的默认
  `primary/secondary/local=1000/500/250` 降为 `800/400/200`，默认
  `obstacleClearance` / `riverBankClearance=8` 升为 `20`；v7 的默认
  `crossingSpacing=1000` 降为 `600`；v8 的默认 `maxWaterWidth=400`、`waterDepth=0.5`、
  `maxTerrainSlope=0.15`、`sampleStep=25`、`riverBankClearance=20` 调整为
  `600` / `0.3` / `0.18` / `15` / `12`；v9 的默认 `obstacleClearance=20`、
  `riverBankClearance=12` 降为 `8` / `8`，已自定义的值保持不变）。

| 字段 | 默认值 | 说明 |
| --- | ---: | --- |
| `primary` | 800 | 主路间距（m），对应 XL Road Divided（8 车道，40 m 宽） |
| `secondary` | 400 | 次路间距（m），对应 Large Road Divided（6 车道，32 m 宽） |
| `local` | 200 | 支路间距（m），对应 Large Road（6 车道，32 m 宽） |
| `maxTerrainSlope` | 0.18 | 最大地形坡度（道路 prefab 上限为 0.2） |
| `junctionClearance` | 44 | 隧道坡道/洞口与网格路口的最小基础距离（m）；实际取 `max(此值, 本路半宽 + 最大路半宽 20 + 12)`，即主路 52、次/支路 48 |
| `edgeMargin` | 600 | 地图边缘内缩留距（m）；默认网格最外线约 ±6400（距地图边界 ±7168 实际约 768 m） |
| `obstacleClearance` | 8 | 道路与高速/铁路/输电线的额外净距（m） |
| `riverBankClearance` | 8 | 道路与河岸/水岸的额外净距（m） |
| `crossingSpacing` | 600 | 同一障碍走廊内下穿点的期望间隔（m）；相邻选中穿越点最小间距为 0.6×此值 = 360 m |
| `maxWaterWidth` | 600 | 可作为河流下穿的最大水域宽度（m）；河流还要求主轴长度 ≥ 270 m（内部常量） |
| `waterDepth` | 0.3 | 判定水域的最小水深（m） |
| `sampleStep` | 15 | 水上/地形采样步长（m） |
| `buildingClearance` | 2 | 道路与建筑的额外净距（m） |
| `avoidBuildings` | true | 是否避让建筑/设施 |
| `allowSteepCorridor` | true | 是否允许隧道走廊跨度包含陡坡；默认开启以支持河谷等陡坡旁的河流/障碍下穿，会增加坡道冲突删边 |

## 已知限制

- 既有普通道路：为稳定全地图 0 失败，遇到地图自带普通道路（弯道/贴边）时采用
  **整边避让**，暂不自动切分接入（`existingRoadJunctionTotal = 0`）。
- 高速公路不建立互通立交；新路网仅在下方或上方穿越，不自动连入高速。
- 大水域、陡坡、建筑/设施区域会被避让，可能留下缺口；`allowSteepCorridor` 默认开启
  （可在 选项 → city-maker 中关闭），开启后河流等障碍隧道更易生成，但坡道冲突删边更多。
- 坡道附近冲突的垂直道路会被删除，可能产生少量断头路；`allowSteepCorridor=true` 时更明显。
- 不支持自动跨线桥；隧道优先，桥梁不在自动生成范围内。
- 生成结果基于当前城市地形/既有网络；读取旧存档或游戏版本升级后可能不同。
- 已在全部 13 张内置地图上验证构建（8/6/6 车道、800/400/200 间距、`maxWaterWidth=600`、
  `waterDepth=0.3`、`maxTerrainSlope=0.18`、`sampleStep=15`、`obstacleClearance=8`、
  `riverBankClearance=8`、`crossingSpacing=600`，含近海/大水域边缘下穿与挡路道路先拆后建）：
  合计 48913 件，0 失败；实际触发拆除的挡路既有道路共 5 条（Sunshine Peninsula 3、
  Delta 2，拆除后正常建成）；2D 近邻节点告警 66 对（均来自加宽后隧道/坡道节点的二维
  近邻，非构建失败）；车辆通行验证在 River Valley 用一条公交线完成（通过隧道与普通路口，
  无死锁），未做全地图长时间交通仿真。
- 模组基于 Cities: Skylines II 1.7.0f1 与环境接口；游戏更新后可能需要适配。

## 目录结构

- `CS2MCP.Bridge/`：游戏内 C# 模组（fork 自 CS2MCP，Apache-2.0），包含 city-maker 功能
- `mcp-server/`：CS2MCP 的 MCP 服务端（Node.js + TypeScript）
- `ui/`：city-maker 游戏内面板（React + TypeScript + webpack）
- `tests/`：回归脚本与测试素材
- `docs/research.md`：可行性调研、需求对齐、实现与实测记录
- `docs/roadmap.md`：后续待办与优先级路线图
- `scripts/build.ps1`：一键构建脚本
- `scripts/launch-game.ps1`：开发启动与环境设置备份/恢复脚本

## 调试

```powershell
powershell -ExecutionPolicy Bypass -File scripts\launch-game.ps1 -Wait
```

脚本会设置 Steam 环境参数、等待 Steam 就绪、以 1600x900 窗口和调试显示配置启动游戏，
并在退出后恢复用户原设置；参数见脚本头部（`-AllMods`、`-DevMode`、`-KeepSettings`、
`-RestoreOnly`）。

## 许可与致谢

- 本项目：MIT（见 `LICENSE`）
- 继承自 CS2MCP（Apache-2.0，见 `LICENSE-CS2MCP`、`NOTICE`）
- 隧道规划算法参考 CS2-NetworkTools（MIT，Copyright (c) 2025 Luca Rager）
