# city-maker 设计与实现说明

> 适用：Cities: Skylines II 1.7.0f1 · 更新：2026-12-31

## 目标与范围

在全图自动生成分级道路网，遇到高速公路、铁路、输电线、河流时自动下穿隧道，并在
路口自动连接。参数在游戏 **选项 → city-maker** 中调整，生成结果受同城账本保护。

## 架构

- `CS2MCP.Bridge/`：游戏内 C# 模组（`CityMaker.dll`，fork 自 CS2MCP）。启动时注册
  本地 HTTP 桥接（默认 `http://127.0.0.1:8642`）、Options 设置页、UI 绑定和建设
  控制器。
- `ui/`：Coherent Gameface 模块（React + SCSS Modules），通过 `CityMaker` 组的
  `panelState` / `start` / `stop` 与 C# 通信。
- `mcp-server/`：可选的 MCP 服务端，转发到本地 HTTP 桥接。
- `tests/bridge-regressions.ps1`：离线回归测试（PowerShell 7）。

## 规划与建设流程

1. **规划**：`/plan/city` 校验参数与网格上限，在主线程采集地形高度、水域深度、
   障碍、建筑、既有道路和道路 prefab 快照，再交给后台线程计算（见下文异步规划）。
2. **网格**：主/次/支路间距默认 `800/400/200 m`，对应
   `XL Road Divided`（8 车道）、`Large Road Divided`（6 车道）、`Large Road`（6 车道）。
3. **分类**：每条网格边按地形坡度、水域、建筑、既有道路、障碍判定为地面边、
   隧道走廊边或被阻挡边；完整处于大水域内部或超过坡度的边跳过。
4. **隧道**：沿障碍/河流走廊按 `crossingSpacing` 选下穿点，采用
   `rampDown → tunnel → rampUp` 分段，洞口/坡道与路口按路宽留距
   `max(44, 本路半宽 + 20 + 12)`；`allowSteepCorridor` 控制走廊能否跨陡坡。
   - **高山（mountain）**：沿每条网格线把连续 `Steep` 边（排除河道/河岸边，长度
     120..2400 m）识别为山体段，生成 kind=`mountain` 的走廊与隧道候选，隧道区间覆盖
     整个山体段，由坡道连接到两侧地面。
   - **深度错层**：水平方向默认 `depthExtra=0 m`，垂直方向默认 `depthExtra=6 m`；
     每条后续隧道与已规划隧道的非地面段做 2D 相交 + 竖向高差检测（阈值 4 m），冲突时
     按 `+4 m` 逐级加深重试最多 3 次；仍冲突则记录 blocker `depthConflict`。
     `/plan/city` 的 `tunnelPlans` 与 `/plan/tunnel` 输出 `depthExtra` / `requiredDepth`。
5. **拆除**：与隧道冲突的既有普通道路记录到规划结果的 `demolitions`，建设前通过
   游戏推土机管线逐条拆除；成功拆除的道路写入账本 `demolished`。
6. **建设**：零件以 `CreationDefinition + NetCourse` 批量提交，未应用件回退到原生
   `BridgeGridBuilderSystem`；可用零件再写入账本（坐标指纹）用于统计与同城保护。

## 参数与持久化

- 参数：`primary/secondary/local`、`maxTerrainSlope`、`junctionClearance`、
  `edgeMargin`、`obstacleClearance`、`riverBankClearance`、`crossingSpacing`、
  `maxWaterWidth`、`waterDepth`、`sampleStep`、`buildingClearance`、
  `avoidBuildings`、`allowSteepCorridor`；默认值见 README，配置版本 v11（旧默认
  `crossingSpacing=600` 自动迁移为 400）。
- 范围由 `CityPlanLimits` 单一常量表统一 Config/Options/查询（间距
  `200..3000 / 200..2000 / 200..1000 m`、坡度 `2%..50%`、路口 `20..120`、净距
  `0..50`、边缘 `0..1000`、`waterDepth 0.05..5`、`maxWaterWidth 20..2000` 等）；
  Sanitize 产生改动时自动写回配置；单轴最多 100 线/15000 边/30000 件；
  `TryGetFloat` 拒绝 NaN/Infinity。
- `config.json` 位于 `ModsData/CityMaker/config.json`；Options 的 `Apply()` 写回该文件，
  `/plan/city` 查询参数可覆盖单次调用。
- `config.json` 与 `ledger-<city>.json` 使用 `.tmp` + `File.Replace` + `.bak` 原子写。
  主文件损坏时依次尝试 `.bak`（恢复并保留唯一 `.corrupt[-时间戳]`）；无可用配置时
  隔离为 `.corrupt[-时间戳]`、立即写回默认值并暴露 `configIssue`。
