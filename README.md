# city-maker

Cities: Skylines II 模组：一键在全图自动生成分级道路网，遇到高速公路、铁路、输电线、
河流、高山时自动下穿隧道，并自动连接路口；第二阶段可按固定间隔沿路自动建设公共服务建筑。

当前状态：核心功能完成；全部 13 张内置地图曾验证 0 构建失败。

## 功能

- **全图分级路网**：主路 800 m（XL Road Divided，8 车道）、次路 400 m
  （Large Road Divided，6 车道）、支路 200 m（Large Road，6 车道）。
- **障碍自动下穿**：高速公路、铁路、输电线、河流、高山优先用隧道下穿；近海/大水域
  边缘（仅部分入水）也可作为下穿候选；建筑区域自动避让。水平与垂直方向隧道默认采用
  不同深度（垂直深 6 m），后续隧道若与前序隧道冲突会逐级加深重试（最多 3 次、每次
  +4 m）。
- **挡路道路先拆后建**：隧道与既有普通道路冲突时，生成前先用游戏推土机管线拆除
  挡路道路；拆除记录写入账本 `demolished`，面板显示“已拆道路”。
- **公共服务自动建设（第二阶段）**：沿普通地面道路按每种建筑各自的间隔（默认值：
  诊所 2000 m、医院 6000 m、火葬场 2000 m、小学 2000 m、中学 6000 m、大学 10000 m、
  消防站 2000 m、警察局 2000 m、公园 1000 m、广播电视塔 2000 m、地下停车场 300 m）
  自动放置：诊所、医院、火葬场、小学、中学、大学、消防站、警察局、公园、广播电视塔、
  地下停车场；清单外建筑不会自动生成。
  每种建筑独立按自己的间隔选点，按建筑实际中心校验二维最小距离（同类型至少为
  配置间隔，不同类型至少 400 m），按间隔从大到小、同间隔按占地从大到小优先处理；
  只沿普通地面道路（排除隧道/高架/高速公路），且建筑足迹会避让地下隧道走廊，
  避免建在隧道上方影响通水通电。放置前会预检水域、道路与既有建筑占用，并在道路
  两侧依次尝试；大型建筑（如大学）普通 200 m 街区放不下时会使用外围道路外侧等
  可容纳位置。结果写入账本 `services` / `servicesGenerated`，同城同样只生成一次。
- **自动路口与解锁**：网格道路在路口自动连接；自动解锁全部地块/里程碑/预制体并开启
  无限资金。
- **异步规划**：点击开始后先暂停模拟并进入“规划中”，后台线程用主线程采集的
  地形/水域/既有路网快照计算，完成后回主线程提交。`/plan/city` 严格单飞（最多 1 个
  规划任务），暂停期间可复用城市快照；新快照采集前先释放旧缓存并记录内存占用，
  超过 512 MB 直接拒绝，模拟恢复运行或 TTL 到期后自动释放缓存。Stop、HTTP 超时或内部
  60 秒超时会取消规划，并在主要计算循环中检查取消；内部规划结果直接以 POCO 传递，
  且仅在存在 HTTP 等待者时才构建 JSON 响应。
- **双 Tab 建城面板**：左上角 CM 按钮始终保留并打开面板，用“道路 / 公共服务”
  两个 Tab 切换：道路页显示状态、进度、已建路段、已拆道路、失败摘要与异常提示，
  未生成时只提供“开始生成”按钮，生成完成后隐藏；公共服务页显示公共服务进度、
  成功/失败、已建数量与失败摘要，道路生成后提供“开始生成公共服务”按钮，完成后
  隐藏并只查看结果。状态文字单行显示（悬停看全文）。
- **参数配置**：在游戏原生 **选项 → city-maker** 中调整，修改后写回 `config.json`；
  `/plan/city` 查询参数可临时覆盖。
- **持久化安全**：`config.json` 与账本 `ledger-<city>.json` 使用临时文件 + 原子替换
  + `.bak` 备份；损坏文件尝试恢复并保留唯一的 `.corrupt[-时间戳]`，无备份的损坏配置
  隔离后立即写回默认值并提示（启动阶段双 Load 不会立即清掉告警），后续合法配置加载
  后告警自动清除；账本构建前写 `.dirty` 标记、完成后清除，若账本 `updated` 时间晚于
  标记则自动清理，否则遗留未完成保存标记（`.dirty`，可通过
  `POST /citymaker/ledger/clear-dirty` 清除）、账本不可读或保存失败都会阻止再次生成
  并提示。

## 安装与构建

已构建版本复制到：

```text
%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\CityMaker
```

从源码构建（需要 .NET SDK 8+、Node.js 18+、已安装游戏）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

- C# 模组与 UI 自动部署到 `Mods\CityMaker`；`-SkipMcp` 跳过 MCP 服务端，
  `-NoDeploy` 只编译不部署，`-SkipUi` 跳过 UI。
- 停用模组：把 `Mods\CityMaker` 重命名为 `.CityMaker`。
- 开发启动/设置备份恢复：`scripts\launch-game.ps1`。
- 离线回归测试：`pwsh -NoProfile -ExecutionPolicy Bypass -File tests\bridge-regressions.ps1`
  （12 项网格校验 + 130 项 P0/P1 回归检查；需要 PowerShell 7）。
