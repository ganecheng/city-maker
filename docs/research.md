# city-maker 可行性调研

> 调研日期：2026-12-28 · 目标游戏：Cities: Skylines II 1.7.0f1 · 仓库许可：MIT
>
> 目标：用 CS2 模组自动建全地图道路；道路遇到高速公路、火车轨道、输电线、河流时
> 自动走地下隧道；道路自动连接路口。尽量复用已有可长期演进的能力。

## 1. 结论

**能实现，且不需要从零造轮子。** 各项能力在现有开源模组里都有已验证的实现路径：

| 目标能力         | 可行性           | 关键依据                                                                                                                                   |
| ---              | ---              | ---                                                                                                                                        |
| 全地图批量建路   | 可行             | CS2MCP 逐段/网格建造；cs2-osm-importer 用批量 `CreationDefinition` 约 2 分钟建完西雅图 4.7 万条 way                                        |
| 自动下穿隧道     | 可行             | CS2 原生按高程自动判定隧道（`NetCompositionHelpers.GetElevationFlags`）；CS2MCP 支持 `e1/e2` 下沉；NetworkTools 有完整的隧道分段与洞口算法 |
| 下穿高速/铁路    | 可行             | 道路与铁路网络层不同、不互连，只要高程避让；隧道分段即普通道路网络                                                                         |
| 下穿输电线       | 可行             | 道路可直接隧道下穿；另外游戏原生有 `High-voltage Ground Cable`（地下高压电缆）预制体，可替换架空线                                         |
| 下穿河流         | 可行，需实机验证 | 隧道按地形（河床）判定；洞口要留在岸上；必要时可用 `TerrainSystem.ReplaceHeightmap` 改地形                                                 |
| 自动连接路口     | 可行             | 共享节点（同位置、同高程）自动成路口；CS2MCP `cs2_connect_road` 原生吸附并切分既有路段                                                     |
| 地形改造（可选） | 可行             | cs2-osm-importer 用 `TerrainSystem.ReplaceHeightmap` 批量下挖地形（西雅图 476 处）                                                         |

推荐路线：**以 `LancerComet/cities-skylines-2-mcp`（Apache-2.0，活跃）为基座
fork/扩展**，在游戏内 C# 侧新增「障碍索引 + 隧道规划 + 路口规划 + 批量执行」模块。
隧道几何算法参考并复用 `lucarager/CS2-NetworkTools`（MIT）的 `TunnelRuns` /
`TunnelMouthSystem`；`cs2-osm-importer` **无许可证，只做思路参考，不复制代码**。

## 2. 逐项技术可行性

### 2.1 全地图批量建路

两条现有路径：

1. **逐段工具管线（CS2MCP）**：`cs2_build_road` 建单段（直/弯，`e1/e2` 高程，
   限长 4–1500 m）；`cs2_connect_road` 端点吸附到既有路口或切分既有路段；
   `cs2_build_grid` 用后台任务整片建网格（主/次/支路、排除圈、跳过已有道路、
   跨水 `water=bridge` 生成坡道-桥-坡道）。走游戏原生 `ToolBaseSystem` 校验与
   结算，直接生效于存档，但逐段执行较慢。
2. **批量 course 定义（cs2-osm-importer 思路）**：直接向 ECS 写入
   `CreationDefinition + NetCourse`（`Flags = Permanent`），每段一个 course，
   共享端点同坐标同高程，游戏异步应用。全西雅图（约 4.7 万 way、约 20 万条定义）
   约 2 分钟建完。**注意**：该仓库没有 LICENSE（issue #6 有人询问，作者未明确
   授权），只能按思路自行实现。

推荐：新建整图路网时用批量 course 定义；补连、改线、吸附既有路网时走 CS2MCP
的原生工具管线。

### 2.2 自动下穿隧道

CS2 没有单独的「隧道预制体」：同一条道路网络按
`NetGeometryData.m_ElevationLimit` 与边/节点高程，经
`NetCompositionHelpers.GetElevationFlags` 判定为地面、高架或隧道
（`CompositionFlags.General.Tunnel`）。

从 `CS2-NetworkTools` 的测试与算法注释可确认的规则（道路
`m_ElevationLimit = 4 m` 为例）：

- 一条边的起点、中点、终点都要在地下足够深：整个路宽有约 `3 × limit`
  （约 12 m）覆土才成隧道；
- 覆土不足会变成**敞开挖方（open cut）**；覆土过多时游戏会在洞口前自动挖坑；
- 隧道洞口要求整个路宽覆土足够且端墙平齐，否则洞口侧会露缝；
- 隧道需要与地形覆土匹配，因此规划时要用真实地形高度（可用 `cs2_terrain` 的
  heightmap）。

现有实现能力：

- CS2MCP `cs2_build_road` / `cs2_connect_road` 已支持 `e1/e2` 相对地形的高程
  （限制 -30..+60 m），下沉路已实测可成隧道；但**没有自动的「遇到障碍 → 下坡
  → 隧道 → 上坡」规划**。
- CS2-NetworkTools（MIT）的 `TunnelRuns.Split` 已实现：沿曲线采样地形，切出
  地面 / 敞开挖方 / 隧道段，按 `3 × limit` 与洞宽算洞口位置；
  `NT_TunnelMouthSystem` 把洞口不合格的边降级为敞开挖方。该模块（含单元测试
  与游戏内测试）可直接适配到 city-maker 的规划器。
- cs2-osm-importer 用 `BaseElevationOffsetMeters`（默认隧道 -10 m、`layer`
  步进 10 m）批量定义，证明负高程 course 在游戏里确实能生成隧道。

待验证：游戏 1.7.0f1 上各道路/铁路预制体的 `m_ElevationLimit` 实际值，隧道在
城内的行车寻路与造价。

### 2.3 高速公路与火车轨道

- 高速、铁路、道路属于不同 `NetData` 网络层，不会误连；只需从路网上查询既有
  边，沿新路中心线找交点，在交点两侧留出净空并按 2.2 下穿即可。
- 高速公路有自己的桥墩/高架，若高速本身是地面/高架，隧道下穿同样成立；需避免
  隧道洞口开在既有道路或建筑下面（洞口挖方会破坏其上物体）。
- cs2-osm-importer 的互通做法可借鉴：跨路净空 8.5 m、跨步道 4.5 m；无法抬高时
  让下方道路下凹。

### 2.4 输电线

- 首查结论：**CS2 原生有地下高压电缆预制体**。游戏 `Locale.cok` 中存在
  `High-voltage Ground Cable`，cs2-osm-importer 按 OSM 的 `power=cable` 直接
  建造该预制体并实测通过。因此两种做法都可行：
  1. 道路按普通障碍处理，直接从输电线下隧道穿过（推荐，无需改动既有输电线）；
  2. 需要路面通行时，把冲突段架空线替换为 `High-voltage Ground Cable`
     （或新建电缆）。
- 输电线在 ECS 中同样是 `Edge`/`Node`，可用 `cs2_road_graph?nets=all`
  （MCP 侧）或直接查 `NetData` 预制体名（`High-voltage Line`）定位，无需额外
  接口。

### 2.5 河流

- 隧道判定用的是地形高度（heightmap），河流对应的是河床地形；只要隧道在**河床
  以下**满足 `3 × m_ElevationLimit` 覆土，并且洞口/坡道留在岸上，理论上可下穿。
- 关键约束：河床比岸低，隧道埋深要按河床算，坡道长度会明显变长（例如河床比岸
  低 8 m、再留 12 m 覆土，则比岸低 20 m，按 8% 坡度单侧坡道约 250 m）。陡坡
  需按预制体限坡校验。
- 若局部地形不满足或洞口位置被挡，可选用：地形下挖
  （`TerrainSystem.ReplaceHeightmap`，见 2.7）、或退化方案上跨桥梁（CS2MCP
  `cs2_build_grid` 已有坡道-桥-坡道模板）。
- 这项是唯一需要重点实机验证的场景（包括水体模拟是否影响隧道、隧道行车是否
  正常）。

### 2.6 自动连接路口

- **新路网内部**：规划阶段先把路网平面化——所有交点都是图顶点、各边共享端点，
  且共享点坐标与高程严格一致（cs2-osm-importer 的经验：同点同高程才稳定成路口；
  同层无共享点的交叉会被游戏直接画穿而不成路口）。批量提交后游戏自动生成路口。
- **与既有路网连接**：用 CS2MCP `cs2_connect_road`（`snap` 吸附最近路口，或
  落在路段中间自动切分成路口），这是纯原生工具管线行为；新路要用同一预制体
  家族与兼容层才能连。
- 现状限制（CS2MCP 已知）：匝道/支路只能连在节点或切分点上，不支持路段中段
  平滑汇入；对自动路口规划来说按「先切分、再连接」即可绕过。
- 完工后可查 `cs2_road_graph`（节点连接数）验证连通性，失败段用
  `cs2_connect_road` 补连。

### 2.7 地形改造（可选增强）

- cs2-osm-importer 的 `OsmImportSystem.Trenches.cs` 是已验证范例：读取
  `TerrainSystem.heightmap`（GPU 回读为 `ushort` 数组），按需修改后构造
  `R16_UNorm` 的 `Texture2D` 调 `TerrainSystem.ReplaceHeightmap`，等待若干帧后
  重新 `GetHeightData(true)` 刷新缓存。用于桥下挖沟（西雅图 476 处）。
- 对本项目用途：隧道口/敞开挖方预处理、桥下净空、特殊河岸地形。注意该仓库
  无许可证，只能按公开 API 自行实现。
- CS2 自身在铺隧道时也会做洞口开挖，一般不必手工动地形。

## 3. 可复用生态与许可

| 项目                                                                               | 许可           | 活跃度（2026-12-28）                               | 定位与复用方式                                                                                                                                                                                      |
| ---                                                                                | ---            | ---                                                | ---                                                                                                                                                                                                 |
| `LancerComet/cities-skylines-2-mcp`                                                | Apache-2.0     | 62★ / 24 fork，最新提交 2026-12-27                 | **首选基座**。游戏内 C# bridge + TS MCP 服务端（83 工具），原生工具管线建路、网格任务、地形/水/路网读取齐全。Fork 后补隧道与全图规划，尽量向上游回馈通用能力（上游 issue #10 正讨论预览/撤销/轨交） |
| `lucarager/CS2-NetworkTools`                                                       | MIT            | 最新提交 2026-12-18，Early Access                  | **隧道算法复用**。`TunnelRuns` / `TunnelMouthSystem` 处理隧道分段、洞口、敞开挖方；含 NUnit 与游戏内测试。MIT 可移植，保留版权声明                                                                  |
| `Aplle08/CS2MCP-Enhanced`                                                          | Apache-2.0     | 0.9.0-preview.1（未过实机建造测试）                | 可选。道路坡度/曲率 guard、施工前后验证、本地路网计划控制器（`road-controller.ps1`）；后续按需借鉴，不作主依赖                                                                                      |
| `digiphreniac/cs2-osm-importer`                                                    | **无 LICENSE** | 最新提交 2026-11-28；issue #12 报 1.7.0f1 启动卡死 | **只做参考，禁止复制代码**。思路价值：批量 course 建整图、高差/跨线处理、地形下挖、地下电缆、同层交叉补节点。可考虑联系作者授权或等其补 LICENSE                                                     |
| `qnssl/cs2-planner`                                                                | 未核查         | 0★                                                 | 纯规划器（6 种城市路网生成器），可参考路网生成算法，非 CS2 运行时模组                                                                                                                               |
| `linziqi967-cmd/cities-skylines2-planner`、`2497436958-code/skylines-city-builder` | 未核查         | 中文生态                                           | 基于 CS2MCP 的自动建城/规划案例，可参考编排方式                                                                                                                                                     |

复用原则：优先 fork 活跃且许可宽松的 CS2MCP；隧道这类「点状能力」适配 MIT 的
NetworkTools；无许可证的 OSM 导入器只当文档看。

## 4. 推荐架构

在 CS2MCP 的 C# bridge 内新增（TS MCP 服务端可按需加工具壳，核心逻辑放游戏内
C#）：

```
既有（CS2MCP）
  BridgeRoadToolSystem / BridgeGridBuilderSystem / BridgeToolSystem
  RequestHandlers（road/connect/grid/terrain/road-graph ...）
新增（city-maker）
  ObstacleIndexSystem    障碍空间索引：高速、铁路、输电线、水体、建筑
  RoadPlanner            全图路网生成 + 平面化路口 + 坡道/隧道段规划
  TunnelPlanner          按高度采样与 m_ElevationLimit 生成 地面→坡道→隧道→坡道→地面
  BatchCourseBuilder     批量 CreationDefinition + NetCourse（新路网）
  PlanVerifier           完工后查路网连通性、缺段、补连（用 connect 管线）
  TerrainEditor（可选）  heightmap 读写与洞口/净空处理
  Trigger/UI             按钮或新城市启动时触发，参数可配置
```

数据流：读地形/水体/既有路网 → 生成平面化路网图 → 对每条边找障碍交点 → 合并
冲突区间、为每个区间算下穿纵断面（坡道 + 隧道）→ 批量提交（新路网）或用原生
工具管线（接既有路网）→ 校验并修复。

隧道纵断面要点（TunnelPlanner）：

- 对每条候选道路按约 2–4 m 采样地形与障碍；
- 读取该道路预制体的 `NetGeometryData.m_ElevationLimit` 与 `m_DefaultWidth`；
- 隧道段底高程按「隧道段内最低地形（含河床）− 3×limit − 余量」定（即保证覆土
  不小于 3×limit）；洞口放在岸/陆地上，两侧坡道按最大允许坡度反推长度，并与
  相邻冲突区间合并；
- 洞口/坡道不得压到被穿越对象或建筑；与 `TunnelRuns` 的洞口修正算法对齐；
- 执行时按段提交带绝对/相对高程的 course，由游戏判定并生成隧道 composition。

既有对象利用：

- 检测：`cs2_terrain`（heightmap + waterDepth）、
  `cs2_road_graph?nets=all&query=...`（Highway / Train Track /
  High-voltage Line）、`cs2_find_prefabs category=net`；
- 新建/接续：`cs2_build_road`、`cs2_connect_road`、`cs2_build_grid`；
- 回读验证：`cs2_list_roads` / `cs2_road_graph` / `cs2_tool_status` / 截图。

## 5. 实施路线

| 阶段     | 内容                                                                                | 验收                             |
| ---      | ---                                                                                 | ---                              |
| 0 环境   | 安装 .NET SDK 8（本机只有运行时，无 SDK）；构建并加载 CS2MCP；确认 1.7.0f1 可用     | `cs2_ping` 正常，能建一段路      |
| 1 单隧道 | 在 CS2MCP 内做「越过某段高速/河流的隧道」原型：用 `TunnelRuns` 思路切坡道/隧道/洞口 | 游戏内出现隧道且车辆可通行       |
| 2 规划器 | ObstacleIndex + TunnelPlanner：自动识别高速/铁路/输电线/河流并生成下穿纵断面        | 给定起终点自动规划出带隧道的道路 |
| 3 全图   | RoadPlanner 生成全图路网并平面化路口；批量提交 + 验证补连                           | 整图路网连通，路口成网           |
| 4 收尾   | 地形编辑、参数配置/UI、测试与回归；向上游回馈通用隧道/地形能力                      | 可重复、可取消、可验证           |

> 后续待办与优先级路线图集中维护在 `docs/roadmap.md`（§14–18 为 Phase 3 各步实测记录）。

## 6. 风险与待验证清单

1. **隧道阈值**：`m_ElevationLimit` 各预制体不同（道路约 4 m，3 倍约 12 m）；
   需运行时读取并在 1.7.0f1 实测不同预制体的隧道判定与洞口表现。
2. **河流下穿**：河床地形导致埋深与坡道很长；洞口不能落水；水体模拟是否影响
   隧道未知，需实机验证。
3. **自动挖方副作用**：洞口/敞开挖方会改动地形，可能影响既有道路、建筑、管线；
   规划时需避让。
4. **造价**：CS2MCP 走游戏结算，会扣城市资金；全图建造需考虑资金、或提供
   「地图编辑器/沙盒」模式。
5. **性能与稳定性**：全图数万段需分批异步提交并做 watchdog；避免单帧卡顿；
   注意 1.7.0f1 兼容（OSM 导入器已在该版本出问题）。
6. **许可**：OSM 导入器无许可证不可抄代码；CS2MCP（Apache-2.0）与
   NetworkTools（MIT）复用时保留 LICENSE/NOTICE 与版权声明。
7. **上游演进**：跟随 CS2MCP 活跃主线，把通用能力（隧道、地形、预览）优先做成
   上游可接收的补丁，降低长期分叉成本。

## 7. 本机环境速览（2026-12-28 实测）

- CS2 已安装：`C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II`，
  存档版本 `1.7.0f1 (1452.d68f)`；本地 Mod 目前只有 `Placemaker`。
- .NET：`D:\DevTools\dotnet-sdk\dotnet.exe` 有 SDK 9.0.321 / 10.0.405；PATH 上的
  `C:\Program Files\dotnet\dotnet.exe` 只有运行时（8/9/10），直接敲 `dotnet` 找
  不到 SDK。无 VS/Rider、无 .NET Framework 4.8 targeting pack（NuGet 参考程序集
  包已缓存，构建时可恢复）。
- Node v26.15.1 / npm 11.21.3（npm 源为华为云镜像，可连通）；Python 3.13.9；
  Git 2.56.1；winget 1.30.320；`D:\DevTools\ilspy\ilspycmd.cmd`（11.3）可反编译。
- 官方 Modding 工具链未安装：无 `CSII_TOOLPATH` 等环境变量、无 `.cache\Modding`、
  无 Unity Editor 2022.3.7f1；但游戏自带 `.ModdingToolchain` 资源目录（Mod.props、
  Mod.targets、ModPostProcessor、ModPublisher、C#/UI 模板等）。