- 账本构建前写 `ledger-<city>.json.dirty`（未完成保存标记），任务终止（成功/失败/取消）
  且保存无错时由 `RestoreSimulation` 清除；加载时若账本 `updated` ≥ 标记时间则自动
  清理，否则遗留标记、账本不可读/结构异常或保存失败分别通过 `ledgerDirty` /
  `ledgerCorrupt` / `ledgerSaveError` 阻止再次生成；面板显示“清除未完成标记”，
  `POST /citymaker/ledger/clear-dirty` 可手动清除。账本匹配优先 `index/version`，指纹
  兜底；合法配置加载/保存后自动清除旧 `configIssue`，但启动初始化期间的双 Load 通过
  `SetIssueClearSuppressed` 保留隔离告警。

## 异步规划与请求安全

- `CityPlanSnapshots.cs` 把地形/水域数据复制为托管数组，按
  `TerrainUtils.SampleHeight` / `WaterUtils.SampleDepth` 的相同公式采样；主线程同时
  采集障碍/建筑/既有道路和 3 种道路 prefab 信息。
- `/plan/city` 严格 single-flight：相同“城市实体 + 排序查询参数”的并发请求共享同一个
  `CityPlanJob`，最多 1 个活动/排队任务，后台计算用 `SemaphoreSlim(1,1)` 串行；内部
  `CityMakerBuildSystem` 规划另有 60 秒超时 watchdog。
- 快照复用仅在同一城市、模拟暂停、10 秒内且道路/建筑数量未变时生效；采集前清空
  旧缓存并记录估算内存（地形/水域/建筑/道路/障碍），超过 512 MB 报错；模拟恢复运行
  或 TTL 到期后由 `TrimCityPlanSnapshotCache` 释放并记录日志；游戏加载取消所有旧
  PlanJob 并清空快照，桥接 mutating 请求和开始建设也会失效缓存。内部规划使用
  `CityPlanResult` POCO 直传主线程，且仅当存在 HTTP waiter 时才构建/序列化 JSON；
  批量等待按秒计算（settle 0.5s / timeout 60s）。
- `BridgeRequest.OnCancel` 与 `CancellationToken` 覆盖水域 mask/采样、网格行、水域
  run、路口候选、零件生成、统计/响应遍历、隧道采样/障碍/分区循环；Stop、HTTP 超时、
  内部超时或 waiter 全部取消时尽快退出后台计算。
- 请求 10 秒过期、等待队列上限 64、每帧最多处理 8 个请求；mutating 路由只允许 POST
  （服务端与 `mcp-server` 各维护一份列表，需保持一致）。桥接只监听 `127.0.0.1`，
  校验 `Host`/`Origin`，可选 `CS2MCP_TOKEN`（请求头 `X-CS2MCP-Token`）。

## UI 与 Options

- 显示名统一为 `city-maker`（无大小写转换、无中文翻译）。CM 入口按钮使用
  `Button variant="floating"`（游戏原生 40rem 尺寸、6rem 圆角）；面板标题用
  `text-transform: none` 覆盖游戏主题。
- CM 面板按“新地图一次性建城”收敛：CM 入口按钮始终保留；只保留阶段/进度、
  成功/失败、已建路段、已拆道路（>0）、单行消息、异常提示、单一“开始生成”按钮与
  失败摘要（最多 3 条）；不再提供界面停止/恢复按钮（HTTP `/citymaker/stop`、
  `clear-dirty` 仍保留供调试）。`ledger > 0` 后隐藏“开始生成”，再次打开 CM 查看结果；
  完成消息与阶段名重复时只显示阶段/计数，不再重复显示成功/失败段数。
- 状态更新：`CityMakerUISystem` 使用 `PanelStateJson()` 精简快照（不含 `plan`），
  状态变化时立即推送、任务运行中约 10 Hz 节流；HTTP `/citymaker/*` 仍返回完整
  `StatusJson()`。
- Options 使用 `CityMakerSettings : ModSetting`（`FileLocation`
  `ModsSettings/CityMaker/CityMaker`，四组参数 + 重置），中英本地化由嵌入资源注册。
- UI 约束与组件细节见 `docs/ui-guide.md`。

## 验证与已知限制

- 已覆盖：13 张内置地图全量构建历史验证 0 失败；Plains 默认规划 `3102` 件 /
  `78` 个隧道方案；`12 + 69` 项离线回归检查（网格/全参数范围、NaN 拒绝、超时判定、
  请求过期/取消、异步完成、POCO JSON 名保持、原子写/失败清理、唯一 `.corrupt`、`.bak`
  恢复、dirty 标记与自动恢复判定）；`27` 项 HTTP 集成检查
  （`tests/citymaker-http-regressions.ps1`，需游戏运行：single-flight、快照复用、
  规划取消、GET/Origin 安全边界、clear-dirty 路由、NaN 回退、配置隔离与告警清除）。
- 已知限制：既有普通道路整边避让，不自动切分接入；不建立高速互通立交；不支持自动
  跨线桥；大水域/陡坡/建筑区域可能留下缺口；生成结果依赖当前地图与游戏 1.7.0f1；
  未做全地图长时间交通仿真。
- 历史调试记录不再保留；当前代码与 git 历史为准。