- HTTP 集成测试（游戏内进入城市后运行）：`pwsh -File tests\citymaker-http-regressions.ps1`
  （27 项检查：single-flight、快照复用、规划取消、安全边界、NaN 回退、配置隔离与告警清除、dirty 清除接口）。

## 使用

1. 进入任意城市或新开地图；模组会自动解锁并开启无限资金。
2. 点击左上角 **CM** 按钮，在 **道路** Tab 点击 **开始生成**；如需调整参数，先到
   **选项 → city-maker** 中设置。
3. 道路生成完成后切到 **公共服务** Tab，点击 **开始生成公共服务**，按设定间隔自动
   建设清单内的公共服务建筑；生成期间同样自动暂停模拟。
4. 同一城市道路与公共服务各自生成过后不能再次生成；需要重来请新开地图。

## 参数配置

配置文件：`%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\ModsData\CityMaker\config.json`

推荐在 **选项 → city-maker** 中调整（含“重置为默认参数”），也可直接编辑
`config.json`；配置版本为 v20，旧版本会自动迁移。

| 字段                  | 默认值 | 说明 |
| --------------------- | -----: | ---- |
| `primary`             |    800 | 主路间距（m） |
| `secondary`           |    400 | 次路间距（m） |
| `local`               |    200 | 支路间距（m） |
| `maxTerrainSlope`     |   0.18 | 最大地形坡度（prefab 上限 0.2） |
| `junctionClearance`   |     44 | 隧道坡道/洞口与路口的最小距离（m） |
| `edgeMargin`          |    600 | 地图边缘内缩留距（m） |
| `obstacleClearance`   |      8 | 与高速/铁路/输电线净距（m） |
| `riverBankClearance`  |      8 | 与河岸/水岸净距（m） |
| `crossingSpacing`     |    400 | 同一障碍走廊下穿点的期望间隔（m） |
| `maxWaterWidth`       |    600 | 河流下穿最大水域宽度（m） |
| `waterDepth`          |    0.3 | 判定水域的最小水深（m） |
| `sampleStep`          |     15 | 水上/地形采样步长（m） |
| `buildingClearance`   |      2 | 与建筑的额外净距（m） |
| `avoidBuildings`      |   true | 是否避让建筑/设施 |
| `allowSteepCorridor`  |   true | 是否允许隧道走廊跨陡坡 |
| `serviceClinicSpacing` | 2000 | 诊所沿地面道路的间隔（m） |
| `serviceHospitalSpacing` | 6000 | 医院沿地面道路的间隔（m） |
| `serviceCrematoriumSpacing` | 2000 | 火葬场沿地面道路的间隔（m） |
| `serviceElementarySchoolSpacing` | 2000 | 小学沿地面道路的间隔（m） |
| `serviceHighSchoolSpacing` | 6000 | 中学沿地面道路的间隔（m） |
| `serviceUniversitySpacing` | 10000 | 大学沿地面道路的间隔（m） |
| `serviceFireStationSpacing` | 2000 | 消防站沿地面道路的间隔（m） |
| `servicePoliceStationSpacing` | 2000 | 警察局沿地面道路的间隔（m） |
| `serviceParkSpacing` | 1000 | 公园沿地面道路的间隔（m） |
| `serviceRadioTowerSpacing` | 2000 | 广播电视塔沿地面道路的间隔（m） |
| `serviceUndergroundParkingSpacing` | 300 | 地下停车场沿普通地面道路的间隔（m） |

- 间距范围 `200..3000 / 200..2000 / 200..1000 m`（0 表示关闭该级），公共服务各间隔
  范围 `200..50000 m`；其余参数范围由
  `CityPlanLimits` 统一供 Config/Options/查询共用，Sanitize 改动会自动写回配置；网格
  硬上限为 100 线/轴、15000 边、30000 个零件，超限时 `/plan/city` 返回 400。
- `config.json` / 账本写入为原子替换；主文件损坏时尝试 `.bak` 恢复，无法恢复的配置
  会隔离为 `.corrupt` 并使用默认值，损坏或保存失败的账本会阻止再次生成。

## 已知限制

- 既有普通道路按整边避让，不自动切分接入；仅隧道冲突的挡路道路会在生成前拆除。
- 不建立高速互通立交，不支持自动跨线桥；水面/陡坡/建筑区域可能留下缺口。
- 200 m 密路网街区内放不下医院/中学/大学等大型建筑时，会跳过多余间隔并在外围
  道路外侧等可容纳位置继续尝试；如找不到可用位置则记录失败并继续下一类型。
- 输出依赖当前地图地形/既有网络与游戏 1.7.0f1，游戏升级后可能需要适配。
- 全量验证以 0 构建失败为准，未做全地图长时间交通仿真。

## 目录结构

- `CS2MCP.Bridge/`：游戏内 C# 模组（fork 自 CS2MCP）
- `mcp-server/`：MCP 服务端（Node.js + TypeScript，可选）
- `ui/`：游戏内面板（React + TypeScript + webpack）
- `tests/`：回归脚本与测试
- `scripts/`：构建与开发启动脚本
- `docs/research.md`：设计与实现说明
- `docs/roadmap.md`：后续路线图
- `docs/ui-guide.md`：UI 开发约定

## 许可与致谢

- 本项目：MIT（`LICENSE`）
- 继承自 CS2MCP：Apache-2.0（`LICENSE-CS2MCP`、`NOTICE`）
- 隧道规划算法参考 CS2-NetworkTools（MIT）