- 实测通过：CS2MCP 的 C# bridge 用 SDK 9 构建成功（约 6 秒，`-p:SkipDeploy=true`
  不部署）；CS2MCP `mcp-server` 的 npm install + tsc 构建通过；官方 UI 模板在
  Node 26 下 npm install + webpack 构建通过（需设置 `CSII_USERDATAPATH`）。
- 项目当前已有 `docs/research.md`，尚无可执行代码。

## 8. 主要参考（本地浅克隆位于 `.qwen/tmp/`，已忽略）

- CS2MCP：`CS2MCP.Bridge/RequestHandlers.{Build,Roads,Grid,Vehicles}.cs`、
  `BridgeRoadToolSystem.cs`、`BridgeGridBuilderSystem.cs`、`README.md`
- NetworkTools：`NetworkTools.Mod/Systems/Tools/Utils/TunnelRuns.cs`、
  `Tunnel/TunnelMouthSystem.cs`、`NetworkTools.Tests/Tunnel/TunnelRunsTests.cs`
- cs2-osm-importer：`OsmImportSystem.cs`（`CreateNetCourseDefinition` 等）、
  `OsmImportSystem.Trenches.cs`、`OsmImportSystem.Utilities.cs`、`OsmParser.cs`、
  `OsmParser.Crossings.cs`、`README.md`

## 9. 需求对齐（2026-12-28，已全部对齐）

### 9.1 已确认

| 决策点         | 结论                                                                                                                               |
| ---            | ---                                                                                                                                |
| 使用形态       | 游戏内实时城市；无限资金、解锁全部；进入游戏后左上角模组按钮打开功能面板                                                           |
| 路网来源       | 程序化生成全图路网（分级方格：主干/次干/支路）；外部规划 JSON 作调试入口；OSM 导入后置                                             |
| 全图路网密度   | 全铺：主干 500 m / 次干 250 m / 支路 125 m，覆盖整张 14.3 km 见方（粗估约 2.6 万段、5800 km；接受耗时与性能风险）                  |
| 障碍来源       | v1 只处理存档/地图已有的高速、铁路、输电线；不自动生成这些设施                                                                     |
| 遇障碍下穿     | 高速/铁路/输电线只隧道，河流优先隧道、不可行改桥；每个障碍沿走向约每 1 km 自动选一个下穿点（优先主干道），其余道路遇障碍断开并记录 |
| 输电线处理     | 道路隧道下穿，不动既有输电线                                                                                                       |
| 大水域与陡坡   | 湖泊/海绕行或断开；陡坡断开不建；路网只铺陆地，大水面不跨                                                                          |
| 既有路网衔接   | 遇既有普通道路自动平交接入；高速不接（不建互通）；新路网自成体系                                                                   |
| 改动权限       | 默认零破坏：不拆建筑/既有道路、不改地形；允许铺路时自动清除挡路树木；受阻则绕行或跳过并报告                                        |
| 无限资金/解锁  | 模组进入城市后自动开启：全地块 + 全里程碑/预制体 + 无限资金                                                                        |
| 建设内容       | 只建道路（含隧道、路口），不分区、不建建筑                                                                                         |
| 面板与生成行为 | 左上角按钮打开面板：开始/停止/重新生成（先清掉模组上次建的路）+ 进度/报告；生成时自动暂停、完成后恢复                              |
| 资金与范围     | 整张地图（14.3 km 见方），全免费                                                                                                   |
| 路口能力       | 普通道路平交，先切分后连接；复杂高速互通/中段平滑汇入留后续                                                                        |
| 实机验证       | 用户已授权由我启动 CS2 进行测试                                                                                                    |

### 9.2 默认约定

- 界面简体中文，模组显示名 city-maker，左上角按钮打开面板。
- 道路预制体：主干 Medium/Large Road、次干 Medium Road、支路 Small Road；
  不生成高速。
- 「重新生成」只清模组记录在案的道路，用户手动改动的内容不动。
- 实机测试先用带河流的新开地图存档；测试中会临时生成高速/铁路/输电线样例来
  验证下穿（不改变「只处理已有设施」的定位）。

### 9.3 待实机验证（无需决策）

各预制体 `m_ElevationLimit`、河流下穿与坡道长度、1.7.0f1 与 CS2MCP 兼容性、
作弊开关能否中途切换、全图建造性能。

### 9.4 风险提示

密度 A 的规模风险：约 2.6 万段 / 5800 km；若实机确认超出 1.7.0f1 的承受能力
（卡顿、生成过久、崩溃），会带回实测数据再对齐降档或分块策略。

## 10. 工具链与本机满足情况（2026-12-28 实测）

### 10.1 两条构建路线

| 路线                    | 需要什么                                                                                                                                                                                                                  | 本机                                                                           | 适用                                                                           |
| ---                     | ---                                                                                                                                                                                                                       | ---                                                                            | ---                                                                            |
| 轻量路线（CS2MCP 方式） | .NET SDK 8+、Node 18+；csproj 直接引用 `Cities2_Data\Managed` 的 DLL，`net472` + C# 9，`Microsoft.NETFramework.ReferenceAssemblies` NuGet 包；手工构建 UI（webpack）并部署到 Mods                                         | **已满足**（SDK 9/10 在 `D:\DevTools\dotnet-sdk`，Node 26；已实测 build 通过） | 当前采用；不依赖官方工具链，但用不了 SystemAPI/Burst 源生成器                  |
| 官方 Modding Toolchain  | 游戏 Options > Modding 安装：Unity 2022.3.7f1（需 Unity 账号/许可）、Unity Mods Project、.NET SDK 8、Node 20.11、模板；设置 `CSII_TOOLPATH` 等环境变量；`net48` + 源生成器 + ModPostProcessor；IDE 建议 VS2022 17.8/Rider | **未满足**（未安装、无 Unity、无 VS/Rider、无环境变量）                        | 需要 Burst/SystemAPI 源生成器、多平台 native DLL、或发布到 Paradox Mods 时再装 |

### 10.2 关键路径与环境变量

- 游戏 Managed DLL：`...\Cities Skylines II\Cities2_Data\Managed`（CS2MCP 的
  `GamePath` 自动探测，也可用 `-p:GamePath=...` 或 `CS2_PATH` 指定）。
- 本地 Mod 部署：`C:\Users\Gane\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\<模组名>`；
  禁用可把文件夹改名为 `.模组名`。
- 游戏自带工具链资源：`...\Cities2_Data\Content\Game\.ModdingToolchain\`（含
  `Mod.props`/`Mod.targets`、`ModPostProcessor`、`ModPublisher`、
  `ColossalOrder.ModTemplate.1.0.0.nupkg`、`npx-create-csii-ui-mod` 模板、
  `UnityModsProject.zip`）。
- 官方工具链环境变量（安装后由模板设置）：`CSII_INSTALLATIONPATH`、
  `CSII_USERDATAPATH`（默认 `C:\Users\Gane\AppData\LocalLow\Colossal Order\Cities Skylines II`）、
  `CSII_TOOLPATH`（默认 `<USERDATAPATH>\.cache\Modding`）、`CSII_LOCALMODSPATH`、
  `CSII_MANAGEDPATH`、`CSII_MODPOSTPROCESSORPATH`、`CSII_MODPUBLISHERPATH` 等。
  UI 的 `webpack.config.js` 强依赖 `CSII_USERDATAPATH`，未装官方工具链时要手动设置。
- 日志：`C:\Users\Gane\AppData\LocalLow\Colossal Order\Cities Skylines II\Player.log`
  与 `Logs\`。

### 10.3 最佳实践（建议）

1. **先走轻量路线**：以 CS2MCP 的 csproj 为基座，不引入官方 `Mod.props`/`Mod.targets`；
   新代码按 CS2MCP 风格写（不依赖 `SystemAPI`/Burst 源生成器）。构建时显式用
   `D:\DevTools\dotnet-sdk\dotnet.exe`，或把该目录加进 PATH。
2. **UI 单独构建**：用游戏自带的 `npx-create-csii-ui-mod` 模板（React 18 + TS +
   webpack），配置 `mod.json` 的 id/author/version；`npm run build` 输出到
   `<CSII_USERDATAPATH>\Mods\<id>`；UI 与 C# 用 `Colossal.UI.Binding` 绑定。
   本机 Node 26 已实测可用；若遇旧 webpack 兼容问题可装 Node 20 便携版。
3. **部署与调试**：`dotnet build` 自动部署到 LocalLow Mods（CS2MCP 复制 DLL/PDB）；
   用 `Player.log` 查加载错误；需要时加 `--developerMode` 启动游戏、`--uiDeveloperMode`
   开 UI 调试器（localhost:9444）并配 `npm run dev` 热更新。
4. **发布/高级特性**：需要发布到 Paradox Mods、或使用 Burst/SystemAPI 源生成器时，
   再在游戏 Options > Modding 安装官方工具链（需 Unity 2022.3.7f1 与账号许可），
   补齐 VS2022/Rider；`ModPostProcessor` 还会生成多平台 native DLL。
5. **契约与兼容**：不提交游戏 DLL；csproj 直接引用安装目录（`Private=false`）；
   记录并实测游戏版本（1.7.0f1）；CS2MCP 用了私有反射，游戏更新后需回归。
6. **依赖与许可**：NuGet 恢复可用（本机缓存已有参考程序集包，源可达）；保留
   CS2MCP Apache-2.0 NOTICE 与 NetworkTools MIT 声明。

### 10.4 实机启动方式（参考 `D:\GitHub\placemaker\tools\suite\Launch.ps1`）

- **不要**直接裸启动 `Cities2.exe`：缺 `SteamAppId`/`SteamGameId` 时 `SceneFlow` 报
  `A platform service integration failed to initialize`，随后 `GameManager.Update`
  抛 `NullReferenceException` 退出。
- **也不要**走 `steam://rungameid/949230`：Steam 会弹启动选项对话框并经 Paradox
  Launcher（`dowser.exe`）启动，自动化麻烦且要人工点按钮。
- 正确做法（与 Placemaker 套件一致）：Steam 保持运行，直接用
  `ProcessStartInfo`（`UseShellExecute=false`）启动
  `C:\Program Files (x86)\Steam\steamapps\common\Cities Skylines II\Cities2.exe`，
  设置环境变量 `SteamAppId=949230`、`SteamGameId=949230`，命令行加
  `-disableModding -disableCodeModding- -noSplash -screen-fullscreen 0 -screen-width 1600 -screen-height 900`
  （只加载本地 `Mods` 目录中的模组；`-disableCodeModding-` 末尾的 `-` 是故意的）。
  已封装为 `scripts/launch-game.ps1`。
- 启动后约 1 分钟内桥接就绪：`GET http://127.0.0.1:8642/ping` 返回
  `{"ok":true,"mod":"city-maker","version":"0.1.0",...}`；菜单态 `gameMode=MainMenu`，
  用 `POST /game/new?mapId=...&cityName=...&theme=...` 新开城市，轮询 `/state`
  到 `cityLoaded=true` 即可用 `/build/road` 等接口。
- 注意：CS2MCP 的 `/game/new` 当前强制关闭 `unlimitedMoney`/`unlockAll`/
  `unlockMapTiles` 三个作弊项，且 milestone 锁住的预制体（如 Large Road）需要
  `force=true` 或后续由 city-maker 的自动解锁功能处理。
- 实机验收（2026-12-28）：city-maker 0.1.0 成功加载；`/game/new` 在 River Valley
  新建 `CityMakerTest`；截图左上角出现 `CM` 按钮（`GameTopLeft` 注入生效）；
  `POST /build/road` 建出 100 m `Small Road`，`/city/roads` 可查回。

## 11. 实机原型记录（Phase 1 隧道，2026-12-28）

- 环境：按需求停用 Placemaker 本地 Mod（`Mods\Placemaker` 改名 `.Placemaker`）；
  `scripts/launch-game.ps1` 在 Steam 未运行时自动拉起 Steam 并等待 `console_log.txt`
  出现 `System startup time`。
- 在 River Valley 新建 `TunnelTest`，沿 `x=-900` 由南向北用 `Medium Road` 跨过既有
  `High-voltage Line`（z≈-23）与 `Highway Oneway`（z≈12–36）：
  1. `POST /build/road/connect`：(-900,-250)→(-900,-70)，`e1=0`、`e2=-14`（下坡）
  2. (-900,-70)→(-900,85)，`e1=e2=-14`（隧道段）
  3. (-900,85)→(-900,265)，`e1=-14`、`e2=0`（上坡）
- `/build/road/connect` 自动把坡道拆成 2 段（节点在 z=-198、z=217），全部节点首尾相连。
- 为核实隧道 composition，给 `/city/roads` 增加诊断字段：`elevation {min,max}`、
  `composition`（`Composition.m_Edge` 指向的 `NetCompositionData.m_Flags.m_General`）、
  `tunnel`（Tunnel 位）。实测：
  - 中段（z=-70..85，155 m）：`elevation = -14.86..-14.15`，
    `composition = "Edge, Tunnel, Pavement"`，`tunnel = true`；
  - 下坡/上坡段：`composition = "Edge, Pavement"`，`tunnel = false`，elevation 约
    -8.5..-9.2；两端 z<-198、z>217 为地面（elevation 0）。
- 隧道判定规则（反编译 `Game.Prefabs.NetCompositionHelpers.GetElevationFlags`）：
  `cmax(start/end/mid 高程) <= -2×limit` 且 `cmin(...) <= -3×limit` 才判
  `CompositionFlags.General.Tunnel`；Elevation 为相对地面值，道路 limit 约 4 m → 需
  最大 ≤ -8、最小 ≤ -12。
- 截图注意：游戏窗口 1600×900 在屏幕左上时，鼠标停在窗口边缘会触发边缘滚动，导致
  `/camera/set` 后 pivot 持续漂移；把鼠标移到窗口中心（800,480）后再 set 即稳定。
- 存档 `CityMakerTunnelProto`（`User/2caad2e126eb63a91a59df116c43eabd`）保留该原型
  隧道，便于下轮加载复查。

## 12. 调试套件最佳实践（借鉴 Placemaker，2026-12-28 实装）

研究 `D:\GitHub\placemaker\tools\suite\`（`Run-Suite.ps1`、`Launch.ps1`、`Game-Dispatcher.ps1`）
与 `Game/Suite/SuiteLook.cs`、`SuiteShots.cs` 后，把适用的做法移植到了
`scripts/launch-game.ps1`：

- **启动前保存设置、退出后恢复**：`Settings.coc`、`launcher-settings.json` 备份到
  `.qwen/dev-run/settings-backup/`，`-Wait` 退出时（或下次启动、`-RestoreOnly`）原样恢复；
  有别的 Cities2.exe 或 Paradox Launcher 在跑时直接 STOP，不碰用户会话。
- **调试档（仅本次运行）**：`launcher-settings.json` 设为 `windowed` + `1600x900` +
  关 vsync；`Settings.coc` 设为 `displayMode=Window`、分辨率 1600x900、`vSync=false`、
  `edgeScrolling=false`（原文件没有该键时插入 `Gameplay Settings` 组）、关体积云/
  距离云/云阴影、`lodCrossFade=false`、`levelOfDetail=1`、关动态分辨率/景深/运动
  模糊、`masterVolume` 存在时置 0。
- **Steam 自动启动与真正就绪**：Steam 未运行时 `-silent` 启动，等到 `console_log.txt`
  出现新的（时间戳 ≥ 启动时刻）`System startup time` 且 `connection_log.txt` 出现新的
  `[Logged On` 行后再启动游戏。只嗅 tail 字符串会误把旧日志当就绪，游戏会以
  `SceneFlow ... failed to initialize` + `GameManager.Update` NullRef 秒退。
- **窗口化 + 关边缘滚动**：`-screen-fullscreen 0 -screen-width 1600 -screen-height 900`
  必须配合上面的持久化设置才生效，否则 CS2 按用户存档的 `borderless_fullscreen` 全屏
  启动；`edgeScrolling` 默认 true 时鼠标停在窗口边缘会让相机持续漂移（`/camera/set`
  后 pivot 一直跑）。实测改后截图 1600x900，`/camera/set` 后 3 秒 pivot 漂移 0.0 m。
- **退出留档**：`-Wait` 退出后把 `Player.log`、`Logs\CityMaker.log` 复制到
  `.qwen/dev-run/last-exit/`。
- 可继续借鉴但暂未做：`SuiteLook`（固定正午光照/无天气/无图标/无路名）、`SuiteShots`
  （相机实测修正、稳定门控与像素差截图）、`GameQueue`（多 Agent 单游戏排队）。

## 13. Phase 2 实机验证（自动隧道规划器，2026-12-28）

新增只读接口（`CS2MCP.Bridge/RequestHandlers.Tunnel.cs`）：

- `GET /city/obstacles?x=&z=&radius=&limit=&kind=`：按 prefab 名识别既有网络障碍：
  `highway`（含 Highway）、`rail`（含 Train Track）、`powerline`（含 voltage Line / Power Line），
  返回每条边的起止坐标与长度。
- `GET /plan/tunnel?prefab=&x1=&z1=&x2=&z2=[&maxGrade=&margin=&portalMargin=&mergeGap=&waterDepth=]`：
  沿直线路径规划纵断面。每 4 m 采样地形高度并用 `WaterUtils.SampleDepth` 找水深 >0.5 m 的
  `river` 区间；障碍边贝塞尔 10 等分求与路径的交点；按 `mergeGap` 合并障碍；
  `portalMargin = max(20, 1.5×宽+10)`（Medium Road 24 m 宽 → 46 m）；
  `requiredDepth = 3×m_ElevationLimit + margin`（3×4+2=14 m）；
  `tunnelY = 隧道区间内最低地形 − requiredDepth`；坡道从洞口向两端按地形扫描到平均坡度
  ≤ `maxGrade`（默认 `min(m_MaxSlopeSteepness, 0.10)`，Medium Road 为 0.10）；输出按顺序的
  `surface / rampDown / tunnel / rampUp / surface` 段，`e1/e2` 是相对端点地形的高程，供
  `POST /build/road/connect` 按顺序吸附建造。限制：单次路径 ≤1500 m；坡道重叠的隧道区间会合并重算。

实机闭环（存档 `CityMakerTunnelAuto`，River Valley，Medium Road，`x=-840, z=-300→420`）：

- 规划识别 2 处高速（z=11.078、29.175，按 320 m 合并间隙并为 1 个区）：rampStart 51.078、
  tunnelStart 265.078、tunnelEnd 375.175、rampEnd 491.175、tunnelY 480.231（minGround 494.231）。
  5 段：surface 51.1 m / rampDown 214 m / tunnel 110.1 m / rampUp 116 m / surface 228.8 m。
- 逐段 `/build/road/connect` 全部 `built=true`；游戏按坡度/段长自动拆段后形成
  z=-300→-200.9→-92.9→-34.9→75.2→155.2→307.2→420 的连续节点链（内部节点 2 路相连，两端 1 路）。
- 其中 `(-840,-92.9)→(-840,-34.9)` 与 `(-840,-34.9)→(-840,75.2)` 两段
  `composition="Edge, Tunnel, Pavement"`、`tunnel=true`（elevation 约 -14.7..-14.2 与
  -16.15..-14.96）；其余为 `Edge, Pavement` 敞开挖方/地面。
- 坑：首测 `x=-880` 与旧原型 `x=-900` 仅相距 20 m，而 Medium Road 宽 24 m，两路侧向重叠，
  CS2 会把旧节点拉并/重连（路段数反而减少）；规划路线与既有平行道路要留 > 路宽 的间距。

## 14. Phase 3 第一步：全图分级方格规划（2026-12-28 实测）

新增只读接口 `GET /plan/city`（`CS2MCP.Bridge/RequestHandlers.CityPlan.cs`）：

- 参数：`primary=500`、`secondary=250`、`local=125`（0 可关闭某级；按世界坐标整数倍生成网格线，
  主=Large Road、次=Medium Road、支=Small Road）；可选区域 `minX/minZ/maxX/maxZ`（默认整图
  ±7168 m）、`maxTerrainSlope=0.12`、`waterDepth=0.5`、`maxWaterWidth=180`、
  `crossingSpacing=1000`、`sampleStep=25`、`limit`。
- 地形/水域：沿网格线每 `sampleStep` 采水深；256×256 粗网格水体连通域按 PCA 细长度区分
  河流（`river`，参与下穿选点）与大水域（`bigWater` 整边跳过）；边端点/中点地形坡度
  > `maxTerrainSlope` 记为 `steep` 跳过。
- 障碍走廊：既有 `highway/rail/powerline` 网络边按共享端点 union-find 成走廊并 PCA 投影；
  河流连通域也是走廊（粗网格抓不到的窄河用横/纵两个 fallback 走廊）。网格边与障碍边
  （贝塞尔 4 等分）求交得候选；每个走廊按 `crossingSpacing` 分箱每箱选 1 个（优先
  primary > secondary > local，同箱取距箱中心近者），再按 0.6×spacing 最小间距过滤；选中边
  记 `tunnelCrossing`，其余相交边按 `blockedObstacle` / `blockedRiver` 断开；同边被多走廊
  选中只记一次。
- 限制：仅规划统计，尚未为每个选中点生成隧道纵断面/坡道；未处理建筑避让；未实际建造。

实测（River Valley，整张地图，默认 500/250/125）：

- 耗时约 0.8–1.0 s；`xLines=zLines=115`，总边数 26220（约 3277 km 网格）。
- counts：`surface=9819`（约 1227 km）、`tunnelCrossing=30`（3750 m）、`blockedObstacle=255`、
  `blockedRiver=0`、`bigWater=1026`、`steep=15090`（River Valley 山多，超半数边判陡坡）；
  六项合计 26220。
- 走廊：highway 1（34250 m 含匝道网，candidates 258 / selected 12）、rail 1（17313 m，128 / 11）、
  powerline 1（7546 m，57 / 7）、river 8（6 个水体 + 2 个 fallback，selected 15）；
  `selectedCrossingTotal=45`。
- 局部区域验证（`minX=-1150,maxX=-600,minZ=-500,maxZ=500`，76 条边）：选中的 powerline 与
  highway 下穿点都落在 x=-1000 的 primary 线上，符合“优先主干”。

## 15. Phase 3 第二步：选中下穿点接入隧道走廊（2026-12-28 实测）

- 重构 `RequestHandlers.Tunnel.cs`：把 `/plan/tunnel` 的规划逻辑抽成 `ComputeTunnelPlan(...)`
  （返回 `TunnelPlanData`，含 zones/segments；`TunnelOptions` 可覆盖 margin/portalMargin/
  maxGrade/waterDepth/mergeGap/MaxRouteLength）。`/plan/tunnel` 行为保持不变，默认路线上限 1500 m。
- `/plan/city` 现在为每个选中下穿点沿其网格线生成隧道走廊：
  - 以选中边为中心沿网格线向两侧扩展（extra 1..12，路线上限 3200 m，靠地图边界自动向内收缩），
    取第一个能生成 zone 的跨度；若选中边已被更早的走廊覆盖则跳过；
  - 走廊覆盖范围内的网格边标记 `TunnelReplaced`（不再按普通网格路面建）；
  - 走廊 ramp/tunnel 足迹（zone.RampStart..RampEnd）经过的网格顶点处，把垂直方向两条相邻
    网格边标记 `TunnelConflictRemoved`（避免与坡道/洞口冲突）；
  - 规划失败的选中点记入 `tunnelFailures`（原因：坡道空间不足/走廊重叠等）；
  - `segments=true` 时 `tunnelPlans` 附带 segments（role/x/z/e1/e2/length）。
- 整图默认密度实测：counts `surface=9520`、`tunnelCorridor=152`、`tunnelConflictBreak=207`、
  `tunnelCrossing=9`（选中但未成功规划）、`blockedObstacle=216`、`blockedRiver=0`、
  `bigWater=1026`、`steep=15090`（合计 26220）；selected 45，tunnelPlans 27
  （river 9、rail 9、powerline 5、highway 4），失败 16（12 前坡道空间不足、1 后坡道空间不足、
  3 路线与既有隧道走廊重叠）；最长规划路线 3125 m。
- 局部区域（x -1150..-600, z -500..500）：选中 2 处（x=-1000 的 powerline + highway）
  → 1 条规划（Large Road，route 625 m，5 段：surface 122、rampDown 174、tunnel 178、
  rampUp 140、surface 11.1；zone 1；冲突移除 8 条垂直边），另一选中边已被该走廊覆盖。
- 端到端实建验证受阻：按该计划逐段 `POST /build/road/connect?force=true` 时第一段被游戏
  `ExceedsCityLimits` 拒绝（x=-1000 在测试存档 9 个已拥有地块之外，测试存档未解锁全部）。
  这与预期一致：批量建造前需先实现“自动解锁全部/无限资金”。Phase 2 已在已拥有区域
  （x=-840）验证过同套隧道段可建成 tunnel 截面。

## 16. Phase 3 第三步：自动解锁全部 + 无限资金（2026-12-28 实测）

- 新增 `CS2MCP.Bridge/CityMakerCheatSystem.cs`（Mod.cs 注册到 UIUpdate）：进入城市后自动执行：
  - 遍历带 `Locked`（排除 `MilestoneData`）的预制体，`SetComponentEnabled<Locked>(false)`；
  - 调用 `MilestoneSystem.UnlockAllMilestones()` 解锁里程碑并发放其奖励；
  - 收集 `MapTile + Native` 的未拥有地块，调用 `MapTilePurchaseSystem.UnlockMapTiles()`，
    并把地块交给 `BridgeMapTileRefreshSystem` 在下个 ToolUpdate 重标 `Updated` 重绘边界；
  - 读 `Game.City.PlayerMoney` 设 `m_Unlimited = true`（游戏原生无限资金，显示 2,000,000,000）；
    之后每 120 帧复查一次保持 unlimited。失败自动重试并写日志。
- 实测（River Valley 新档 `CheatTest`，`/game/new` 强制 cheats=false 开局）：
  - `/city/tiles`：`ownedTiles=529/529`；`/city/overview`：`money=2000000000`；
    `/prefabs` Large Road / Medium Road 均 `locked=false`；
  - `CityMaker.log`：`auto cheats applied: 1093 prefabs unlocked, milestones unlocked,
    520 map tiles unlocked, money 6250000 -> unlimited=True`（加载后重复执行一次无害）。
  - 全图规划走廊实建：CheatTest 中 x=-1000 局部规划（Large Road，5 段）全部 `built=true`；
    `/city/roads` 显示 2 段 `Edge, Tunnel, Pavement`、`tunnel=true`（z -117..-79 与 -79..99，
    elevation 约 -14.4..-13.5 与 -15.6..-14.8），其余为地面/敞开挖方。自动解锁 + 隧道走廊
    端到端闭环通过。

## 17. Phase 3 第四步：后台批量建造器 + CM 面板（2026-12-28 实测）

- `/plan/city` 新增 `pieces=true`：输出所有可建件（每条 surface 网格边 + 每条隧道走廊段：
  prefab/x1/z1/x2/z2/e1/e2/role/group）；完整默认参数约 9.5k 件。
- `BridgeGridBuilderSystem` 扩展：`GridPiece.BuiltRoads` 记录 `/build/road/connect` 返回的
  `segments[].road` 实体，供建造器记账。
- 新增 `CityMakerBuildSystem`（UIUpdate）：
  - `Start`：调 `/plan/city?pieces=true` 生成 `GridJob` 提交给 `BridgeGridBuilderSystem`，
    自动暂停模拟并保存原速度；开始前若账本非空会拒绝（提示用“重新生成”）；
  - 任务结束/取消/失败时把成功件的 `BuiltRoads` 记入内存账本并恢复原模拟速度；
  - `Stop`：取消当前 GridJob；
  - `Regenerate`：先停当前任务（如有），逐条用 `/build/demolish`（游戏推土机管线）拆除账本里的
    道路，清理完后再重新规划并建造；
  - `StatusJson()`：`state/message/processed/total/built/failed/ledger`。
- 新增 `CityMakerUISystem`（UISystemBase，UIUpdate）：注册绑定
  `CityMaker.panelState`（JSON ValueBinding）+ 触发 `start/stop/regenerate`（字符串参数可传
  `/plan/city` 查询串，空串=全图）。
- 新增开发端点（`RequestHandlers.CityMaker.cs`，已加入 POST 校验）：
  `GET /citymaker/status`、`POST /citymaker/start?<plan参数>`、`POST /citymaker/stop`、
  `POST /citymaker/regenerate?<plan参数>`。
- `CS2MCP.Bridge.csproj` 增加 `Colossal.UI.Binding.dll` / `Colossal.UI.dll` 引用。
- UI 面板（`ui/src/mods/cityMakerTopLeft.tsx`）：CM 按钮展开面板，显示状态、进度条、
  成功/失败/已建路段数、消息，以及“开始生成/停止/重新生成”按钮；`ui` 构建通过。

实测（新档 `BuildTest`，自动解锁/无限资金已生效）：

- 小区域 `minX=-1150..-600, minZ=-500..500`：`/citymaker/start` 返回 55 段；任务
  **约 3.5 秒完成**（成功 54、失败 1、账本 55 条路段——游戏拆分导致条数多于件数）；
  模拟速度恢复为 `paused=false, selectedSpeed=1.0`；`/city/roads` 中仍有 2 段
  `Edge, Tunnel, Pavement`（tunnel=true）。
- `/citymaker/regenerate` 同区域：清理旧路（55 条）后重建，状态 cleaning→running→done，
  重建 58 段全部成功、0 失败、账本 61；件数变化因道路施工自动改地形导致少量坡度/障碍分类
  变化（随后再查规划为 56 件），属预期。
- `stop` 测试：`/citymaker/regenerate` 放大区域（132 件），清理 61 条后开始建造，在
  `processed=5/built=5` 时 `POST /citymaker/stop`，最终 `state=cancelled`、已建 6、未建 126、
  账本 6；模拟速度同样恢复 1.0。
- UI 实测：截图确认左上角 CM 按钮点击后面板展开，显示“已停止 / 132/132 / 成功 6 / 失败 0 /
  已建路段 6”和三个按钮。

已知限制（后续）：失败件的具体错误还没在面板列出；账本只在内存（读档后不保留，重新生成
无法清掉上次存档建的路）；全图约 9600 件未整图实跑（小区域 55~132 件 3~6 秒，按比例需数分钟）；
普通既有道路平交接入/建筑避让/大水域与陡坡的完整处理仍待补；隧道走廊与地面网格交叉冲突目前
按删除垂直边处理。

## 18. Phase 3 第五步：整张地图全量生成实跑（2026-12-28 实测）

- 新档 `FullMapTest`（River Valley，`/game/new` cheats=false 开局 → 自动解锁/无限资金生效）：
  `POST /citymaker/start`（空查询 = 全图默认 500/250/125）。
- 日志起止：`23:41:47.572 CityMaker build submitted: 9655 pieces` →
  `23:54:48.505 CityMaker job finished: state=done built=9615 failed=40 cancelled=0 ledger=9721`
  → **约 13 分 01 秒**；前期约 17.9 段/秒，后期随路网增大降到约 9 段/秒（平均 12.4 段/秒）。
- 结果：处理 **9655** 件（surface 网格 + 隧道走廊段），成功 **9615**、失败 **40**（99.6% 成功），
  账本 **9721** 条路段实体（游戏自动拆段使条数略多于件数）。
- 建造期间模拟自动暂停，完成后恢复：`paused=false, selectedSpeed=1.0, effectiveSpeed≈1.0`；
  `/city/overview`：money=2000000000（无限资金保持）；`/city/roads?limit=1`：totalMatches=10160
  （含原有高速/铁路/输电线等非模组道路）；截图确认全图网格路网成形、CM 按钮正常。
- 说明：全图“重新生成”未实跑（9721 条逐条推土机拆除预计耗时较长）；小区域清理+重建、
  停止/取消已在 §17 验证。40 条失败的具体原因当前未在状态里列出。

## 19. 全图生成提速第一批（2026-12-29 实测）

- 改动：
  1. `CityMakerBuildSystem` 的 `GapSeconds` 0.02 → 0（每段少 20 ms 固定等待）。
  2. `RequestHandlers.Roads.ResolveBuildEnd` → `ResolveBuildEnds`：一次调用只取一次
     Edge/Curve/PrefabRef 批量数组并同时解析两个端点；用 prefab 层兼容字典缓存；
     先做曲线包围盒筛除后才取 Edge/Node 与算距离（语义、tie-break 与旧实现一致）。
  3. `BridgeRoadToolSystem.BuildConnectResponse`：在 3 次 `MathUtils.Distance` 前先做
     course 包围盒（±2 m）预筛，跳过绝大多数同 prefab 的远处路段。
- 全图复测（`OptTest` 新档，River Valley，同样 9655 件）：
  - 日志 `11:11:37.578 build submitted` → `11:23:01.839 done` = **11 分 24 秒**
    （旧 13 分 01 秒，约提升 **12%**）。
  - 结果 built 9616 / failed 39 / ledger 9722；模拟恢复 `paused=false, selectedSpeed=1.0`。
  - 速率：前期 18.5 段/秒（旧 17.9），后期约 10 段/秒（旧约 9–10）。
- 结论：主要瓶颈不是 20 ms 间隔，也不只是两处 O(N) 扫描，而是：
  - `BridgeRoadToolSystem` 每段必经 3 个 tool 帧（CreateDefinitions → Apply → Finish），
    9655 段 × 3 帧 ≈ 2.9 万帧；路网变大后游戏帧率由约 54 fps 降到约 27–37 fps
    （渲染/模拟负载上升），单靠扫描优化收益有限；当前耗时下限约 10 分钟。
  - 要再显著提速需减少件数（同线合并长段，需验证交叉口切分；或降低支路密度——需重新确认
    密度 A）或改用批量 `CreationDefinition + NetCourse`（绕过逐段 tool frame，见 §2.1）。

## 20. P0 正确性前置完成（2026-12-29 实测）

- A1 失败明细：`CityMakerBuildSystem.FinalizeJob` 收集 `failed` 的 `GridPiece`（前 20 条：
  prefab/group/坐标/错误）写入状态 JSON `failures`，`CityMaker.log` 输出按原因分组的前 5 类摘要；
  UI 面板新增失败明细块。实测 6 段局部建造失败 1 条时状态返回具体坐标与
  “both ends snap to the same junction or segment…”。
- A2 账本持久化：写入 `ModsData/CityMaker/ledger-<城市名>.json`；保存实体 id/version +
  预制体名与起止坐标指纹。实测读档后实体 ID 会重排（旧版按 id 全部 skipped），改为按指纹
  从当前路网匹配恢复：存档→读档后 ledger 4/4 恢复，读档后 regenerate 清 4 条建 5 条成功。
- A3 既有普通道路平交：`CollectExistingOrdinaryRoads` 收集非高速 `RoadPrefab`；表面网格边与
  既有路求交，交点距边端 >10 m 时切分 pieces（切分点端点落在既有路上，由原 tool 管线在
  切分既有路时生成路口）；≤10 m 不切分，让端点 8 m 吸附自动接既有路（修复
  “both ends snap to the same junction or segment”）。本地 x=-800..-600,z=-100..200 实测：
  `existingRoadJunctionTotal=1`，既有 Medium Road 在 x=-750 处切出路口，5/5 成功。
- A4 建筑/设施避让：`CollectBuildingFootprints` 读取已放置建筑 `Transform` +
  `ObjectGeometryData.m_Bounds` 保守半径 + `buildingClearance`；网格边按路宽（16/12/8 m）
  判 `blockedBuilding`，不进候选也不建；隧道走廊跨度遇到建筑/大水域/陡坡时不采用并记失败。
  全图实测 `buildingCount=15`（遗迹建筑），`blockedBuilding=23`。
- A5 失败归因第一轮：新代码在 P0Test2 读档后 `/citymaker/regenerate` 全图（9647 件），
  本轮耗时 **5 分 26 秒**（11:49:30→11:54:56，41→20 段/秒；与之前 11:24 的差异说明帧率/
  负载波动较大），成功 9616 / 失败 31；日志分组：OverlapExisting 14、
  OverlapExisting+InvalidShape 3、SteepSlope 3、InWater 1、TightCurve 1、其余 InvalidShape
  与“both ends snap to same junction/segment”等少量。已修：端点附近既有路吸附（A3 边距 10 m）、
  隧道走廊避开大水域/陡坡（最后加入，编译通过，尚未全图复测）。

后续仍需：A5 复测；OverlapExisting 的主因（既有普通路贴近/平行、地图边缘外部道路或相邻新路
近距离重叠）需要在规划期对既有普通路做走廊避让（与 A4 建筑避让类似），然后进入 P1 的
批量 `CreationDefinition + NetCourse` 提速。

## 21. 既有路避让、批量 NetCourse 创建与清理尝试（2026-12-29 实测）

### 21.1 既有普通道路走廊避让

- `CityExistingRoad` 记录 `NetGeometryData.m_DefaultWidth` 宽度；新增 `SegmentOverlapsExistingRoad`：
  当新网格边与既有普通路夹角 sin < 0.35（约 20°）且最小端点距离 < 新路半宽 + 既有路半宽 + 1.5 m 时
  判 `ExistingRoadBlocked`（近/平行重叠）；垂直相交仍按 A3 切分接入。
- `ExistingRoadBlocked` 进入 counts（`blockedExistingRoad`）、不参与障碍/河流候选、不生成 pieces、
  隧道走廊跨度避开；结果删除/阻断既有路附近的网格段（本地测试中原先会覆盖既有 Medium Road 的
  Large Road 段被正确挡住）。

### 21.2 批量 `CreationDefinition + NetCourse` 创建（成功）

- 新增 `CityMakerBatch.cs`（`CityMakerBuildSystem` 改 partial 并注册到 ToolUpdate），带自定义标签组件
  `CityMakerDefinition`：一帧内用 `EntityManager.CreateEntity(archetype, N)` + `SetComponentData` 创建
  全部 `CreationDefinition + NetCourse + Updated + CityMakerDefinition`（`CreationFlags.Permanent`；
  `CoursePosFlags.IsFirst/IsLast` 不带 FreeHeight；端点 y=terrain+e；`m_Elevation` 用 |
  e|≥1m 的端点高差；曲线为直线贝塞尔，tangent=delta/3）——全部定义必须同帧提交，避免 CS2 将跨帧新点
  并入旧节点。
- 等待 `CreationDefinition+NetCourse+Updated+CityMakerDefinition` 查询清零后再静置 30 帧；用 32 m 网格
  空间哈希把计划段与新增边匹配（prefab 同名 + 起/中/末三点 XZ 到计划段距离 ≤3.5 m）；匹配边写入账本并
  把段标 ok；未被游戏应用的段用 `BridgeGridBuilderSystem` 原生管线回退重试并得到具体 validation 错误。
- 小区域（x -800..-600,z -100..200，4 段）：批量直接应用 2 段，另 2 段回退成功，4/4 成功（总耗时 <0.1 秒）。
- **全图实测（BatchTest3，9737 段）**：一次提交；批处理约 2.9 秒应用 9674 段（99.4%），63 段回退原生管线
  约 4.6 秒，**总耗时约 7.6 秒**：成功 9717 / 失败 20 / 账本 9752；模拟恢复 1.0；`/city/roads` 总数 10177；
  节点检查（如 (-625,125) 2 路、(-750,125) 4 路）连通正常。相比 13:01 / 11:24 / 5:26 的逐段方案提升
  约 40–100 倍。
- 失败 20 的原因由回退给出：InvalidShape、OverlapExisting、SteepSlope+TightCurve+OverlapExisting、
  NotEnoughClearance、both ends snap same junction、segment after snapping 2m < 4m 等少量边缘件。

### 21.3 批量清理（尝试失败，已回退）

- 曾尝试对账本中的边批量 `EntityManager.AddComponent<Deleted>` + `Updated` 直接删除：清理瞬间完成，
  但游戏随后发生原生崩溃（Native Crash；13:14 与 13:17 附近各复现一次），判定为不可用，已回退到原先
  逐条 `/build/demolish` 推土机管线（安全但全图 9700+ 条预计较慢）。
- 后续需改走原生推土机批量定义或其它安全清理路径；目前“重新生成”的清理阶段仍是逐条推土机。

## 22. 移除“重新生成/清理”功能（2026-12-29）

- 用户决定不再需要重建及清理功能：需要重来直接重开一张新地图。
- 移除内容：
  - `CityMakerBuildSystem`：删除 `Regenerate`、`BeginCleanup/StepCleanup/FinishCleanup`、清理状态字段、
    `m_RegeneratePending` 等；批量回退完成后直接恢复模拟；`Start` 对已有账本的城市拒绝并提示
    “当前城市已生成过道路，请重开新地图再次生成”。
  - `CityMakerBatch.cs`：移除清理批次常量/字段与批量重建衔接，回退完成后直接结束。
  - `RequestHandlers.CityMaker.cs` / `RequestHandlers.cs` / `HttpBridgeServer.cs`：删除
    `/citymaker/regenerate` 端点与 POST 白名单项。
  - `CityMakerUISystem.cs`：删除 `regenerate` 触发绑定。
  - `ui/src/mods/cityMakerTopLeft.tsx`：面板去掉“重新生成”按钮与 cleaning 状态，提示补充
    “已生成过后不再重复生成；如需重来请重开一张新地图”。
- 保留：`/citymaker/status`、`/citymaker/start`、`/citymaker/stop`；内存/落盘账本仍用于统计与阻止
  同一城市重复生成（读档恢复的账本也会阻止）。
- 验证（新档 `RemoveTest`）：局部 4 段批量生成 4/4 成功（批量 2 段 + 原生回退 2 段）；
  `POST /citymaker/regenerate` 返回 404；重复 `POST /citymaker/start` 返回 409
  “当前城市已生成过道路，请重开新地图再次生成”；C# 与 UI 构建通过；游戏与 Steam 已关闭、设置已还原。

## 23. 失败件清零与隧道冲突策略收窄（2026-12-29 实测）

- 全图失败归因（`FixTest1`，River Valley 新档）：批量 9737 件，成功 9717 / 失败 20；失败件中
  18 件紧邻高速/铁路/输电线（距障碍中心线 0.5–17 m），并非与障碍相交：原先只按相交判
  `HasObstacle`，近贴/近平行不挡边；1 件是既有路切分出的 14 m 短段
  （`both ends snap to the same junction or segment`）；1 件是隧道端头 1.6 m 地面残段
  （吸附后 2 m < 4 m）。
- 改动：
  - 障碍净距避让：`ObstacleEdge` 记录 `HalfWidth`（`NetGeometryData.m_DefaultWidth / 2`：铁路、
    高速 6 m，高压线 15 m）与曲线包围盒；新增 `SegmentNearObstacle` 与
    `CityGridEdge.ObstacleBlocked`，网格边与障碍曲线距离小于“新路半宽 + 障碍半宽 + 1.5 m”时挡边，
    不再只判相交；统计新增 `counts.blockedObstacleNearby`。相交边仍走原隧道选点/下穿逻辑，未选中
    的相交边仍计入 `blockedObstacle`。
  - 既有路切分：`MinSurfacePieceLength = 20 m`，切分后不足 20 m 的地面件不生成（本图省掉 14 m 段）。
  - 隧道端头残段：`MergeShortSurfaceEnds` 把短于 8 m 的首/尾 `surface` 段并入相邻 `rampDown` /
    `rampUp`（本图 1.6 m 残段并入 rampUp）。
  - 隧道冲突删边收窄（`TunnelConflictRemoved`）：从 `RampStart..RampEnd` 整个区段改为只在
    下坡段 `[RampStart, TunnelStart)` 与上坡段 `(TunnelEnd, RampEnd]` 删除垂直网格边；深埋隧道段
    上方垂直路保留，不再在此处产生断头。全图 12 条隧道走廊中 16 个深埋段顶点不再删边，坡道段
    37 个顶点仍删边（去重后 `counts.tunnelConflictBreak = 66`，`conflictEdgesRemoved` 合计 70）。
- 新档 `FixTest3` 仅规划统计（未建造，River Valley）：edges 26220，`pieceTotal = 9620`
  （surface 9562 + 隧道件 58：surface 22 / rampDown 12 / tunnel 12 / rampUp 12）；counts：
  `surface 9562, tunnelCorridor 78, tunnelConflictBreak 66, tunnelCrossing 17,
  blockedObstacle 240, blockedObstacleNearby 126, blockedBuilding 23, blockedExistingRoad 5,
  bigWater 1026, steep 15077`；`existingRoadJunctionTotal = 1`，`tunnelPlanTotal = 12`，
  `tunnelPlanFailures = 32`。
- 全图实跑（`FixTest2`）：`/citymaker/start` 提交 9620 件；日志 15:28:59.471 提交、
  15:29:02.709 批量应用 9617 件 + 3 件原生回退、15:29:04.492 完成 = 约 **5.02 秒**；
  **成功 9620 / 失败 0**，账本 9655；模拟恢复（paused=false，selectedSpeed=1.0）。
- 连通性抽查（`/city/road-graph`，隧道中点 (-1965.6, -5500)）：垂直主路 x=-2000 的路段跨过
  z=-5500 隧道走廊连续存在，不再在走廊处断开。
- 备注：C# 构建通过；游戏与 Steam 已关闭、设置已还原，测试账本已删除。

## 24. B4 实车通行验证与隧道遗留项检查（2026-12-29 实测）

- 验证环境：River Valley 新档 `VehiTest1` 全图批量 `9620` 件成功、失败 0。空城无人口/水电，
  新生成的网格道路 `roadsWithTraffic = 0`（只有原版高速有车流），自然生长无法产生本地车辆。
- 测试布置（均走游戏原生管线，测试后已清理）：
  - 在 z=-5500 高速公路隧道走廊（`rampDown` -2189.145→-2055.145、`tunnel` -2055.145→-1876.005、
    `rampUp` -1876.005→-1652.005）两端各放一个公交站：(-2220, -5487) 与 (-1632, -5475)；
  - 创建 1 条公交线路（2 站，游戏寻路成功，循环线路显示 `lengthMeters ≈ 2199.4`）；
  - 公交站/线路刚创建时无车库可用，车辆数为 0；把 `BusDepot01` 放到线路可达的网格道路
    (-1500,-6000)→(-1500,-5875) 右侧（位置 (-1448,-5937.5)）后开始派车；
  - 空城无电力/工人导致车库效率为 0，临时加测试系统在 `PreSimulation` 把公交仓库的
    `Efficiency` 缓冲各因子置 1（仅测试用，验证后已删除并还原 `Mod.cs`、重新构建干净 DLL）。
- 实车结果（模拟速度 8，持续观察约 50 s + 后续采样）：
  - 线路 `vehicles = 2` 稳定维持；隧道走廊 380 m 范围内多次有 2–4 辆公交车在行驶；
  - 隧道段 z=-5500、x∈[-2055,-1876] 的 `volume` 由 0 → 1 → 2 增长；后续整条走廊各段均有流量：
    地面 -2250→-2189 `vol=3 flow=62%`，下坡 -2189→-2055 `vol=4`，隧道 -2055→-1876 `vol=4`，
    上坡 -1876→-1740 `vol=3`，地面 -1740→-1652 `vol=4 flow=89%`；
    该区域带流量道路 11 条（含相邻路口/街道），其他网格路段也有流；全程 deadlock=0，
    偶有 1–4 辆因停站/等待短暂处于 stopped，之后恢复。
  - 结论：实际车辆可沿“地面路 → 下坡 → 隧道 → 上坡 → 地面路”连续通行，并通过沿线普通路口。
- 隧道失败选点检查（同一新档、建造前 `/plan/city?segments=true`）：
  - `tunnelPlanTotal = 12`，`tunnelPlanFailures = 32`；32 条失败原因全部是
    `tunnel corridor would cross a building, existing road, big water or steep terrain`；
  - 按障碍类型：river 15、highway 7、rail 6、powerline 4；
  - 说明走廊跨度被陡坡/大水域等阻断（全图 15077 条边被标 steep、1026 条 bigWater），
    这些选点不会生成隧道件，对应穿越点断开，后续可做失败原因细分与备选选点/跨度优化。
- 隧道冲突删边检查：12 条隧道走廊的坡道段共 37 个顶点仍触发垂直路删边（去重后
  `tunnelConflictBreak = 66`，`conflictEdgesRemoved` 合计 70），深埋段 16 个顶点上方垂直路保留；
  剩余断头集中在坡道段，后续可评估跨线桥或坡道上方让行。
- 清理：临时测试系统删除、`Mod.cs` 还原后 `build.ps1 -SkipMcp` 重新构建通过；测试存档
  `VehiTest1.cok`、账本 `ledger-VehiTest1.json` 已删除；游戏与 Steam 已关闭、设置已还原。

## 25. 隧道失败细分、备选选点与陡坡规则复核（2026-12-29 实测）

- 失败细分（`/plan/city`）：
  - 隧道走廊跨度受阻不再只给笼统原因，改为 `blockers`（`steep` / `bigWater` /
    `building` / `existingRoad` / `overlap` / `tunnelPlan` / `spanRange`）与 `blockingEdges`
    （每类首条阻挡边的起止坐标/道路等级）；失败记录增加 `roadClass`、`prefab`、
    `alternativesTried`；顶层增加 `tunnelFailuresByBlocker` 与 `tunnelFailureCombos` 计数。
  - 细分后确认：旧版 32 条失败全部可归因于走廊跨度受阻，其中默认 0.12 阈值下全部剩余
    失败均为 `steep`（共 23 条，见下）。
- 备选选点（同 corridor bin）：
  - 每个 corridor 的 `crossingSpacing` 分箱保留全部候选，按“道路等级优先、距箱中心近优先”
    排序；首选选点隧道规划失败时，依次尝试同箱其余候选，要求不与同走廊已选点冲突
    （`minSelectedGap = 0.6 * crossingSpacing`）且边未被占用；成功则把 `Selected` 从原边换到备选边，
    失败则保留原选点并记录诊断。
  - 效果（默认 `maxTerrainSlope=0.12`）：隧道计划 `12 -> 21`、失败 `32 -> 23`、选中 45 个
    选点；剩余 23 条失败全部为 `steep`（`tunnelFailuresByBlocker = {steep: 23}`）。
- 陡坡阈值敏感性（River Valley 新档，纯规划，默认备选选点开启）：

  | maxTerrainSlope | steep 边 | surface 边 | tunnelCorridor | 隧道计划 | 隧道失败 | 失败组合 |
  | --- | --- | --- | --- | --- | --- | --- |
  | 0.12 | 15077 | 9475 | 141 | 21 | 23 | steep 23 |
  | 0.15 | 12780 | 11699 | 163 | 23 | 22 | steep 22 |
  | 0.18 | 11169 | 13248 | 184 | 24 | 22 | steep 21 + bigWater 1 |
  | 0.20 | 10432 | 13933 | 215 | 27 | 19 | steep 18 + bigWater 1 |
  | 0.22 | 9755 | 14596 | 222 | 28 | 18 | steep 16 + bigWater 1 + overlap 1 |
  | 0.50（试验） | 4041 | 20061 | 324 | 39 | 9 | steep 6 + bigWater 3 |

  - 道路 prefab 上限 `maxSlope = 0.2`（Large/Medium/Small Road 均一致）；0.12 约为 60%，
    0.15 为 75%。提高阈值主要增加地面路覆盖（0.15 比 0.12 多 2224 条边可建地面路），
    对隧道失败改善有限（23 -> 22），因为走廊受阻主因是把 `Steep` 边当作跨度阻断。
  - 决策：**默认 `maxTerrainSlope` 从 0.12 调整为 0.15**；0.15 全图实跑 11812 件
    **成功 11812 / 失败 0**、账本 11899、约 5.20 秒（批量 11809 + 原生回退 3），
    相比旧默认 9620 件地面覆盖显著提升且保持 0 失败；0.18+ 未采用（收益递减、离 0.2 上限更近）。
- 走廊 `Steep` 约束试验（新增查询参数 `allowSteepCorridor`，默认 false）：
  - 0.12 + `allowSteepCorridor=true`：隧道计划 35、失败 8（bigWater 6 + overlap 1 +
    tunnelPlan 1）、tunnelCorridor 200、conflictBreak 193、surface 9364、隧道件 35×3+地面 68；
    说明走廊禁止 Steep 是当前隧道失败的主要规则限制（可多出 14 条隧道、少 15 条失败）。
  - 但全图实跑 9542 件中 2 件 `surface:secondary` Medium Road 因既有斜向 Medium Road
    相邻被游戏拒绝（`OverlapExisting`，位置 (-750,-125..0) 与 (-750,14..125)），
    且坡道冲突删边由 114 增至 193；因此暂不默认开启，仅保留查询参数供后续复测。
  - 0.16 + allowSteep：计划 37、失败 7（bigWater 5 + overlap 1 + tunnelPlan 1）。
- 收尾：C# 构建通过；测试城市 `PlanReview1/2/3` 的 ledger 已删除；游戏与 Steam 已关闭、
  设置已还原；未提交改动 `CS2MCP.Bridge/RequestHandlers.CityPlan.cs`、`docs/research.md` §25、
  `docs/roadmap.md`。

## 26. `allowSteepCorridor` 既有路交叉保护与转正评估（2026-12-29 实测）

- 问题定位：§25 中 `allowSteepCorridor=true` 的 2 条 `OverlapExisting` 失败源于新增的
  x=-625 河流通道路线把该处地面网格边替换为隧道，从而覆盖/切断了旁边既有斜向 Medium Road
  与网格的平交连接（`FindExistingRoadCrossings` 只切分地面件，不作用于隧道走廊）。
- 修复：新增 `SegmentCrossesExistingRoad`（既有路 Bezier 16 段折线与走廊边求交，带包围盒预筛），
  在隧道走廊跨度检查中新增 `existingRoadCrossing` 阻断类型；走廊不再覆盖与既有普通路相交的
  网格边，既有路交叉/平交连接保留。
- 规划对比（River Valley 新档，`maxTerrainSlope=0.15`，备选选点开启）：
  - 默认（`allowSteepCorridor=false`）：`surface=11699, tunnelCorridor=163, tunnelConflictBreak=138`，
    `selected=46, plans=23, failures=22`（全部 steep）；加保护后与 §25 完全一致，无回归。
  - `allowSteepCorridor=true`：`surface=11580, tunnelCorridor=226, tunnelConflictBreak=226`，
    `selected=46, plans=36, failures=8`（`bigWater 5 + existingRoadCrossing 1 + overlap 1 +
    tunnelPlan 1`）。
- 实跑验证：
  - `allowSteepCorridor=true`（`SteepFix1`）：11758 件，**成功 11758 / 失败 0**，账本 11934，
    约 5.5 秒（此前 2 条 `OverlapExisting` 已消失）；
  - 默认（`SteepFix2`）：11812 件，**成功 11812 / 失败 0**，账本 11899，约 5.05 秒（无回归）。
- 转正决定：**暂不默认开启 `allowSteepCorridor`**。虽然它把隧道失败 22 → 8、隧道计划 23 → 36，
  但现在安全无失败；代价是坡道冲突删边 `tunnelConflictBreak` 138 → 226（+88 条、约 +44 个坡道
  顶点），每多修 13 条障碍穿越却增加约 44 处垂直路断头，净连通性不划算。保留查询参数，待
  B2 坡道冲突策略（按覆土深度收窄/跨线桥）完成后再转正复测。
- 收尾：C# 构建通过；测试城市 `SteepFix1/2` ledger 已删除；游戏与 Steam 已关闭、设置已还原；
  未提交改动 `CS2MCP.Bridge/RequestHandlers.CityPlan.cs`、`docs/research.md` §26、`docs/roadmap.md`。

## 27. 交叉口/障碍/地图边缘留距规则（2026-12-29 实测）

- 新规则：
  - 隧道两端坡道与路面连接点（`RampStart` / `RampEnd`）离最近的网格交叉口至少留出连接距离，
    避免隧道/坡道肩部延伸到路口；
  - 道路遇到高速公路、铁路、输电线、河流、地图边缘时留出足够净距，避免不必要的贴边/自动连接。
- 实现：
  - 隧道（`RequestHandlers.Tunnel.cs`）：`TunnelOptions` 新增 `JunctionClearance`（默认 0/关闭）与
    `JunctionSpacing`；`ComputeZones` 选 `RampStart` / `RampEnd` 时跳过距相邻网格顶点小于
    `JunctionClearance` 的站点（`AwayFromJunction`），从而自动加长引道/展开走廊，避免坡道端紧贴路口。
  - 城市规划（`RequestHandlers.CityPlan.cs`）新增参数与默认值：
    - `junctionClearance = 30`（实际取 `max(30, 路宽)`：Large 32 / Medium 30 / Small 30 m）；
      `junctionSpacing` 取各轴间距 gcd（默认 125 m）；
    - `edgeMargin = 125`：网格线限制在地图边缘内缩后范围，默认线数 `115×115 → 113×113`，
      边数 `26220 → 25312`，最外圈网格线从 ±7125 退到 ±7000（距地图边界 ±7168 实际 168 m）；
    - `obstacleClearance = 8`：原 `SegmentNearObstacle` 硬编码 1.5 m 改为可配净距；
      默认 `blockedObstacleNearby 119 → 169`（`obstacleClearance=0` 对比）；
    - `riverBankClearance = 8`：临水而非跨水的边记为 `WaterBankBlocked` 并输出
      `blockedWaterBank`（River Valley 实测该计数为 0，因临水边多为陡坡/大水域/障碍已先挡）。
  - 以上参数均进入 `/plan/city` 的 `parameters`，可按需覆盖查询。
- 规划实测（新档 `ClearTest1`，默认 0.15 + 备选选点，未建造）：
  - `grid 113x113, edges 25312`；`surface=11352, tunnelCorridor=179, tunnelConflictBreak=173,
    tunnelCrossing=7`；`steep=12151, bigWater=1011, blockedObstacle=242,
    blockedObstacleNearby=169, blockedWaterBank=0, blockedBuilding=23, blockedExistingRoad=5`；
    `selected=46, tunnelPlanTotal=23, tunnelPlanFailures=22`（全部 steep，与加净距前数量相同）。
  - 23 条隧道计划的 46 个坡道端点到最近 125 m 网格顶点距离最小 **30.3 m**（全部 ≥30 m）。
  - 对照（关闭净距）：`junctionClearance=0` 时冲突删边 167→173（+6 条，因坡道移动），
    `obstacleClearance=0` 时 `blockedObstacleNearby 119`、surface 11402。
- 全图实跑（`ClearTest1`）：**11467 件成功 11467 / 失败 0**（surface 11352 + 隧道件 115），
  ledger 11564；日志 21:25:02.291 → 21:25:07.897 约 **5.61 秒**（批量 11464 + 原生回退 3）。
- 收尾：C#/UI 构建通过；测试 ledger `ClearTest1` 已删除；游戏与 Steam 已关闭、设置已还原；
  未提交改动 `CS2MCP.Bridge/RequestHandlers.CityPlan.cs`、`RequestHandlers.Tunnel.cs`、
  `docs/research.md` §27、`docs/roadmap.md`。

## 28. 坡道—路口路肩重叠归因与连接留距修正（2026-12-29 实测）

- 复现与定位：现有 `junctionClearance` 默认 30 m、实际按 `max(30, 隧道道路宽)` 取
  Large 32 / Medium 30 / Small 30 m，且只按“隧道所在道路宽度”判定，**没有考虑路口横向道路半宽与
  路肩/节点过渡余量**。新档 `ClearTest1` 规划中：
  - 23 条隧道计划共 46 个坡道端点，到最近网格路口最小 30.3 m；
  - 按“隧道半宽 + 横向道路半宽”统计，13 个端点的富余 <8 m，最小富余仅 **3.0 m**
    （Medium 隧道 24 m 宽接 Large 横向路 32 m 宽，端点距路口 31.0 m 时，半宽和已达 28 m），
    另有 4.0–4.7 m（Large 隧道接 Medium 路口）；
  - 隧道/坡道连接段实际是短边（例如 Medium 路线 (-2000,-1750)->(-875,-1750) 的 `rampUp`
    到 x=-1250 路口只有 32.1 m），节点两侧路肩边界在 32 m 间距内重叠，表现为路上路肩伸进路口。
  - 另：`portalMargin = max(20, 1.5×路宽+10)`（Large58 / Medium46 / Small34）、障碍净距 8 m、
    河岸 8 m、地图边缘 125 m（最外线 ±7000）与本次重叠无直接关系。
- 修正：默认 `junctionClearance` 30 → **44 m**（= Large 半宽 16 + 横向 Large 半宽 16 + 12 m
  路肩/节点过渡余量；仍取 `max(44, 道路宽)`），坡道端点会被推到距路口至少 44 m 处。
- 规划对比（新档 `PlanClear2`，同图同档）：
  - `jc=30`：`surface=11352, tunnelCorridor=179, conflict=173, plans=23, failures=23`；
  - `jc=36/40/44/48`：`surface=11345, tunnelCorridor=181, conflict=178, plans=23, failures=23`
    （增加留距几乎不损隧道计划，冲突删边仅 +5）；`jc=56/60` 时冲突 183。
- 实跑验证（`PlanClear2` 以 `junctionClearance=44` 启动）：**11460 件成功 11460 / 失败 0**，
  ledger 11563；日志 22:00:00.612 → 22:00:05.708 约 **5.10 秒**（批量 11457 + 原生回退 3）。
- 收尾：默认值已写入 `CityPlan.cs` 并重新构建部署；测试 ledger `Inspect1` / `PlanClear2` 已删除；
  游戏与 Steam 已关闭、设置已还原；未提交改动 4 个文件（`CityPlan.cs`、`Tunnel.cs`、
  `docs/research.md`、`docs/roadmap.md`）。

## 29. “物体重叠”根因：洞口净距与长隧道分段（2026-12-29 实测）

- 现象：路口/隧道附近仍出现异常，游戏提示“物体重叠”。用实跑 ledger 的实际起止坐标做
  节点间距检查（两节点距离 < 两侧路半宽和即判定重叠），初版 `OverlapTest1` 有 15 对。
- 根因一：上一轮 44 m `junctionClearance` 只约束 `RampStart/RampEnd`，**没有约束洞口节点
  `TunnelStart/TunnelEnd`**。实测 23 条隧道两端 92 个分界点中 31 个距网格路口 <44 m、
  10 个 <10 m（最近 1.0 m、4.0 m、4.6 m、5.9 m、6.6 m…）。这些洞口节点落在路口旁，
  与十字路口节点重叠。
  - 修复（`Tunnel.cs` `ComputeZones`）：`TunnelStart`/`TunnelEnd` 也按同一 `AwayFromJunction`
    向障碍两侧外推（增大 effective portal margin，每次 2 m，最多 `portalMargin + 2×spacing`），
    放不下则由走廊扩展/备选选点处理。修复后 80 个分界点全部 ≥44 m。
  - 代价：规划隧道计划 23→20、失败 22→25、`tunnelConflictBreak` 178→157（更少坡道断头）。
- 根因二（剩余 9 对的主因）：**游戏单条道路边上限 200 m**（prefab `segmentLength.max=200`），
  而隧道规划把很长的 `surface` 段作为单个 NetCourse 提交；游戏自动按 ≤200 m 平均切分，
  切点随机落在路口附近：
  - 例：route `(1000,2500)->(2375,2500)` 的 surface 1000→1572.232（572.2 m）被游戏自动切成
    192 / 188 / 192 m，节点落在 1192、**1380**，而该处网格路口在 x=1375（仅差 5 m）；
  - 同类：1134 vs 1125（9 m）、1514 vs 1500（14 m）、1144 vs 1125（19 m）、1229 vs 1250（21 m）、
    1104 vs 1125（21 m）、1795.2 vs 1812.5（17.3 m）等，均产生两个邻近节点/路肩重叠。
  - 修复（`CityPlan.cs` 出件阶段 `AddTunnelSegmentPieces`）：
    - `surface` 段按经过的网格路口坐标主动切分（洞口端 44 m 净距 + 网格间距 125 m，切后每段
      ≥44 m），保证 ground 段在真实路口节点与横向网格路相接；
    - 非 surface 段（`rampDown`/`tunnel`/`rampUp`）仅当长度 >195 m 时**等长**切分
      （`ceil(len/195)` 段，每段 ≥97.5 m），不再用中点切分，避免短段/节点过近；
    - 既有路切分距边端点 < `max(junctionClearance, MinSurfacePieceLength)` 时整条网格边跳过，
      消除剩余的 `(-750,0)` 与既有路切分点 `(-750,13.6)` 13.6 m 重叠对。
- 验证（新档 `OverlapTest6`，默认参数 junctionClearance=44）：
  - **11537 件成功 11537 / 失败 0**，ledger 11581，日志 22:36:38.818→22:36:44.218 ≈ **5.40 秒**
    （批量 11535 + 原生回退 2）；
  - 实际路网节点重叠对（距离<半宽和）：15 →（洞口修复后）9 → **0**；
  - 抽查原先 1229 vs 1250 的错位路口：`(1250,-2500)` 现在是 4 路共享节点（node 73866），
    Large Road 1125→1250→1329.4 与 Medium Road 竖路正确相接。
- 收尾：测试 ledger `OverlapTest1..6` 已删除；游戏与 Steam 已关闭、设置已还原；
  未提交改动 `CS2MCP.Bridge/RequestHandlers.CityPlan.cs`、`RequestHandlers.Tunnel.cs`、
  `docs/research.md`、`docs/roadmap.md`。

## 30. 全内置地图排查与修复（2026-12-29/30 实测）

- 范围：CS2 全部 13 张内置地图（Sunshine Peninsula、Mountain Village、Delta、Fjords、Tampere、
  Highlands、River Valley、Lakeland、Plains、Coast、Archipelago、Barrier Island、Corral Riches）。
  每张新档解锁后跑全图生成，收集状态失败件与实跑 ledger 的节点重叠对（节点距离 < 两侧半宽和）。
- 首轮结果：总失败 9 件（Delta 5、Fjords 1、Lakeland 1、Plains 1、Archipelago 1；类型
  InvalidShape/OverlapExisting），节点重叠对 24 对，分布于 10 张地图（其中 River Valley 0）。
- 修复：
  1. **地形坡度密采样**：`AddCityEdge` 原只检查端点/中点 3 处坡度，改为沿边每 10 m 采样一次
     `TerrainSlopeAt`；修复 Fjords/Lakeland 的 InvalidShape 及 Delta 部分边。
  2. **既有普通路改为整边避让**：精确求既有路 Bezier 与网格线交点（48 段采样+24 次二分），并新增
     `EdgeEndpointNearExistingRoad(10m)`；凡与既有快路相交或端点距其 <10 m 的网格边直接
     `ExistingRoadBlocked`，不再切分接入。原因是既有路多弯道/节点贴近网格，切分后天然
     `InvalidShape`/`OverlapExisting`，且接点会漂移产生近邻节点；修复 Delta/Archipelago 失败及
     Delta/Archipelago 重叠对（`existingRoadJunctionTotal` 变为 0，既有路邻接平交暂不自动接入）。
  3. **隧道 ramp/surface 邻障检查**：计划段中的 `surface`/`rampDown`/`rampUp` 与任意障碍物距离
     小于“路半宽+障碍半宽+`obstacleClearance`”时拒绝该方案（`blockers=obstacleOverlap`），修复
     Plains `tunnel:rail` rampUp 贴近高速导致的 InvalidShape。
  4. **隧道分段修正**：`surface` 段按网格路口切分；非 surface 段仅 >195 m 时在街区间中点切分，
     且切点距段端/相邻切点 <44 m 时跳过；切分后 ramp/tunnel 的 `E1/E2` 用绝对高程线性插值再
     减新端点地形高度（避免地形起伏造成坡度跳变/InvalidShape）；`ComputeZones` 增加坡道高程
     不得高于地形的保护。
  5. **既有路切分跳过**：若端点切分距边端 <max(junctionClearance,20) 或相邻跨距 <同阈值，整边跳过。
- 最终全量结果（13 张内置地图，默认 0.15 坡度 + 留距 44 m）：

  | 地图 | 生成件数 | 失败 | 严格重叠对 | 超 0.25 m 重叠对 |
  | --- | ---: | ---: | ---: | ---: |
  | Sunshine Peninsula | 14105 | 0 | 0 | 0 |
  | Mountain Village | 3924 | 0 | 0 | 0 |
  | Delta | 7836 | 0 | 0 | 0 |
  | Fjords | 4060 | 0 | 0 | 0 |
  | Tampere | 15097 | 0 | 0 | 0 |
  | Highlands | 7794 | 0 | 0 | 0 |
  | River Valley | 11215 | 0 | 0 | 0 |
  | Lakeland | 10111 | 0 | 0 | 0 |
  | Plains | 7086 | 0 | 0 | 0 |
  | Coast | 9617 | 0 | 0 | 0 |
  | Archipelago | 2520 | 0 | 0 | 0 |
  | Barrier Island | 9048 | 0 | 0 | 0 |
  | Corral Riches | 18571 | 0 | 1 | 0 |

  合计 120984 件全部成功、失败 0。唯一严格阈值项在 Corral Riches：节点距 31.99 m、
  半宽和 32 m，差 0.01 m（游戏自身在坡道起点后 32 m 处切点产生的取整差，非实际重叠）。
- 备份：`D:\CS2-Mod\CityMaker-bd97240-20261229-233032.zip`（修复前初版）与
  `CityMaker-bd97240-20261230-001509.zip`（最终修复版）。
- 收尾：测试 ledger 已全部删除（AllMap*/TestDelta4）；游戏与 Steam 已关闭、设置已还原；
  未提交改动 `RequestHandlers.CityPlan.cs`、`RequestHandlers.Tunnel.cs`、
  `docs/research.md`、`docs/roadmap.md`。

## 31. 决策收口与 B3 面板最小完善（2026-12-30）

- 用户决策：2A（既有普通路保持整边避让，不恢复接入）、3A（面板最小完善）、
  5A（隧道策略保持保守，`allowSteepCorridor=false`）、6A（冻结当前默认参数：
  `maxTerrainSlope=0.15`、`junctionClearance=44`、`edgeMargin=125`、`obstacleClearance=8`、
  `riverBankClearance=8`）。其余项（提交/B6/P2/B4 加严/上游回馈）未选择，本次不动。
- 路线图 A3 同步改写：既有普通路不再切分平交接入，改为整边避让（与 §30 一致）。
- B3（3A 最小完善）实现：
  - `CityMakerBuildSystem`：`BuildJobFromPlan` 解析 `/plan/city` 的 `counts`、
    `tunnelPlanTotal/Failures`、`tunnelFailuresByBlocker` 及按 group 统计的地面/隧道件数，
    存入 `m_PlanInfo`；`StatusJson` 新增 `stage`（planning/batch/fallback/build/done 等）与
    `plan`（`groundPieces`、`tunnelPieces`、各 `blocked*`、`steep`、`bigWater`、
    `tunnelPlanTotal/Failures`、`tunnelFailuresByBlocker`）。
  - UI 面板：状态行优先显示阶段标签（规划中/批量提交中/原生回退中/建设中…）；新增规划信息块
    （地面件数、隧道件数、受阻统计、隧道方案失败与 blocker 摘要）；保留原失败前 3 条列表。
- 验证：新档 `B3Test1`（River Valley）全图生成，`/citymaker/status` 返回：
  `stage` 由 `batch`→`done`；`plan.groundPieces=11037, tunnelPieces=178,
  surface=11037, tunnelCorridor=160, tunnelConflictBreak=141, blockedObstacle=249,
  blockedObstacleNearby=180, blockedBuilding=23, blockedExistingRoad=15,
  bigWater=1011, steep=12485, tunnelPlanTotal=18, tunnelPlanFailures=26,
  tunnelFailuresByBlocker={steep:26}`；最终 **11215 件成功 / 失败 0**，账本 11255。
  C# 与 UI webpack 构建通过。
- 收尾：测试 ledger `B3Test1` 已删除；游戏与 Steam 已关闭、设置已还原。

## 32. 参数配置（2C）与 README 文档（6B）（2026-12-30）

- 用户决策：2C（`config.json` 配置文件 + CM 面板双向读写）、4A（暂不加严车辆验证）、
  6B（更新 README 文档）。未选提交/P2/上游回馈，本次未动。
- 2C 实现：
  - 新增 `CityMakerConfig.cs`：默认值（primary 500 / secondary 250 / local 125、
    maxTerrainSlope 0.15、waterDepth 0.5、maxWaterWidth 180、crossingSpacing 1000、
    sampleStep 25、buildingClearance 2、avoidBuildings true、allowSteepCorridor false、
    junctionClearance 44、edgeMargin 125、obstacleClearance 8、riverBankClearance 8），
    路径 `ModsData/CityMaker/config.json`；缺失时自动生成；读取时 Apply+Sanitize 范围校验，
    保存为缩进 JSON。
  - `RequestHandlers.CityPlan.PlanCity`：所有参数在查询参数未提供时读取 `CityMakerConfig.Load()`
    默认值；查询参数仍可临时覆盖。
  - `CityMakerUISystem`：新增 `configState` ValueBinding（JSON）与 `setConfig`
    TriggerBinding（JSON patch）；保存后原子写回 config.json 并刷新绑定；每 1 秒检查
    config.json 修改时间，外部编辑会自动重新加载到面板。
  - UI `cityMakerTopLeft.tsx/.module.scss`：面板增加可折叠“参数设置（保存后下次生成生效）”
    表单（13 个数值字段 + `allowSteepCorridor` / `avoidBuildings` 复选框），“保存参数”
    通过 setConfig 写入配置文件，“恢复默认值”填充默认草稿后保存；面板高度限制 780 rem 可滚动。
- 实机验证（`ConfigTest1`，River Valley）：
  - 进入城市后自动创建 `ModsData/CityMaker/config.json`（默认值与上表一致）；
  - 修改 config：`maxTerrainSlope=0.16, junctionClearance=50`，`/plan/city?limit=1` 返回
    `parameters.maxTerrainSlope=0.16, junctionClearance=50`，`steep=11917`、`conflicts=158`；
  - 查询覆盖：`/plan/city?limit=1&maxTerrainSlope=0.12&junctionClearance=40` 返回
    `0.12 / 40`，`steep=14712`、`conflicts=147`；
  - 恢复默认后 `/plan/city` 返回 `0.15 / 44`，`steep=12485`；
  - 默认配置全图生成：**11215 件成功 / 失败 0**，账本 11255，status.plan 正常；
  - C# / UI webpack 构建通过；测试 ledger 已删除，游戏与 Steam 已关闭、设置已还原。
- 6B：`README.md` 已重写，包含功能、安装（已构建版本/源码构建）、使用步骤、CM 面板、
  `config.json` 全字段默认值表、已知限制（既有路避让、无互通/桥、坡道断头、车辆验证范围、
  13 张内置地图验证）与目录/调试/许可说明。
- 当前未提交改动：`CityMakerConfig.cs`、`RequestHandlers.CityPlan.cs`、
  `CityMakerUISystem.cs`、`ui/src/mods/cityMakerTopLeft.tsx`、
  `ui/src/mods/cityMakerTopLeft.module.scss`、`README.md`、`docs/research.md`、
  `docs/roadmap.md`。

## 33. allowSteepCorridor 默认开启与勾选框（2026-12-30）

- 用户决定：`allowSteepCorridor` 默认改为 `true`，并在 CM 面板中做成勾选框（可见）。
- 实现：
  - `CityMakerConfig.CurrentVersion = 2`，`AllowSteepCorridor` 默认 `true`；
    `Load()` 读取旧版本配置（version < 2）时自动把 `allowSteepCorridor` 迁移为 `true` 并写回 v2；
    已保存的 v2 配置仍尊重用户显式设置（可手动改回 false）。
  - `PlanCity` 默认值链路不变：查询参数 > `config.json` > 类默认；因此默认生成会自动走
    `allowSteepCorridor=true`。
  - UI：`DEFAULT_CONFIG.allowSteepCorridor=true`；参数设置 `<details open>` 默认展开，
    `allowSteepCorridor` / `avoidBuildings` 勾选框放在参数表单顶部，直接可见可切换。
  - `README.md` 更新默认值与已知限制说明。
- 实机验证：
  - 旧 `config.json`（version 1, `allowSteepCorridor=false`）启动后自动写为 version 2、
    `allowSteepCorridor: true`；
  - 新建 River Valley 默认 `/plan/city?segments=true`：`parameters.allowSteepCorridor=true`，
    隧道方案 `rail 10 / river 8 / highway 7 / powerline 6`，失败 13（bigWater 等）；
    （此前 `allowSteepCorridor=true` 全图实跑 9925 件 0 失败、账本 9991）
  - C# / UI webpack 构建通过；测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。
- 当前主要默认常量（供后续评估）：
  - 配置项：primary500 / secondary250 / local125 / maxTerrainSlope0.15 / waterDepth0.5 /
    maxWaterWidth180 / crossingSpacing1000 / sampleStep25 / buildingClearance2 /
    avoidBuildings true / allowSteepCorridor true / junctionClearance44 / edgeMargin125 /
    obstacleClearance8 / riverBankClearance8。
  - 内部固定：mapHalf7168、waterRes256、坡度采样步长10m（梯度差分 d=8m）、
    MinSurfacePieceLength20、MaxTunnelPieceLength195、既有路端点保护10m/并行余量1.5m、
    隧道采样步长4m、depthMargin2（requiredDepth=limit*3+2=14m）、
    portalMargin=max(20,width*1.5+10)（Large58/Medium46/Small34）、
    maxGrade=min(prefabMaxSlope,0.10)/fallback0.08、mergeGap=max(60,2*nominalRamp+40)、
    junctionClearance 实际取 max(44, 2*路半宽)、走廊 extra 1..12、MaxRouteLength3200、
    跨点最小间距=0.6*crossingSpacing(600m)、短 surface 并入阈值8m、
    批量静置30帧/匹配容差3.5m/超时3600帧、回退超时10s。

## 34. 河流宽度阈值、地图边缘留距与既有隧道避让（2026-12-30）

- 用户决定：
  - 河流阈值调大一些：`maxWaterWidth` 默认 180 → **300 m**；同时把河流最短主轴长度从
    `maxWaterWidth×1.5`（会随宽度阈值同步变大，反而可能漏掉短河）解耦为固定
    `riverMinLength = 270 m`；
  - 地图边缘间距默认 125 → **800 m**（网格线范围 ±7168−800=±6368，最外实际网格线 ±6250，
    距地图边界约 918 m；River Valley 网格线 113×113 → 101×101，边数 20200）。
- 配置迁移：`CityMakerConfig.CurrentVersion = 3`；读旧版本 config 时：
  - v1 → `allowSteepCorridor=true`；
  - v2 → 若 `maxWaterWidth` 仍为旧默认 180 则升为 300，若 `edgeMargin` 仍为旧默认 125 则升为 800
    （已自定义的其他值保留）；写回 v3。UI `DEFAULT_CONFIG` 同步。
- 回归中发现并修复：默认 `allowSteepCorridor=true` 后 Tampere 的 river 隧道方案会穿过既有地下
  高速隧道，导致 1 件 `Small Road tunnel` `InvalidShape`。`ObstacleEdge` 增加 `IsTunnel`
  （由 `Composition.m_Edge` 的 `NetCompositionData.m_Flags.m_General & Tunnel` 判定）；
  `ComputeTunnelPlan` 若路线与既有地下障碍隧道相交则直接拒绝
  （`route crosses an existing underground obstacle tunnel`）。修复后 Tampere 构建失败清零。
- 验证：
  - River Valley 宽度阈值对比（旧耦合公式）：180→river plans 8；220/240/260/300→7
    （长度门槛 1.5×宽度 变大导致少一条河）；解耦 + 300 后恢复 river plans 8；
  - 配置自动迁移实测：v2（180/125）→ v3（300/800，allowSteep 保持 true）；
  - 新默认 River Valley：网格 101×101、边 20200，全图 **9909 件成功 / 失败 0**，账本 9974；
  - 13 张内置地图回归（AllMapG，round7）：合计 **103024 件全部成功、失败 0**，
    节点重叠对仅剩：Tampere 1 对（13.5 m，Large 32 vs Small 16 端点在 3500/3513.5）、
    Barrier Island 1 对（4.4 m，Medium×Medium 1250 附近）、Corral Riches 1 对（31.99 vs 32 m，
    0.01 m 取整）；其余 10 张地图 0 对。前两对来自 `allowSteepCorridor=true` 新增隧道走廊的
    坡道/洞口邻近节点，属保守开启陡坡走廊的已知代价。
  - 全部测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。

## 35. 河流宽度阈值继续上调到 400 m（2026-12-30）

- 用户决定：河流阈值继续调大。
- 宽度档位实测（新 River Valley 档，`/plan/city?segments=true&maxWaterWidth=...`）：
  - 300 m：riverPlans=9；360 / 420 / 500 / 600 / 800 / 1000 m：riverPlans=10（之后进入平台，
    不再增加）；`bigWater` 891→875。综合取 **400 m** 作为新默认。
- 实现：
  - `CityMakerConfig.MaxWaterWidth` 默认 300→**400 m**；`Sanitize` 回退值同步 400；
    `CurrentVersion = 4`；
  - 旧配置迁移：v1→`allowSteepCorridor=true`；v2 旧默认 180/125→300/800；v3 且
    `maxWaterWidth` 仍为旧默认 300 → 400（用户自定义的其他值保留），写回 v4；
  - UI `DEFAULT_CONFIG.maxWaterWidth = 400`；README 配置表与 v4 迁移说明更新；
  - 河流最短主轴仍固定 `riverMinLength = 270 m`（不随宽度阈值变化）。
- 验证：
  - 现有 v3 配置启动后自动写为 `version: 4, maxWaterWidth: 400`；
  - River Valley 新默认（`maxWaterWidth=400, edgeMargin=800`）：
    `rail 10 / river 9 / highway 7 / powerline 6`（tunnelPlanTotal 32，失败 13 主要 bigWater）；
    全图 **9899 件成功 / 失败 0**，账本 9967；
  - 13 张内置地图回归（AllMapH）：**13/13 构建失败 0**；节点重叠检测剩 Highlands /
    Lakeland / Barrier Island 各 1 对（`allowSteepCorridor=true` 新增隧道走廊的坡道邻近节点）
    与 Corral Riches 31.99 vs 32 m 的 0.01 m 取整项，其余 9 张地图 0 对。
  - 测试 ledger 已全部清理，游戏与 Steam 已关闭、设置已还原。

## 36. 隧道走廊跨度压缩：坡道坡度 0.15 与左右非对称扩展（2026-12-30）

- 目标：在确保隧道能正确建立（全图构建 0 失败）的前提下，尽可能缩短隧道两侧路口之间的
  总走廊长度，减少占地并让更多候选穿越点可行。
- 实现：
  - `RequestHandlers.Tunnel.cs`：默认坡道最大坡度 `maxGrade` 从 `0.10` 提到 **0.15**
    （仍低于道路 prefab 上限 0.20）；`tunnelY` 埋深与洞口留距不变；
    `mergeGap = max(60, 2×名义坡道+40)` 随 nominalRamp 自动从约 320 m 降到约 226 m。
  - `RequestHandlers.CityPlan.cs`：走廊扩展从固定对称 `extra=1..12`（左右同扩）改为
    **按错误方向逐步扩展**：`leftExtra` / `rightExtra` 初始各 1；`ComputeTunnelPlan` 返回
    “before the obstacle / rampDown”时只增左扩展，“after the obstacle / rampUp”时只增右扩展，
    其他错误两侧各 +1；直到方案成功或触达地图边界/路线长度 3200 m 上限（不再人为限于每侧 12 格）。
    这样不会为了某一侧的空间把另一侧也扩 125 m，并允许单侧超过旧 12 格上限的候选成功。
- River Valley 实测对比（默认配置）：
  | 指标 | 修改前（对称/0.10） | 修改后（非对称/0.15） |
  | --- | ---: | ---: |
  | 隧道方案数 | 32 | **38**（rail11/river12/highway8/powerline7） |
  | 隧道失败数 | 13 | **6**（bigWater3/spanRange1/tunnelPlan2） |
  | 两侧路口总长 min/avg/max | 875 / 1398 / 3125 m | **500 / 908 / 2000 m** |
  | 地面段平均长度 | 441 m | **152 m** |
  | 坡道总长平均（rampDown+rampUp） | 756 m | **512 m** |
  | 隧道段平均长度 | 202 m | 244 m |
  - 全图实跑 `ShortTest1`：**10003 件成功 / 失败 0**，账本 10054；隧道构件 314 件。
- 13 张内置地图回归（AllMapI）：
  - **13/13 地图构建失败 0**（全部件成功）；
  - 节点间距告警：Fjords 2 对、Tampere 1 对、Barrier Island 2 对，其余 9 张（含 River Valley、
    Corral Riches）0 对；这些为本次更大坡度/更短走廊新启用的隧道在游戏自动切分/吸附后
    出现的近邻节点，无构建失败。
- 收尾：测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。

## 37. 隧道走廊再压缩：地形纵坡剖面、坡道坡度 0.19 与批处理匹配修复（2026-12-30）

- 目标：在确保隧道正确建立的前提下继续缩短隧道走廊总长，并在全部内置地图验证。
- 实现：
  - `RequestHandlers.Tunnel.cs`：
    - 默认坡道最大坡度 0.15 → **0.19**（仍低于道路 prefab 上限 0.20，留 0.01 安全余量）。
    - 新增 `ComputeTunnelProfile`：隧道段不再固定水平在“区间最低地形 − 14 m”，而以
      `ground − requiredDepth`（14 m）为上限做前后向 `|slope| ≤ grade` 的 Lipschitz 下包络，
      得到最浅可行纵断面，再贪心简化为少量直线段。折点只放在 `AwayFromJunction`
      （距网格路口 ≥ 44 m，间距 125 m）的采样点上；相邻折点间距 ≥ 路宽
      （Large 32 / Medium 24 / Small 16，最少 20 m）；折线相对上限容差 0.5 m
      （覆土仍 ≥ 13.5 m，高于游戏约 12 m 的隧道判定线）。隧道随地形起伏可下坡/上坡，
      深谷与河床段洞口埋深明显降低。
    - `ComputeZones` 新增 `roadWidth` 参数（由 `ComputeTunnelPlan` 传入）供折点间距使用；
      `PlanTunnel` 的 zone 输出增加 `tunnelYStart` / `tunnelYEnd` / `profilePoints`。
  - `CityMakerBatch.cs`：批处理匹配修复。游戏生成的边中点可能漂移（例如 x = -4000 恰是
    32 m 网格边界，`floor` 后落到相邻格），只查单格候选表会漏配并误报“批处理未应用”，
    随后回退原生管线报 OverlapExisting/SteepSlope。改为先查本格、未命中再按环序查 8 个
    邻格，所有候选统一按 prefab + 端点/中点 3.5 m 距离校验。
  - `RequestHandlers.Roads.cs`：`ConnectRoad` 仅对自由端（`Entity == Null`）把 `Elevation`
    叠加到贝塞尔控制点 `b/c`；吸附到已有节点的端点直接使用节点绝对高度，修复隧道坡道
    回退连接被二次叠加相对高程弯成超限坡（SteepSlope）的问题。
- River Valley 实测对比（默认配置）：
  | 指标 | 第 36 节（0.15/水平隧道） | 本节（0.19/地形纵坡） |
  | --- | ---: | ---: |
  | 隧道方案数 | 38 | **39** |
  | 隧道失败数 | 6 | **4**（bigWater 2 / tunnelPlan 2） |
  | 两侧路口总长 min/avg/max | 500 / 908 / 2000 m | **500 / 750 / 2375 m** |
  | 走廊总长（方案合计） | 34500 m | **29250 m（-15.2%）** |
  | 地面段平均长度 | 152 m | 157.6 m |
  | 坡道总长平均（rampDown+rampUp） | 512 m | **360.2 m**（177.8 + 182.4） |
  | 隧道段平均长度 | 244 m | 232.2 m |
  | 方案格数分布（×125 m） | — | 4:7 / 5:19 / 6:6 / 7:2 / 8:1 / 9:1 / 10:1 / 15:1 / 19:1 |
  - 全图实跑 `ShortTest8`：**10066 件成功 / 失败 0**，账本 10104，近邻节点告警 0。
- 13 张内置地图回归（AllMapJ）：
  - **13/13 地图构建失败 0**，合计 104139 件全部建成（账本 104598 条）。
  - 2D 节点近邻告警共 3 对：Fjords 1（32.0 vs 32.0 m，恰等路宽的隧道分段节点）、
    Tampere 1（13 vs 24 m，地下 Small Road 隧道节点靠近地表路口）、Barrier Island 1
    （13.8 vs 28 m，地下 Medium Road 隧道节点靠近地表路口）；其余 10 张地图 0 对。
    均为地下隧道节点与地表网格节点的二维近邻（非真实几何重叠），无构建失败；
    上轮同类告警为 5 对（Fjords 2 / Tampere 1 / Barrier Island 2）。
- 收尾：测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。

## 38. 地图边缘留距默认 800 → 600 m（2026-12-30）

- 用户决定：`edgeMargin` 默认值由 800 m 调整为 **600 m**。
- `CityMakerConfig.cs`：`CurrentVersion` 4 → **5**，`EdgeMargin` 默认 600；v5 迁移：
  `version < 5` 且 `edgeMargin == 800`（旧默认）时改为 600，已自定义值保持不变；
  旧 v2 的 125 经 125→800→600 顺序迁移。`Sanitize` 回退默认同步 600。
- UI `DEFAULT_CONFIG.edgeMargin` 600；README 配置表与迁移说明同步。
- 网格影响（定制点间距仍 500/250/125）：`mapHalf=7168`，线范围
  `±(7168−600)=±6568`，按 125 m 对齐后最外网格线 **±6500**，网格由 101×101 变为
  **105×105**，最外线距地图边界实际约 668 m（800 m 时为 ±6250，约 918 m）。
- 实机验证（AllMapK）：
  - 启动后旧 v4 配置自动迁移为 `version: 5`、`edgeMargin: 600`。
  - **13/13 地图构建失败 0**，合计 **109937 件全部建成**（账本 110392 条，较 800 m 的
    104139 件增加 5798 件）；River Valley 10457 件。
  - 2D 节点近邻告警仍为 3 对（Fjords/Tampere/Barrier Island 各 1，均为地下隧道节点），
    其余 10 张地图 0 对。
- 收尾：测试 ledger 已清理（仅保留用户自有账本），游戏与 Steam 已关闭、设置已还原。

## 39. 道路规格提升为 8/6/6 车道（2026-12-30）

- 需求：缓解拥堵，将三级道路提升为 8 / 6 / 6 车道。
- 预制体确认（实机 `/prefabs/info` + 建造 70 m 测试路段统计运行时车道）：
  - **XL Road Divided**：8 行驶车道（双向 4+4，另含路侧停车道），宽 40 m，maxSlope 0.2；
  - **Large Road Divided**：6 行驶车道（3+3），宽 32 m；
  - **Large Road**：6 行驶车道（3+3），宽 32 m；
  - 原配置：Small Road 2 车道 / Medium Road 4 车道 / Large Road 6 车道（均双向）。
- 映射修改（`RequestHandlers.CityPlan.cs`）：
  - `PrefabOf`：primary → `XL Road Divided`，secondary → `Large Road Divided`，
    local → `Large Road`；`prefabs` 响应同步。
  - `RoadHalfWidthOf`：16 / 12 / 8 → **20 / 16 / 16**（用于建筑、障碍、河岸净距和路口净距）。
- 净距适配：
  - 隧道坡道/洞口与网格路口净距从 `max(junctionClearance, 半宽×2)` 改为
    `max(junctionClearance, 本路半宽 + 最大路半宽 20 + 12)`：主路 52 m、次/支路 48 m；
    `AddTunnelSegmentPieces` 使用同一 plan 级净距。
  - 地面既有路避让 `SegmentOverlapsExistingRoad` 不再只检查近平行（sin<0.35）路段，
    改为任意角度全段最小距离（候选段与既有路采样段之间的端点/段间最小距离），
    阈值 `本路半宽 + 既有路半宽 + 1.5 m`。修复加宽后与既有地图普通路斜向近邻
    （如 Tampere 既有路距端点 30.7 m，40 m 路需 20+12+1.5=33.5 m）导致的
    XL/Large Road Divided 地面件 `InvalidShape` / `OverlapExisting`。
- 实机验证（AllMapM，`edgeMargin=600` 默认配置）：
  - **13/13 地图构建失败 0**，合计 **109344 件全部建成**（账本 109564 条）；
    River Valley 10411 件；
  - 2D 近邻节点告警 6 对（Delta / Fjords / Highlands / River Valley / Archipelago /
    Barrier Island 各 1，均为加宽后隧道/坡道节点的二维近邻，非构建失败）。
  - 中途曾出现 5 件 Divided 地面件失败（Tampere、Plains、Archipelago、Barrier Island），
    由既有路全段净距修复后清零。
- 收尾：测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。

## 40. 网格间距放大：1000/500/250 m（2026-12-30）

- 背景：道路升级为 8/6/6 车道（宽 40/32/32 m）后，原默认网格 500/250/125 m 下支路
  中心距 125 m、32 m 路宽使路缘间仅约 93 m（原 Small Road 16 m 时为 109 m），且支路
  占道路面积比例由 12.8% 翻倍到 25.6%，围合街区过小、建房面积浪费。
- 决策：三级网格默认间距整体放大一倍：**primary 1000 / secondary 500 / local 250 m**
  （原 500/250/125）。支路路宽 32/250 = 12.8% 恢复到升级前的道路占地比例；相邻支路
  路缘净宽由 93 m 增至 218 m，围合街区面积约 4 倍；主/次路道路占地比例进一步下降
  （40/1000=4%，32/500=6.4%）。
- 配置（`CityMakerConfig.cs`）：`CurrentVersion` 5 → **6**；默认 Primary/Secondary/Local
  1000/500/250；`Sanitize` 全 0 回退默认同步；v6 迁移：`version < 6` 且三者恰为旧默认
  500/250/125 时改为 1000/500/250，自定义值保留。UI `DEFAULT_CONFIG` 同步。
- 网格：edgeMargin=600 时线范围仍 ±6500，按 250 m 对齐后为 **53×53** 网格（原 105×105）。
- 实机验证（AllMapN）：
  - 启动后旧 v5 配置（500/250/125）自动迁移为 v6（1000/500/250）；
  - **13/13 地图构建失败 0**，合计 **25998 件全部建成**（账本 49570 条）；River Valley
    2504 件；
  - 2D 近邻节点告警 13 对（Sunshine1/Delta1/Fjords1/Tampere1/Highlands1/Plains4/
    Archipelago2/Barrier2，均为加宽后隧道/坡道节点的二维近邻，无构建失败）。
- 收尾：测试 ledger 已清理，游戏与 Steam 已关闭、设置已还原。

## 41. 间距回调为 800/400/200 m 与障碍/河岸净距 20 m（2026-12-30）

- 用户反馈：1000/500/250 间距又偏大，再小一点；道路离高速公路和河流需要更远。
- 网格间距（`CityMakerConfig.cs`，`CurrentVersion` 6 → **7**）：
  - 默认 **primary 800 / secondary 400 / local 200 m**（原 1000/500/250）；
  - v7 迁移：`version < 7` 且恰为旧默认 1000/500/250 时改为 800/400/200，
    自定义值保留；`Sanitize` 全 0 回退默认同步；UI `DEFAULT_CONFIG` 同步。
  - `edgeMargin=600` 下线范围 ±6568 按 200 m 对齐后最外线 ±6400（距地图边约 768 m），
    网格 **65×65**；支路中心距 200 m、32 m 路宽下围合净宽约 168 m、道路占地 16%
    （介于 125 m 时的 93 m 与 250 m 时的 218 m 之间）。
- 净距默认值（`CityMakerConfig.cs`）：
  - `ObstacleClearance` 8 → **20 m**（高速/铁路/输电线的额外横向净距）；
  - `RiverBankClearance` 8 → **20 m**（河岸/水岸额外净距）；
  - v7 迁移仅把旧默认 8 升为 20，自定义值保留；UI 默认值同步。
  - 跨障碍/跨河的网格边仍按 `HasObstacle`/`HasRiver` 作为隧道候选，不受净距阻断；
    仅其附近平行/邻近的地面道路被 `ObstacleBlocked` / `WaterBankBlocked` 避让。
- 实机验证（AllMapO，默认配置）：
  - 启动后 v6 配置自动迁移为 v7，`primary/secondary/local=800/400/200`、
    `obstacleClearance=riverBankClearance=20`；
  - **13/13 地图构建失败 0**，合计 **39609 件全部建成**（账本 39841 条）；
  - 2D 近邻节点告警 15 对（Delta1 / Fjords2 / Tampere4 / Highlands2 / River Valley1 /
    Lakeland1 / Plains4，均为加宽后隧道/坡道节点的二维近邻，无构建失败）。
- 收尾：测试 ledger 清理，游戏/Steam 关闭、设置还原。

## 42. crossingSpacing 默认 1000 → 600 m（2026-12-30）

- 用户要求：把 `crossingSpacing` 调小（例如 600，最小间距随之变为 360 m），以增加隧道下穿密度。
- 配置（`CityMakerConfig.cs`，`CurrentVersion` 7 → **8**）：
  - `CrossingSpacing` 默认 1000 → **600 m**；`Sanitize` 兜底默认同步 600；
  - v8 迁移：`version < 8` 且 `crossingSpacing ≈ 1000`（旧默认）时改为 600，已自定义值保留；
  - UI `DEFAULT_CONFIG.crossingSpacing` 同步 600。
- 规则影响：每个连续障碍/河流走廊沿轴每 600 m 分箱选 1 个穿越点；同走廊相邻选中点
  最小间距 `minSelectedGap = 0.6 × crossingSpacing = 360 m`。在 200 m 网格下，沿障碍走廊
  约每 1.5–3 条网格线就有一个隧道口（仍优先主路、再按箱中心距离选取）。
- 实机验证（AllMapP，其余默认：800/400/200 间距、障碍/河岸 20 m）：
  - 启动后旧 v7 配置自动迁移为 v8、`crossingSpacing=600`；
  - **13/13 地图构建失败 0**，合计 **40091 件全部建成**（较 1000 m 的 39609 件 +482，
    来自新增的下穿走廊件；账本 40412 条）；
  - 2D 近邻节点告警 9 对（Delta2 / Tampere3 / Highlands1 / River Valley2 / Plains1，
    均为加宽后隧道/坡道节点的二维近邻，无构建失败）。
- 收尾：测试 ledger 已清理，游戏/Steam 已关闭、设置已还原。

## 43. 河流/坡度默认参数调整（v9）与设置脚本修复（2026-12-30）

- 用户指定新默认：`maxWaterWidth` 400 → **600 m**、`waterDepth` 0.5 → **0.3 m**、
  `maxTerrainSlope` 0.15 → **0.18**、`sampleStep` 25 → **15 m**、
  `riverBankClearance` 20 → **12 m**。
- 配置（`CityMakerConfig.cs`，`CurrentVersion` 8 → **9**）：默认值与 `Sanitize` 兜底同步；
  v9 迁移仅在值等于旧默认时升级（已自定义值保留）；UI `DEFAULT_CONFIG` 同步。
- 实机验证（AllMapQ，其余默认：800/400/200 间距、8/6/6 车道、`crossingSpacing=600`、
  `obstacleClearance=20`）：
  - 启动后旧 v8 配置自动迁移为 v9 五项新值；
  - **13/13 地图构建失败 0**，合计 **42972 件全部建成**（较 v8 的 40091 件 +2881，
    来自更宽的河流/更浅水深/更陡地形带来的更多穿越与隧道件；账本 43326 条）；
    River Valley 4457 件；
  - 2D 近邻节点告警 11 对（Delta3 / Tampere3 / River Valley2 / Plains3，均为加宽后
    隧道/坡道节点的二维近邻，无构建失败）。
- `scripts/launch-game.ps1` 修复：`Apply-DevProfile` 原用
  `'"resolution":\s*\{[^}]*\}'` 整体替换 `resolution` 块，但 CS2 的 `resolution` 内
  嵌套 `refreshRate { ... }`，`[^}]*` 只匹配到内层 `}`，替换后多出 `}` 并把
  `displayMode` 等挤出对象，导致游戏报 `COCParserUnexpectedEndException: Unexpected end
  of input at 151:0 from 145:6`（GUID 3d823d0b4fa8ce43a78024c22727caa3 = Settings.coc）。
  改为只原地替换 `"width"` / `"height"` 标量值，保留嵌套结构。已用
  `.qwen/dev-run/settings-backup` 还原原始 `Settings.coc`（152 行、2560x1440），修复后
  以 1600x900 dev 配置重启，`Settings.coc` 结构完整且 `Player.log` 无解析错误。
- 收尾：测试 ledger 已清理，游戏/Steam 已关闭、设置已还原。

## 44. 近海/大水域边缘下穿、挡路道路拆除与净距调回 8 m（2026-12-30）

- 用户要求：① 允许近海/大水域边缘下穿；② 为促成隧道成功建设，允许拆掉一些旁边的道路；
  ③ 因为允许拆路，道路与高速/铁路/输电线/河流之间的间距可以调小。
- 实现（`RequestHandlers.CityPlan.cs`）：
  - **大水域岸边下穿**：`AddCityWaterRun` 为 big run 也保留方向型 fallback 走廊
    （`Kind = "bigWater"`）；`AddCityEdge` 区分大水域覆盖整条网格边（`BigWater`，仍不建
    地面路）与只部分入水（`ShoreBigWater`，岸边网格边）。部分入水的岸边边可生成
    `kind = bigWater` 下穿候选；隧道走廊不再用 `bigWater` 直接否决（走廊跨度可穿越大水域
    边缘/大水域边）；全水覆盖的网格边仍不生成地面件。
  - **挡路既有普通道路先拆后建**：`CityExistingRoad` 记录实体；`ClassifyEdgeAgainstObstacles`
    与水系候选不再因 `ExistingRoadBlocked` 直接排除；走廊 blocker 去掉 `existingRoad` /
    `existingRoadCrossing`；`CollectExistingRoadsInPlanWay` 检查隧道方案中非深埋段
    （surface/rampDown/rampUp）与既有普通道路的距离（`本路半宽 + 既有路半宽 + 2 m`），
    命中者写入响应 `demolitions`（含 prefab/index/version/端点坐标）与 `counts.demolitions`。
  - **建设前拆除阶段**（`CityMakerBuildSystem.cs`）：`Start` 规划出 demolitions 后先进入
    `demolish` 阶段，逐条按几何匹配当前道路实体并通过 `BridgeToolSystem.TryQueueDemolish`
    走游戏推土机管线拆除（带超时/停止处理），全部完成后再 `BeginBatchBuild`；`StatusJson`
    返回 `stage = "demolish"` 与拆除进度。
  - **短间隔隧道区合并**（`RequestHandlers.Tunnel.cs`）：相邻隧道区的 `RampStart <=
    前区 RampEnd + 1 m` 合并阈值提高到 **20 m**，消除如 Barrier Island 两张区间仅 2 m
    地面碎段（`segment length after snapping is 2m; it must be 4-1500m`）的失败。
- 配置（`CityMakerConfig.cs`，`CurrentVersion` 9 → **10**）：
  - 默认 `ObstacleClearance` 20 → **8 m**、`RiverBankClearance` 12 → **8 m**；
    `Sanitize` 兜底同步；v10 迁移仅把旧默认 20 / 12 改为 8 / 8，自定义保留；
    UI `DEFAULT_CONFIG` 同步。
- 实机验证（AllMapS，默认配置 v10）：
  - 启动后旧 v9 配置自动迁移为 v10（`obstacleClearance=riverBankClearance=8`）；
  - **13/13 地图构建失败 0**，合计 **48913 件全部建成**（账本 49899 条）；
  - 拆除阶段实际触发：Sunshine Peninsula 3 条、Delta 2 条挡路既有普通道路被游戏推土机
    管线拆除后隧道正常建成，所有地图 0 失败；
  - 岸线 `ShoreBigWater` 候选在 13 张图共 6748 条（每图 124–1240 条），Plains 由 55 条
    隧道方案（23 river）增至 78 条（22 条 `bigWater` 下穿成功），全图 3102/3102 建成；
  - 2D 近邻节点告警 66 对（均来自加宽后隧道/坡道节点的二维近邻，非构建失败）。
- 收尾：测试 ledger 已清理，游戏/Steam 已关闭、设置已还原。

## 45. CM 面板按 UI 指南重构（2026-12-31）

- 按 `docs/ui-guide.md` 将左上角 CM 面板改为 `cs2/ui` 原生组件：`Button`（round 入口、
  flat 开关、primary/默认操作按钮）、`Panel`（可拖拽、标题栏与关闭按钮）、`Scrollable`
  （纵向滚动）、`InfoRow`（状态/进度/规划统计行）、`InfoSectionFoldout`（规划统计、
  失败原因、参数设置折叠区）、`Tooltip`（说明与提示；移除 `title` 属性）。
- 开关改用 `Button variant="flat" selected={...}`；规划统计新增显示岸线大水域候选、
  拆除挡路道路数；`demolish` 阶段有独立标签。
- `cityMakerTopLeft.module.scss` 全部 `rem` 改为 `px`，移除 Gameface 不支持的
  `grid-template-columns: 1fr`（改为纵向 flex），输出 CSS 无 `rem`/`inset`/`flex-flow`。
- `ui/package.json` / lock 将 `sass` 锁定为 **1.78.0**（防高版本 CSS Color 4 语法）；
  构建通过（`scripts/build.ps1 -SkipMcp`），实机加载 `Player.log` 无 UI/CSS 解析告警。

## 46. 参数迁入 Options 菜单与精简 CM 面板（2026-12-31）

- 背景：§45 的 `InfoRow` / `InfoSectionFoldout` 在运行时并不存在（`cs2/ui` 仅导出
  `PanelSectionRow` / `PanelFoldout`），`px` 字号过小、自绘开关无状态感；且用户要求
  把参数设置迁到游戏原生 Options 菜单，CM 面板只保留状态、进度、开始/停止、失败摘要。
- 参数设置迁入原生 Options（`CityMakerSettings : ModSetting`）：
  - `[FileLocation("ModsSettings/CityMaker/CityMaker")]`，
    `[SettingsUIGroupOrder]` / `[SettingsUIShowGroupName]` 分为道路网、隧道与障碍、
    河流与水域、操作四组；14 个 `SettingsUISlider` / 开关属性 + “重置为默认参数”
    `SettingsUIButton`（带确认）。
  - 分组：道路网（主/次/支路间距、路口间距、边缘留距、建筑净距、避开建筑与设施）；
    隧道与障碍（最大地形坡度 %、下穿点间距、障碍净距、河岸净距、允许隧道走廊跨陡坡）；
    河流与水域（最大河流宽度、水域深度阈值 cm、采样步长）；操作（重置默认）。
  - 中英文案通过嵌入资源 `CS2MCP.Bridge/Locales/zh-HANS.json` / `en-US.json`
    （`CS2MCP.Bridge.csproj` 的 `EmbeddedResource`，逻辑名 `CityMaker.Locales.<locale>.json`）
    在 `Mod.OnLoad` 中用本地化 `MemorySource` 按 locale 注册（`选项.SECTION[CityMaker.CS2MCP.Mod]`
    等 ModSetting 约定键）。
  - `Mod.OnLoad` 注册顺序：`new CityMakerSettings(this)` → `RegisterLocales()` →
    `RegisterInOptionsUI()` → `AssetDatabase.global.LoadSettings` → `SyncFromConfig`
    读取现有 `config.json` → `ApplyAndSave()`；异常仅记 Warn 不阻断桥接启动。
  - `Apply()` 把属性写回 `CityMakerConfig`（坡度 %→0.18、水深 cm→0.30 等换算）、
    `Sanitize()`、`Save()` 到原 `config.json`，再同步界面值，并调用 `base.Apply()`。
    `config.json` 仍是规划器与 HTTP 接口的唯一数据源。
  - `CityMakerUISystem` 移除配置绑定 / `configState` / `setConfig` 触发与文件 mtime
    轮询，只保留 `panelState`、`start`、`stop`。
- 精简 CM 面板：
  - `cityMakerTopLeft.tsx` 仅显示阶段行（`processed / total`）、进度条、成功/失败、
    已建路段、单行消息（Tooltip 看全文）、开始生成/停止按钮、Options 提示，以及失败摘要
    `PanelFoldout`（最多 3 条，单行+Tooltip）。
  - `cityMakerTopLeft.module.scss` 使用社区实践：`rem`、游戏 CSS 变量
    （`--fontSizeM/S`、`--textColor`、`--accentColorNormal`、`--menuText1Normal`）、
    `white-space: nowrap`、`coh-font-fit-mode: shrink`、`overflow: hidden`，确保状态文字单行。
- 实机验证（UITest6，Plains）：
  - 启动日志无 `settings registration failed`；`config.json` 在启动时被 `ApplyAndSave`
    重写且保持 v10 默认值；
  - 游戏暂停菜单 → 选项：左侧出现 `city-maker` 条目（游戏 Options 侧栏样式显示为
    全大写 `CITY-MAKER`，见 §47），分类下正常渲染全部四组参数、
    当前默认数值、中文标签/说明与“重置为默认参数”按钮（中文本地化生效）；
  - CM 精简面板：默认状态显示“空闲 0/0”、成功/失败、已建路段，无参数表单；
  - 点击“开始生成”进入 `running/batch`，面板显示“批量提交中 3093 / 3093”、进度条、
    单行消息“等待游戏应用：3093/3093”，开始按钮置灰、停止可用；完成后显示
    “已完成”“成功 / 失败 3093 / 0”“已建路段 3169”与单行消息
    “完成：成功 3093 段，失败 0 段”，说明开始/停止绑定与进度推送正常；
  - `UI.log` 无新增错误；测试 ledger 已清理，游戏/Steam 已关闭、设置已还原。
- 备注：`ModsSettings/CityMaker/CityMaker.coc` 在本次未修改参数的验证中未落盘
  （与 Placemaker 的 `ModsSettings/Placemaker` 空目录一致），但 Options 读取与
  `Apply()` 写 `config.json` 链路均已验证；实际修改参数后的 `.coc` 落盘行为可在后续
  实机操作中再确认。

## 47. 模组显示名统一为 city-maker（2026-12-31）

- 用户要求：模组名和文档中出现名称的地方统一为精确的 `city-maker`，不做大小写转换，
  不添加中文翻译。
- 已统一的展示层：
  - `Mod.Name = "city-maker"`：`/ping`、`/state` 的 `mod` 字段返回 `city-maker`，
    日志文件名变为 `Logs/city-maker.log`（`scripts/launch-game.ps1` 同步读取新文件名）。
  - Options 本地化：`Locales/zh-HANS.json`、`en-US.json` 的 `Options.SECTION[...]`
    均改为 `city-maker`；`ResetSettings` 说明中的名称同步为 `city-maker`。
  - CM 面板：入口 Tooltip、Panel 标题、Options 提示统一为 `city-maker`；
    面板标题包一层 `.panelTitle { text-transform: none }`，覆盖游戏 Panel 主题的
    `text-transform: uppercase`，实机显示为小写 `city-maker`。
  - C# 日志文案前缀（`CityMaker ...` → `city-maker ...`）与相关注释同步。
  - 文档：README、`docs/ui-guide.md`、`docs/roadmap.md`、`docs/research.md` 中的
    模组称呼改为 `city-maker`，不再使用 `CityMaker 自动路网` / `CITYMAKER` 译名。
- 保留的技术标识符（改动会破坏兼容性，不在统一范围内）：程序集/DLL 名 `CityMaker`、
  安装目录 `Mods\CityMaker`、UI `mod.json` id `CityMaker`、ModSetting id
  `CityMaker.CS2MCP.Mod` 及对应本地化键、`CityMaker*` 类名/文件名、`/citymaker/*`
  接口路径、`ModsData/CityMaker` / `ModsSettings/CityMaker` 数据路径、历史日志与
  测试存档名（如 `CityMaker.log`、`CityMakerTest`）。
- 已知限制：游戏原生 Options 侧栏条目使用全局样式 `.item_pq7 { text-transform: uppercase }`，
  该样式对所有选项分区生效，模组无法只针对自己的条目覆盖而不影响其他分区；因此条目
  原始值为 `city-maker`，实机侧栏视觉显示为 `CITY-MAKER`。若强行全局去掉大写会改变
  游戏原生 Options 样式，本次未采用。
- 实机验证（UITest7，Plains）：
  - `scripts/build.ps1 -SkipMcp` 构建通过；
  - 启动日志无设置注册失败，`/ping` 返回 `{"mod":"city-maker"}`，日志写入
    `Logs/city-maker.log`；
  - Options 中 `city-maker` 分区可打开，四组参数正常渲染（侧栏视觉为大写，见上）；
  - CM 面板标题与提示显示 `city-maker`，面板功能正常；
  - 测试 ledger（如有）已清理，游戏/Steam 已关闭、设置已还原。

## 48. CM 按钮改为原生 floating 圆角矩形（2026-12-31）

- 用户要求：左上角 CM 按钮与其他游戏图标一致，做成圆角矩形。
- 实现：`ui/src/mods/cityMakerTopLeft.tsx` 的入口按钮由 `variant="round"` 改为
  `variant="floating"`；SCSS 删除自定义 44rem 圆形背景/边框/阴影及 hover/active 覆盖，
  只保留文字白色、16rem、加粗样式。按钮直接复用游戏原生 floating 按钮样式
  （`--floatingToggleSize: 40rem`、`--floatingToggleBorderRadius: 6rem`、accent 背景与
  原生 hover/active 状态）。
- 实机验证（UITest8，Plains）：CM 按钮与左上角原生信息图标同为圆角方形的浅蓝色图标
  按钮，`CM` 白色加粗文字居中；点击后 city-maker 面板正常打开；测试数据已清理，
  游戏/Steam 已关闭、设置已还原。

## 49. P0 边界加固：网格密度上限、请求过期/队列上限、拆除记录（2026-12-31）

- **规划网格密度上限**（`RequestHandlers.CityPlan.cs`）：
  - 非零间距下限统一为 `primary/secondary/local ≥ 200 m`（0 仍表示关闭该级）；
    `CityMakerConfig.Sanitize`、`/plan/city` 查询参数与 Options 滑条最小值同步。
  - 硬上限：单轴最多 **100 条线**、最多 **15000 条边**、最多 **30000 个零件**；
    超限在分配前返回 HTTP 400（`grid too dense: ...; increase spacing or edgeMargin`），
    避免极小间距构造出数亿 `CityGridEdge` 造成卡死/OOM。
- **HTTP 请求过期与队列上限**（`HttpBridgeServer.cs` / `BridgeRequest.cs` / `BridgeSystem.cs`）：
  - 每个入队请求记录 10 秒过期时间；客户端超时后 `Cancel()`；`BridgeSystem` 出队时
    丢弃过期请求并记 `dropping expired bridge request`，不再出现“客户端收到 503 但操作稍后执行”。
  - 主线程等待队列上限 **64**（超限立即返回 503 `bridge request queue is full`）；
    `BridgeSystem.OnUpdate` 每帧最多处理 **8** 个请求，避免请求洪水拖住主线程。
- **拆除记录（不弹确认）**（`CityMakerBuildSystem.cs` / `cityMakerTopLeft.tsx`）：
  - 新地图流程不增加拆除确认；拆除完成后把实际被拆道路的 `prefab/index/version/x1/z1/x2/z2`
    追加到账本 `ModsData/CityMaker/ledger-<city>.json` 的 `demolished` 数组并立即保存，
    日志输出 `city-maker recorded demolished road: ...`。
  - `StatusJson` 新增 `demolished` 计数；面板在计数 >0 时显示“已拆道路”一行。
  - `LoadLedger` 即使 `roads` 为空也会读取 `demolished`，`SaveLedger` 始终写回该数组。
- **实机验证（UITest10/UITest11，Plains）**：
  - `primary=250&secondary=125&local=100`（下限修正后为 250/200/200）返回 400：
    `grid too dense: 105x105 lines, 21632 edges`（约 0.7s 拒绝）；
  - `primary=1&secondary=1&local=1` 被下限修正为 200/200/200，`/plan/city` 1.34s 返回
    65×65 线 / 8320 边正常规划（不再卡死）；
  - 建设 3102 件全部成功，`/citymaker/status` 含 `demolished=0`，账本含
    `demolished: []` 字段；面板显示“已建路段/完成”且未显示冗余拆除行；
  - 100 并发 `/state` 压测未出现异常或连接中断，游戏保持可响应；测试数据已清理，
    游戏/Steam 已关闭并还原设置。

## 50. 状态推送精简、规划异步化、持久化原子性与 P0 回归测试（2026-12-31）

- **状态推送精简**（`CityMakerUISystem.cs` / `CityMakerBuildSystem.cs`）：
  - `StatusJson()` 拆成共享的 `BuildStatusObject(includePlan, maxFailures)`：
    HTTP 接口继续返回含 `plan` 和全部失败的完整 JSON；UI 绑定改用 `PanelStateJson()`
    （不含 `plan`，失败最多 3 条，新增 `ledgerCorrupt` / `ledgerCorruptReason`）。
  - `CityMakerBuildSystem` 增加 `StatusRevision`，在状态/消息/计数变化处递增；
    `CityMakerUISystem` 仅在非忙碌且 revision 变化时立即推送，忙碌时每 6 帧（约 10 Hz）
    节流推送，空闲时不再每帧序列化 JSON。
- **规划异步化**（`CityPlanSnapshots.cs` / `RequestHandlers.CityPlan.cs` /
  `CityMakerBuildSystem.cs` / `RequestHandlers.Tunnel.cs`）：
  - 主线程完成参数/网格校验并采集不可变快照：`TerrainSnapshot`（复制 heights/
    downscaled 并复刻 `TerrainUtils.SampleHeight`）、`WaterDepthSnapshot`（复制深度并复刻
    `WaterUtils.SampleDepth`）、障碍/建筑/既有道路列表及 3 种道路 prefab 的
    `TunnelPrefabInfo`。
  - `PlanCity` 在校验失败时同步返回错误；成功路径用 `Task.Run` 在后台计算并通过
    `BridgeRequest.Complete` 返回结果，HTTP `/plan/city` 改为异步完成。`ComputeTunnelPlan`
    增加快照参数，工作线程不再访问 ECS/TerrainSystem/WaterSystem。
  - `CityMakerBuildSystem.Start` 先 `PauseSimulation()` 并立即返回 `planning` 状态；
    `OnUpdate` 轮询内部 `BridgeRequest` 完成后在主线程解析规划、启动拆除/批处理；
    `Stop` 可取消规划阶段（后台任务结果被丢弃）；`OnUpdate` 捕获异常时终止任务、恢复速度
    并置 `failed`，避免模拟永久停在 0 速。
  - 实测 `/plan/city?pieces=true&limit=1` 约 2.66s、`pieceTotal=3102`、
    `tunnelPlanTotal=78` 与重构前一致；`POST /citymaker/start` 约 0.69s 返回
    `state=planning`，随后异步完成 `built=3102 failed=0`。
- **原子写与 fail-closed**（`AtomicFile.cs` / `CityMakerConfig.cs` /
  `CityMakerBuildSystem.cs`）：
  - 新增 `AtomicFile.WriteAllText`：写 `.tmp` → `Flush(true)` → `File.Replace(..., .bak)`，
    异常清理 `.tmp`；`config.json` 与账本均改用该路径。
  - `CityMakerConfig.Load`：主文件解析失败时尝试 `.bak`，恢复后立即原子写回主文件。
  - `LoadLedger`：依次尝试主文件与 `.bak`；结构非法、条目解析失败或字段非数组视为损坏；
    有效备份可恢复（保留 `demolished`），主/备都不可读时置 `ledgerCorrupt` 并阻止 `Start`，
    日志记录 `city-maker ledger corrupt ... generation blocked`；`SaveLedger` 增加
    `version: 1` 并拒绝在损坏状态下覆盖证据。
  - UI 面板新增损坏提示并禁用“开始生成”。
- **P0 回归测试**（`tests/P0RegressionTests.cs` / `tests/bridge-regressions.ps1`）：
  - 新增 `CityPlanLimits.cs` 承载网格/零件上限与间距 Clamp，供规划器与测试共用。
  - `pwsh tests/bridge-regressions.ps1` 通过：12 项网格验证 + **24 项 P0 检查**
    （间距下限、线/边上限、默认网格 8192 边、请求过期/取消/超时、原子写及 `.bak` 保留）。
- **实机验证**：UITest12 正常规划/生成与账本；UITest13 损坏账本返回 409 并置
  `ledgerCorrupt=true`；UITest14 主账本损坏但 `.bak` 有效时自动恢复并读出 `demolished=1`。
  测试 ledger 已清理，游戏/Steam 已关闭并还原设置。

## 51. 异步规划 single-flight/取消/快照复用与持久化 fail-closed 补全（2026-12-31）

- **异步规划单飞、取消与快照复用**（`RequestHandlers.CityPlan.cs` / `BridgeRequest.cs`）：
  - `PlanCity` 以 `城市实体 + 排序查询参数` 生成 key；相同 key 的并发请求合并到同一个
    `CityPlanJob`（同一响应广播给全部 waiter），不再重复采集快照或重复计算。
  - 最多允许 4 个 plan job（活动+排队）；后台计算用 `SemaphoreSlim(1,1)` 串行化，避免
    多份完整规划同时争抢 CPU。队列满返回 503 `plan queue is full; retry later`。
  - `CityPlanBaseSnapshot` 复用主线程采集的地形/水域/障碍/既有道路/raw 建筑/prefab 快照：
    仅当同一城市实体、**模拟处于暂停**（`selectedSpeed <= 0.001`）、10 秒内、已放置道路/
    建筑数量未变且无桥接变更时复用（日志 `plan snapshot reused`）；桥接 mutating 请求、
    游戏加载与 StartBuildInternal 均主动失效快照缓存。
  - `BridgeRequest.OnCancel` 注册回调；`HttpBridgeServer` 超时或 `CityMakerBuildSystem.Stop`
    取消 waiter，最后一个 waiter 取消时触发 `CancellationTokenSource.Cancel()`；规划在
    水域 mask、逐行网格构建、水域 run、路口候选、零件生成与 `ComputeTunnelPlan` 采样/
    障碍循环中检查取消并快速退出（日志 `plan job cancelled`）。
- **配置/账本完整 fail-closed**（`AtomicFile.cs` / `CityMakerConfig.cs` /
  `CityMakerBuildSystem.cs` / `cityMakerTopLeft.tsx`）：
  - 新增 `AtomicFile.HealFromBackup`：从已验证 `.bak` 恢复主文件并保留原损坏文件为
    `.corrupt`，不再让后续 `File.Replace` 把损坏主文件覆盖成 `.bak`。
  - `CityMakerConfig.Load`：备份恢复后自动 Heal；无可用备份的损坏配置隔离为
    `config.json.corrupt` 并使用默认值，记录 `LastIssue` → 状态 `configIssue` / 面板提示。
  - `SaveLedger` 失败记录 `m_LedgerSaveError`、状态 `ledgerSaveError` 并阻止后续
    `Start`；成功写回后清除。UI 面板对 `ledgerSaveError` 显示提示并禁用开始。
  - 账本损坏/备份恢复同样使用 `HealFromBackup` 并保留 `.corrupt` 证据。
- **回归测试**（`tests/P0RegressionTests.cs` / `tests/bridge-regressions.ps1`）：
  - 测试增至 **12 + 35** 项：新增 `OnCancel` 回调（重复 Cancel 只触发一次、Cancelled
    后注册立即执行）、异步 worker 完成唤醒等待者、`AtomicFile.HealFromBackup`
    （主恢复/.bak 保留/.corrupt 保留/.heal 清理/无备份返回 false）。
- **实机验证（UITest20，Plains）**：
  - 暂停模拟后两个并发相同 `/plan/city?pieces=true&limit=1` 均 200/`pieceTotal=3102`，
    日志只有一个 `plan job queued` 与 `finished waiters=2`；
  - 紧接着不同查询 `/plan/city?pieces=true` 命中 `plan snapshot reused`，2.0s 返回同结果；
  - `POST /citymaker/start` 0.04s 返回 `planning`，立即 `POST /citymaker/stop` 后日志
    `plan job cancelled` + `finished waiters=0 status=503`，状态 `cancelled`；
  - 损坏 `config.json`（移除 `.bak`）调用 `/plan/city` 后主文件被隔离为
    `config.json.corrupt`，`/citymaker/status` 返回 `configIssue`；随后恢复原配置；
  - 将 `ledger-UITest20.json` 设为只读后完成生成 3102 段，状态显示
    `ledgerSaveError=UnauthorizedAccessException...`，再次 `/citymaker/start` 返回 409。
    测试文件已清理，游戏/Steam 已关闭并还原设置。
