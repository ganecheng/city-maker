using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// city-maker whole-map builder controller: plans via /plan/city (pieces=true),
    /// submits the pieces as one batch of CreationDefinition + NetCourse (with a
    /// native-pipeline fallback for pieces the game did not apply), pauses the
    /// simulation while building and restores the previous speed when finished.
    /// Exposed to the UI bindings and /citymaker/* dev endpoints.
    /// </summary>
    public sealed partial class CityMakerBuildSystem : GameSystemBase
    {
        private RequestHandlers m_Handlers;
        private BridgeGridBuilderSystem m_GridBuilder;
        private SimulationSystem m_Simulation;
        private EntityQuery m_RoadEdgeQuery;

        private GridJob m_Job;
        private GridJob m_DemolitionJob;
        private BridgeRequest m_PlanRequest;
        private string m_PlanQuery = "";
        private float m_PlanStartedAt;
        private const float PlanTimeoutSeconds = 60f;
        private JArray m_PendingDemolitions;
        private int m_DemolitionIndex;
        private int m_DemolitionWaitFrames;
        private BridgeRequest m_DemolitionRequest;
        private bool m_PausedByUs;
        private float m_SavedSpeed = 1f;

        private readonly List<Entity> m_Ledger = new List<Entity>();
        private readonly HashSet<Entity> m_LedgerSet = new HashSet<Entity>();
        private string m_LedgerCity;
        private bool m_LedgerCorrupt;
        private string m_LedgerCorruptReason = "";
        private bool m_LedgerDirty;
        private string m_LedgerDirtyReason = "";
        private string m_LedgerSaveError = "";
        private JArray m_Failures = new JArray();
        private JArray m_DemolishedRoads = new JArray();
        private JObject m_PendingDemolitionRecord;
        private int m_StatusRevision;
        private string m_LastConfigIssue = "";

        private string m_State = "idle";
        private string m_Message = "空闲";
        private JObject m_PlanInfo = new JObject();
        private int m_LastProcessed;
        private int m_LastTotal;
        private int m_LastBuilt;
        private int m_LastFailed;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_GridBuilder = World.GetOrCreateSystemManaged<BridgeGridBuilderSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_RoadEdgeQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Edge>(),
                    ComponentType.ReadOnly<Curve>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Game.Tools.Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                },
            });
            InitializeBatch();
            InitializeServices();
        }

        public bool IsBusy =>
            m_PlanRequest != null
            || m_State == "planning"
            || m_State == "running"
            || m_State == "stopping"
            || BatchActive
            || m_DemolitionJob != null
            || m_ServiceJob != null;

        public int StatusRevision => m_StatusRevision;

        private void NotifyStatusChanged()
        {
            unchecked
            {
                m_StatusRevision++;
            }
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_Job = null;
            m_DemolitionJob = null;
            m_PlanRequest = null;
            m_PlanQuery = "";
            m_PlanStartedAt = 0f;
            m_PendingDemolitions = null;
            m_DemolitionIndex = 0;
            m_DemolitionWaitFrames = 0;
            m_DemolitionRequest = null;
            m_Ledger.Clear();
            m_LedgerSet.Clear();
            m_LedgerCity = null;
            m_LedgerCorrupt = false;
            m_LedgerCorruptReason = "";
            m_LedgerDirty = false;
            m_LedgerDirtyReason = "";
            m_LedgerSaveError = "";
            m_Failures = new JArray();
            m_DemolishedRoads = new JArray();
            m_PendingDemolitionRecord = null;
            m_PausedByUs = false;
            m_State = "idle";
            m_Message = "空闲";
            m_PlanInfo = new JObject();
            m_LastProcessed = 0;
            m_LastTotal = 0;
            m_LastBuilt = 0;
            m_LastFailed = 0;
            ResetBatchState();
            ResetServiceState();
            m_LastConfigIssue = CityMakerConfig.LastIssue ?? "";
            GetHandlers()?.CancelAllCityPlanJobs();
            NotifyStatusChanged();
        }

        private RequestHandlers GetHandlers()
        {
            return BridgeSystem.Instance != null ? BridgeSystem.Instance.Handlers : null;
        }

        private void PauseSimulation()
        {
            if (m_PausedByUs)
            {
                return;
            }
            m_SavedSpeed = m_Simulation.selectedSpeed;
            m_Simulation.selectedSpeed = 0f;
            m_PausedByUs = true;
        }

        private void RestoreSimulation()
        {
            if (!m_PausedByUs)
            {
                return;
            }
            m_Simulation.selectedSpeed = m_SavedSpeed;
            m_PausedByUs = false;
            ClearLedgerDirty();
            GetHandlers()?.InvalidateCityPlanSnapshot();
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "city";
            }
            char[] invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(name.Length);
            foreach (char ch in name)
            {
                bool bad = false;
                foreach (char c in invalid)
                {
                    if (ch == c)
                    {
                        bad = true;
                        break;
                    }
                }
                builder.Append(bad ? '_' : ch);
            }
            return builder.ToString();
        }

        private static string GetLedgerPath(string cityName)
        {
            return Path.Combine(
                UnityEngine.Application.persistentDataPath,
                "ModsData",
                "CityMaker",
                "ledger-" + SanitizeFileName(cityName) + ".json");
        }

        private void MarkLedgerDirty(string reason)
        {
            if (string.IsNullOrEmpty(m_LedgerCity))
            {
                return;
            }
            try
            {
                LedgerDirtyMarker.Mark(GetLedgerPath(m_LedgerCity), reason);
            }
            catch (Exception e)
            {
                m_LedgerSaveError = $"{e.GetType().Name}: {e.Message}";
                NotifyStatusChanged();
                Mod.Log.Warn($"city-maker ledger dirty marker write failed for '{m_LedgerCity}': {e.GetType().Name}: {e.Message}");
            }
        }

        public bool ClearLedgerDirtyFlag(out string error)
        {
            error = null;
            EnsureLedgerLoaded();
            if (string.IsNullOrEmpty(m_LedgerCity))
            {
                error = "当前未加载城市账本";
                return false;
            }
            if (!m_LedgerDirty)
            {
                return true;
            }
            if (!LedgerDirtyMarker.Clear(GetLedgerPath(m_LedgerCity)))
            {
                error = "无法删除账本 dirty 标记";
                return false;
            }
            m_LedgerDirty = false;
            m_LedgerDirtyReason = "";
            Mod.Log.Info($"city-maker ledger dirty marker manually cleared for '{m_LedgerCity}'");
            NotifyStatusChanged();
            return true;
        }

        private void ClearLedgerDirty()
        {
            if (string.IsNullOrEmpty(m_LedgerCity) || m_LedgerCorrupt || m_LedgerDirty
                || !string.IsNullOrEmpty(m_LedgerSaveError))
            {
                return;
            }
            if (!LedgerDirtyMarker.Clear(GetLedgerPath(m_LedgerCity)))
            {
                Mod.Log.Warn($"city-maker ledger dirty marker clear failed for '{m_LedgerCity}'");
            }
        }

        private void EnsureLedgerLoaded()
        {
            GameManager manager = GameManager.instance;
            if (manager == null || manager.gameMode != GameMode.Game)
            {
                return;
            }
            if (m_Job != null || BatchActive || m_ServiceJob != null)
            {
                return;
            }
            if (World.GetOrCreateSystemManaged<CitySystem>().City == Entity.Null)
            {
                return;
            }
            string cityName = World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>().cityName;
            if (string.IsNullOrEmpty(cityName) || m_LedgerCity == cityName)
            {
                return;
            }
            LoadLedger(cityName);
        }

        private static string RoadFingerprint(string prefab, float ax, float az, float bx, float bz)
        {
            long axq = (long)System.Math.Round(ax * 10f);
            long azq = (long)System.Math.Round(az * 10f);
            long bxq = (long)System.Math.Round(bx * 10f);
            long bzq = (long)System.Math.Round(bz * 10f);
            if (axq > bxq || (axq == bxq && azq > bzq))
            {
                long tx = axq;
                axq = bxq;
                bxq = tx;
                long tz = azq;
                azq = bzq;
                bzq = tz;
            }
            return (prefab ?? "") + "|" + axq + "," + azq + "|" + bxq + "," + bzq;
        }

        private string GetRoadPrefabName(Entity road)
        {
            if (!EntityManager.HasComponent<PrefabRef>(road))
            {
                return null;
            }
            PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(road);
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(prefabRef.m_Prefab);
            return prefab != null ? prefab.name : null;
        }

        private void LoadLedger(string cityName)
        {
            m_LedgerCity = cityName;
            m_Ledger.Clear();
            m_LedgerSet.Clear();
            m_DemolishedRoads = new JArray();
            ResetLoadedServiceLedger();
            m_LedgerCorrupt = false;
            m_LedgerCorruptReason = "";
            m_LedgerDirty = false;
            m_LedgerDirtyReason = "";
            m_LedgerSaveError = "";
            string path = GetLedgerPath(cityName);
            string backupPath = path + ".bak";
            string dirtyReason = LedgerDirtyMarker.TryRead(path);
            bool hadDirtyMarker = dirtyReason != null;
            if (!File.Exists(path) && !File.Exists(backupPath))
            {
                if (hadDirtyMarker)
                {
                    m_LedgerDirty = true;
                    m_LedgerDirtyReason = dirtyReason;
                    Mod.Log.Warn($"city-maker ledger dirty marker found for '{cityName}' without ledger file: {dirtyReason}");
                }
                NotifyStatusChanged();
                return;
            }

            string[] candidates = { path, backupPath };
            Exception lastError = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                string candidate = candidates[i];
                if (!File.Exists(candidate))
                {
                    continue;
                }
                m_Ledger.Clear();
                m_LedgerSet.Clear();
                m_DemolishedRoads = new JArray();
                ResetLoadedServiceLedger();
                try
                {
                    JObject root = JObject.Parse(File.ReadAllText(candidate));
                    if (TryApplyLedgerRoot(root, cityName, out int malformed) && malformed == 0)
                    {
                        if (i > 0)
                        {
                            bool healed = AtomicFile.HealFromBackup(path);
                            Mod.Log.Warn(
                                $"city-maker ledger for '{cityName}' recovered from .bak backup healed={healed}");
                        }
                        Mod.Log.Info(
                            $"city-maker ledger loaded for '{cityName}': {m_Ledger.Count} roads, " +
                            $"{m_DemolishedRoads.Count} demolished");
                        if (hadDirtyMarker)
                        {
                            DateTime ledgerUpdated;
                            bool savedAfterMarker = TryReadLedgerUpdatedUtc(root, out ledgerUpdated)
                                && LedgerDirtyMarker.ShouldAutoRecover(dirtyReason, ledgerUpdated);
                            if (savedAfterMarker)
                            {
                                LedgerDirtyMarker.Clear(path);
                                Mod.Log.Info(
                                    $"city-maker ledger dirty marker auto-cleared for '{cityName}' " +
                                    $"(ledger updated {ledgerUpdated:o} >= marker)");
                            }
                            else
                            {
                                m_LedgerDirty = true;
                                m_LedgerDirtyReason = dirtyReason;
                                Mod.Log.Warn($"city-maker ledger dirty marker found for '{cityName}': {dirtyReason}");
                            }
                        }
                        NotifyStatusChanged();
                        return;
                    }
                    lastError = new InvalidDataException(
                        $"malformed ledger entries: {malformed}");
                }
                catch (Exception e)
                {
                    lastError = e;
                }
            }

            m_Ledger.Clear();
            m_LedgerSet.Clear();
            m_DemolishedRoads = new JArray();
            ResetLoadedServiceLedger();
            m_LedgerCorrupt = true;
            m_LedgerCorruptReason = lastError != null
                ? $"{lastError.GetType().Name}: {lastError.Message}"
                : "unreadable ledger";
            if (hadDirtyMarker)
            {
                m_LedgerDirty = true;
                m_LedgerDirtyReason = dirtyReason;
            }
            Mod.Log.Warn(
                $"city-maker ledger corrupt for '{cityName}': {m_LedgerCorruptReason}; " +
                "generation blocked. Inspect or move the ledger/.bak files to continue.");
            NotifyStatusChanged();
        }

        private static bool TryReadLedgerUpdatedUtc(JObject root, out DateTime updatedUtc)
        {
            updatedUtc = default;
            string raw = root.Value<string>("updated");
            return !string.IsNullOrEmpty(raw)
                && DateTime.TryParse(
                    raw,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out updatedUtc);
        }

        private bool TryApplyLedgerRoot(JObject root, string cityName, out int malformed)
        {
            malformed = 0;
            JToken demolishedToken = root["demolished"];
            if (demolishedToken != null && demolishedToken.Type != JTokenType.Null)
            {
                if (!(demolishedToken is JArray demolishedArray))
                {
                    throw new InvalidDataException("demolished is not an array");
                }
                m_DemolishedRoads = (JArray)demolishedArray.DeepClone();
            }
            JToken servicesToken = root["services"];
            if (servicesToken != null && servicesToken.Type != JTokenType.Null)
            {
                if (!(servicesToken is JArray servicesArray))
                {
                    throw new InvalidDataException("services is not an array");
                }
                foreach (JToken token in servicesArray)
                {
                    if (!(token is JObject record))
                    {
                        malformed++;
                        continue;
                    }
                    string prefab = record.Value<string>("prefab");
                    float x = record.Value<float?>("x") ?? float.NaN;
                    float z = record.Value<float?>("z") ?? float.NaN;
                    if (string.IsNullOrEmpty(prefab) || !IsFinite(x) || !IsFinite(z))
                    {
                        malformed++;
                        continue;
                    }
                    m_ServiceRecords.Add((JObject)record.DeepClone());
                }
            }
            m_ServicesGenerated = root.Value<bool?>("servicesGenerated") ?? (m_ServiceRecords.Count > 0);
            m_ServiceBuiltTotal = m_ServiceRecords.Count;
            JToken roadsToken = root["roads"];
            if (roadsToken == null || roadsToken.Type == JTokenType.Null)
            {
                return true;
            }
            if (!(roadsToken is JArray roads))
            {
                throw new InvalidDataException("roads is not an array");
            }
            if (roads.Count == 0)
            {
                return true;
            }

            var byFingerprint = new Dictionary<string, Entity>();
            var byIndex = new Dictionary<int, Entity>();
            using (NativeArray<Entity> entities = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!EntityManager.HasComponent<Curve>(entity))
                    {
                        continue;
                    }
                    string prefab = GetRoadPrefabName(entity);
                    if (string.IsNullOrEmpty(prefab))
                    {
                        continue;
                    }
                    Bezier4x3 bezier = EntityManager.GetComponentData<Curve>(entity).m_Bezier;
                    string key = RoadFingerprint(prefab, bezier.a.x, bezier.a.z, bezier.d.x, bezier.d.z);
                    if (!byFingerprint.ContainsKey(key))
                    {
                        byFingerprint[key] = entity;
                    }
                    if (!byIndex.ContainsKey(entity.Index))
                    {
                        byIndex[entity.Index] = entity;
                    }
                }
            }

            int skipped = 0;
            int matchedById = 0;
            int matchedByFingerprint = 0;
            foreach (JToken token in roads)
            {
                if (!(token is JObject road))
                {
                    malformed++;
                    continue;
                }
                try
                {
                    string prefab = road.Value<string>("prefab");
                    float ax = road.Value<float?>("x1") ?? float.NaN;
                    float az = road.Value<float?>("z1") ?? float.NaN;
                    float bx = road.Value<float?>("x2") ?? float.NaN;
                    float bz = road.Value<float?>("z2") ?? float.NaN;
                    if (string.IsNullOrEmpty(prefab)
                        || !IsFinite(ax) || !IsFinite(az) || !IsFinite(bx) || !IsFinite(bz))
                    {
                        malformed++;
                        continue;
                    }
                    Entity matched = Entity.Null;
                    int? indexValue = road.Value<int?>("index");
                    int? versionValue = road.Value<int?>("version");
                    if (indexValue.HasValue && versionValue.HasValue
                        && byIndex.TryGetValue(indexValue.Value, out Entity byId)
                        && byId.Version == versionValue.Value
                        && EntityManager.Exists(byId)
                        && !EntityManager.HasComponent<Deleted>(byId)
                        && string.Equals(GetRoadPrefabName(byId), prefab, StringComparison.Ordinal))
                    {
                        matched = byId;
                    }
                    if (matched != Entity.Null)
                    {
                        matchedById++;
                    }
                    else
                    {
                        string key = RoadFingerprint(prefab, ax, az, bx, bz);
                        if (byFingerprint.TryGetValue(key, out Entity byFp)
                            && EntityManager.Exists(byFp)
                            && !EntityManager.HasComponent<Deleted>(byFp))
                        {
                            matched = byFp;
                            matchedByFingerprint++;
                        }
                    }
                    if (matched != Entity.Null && m_LedgerSet.Add(matched))
                    {
                        m_Ledger.Add(matched);
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch
                {
                    malformed++;
                }
            }
            Mod.Log.Info(
                $"city-maker ledger '{cityName}' match: {matchedById} by id/version, " +
                $"{matchedByFingerprint} by fingerprint, {skipped} skipped");
            if (skipped > 0)
            {
                Mod.Log.Info($"city-maker ledger '{cityName}': {skipped} road(s) no longer present");
            }
            return true;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private void SaveLedger()
        {
            if (string.IsNullOrEmpty(m_LedgerCity) || m_LedgerCorrupt)
            {
                return;
            }
            try
            {
                var root = new JObject
                {
                    ["version"] = 1,
                    ["city"] = m_LedgerCity,
                    ["updated"] = DateTime.UtcNow.ToString("o"),
                };
                var roads = new JArray();
                foreach (Entity entity in m_Ledger)
                {
                    if (!EntityManager.Exists(entity) || !EntityManager.HasComponent<Curve>(entity))
                    {
                        continue;
                    }
                    string prefab = GetRoadPrefabName(entity);
                    Bezier4x3 bezier = EntityManager.GetComponentData<Curve>(entity).m_Bezier;
                    roads.Add(new JObject
                    {
                        ["index"] = entity.Index,
                        ["version"] = entity.Version,
                        ["prefab"] = prefab ?? "",
                        ["x1"] = System.Math.Round(bezier.a.x, 2),
                        ["z1"] = System.Math.Round(bezier.a.z, 2),
                        ["x2"] = System.Math.Round(bezier.d.x, 2),
                        ["z2"] = System.Math.Round(bezier.d.z, 2),
                    });
                }
                root["roads"] = roads;
                root["demolished"] = m_DemolishedRoads;
                root["services"] = m_ServiceRecords;
                root["servicesGenerated"] = m_ServicesGenerated;
                string path = GetLedgerPath(m_LedgerCity);
                AtomicFile.WriteAllText(path, root.ToString(Newtonsoft.Json.Formatting.None));
                if (!string.IsNullOrEmpty(m_LedgerSaveError))
                {
                    m_LedgerSaveError = "";
                    NotifyStatusChanged();
                }
            }
            catch (Exception e)
            {
                m_LedgerSaveError = $"{e.GetType().Name}: {e.Message}";
                NotifyStatusChanged();
                Mod.Log.Warn($"city-maker ledger save failed for '{m_LedgerCity}': {e.GetType().Name}: {e.Message}");
            }
        }

        private void PruneLedger()
        {
            for (int i = m_Ledger.Count - 1; i >= 0; i--)
            {
                Entity entity = m_Ledger[i];
                if (!EntityManager.Exists(entity)
                    || !EntityManager.HasComponent<Game.Net.Edge>(entity)
                    || EntityManager.HasComponent<Deleted>(entity))
                {
                    m_Ledger.RemoveAt(i);
                }
            }
            m_LedgerSet.Clear();
            foreach (Entity entity in m_Ledger)
            {
                m_LedgerSet.Add(entity);
            }
        }

        public bool Start(string query, out string error)
        {
            error = null;
            EnsureLedgerLoaded();
            if (m_LedgerCorrupt)
            {
                error = $"当前城市账本损坏，已阻止生成：{m_LedgerCorruptReason}";
                return false;
            }
            if (m_LedgerDirty)
            {
                error = $"当前城市账本上次保存未完成（dirty），已阻止生成：{m_LedgerDirtyReason}";
                return false;
            }
            if (!string.IsNullOrEmpty(m_LedgerSaveError))
            {
                error = $"当前城市账本保存失败，已阻止生成：{m_LedgerSaveError}";
                return false;
            }
            if (BatchActive || m_PlanRequest != null || m_DemolitionJob != null
                || (m_Job != null && !BridgeGridBuilderSystem.IsFinished(m_Job)))
            {
                error = "已有生成任务进行中";
                return false;
            }
            PruneLedger();
            if (m_Ledger.Count > 0)
            {
                error = "当前城市已生成过道路，请重开新地图再次生成";
                return false;
            }
            return StartBuildInternal(query ?? "", out error);
        }

        public bool Stop(out string error)
        {
            error = null;
            if (m_ServiceJob != null)
            {
                m_ServiceJob.StopRequested = true;
                m_ServiceJob.Message = "正在停止…";
                m_ServiceState = "stopping";
                m_ServiceMessage = "正在停止…";
                NotifyStatusChanged();
                return true;
            }
            if (m_PlanRequest != null)
            {
                m_PlanRequest.Cancel();
                m_PlanRequest = null;
                m_PlanQuery = "";
                m_PlanStartedAt = 0f;
                m_State = "cancelled";
                m_Message = "已停止";
                RestoreSimulation();
                NotifyStatusChanged();
                return true;
            }
            if (BatchActive)
            {
                m_BatchStopRequested = true;
                m_State = "stopping";
                m_Message = "正在停止…";
                NotifyStatusChanged();
                return true;
            }
            if (m_DemolitionJob != null)
            {
                if (m_DemolitionRequest != null
                    && m_DemolitionRequest.IsCompleted
                    && m_DemolitionRequest.Result != null
                    && m_DemolitionRequest.Result.Status == 200)
                {
                    RecordDemolishedRoad(m_PendingDemolitionRecord);
                }
                m_DemolitionJob = null;
                m_PendingDemolitions = null;
                m_DemolitionRequest = null;
                m_PendingDemolitionRecord = null;
                m_DemolitionIndex = 0;
                m_State = "cancelled";
                m_Message = "已停止";
                RestoreSimulation();
                NotifyStatusChanged();
                return true;
            }
            if (m_Job == null || BridgeGridBuilderSystem.IsFinished(m_Job))
            {
                error = "当前没有建设任务";
                return false;
            }
            m_State = "stopping";
            m_Message = "正在停止…";
            NotifyStatusChanged();
            m_GridBuilder.Cancel(m_Job);
            return true;
        }

        private bool StartBuildInternal(string query, out string error)
        {
            error = null;
            RequestHandlers handlers = GetHandlers();
            if (handlers == null)
            {
                error = "bridge 尚未就绪";
                return false;
            }
            m_Handlers = handlers;
            m_PlanQuery = query ?? "";
            m_State = "planning";
            m_Message = "正在规划全图路网…";
            m_PlanInfo = new JObject();
            m_PendingDemolitions = null;
            NotifyStatusChanged();
            PauseSimulation();

            var request = new BridgeRequest
            {
                Method = "GET",
                Path = "/plan/city",
                IsInternalPlanRequest = true,
            };
            ParseQuery(m_PlanQuery, request.Query);
            request.Query["pieces"] = "true";
            request.Query["limit"] = "1";
            BridgeResponse response;
            try
            {
                response = m_Handlers.Handle(request);
            }
            catch (Exception e)
            {
                m_State = "failed";
                m_Message = $"规划异常：{e.GetType().Name}: {e.Message}";
                RestoreSimulation();
                NotifyStatusChanged();
                error = m_Message;
                return false;
            }
            if (response != null)
            {
                m_Handlers.InvalidateCityPlanSnapshot();
                return CompletePlanning(response, out error);
            }
            // PlanCity captures ECS data on this thread and finishes on a worker.
            // Drop the cached snapshot immediately so later edits cannot reuse it.
            m_Handlers.InvalidateCityPlanSnapshot();
            m_PlanRequest = request;
            m_PlanStartedAt = UnityEngine.Time.realtimeSinceStartup;
            return true;
        }

        private void StepPendingPlan()
        {
            if (m_PlanRequest == null)
            {
                return;
            }
            if (!m_PlanRequest.IsCompleted)
            {
                if (!CityPlanLimits.IsPlanTimedOut(
                        m_PlanStartedAt,
                        UnityEngine.Time.realtimeSinceStartup,
                        PlanTimeoutSeconds))
                {
                    return;
                }
                Mod.Log.Warn($"city-maker internal plan timed out after {PlanTimeoutSeconds:F0}s");
                m_PlanRequest.Cancel();
                m_PlanRequest = null;
                m_PlanStartedAt = 0f;
                m_State = "failed";
                m_Message = $"规划超时（超过 {PlanTimeoutSeconds:F0} 秒），已取消";
                RestoreSimulation();
                NotifyStatusChanged();
                return;
            }
            BridgeRequest request = m_PlanRequest;
            m_PlanRequest = null;
            m_PlanStartedAt = 0f;
            if (request.InternalPlanResult != null)
            {
                CompletePlanning(request.InternalPlanResult, out string _);
            }
            else
            {
                CompletePlanning(request.Result, out string _);
            }
        }

        private bool CompletePlanning(BridgeResponse response, out string error)
        {
            error = null;
            m_PlanStartedAt = 0f;
            GridJob job = ParsePlanResponse(response, out error);
            if (job == null)
            {
                m_State = "failed";
                m_Message = error ?? "规划失败";
                RestoreSimulation();
                NotifyStatusChanged();
                return false;
            }
            return StartPlannedJob(job, out error);
        }

        private bool CompletePlanning(CityPlanResult result, out string error)
        {
            error = null;
            m_PlanStartedAt = 0f;
            GridJob job = BuildGridJobFromResult(result, out error);
            if (job == null)
            {
                m_State = "failed";
                m_Message = error ?? "规划失败";
                RestoreSimulation();
                NotifyStatusChanged();
                return false;
            }
            return StartPlannedJob(job, out error);
        }

        private bool StartPlannedJob(GridJob job, out string error)
        {
            error = null;
            m_Job = null;
            m_Failures = new JArray();
            m_LastProcessed = 0;
            m_LastTotal = job.Pieces.Count;
            m_LastBuilt = 0;
            m_LastFailed = 0;
            MarkLedgerDirty("build started");
            if (!string.IsNullOrEmpty(m_LedgerSaveError))
            {
                m_State = "failed";
                m_Message = $"无法写入账本 dirty 标记：{m_LedgerSaveError}";
                RestoreSimulation();
                NotifyStatusChanged();
                error = m_Message;
                return false;
            }
            Mod.Log.Info($"city-maker build submitted: {job.Pieces.Count} pieces via batch definitions (query='{m_PlanQuery}')");
            if (m_PendingDemolitions != null && m_PendingDemolitions.Count > 0)
            {
                m_DemolitionJob = job;
                m_DemolitionIndex = 0;
                m_DemolitionWaitFrames = 0;
                m_DemolitionRequest = null;
                m_State = "running";
                m_Message = $"拆除挡路道路 0/{m_PendingDemolitions.Count}…";
                NotifyStatusChanged();
                Mod.Log.Info($"city-maker will demolish {m_PendingDemolitions.Count} blocking road(s) before building");
                return true;
            }
            BeginBatchBuild(job);
            NotifyStatusChanged();
            return true;
        }

        private GridJob BuildGridJobFromResult(CityPlanResult result, out string error)
        {
            error = null;
            if (result == null)
            {
                error = "规划结果为空";
                return null;
            }
            var demolitions = new JArray();
            foreach (CityPlanDemolition demolition in result.Demolitions)
            {
                demolitions.Add(new JObject
                {
                    ["prefab"] = demolition.Prefab,
                    ["index"] = demolition.Index,
                    ["version"] = demolition.Version,
                    ["x1"] = demolition.X1,
                    ["z1"] = demolition.Z1,
                    ["x2"] = demolition.X2,
                    ["z2"] = demolition.Z2,
                });
            }
            m_PendingDemolitions = demolitions;
            int groundPieces = 0;
            int tunnelPieces = 0;
            foreach (CityPlanPiece piece in result.Pieces)
            {
                if (!string.IsNullOrEmpty(piece.Group)
                    && piece.Group.StartsWith("tunnel:", StringComparison.Ordinal))
                {
                    tunnelPieces++;
                }
                else
                {
                    groundPieces++;
                }
            }
            var blockers = new JObject();
            foreach (KeyValuePair<string, int> pair in result.TunnelFailuresByBlocker)
            {
                blockers[pair.Key] = pair.Value;
            }
            m_PlanInfo = new JObject
            {
                ["groundPieces"] = groundPieces,
                ["tunnelPieces"] = tunnelPieces,
                ["surface"] = result.Surface,
                ["tunnelCorridor"] = result.TunnelCorridor,
                ["tunnelConflictBreak"] = result.TunnelConflictBreak,
                ["blockedObstacle"] = result.BlockedObstacle,
                ["blockedObstacleNearby"] = result.BlockedObstacleNearby,
                ["blockedBuilding"] = result.BlockedBuilding,
                ["blockedExistingRoad"] = result.BlockedExistingRoad,
                ["blockedWaterBank"] = result.BlockedWaterBank,
                ["blockedRiver"] = result.BlockedRiver,
                ["blockedShoreBigWater"] = result.BlockedShoreBigWater,
                ["demolitions"] = result.Demolitions.Count,
                ["bigWater"] = result.BigWater,
                ["steep"] = result.Steep,
                ["tunnelPlanTotal"] = result.TunnelPlanTotal,
                ["tunnelPlanFailures"] = result.TunnelPlanFailures,
                ["tunnelFailuresByBlocker"] = blockers,
            };
            var job = new GridJob
            {
                State = "queued",
                Force = true,
                Snap = 8f,
                GapSeconds = 0f,
            };
            int index = 0;
            foreach (CityPlanPiece piece in result.Pieces)
            {
                if (string.IsNullOrEmpty(piece.Prefab))
                {
                    continue;
                }
                job.Pieces.Add(new GridPiece
                {
                    Index = index++,
                    Prefab = piece.Prefab,
                    X1 = piece.X1,
                    Z1 = piece.Z1,
                    X2 = piece.X2,
                    Z2 = piece.Z2,
                    E1 = piece.E1,
                    E2 = piece.E2,
                    Group = string.IsNullOrEmpty(piece.Group) ? piece.Role ?? "" : piece.Group,
                });
            }
            return job;
        }

        private GridJob ParsePlanResponse(BridgeResponse response, out string error)
        {
            error = null;
            m_PendingDemolitions = null;
            if (response == null)
            {
                error = "规划请求未返回结果";
                return null;
            }
            string text = Encoding.UTF8.GetString(response.Body);
            if (response.Status != 200)
            {
                error = $"规划失败 HTTP {response.Status}: {Truncate(text, 240)}";
                return null;
            }
            JObject root;
            try
            {
                root = JObject.Parse(text);
            }
            catch (Exception e)
            {
                error = $"规划返回无法解析：{e.Message}";
                return null;
            }
            if (!root.Value<bool?>("ok").GetValueOrDefault(false))
            {
                error = "规划失败：" + (root.Value<string>("error") ?? "unknown");
                return null;
            }
            JArray pieceArray = root["pieces"] as JArray;
            if (pieceArray == null)
            {
                error = "规划没有返回 pieces（缺少 pieces=true？）";
                return null;
            }
            m_PendingDemolitions = root["demolitions"] as JArray;
            JObject counts = root["counts"] as JObject ?? new JObject();
            JObject blockers = root["tunnelFailuresByBlocker"] as JObject ?? new JObject();
            int groundPieces = 0;
            int tunnelPieces = 0;
            foreach (JToken token in pieceArray)
            {
                if (!(token is JObject pieceObject))
                {
                    continue;
                }
                string group = pieceObject.Value<string>("group") ?? "";
                if (group.StartsWith("tunnel:", StringComparison.Ordinal))
                {
                    tunnelPieces++;
                }
                else
                {
                    groundPieces++;
                }
            }
            m_PlanInfo = new JObject
            {
                ["groundPieces"] = groundPieces,
                ["tunnelPieces"] = tunnelPieces,
                ["surface"] = IntOf(counts, "surface"),
                ["tunnelCorridor"] = IntOf(counts, "tunnelCorridor"),
                ["tunnelConflictBreak"] = IntOf(counts, "tunnelConflictBreak"),
                ["blockedObstacle"] = IntOf(counts, "blockedObstacle"),
                ["blockedObstacleNearby"] = IntOf(counts, "blockedObstacleNearby"),
                ["blockedBuilding"] = IntOf(counts, "blockedBuilding"),
                ["blockedExistingRoad"] = IntOf(counts, "blockedExistingRoad"),
                ["blockedWaterBank"] = IntOf(counts, "blockedWaterBank"),
                ["blockedRiver"] = IntOf(counts, "blockedRiver"),
                ["blockedShoreBigWater"] = IntOf(counts, "blockedShoreBigWater"),
                ["demolitions"] = IntOf(counts, "demolitions"),
                ["bigWater"] = IntOf(counts, "bigWater"),
                ["steep"] = IntOf(counts, "steep"),
                ["tunnelPlanTotal"] = root.Value<int?>("tunnelPlanTotal") ?? 0,
                ["tunnelPlanFailures"] = root.Value<int?>("tunnelPlanFailures") ?? 0,
                ["tunnelFailuresByBlocker"] = blockers.DeepClone(),
            };
            var job = new GridJob
            {
                State = "queued",
                Force = true,
                Snap = 8f,
                GapSeconds = 0f,
            };
            int index = 0;
            foreach (JToken token in pieceArray)
            {
                if (!(token is JObject pieceObject))
                {
                    continue;
                }
                string prefab = pieceObject.Value<string>("prefab");
                if (string.IsNullOrEmpty(prefab))
                {
                    continue;
                }
                job.Pieces.Add(new GridPiece
                {
                    Index = index++,
                    Prefab = prefab,
                    X1 = FloatOf(pieceObject, "x1"),
                    Z1 = FloatOf(pieceObject, "z1"),
                    X2 = FloatOf(pieceObject, "x2"),
                    Z2 = FloatOf(pieceObject, "z2"),
                    E1 = FloatOf(pieceObject, "e1"),
                    E2 = FloatOf(pieceObject, "e2"),
                    Group = pieceObject.Value<string>("group") ?? pieceObject.Value<string>("role") ?? "",
                });
            }
            return job;
        }

        private static float FloatOf(JObject obj, string key)
        {
            JToken token = obj[key];
            return token != null && token.Type != JTokenType.Null ? token.Value<float>() : 0f;
        }

        private static int IntOf(JObject obj, string key)
        {
            JToken token = obj[key];
            return token != null && token.Type != JTokenType.Null ? token.Value<int>() : 0;
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }
            return text.Length <= max ? text : text.Substring(0, max) + "…";
        }

        private static void ParseQuery(string query, Dictionary<string, string> target)
        {
            if (string.IsNullOrEmpty(query))
            {
                return;
            }
            foreach (string part in query.Split('&'))
            {
                if (string.IsNullOrEmpty(part))
                {
                    continue;
                }
                int equals = part.IndexOf('=');
                string key = equals >= 0 ? part.Substring(0, equals) : part;
                string value = equals >= 0 ? part.Substring(equals + 1) : "";
                try
                {
                    target[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
                }
                catch (Exception)
                {
                    target[key] = value;
                }
            }
        }

        private void FinalizeJob(GridJob job)
        {
            List<GridPiece> pieces = m_FallbackOverBatch ? m_BatchPieces : job.Pieces;
            int built = 0;
            int failed = 0;
            int cancelled = 0;
            foreach (GridPiece p in pieces)
            {
                if (p.Status == "ok") built++;
                else if (p.Status == "failed") failed++;
                else if (p.Status == "cancelled") cancelled++;
            }
            var failures = new JArray();
            var failureGroups = new Dictionary<string, int>();
            foreach (GridPiece piece in pieces)
            {
                if (piece.Status == "failed")
                {
                    string message = string.IsNullOrEmpty(piece.Message) ? "unknown" : piece.Message;
                    failureGroups[message] = failureGroups.TryGetValue(message, out int count) ? count + 1 : 1;
                    if (failures.Count < 20)
                    {
                        failures.Add(new JObject
                        {
                            ["prefab"] = piece.Prefab ?? "",
                            ["group"] = piece.Group ?? "",
                            ["x1"] = System.Math.Round(piece.X1, 1),
                            ["z1"] = System.Math.Round(piece.Z1, 1),
                            ["x2"] = System.Math.Round(piece.X2, 1),
                            ["z2"] = System.Math.Round(piece.Z2, 1),
                            ["error"] = message,
                        });
                    }
                }
                if (piece.Status != "ok")
                {
                    continue;
                }
                foreach (Entity road in piece.BuiltRoads)
                {
                    if (EntityManager.Exists(road) && m_LedgerSet.Add(road))
                    {
                        m_Ledger.Add(road);
                    }
                }
            }
            m_Failures = failures;
            if (failureGroups.Count > 0)
            {
                var lines = new List<string>();
                foreach (KeyValuePair<string, int> pair in failureGroups)
                {
                    lines.Add($"{pair.Value}x {pair.Key}");
                }
                lines.Sort();
                Mod.Log.Warn($"city-maker failures ({failed}): " + string.Join(" | ", lines.GetRange(0, System.Math.Min(5, lines.Count))));
            }
            SaveLedger();
            m_LastProcessed = pieces.Count;
            m_LastTotal = pieces.Count;
            m_LastBuilt = built;
            m_LastFailed = failed;
            m_Job = null;
            m_State = job.State;
            if (job.State == "done")
            {
                m_Message = "已完成";
            }
            else if (job.State == "cancelled")
            {
                m_Message = "已停止";
            }
            else
            {
                m_Message = $"失败：{job.Error ?? job.Summary ?? "unknown"}";
            }
            Mod.Log.Info($"city-maker job finished: state={job.State} built={built} failed={failed} cancelled={cancelled} ledger={m_Ledger.Count} note={job.Error}");
            if (m_FallbackOverBatch)
            {
                m_FallbackOverBatch = false;
                m_BatchPieces.Clear();
                m_BatchTotal = 0;
                m_BatchWaiting = false;
                m_BatchNeedsSubmit = false;
                m_BatchStopRequested = false;
            }
            NotifyStatusChanged();
            RestoreSimulation();
        }

        private Entity FindExistingRoadEntity(string prefab, float x1, float z1, float x2, float z2)
        {
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> roads = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                Entity best = Entity.Null;
                float bestError = 4f;
                foreach (Entity entity in roads)
                {
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
                    PrefabBase prefabBase = prefabSystem.GetPrefab<PrefabBase>(prefabRef.m_Prefab);
                    if (prefabBase == null || !string.Equals(prefabBase.name, prefab, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    Curve curve = EntityManager.GetComponentData<Curve>(entity);
                    float3 a = curve.m_Bezier.a;
                    float3 d = curve.m_Bezier.d;
                    float err1 = math.distance(new float2(a.x, a.z), new float2(x1, z1))
                        + math.distance(new float2(d.x, d.z), new float2(x2, z2));
                    float err2 = math.distance(new float2(a.x, a.z), new float2(x2, z2))
                        + math.distance(new float2(d.x, d.z), new float2(x1, z1));
                    float err = math.min(err1, err2);
                    if (err < bestError)
                    {
                        bestError = err;
                        best = entity;
                    }
                }
                return best;
            }
        }

        private JObject BuildDemolitionRecord(Entity target, string prefab)
        {
            float x1 = 0f;
            float z1 = 0f;
            float x2 = 0f;
            float z2 = 0f;
            if (EntityManager.HasComponent<Curve>(target))
            {
                Bezier4x3 bezier = EntityManager.GetComponentData<Curve>(target).m_Bezier;
                x1 = bezier.a.x;
                z1 = bezier.a.z;
                x2 = bezier.d.x;
                z2 = bezier.d.z;
            }
            return new JObject
            {
                ["prefab"] = prefab ?? "",
                ["index"] = target.Index,
                ["version"] = target.Version,
                ["x1"] = System.Math.Round(x1, 2),
                ["z1"] = System.Math.Round(z1, 2),
                ["x2"] = System.Math.Round(x2, 2),
                ["z2"] = System.Math.Round(z2, 2),
            };
        }

        private void RecordDemolishedRoad(JObject record)
        {
            if (record == null)
            {
                return;
            }
            m_DemolishedRoads.Add(record);
            NotifyStatusChanged();
            SaveLedger();
            Mod.Log.Info(
                $"city-maker recorded demolished road: {record.Value<string>("prefab")} " +
                $"({record.Value<float>("x1"):F1},{record.Value<float>("z1"):F1})->" +
                $"({record.Value<float>("x2"):F1},{record.Value<float>("z2"):F1})");
        }

        private void StepDemolitions()
        {
            if (m_DemolitionRequest != null)
            {
                m_DemolitionWaitFrames++;
                if (!m_DemolitionRequest.IsCompleted)
                {
                    if (m_DemolitionWaitFrames > 900)
                    {
                        Mod.Log.Warn("city-maker demolition request timed out");
                        m_DemolitionRequest = null;
                        m_PendingDemolitionRecord = null;
                        m_DemolitionWaitFrames = 0;
                        m_DemolitionIndex++;
                    }
                    return;
                }
                BridgeResponse response = m_DemolitionRequest.Result;
                if (response != null && response.Status == 200)
                {
                    RecordDemolishedRoad(m_PendingDemolitionRecord);
                }
                else if (response != null)
                {
                    Mod.Log.Warn($"city-maker demolition request failed: status={response.Status}");
                }
                m_DemolitionRequest = null;
                m_PendingDemolitionRecord = null;
                m_DemolitionWaitFrames = 0;
                m_DemolitionIndex++;
            }
            BridgeToolSystem tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            int total = m_PendingDemolitions != null ? m_PendingDemolitions.Count : 0;
            while (m_DemolitionIndex < total)
            {
                JObject item = m_PendingDemolitions[m_DemolitionIndex] as JObject;
                if (item == null)
                {
                    m_DemolitionIndex++;
                    continue;
                }
                string prefab = item.Value<string>("prefab") ?? "Road";
                float x1 = FloatOf(item, "x1");
                float z1 = FloatOf(item, "z1");
                float x2 = FloatOf(item, "x2");
                float z2 = FloatOf(item, "z2");
                Entity target = FindExistingRoadEntity(prefab, x1, z1, x2, z2);
                if (target == Entity.Null)
                {
                    Mod.Log.Info($"city-maker demolition skipped (road not found): {prefab} ({x1:F1},{z1:F1})->({x2:F1},{z2:F1})");
                    m_DemolitionIndex++;
                    continue;
                }
                if (tool.IsBusy)
                {
                    return;
                }
                JObject record = BuildDemolitionRecord(target, prefab);
                var request = new BridgeRequest { Method = "POST", Path = "/build/demolish" };
                if (!tool.TryQueueDemolish(target, prefab, request))
                {
                    return;
                }
                m_PendingDemolitionRecord = record;
                m_DemolitionRequest = request;
                m_DemolitionWaitFrames = 0;
                m_Message = $"拆除挡路道路 {m_DemolitionIndex + 1}/{total}…";
                return;
            }
            GridJob job = m_DemolitionJob;
            m_DemolitionJob = null;
            m_PendingDemolitions = null;
            m_DemolitionRequest = null;
            m_DemolitionIndex = 0;
            if (job != null)
            {
                BeginBatchBuild(job);
            }
        }

        [Preserve]
        protected override void OnUpdate()
        {
            try
            {
                string configIssue = CityMakerConfig.LastIssue ?? "";
                if (configIssue != m_LastConfigIssue)
                {
                    m_LastConfigIssue = configIssue;
                    NotifyStatusChanged();
                }
                EnsureLedgerLoaded();
                StepPendingPlan();
                if (m_DemolitionJob != null)
                {
                    StepDemolitions();
                }
                StepServices();
                if (m_BatchNeedsSubmit)
                {
                    SubmitBatchDefinitions();
                }
                if (m_BatchWaiting)
                {
                    StepBatchCreate();
                }
                if (m_Job != null && BridgeGridBuilderSystem.IsFinished(m_Job))
                {
                    FinalizeJob(m_Job);
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"city-maker build error: {e.GetType().Name}: {e.Message}");
                string detail = $"{e.GetType().Name}: {e.Message}";
                if (m_ServiceJob != null)
                {
                    ServiceJob failed = m_ServiceJob;
                    m_ServiceJob = null;
                    m_ServiceState = "failed";
                    m_ServiceMessage = $"内部错误：{detail}";
                    m_ServiceProcessed = failed.Processed;
                    m_ServiceTotal = failed.Slots.Count;
                    m_ServiceFailed = failed.Failed;
                    m_ServiceFailures = failed.Failures;
                    m_ServiceBuiltTotal = m_ServiceRecords.Count;
                    if (failed.Built > 0)
                    {
                        m_ServicesGenerated = true;
                    }
                    try
                    {
                        SaveLedger();
                    }
                    catch (Exception saveError)
                    {
                        Mod.Log.Warn($"city-maker services ledger save after error failed: {saveError.GetType().Name}: {saveError.Message}");
                    }
                    RestoreSimulation();
                    NotifyStatusChanged();
                    return;
                }
                if (m_PausedByUs || m_State == "planning" || m_State == "running" || m_State == "stopping")
                {
                    m_PlanRequest = null;
                    m_PlanStartedAt = 0f;
                    m_Job = null;
                    m_DemolitionJob = null;
                    m_PendingDemolitions = null;
                    m_DemolitionRequest = null;
                    m_DemolitionIndex = 0;
                    m_PendingDemolitionRecord = null;
                    ResetBatchState();
                    m_State = "failed";
                    m_Message = $"内部错误：{detail}";
                    RestoreSimulation();
                    NotifyStatusChanged();
                }
            }
        }

        private JObject BuildStatusObject(bool includePlan, int maxFailures)
        {
            string state = m_State;
            int processed = m_LastProcessed;
            int total = m_LastTotal;
            int built = m_LastBuilt;
            int failed = m_LastFailed;
            if (m_DemolitionJob != null)
            {
                state = "running";
                processed = m_DemolitionIndex;
                total = m_PendingDemolitions != null ? m_PendingDemolitions.Count : 0;
                built = 0;
                failed = 0;
            }
            else if (BatchActive)
            {
                if (state != "stopping")
                {
                    state = "running";
                }
                processed = m_BatchProcessed;
                total = m_BatchTotal;
                built = 0;
                failed = 0;
            }
            else if (m_FallbackOverBatch && m_Job != null)
            {
                if (state != "stopping")
                {
                    state = "running";
                }
                processed = math.clamp((m_BatchTotal - m_Job.Pieces.Count) + m_Job.NextPiece, 0, m_BatchTotal);
                total = m_BatchTotal;
                int b = 0;
                int f = 0;
                foreach (GridPiece p in m_BatchPieces)
                {
                    if (p.Status == "ok") b++;
                    else if (p.Status == "failed") f++;
                }
                built = b;
                failed = f;
            }
            else if (m_Job != null && !BridgeGridBuilderSystem.IsFinished(m_Job))
            {
                if (state != "stopping")
                {
                    state = "running";
                }
                processed = m_Job.NextPiece;
                total = m_Job.Pieces.Count;
                built = m_Job.Count("ok");
                failed = m_Job.Count("failed");
            }
            string stage = state;
            if (m_DemolitionJob != null)
            {
                stage = "demolish";
            }
            else if (state == "running")
            {
                stage = BatchActive ? "batch" : (m_FallbackOverBatch ? "fallback" : "build");
            }
            var failures = new JArray();
            int failureCount = maxFailures < 0
                ? m_Failures.Count
                : System.Math.Min(maxFailures, m_Failures.Count);
            for (int i = 0; i < failureCount; i++)
            {
                failures.Add(m_Failures[i].DeepClone());
            }
            var obj = new JObject
            {
                ["state"] = state,
                ["stage"] = stage,
                ["message"] = m_Message ?? "",
                ["processed"] = processed,
                ["total"] = total,
                ["built"] = built,
                ["failed"] = failed,
                ["ledger"] = m_Ledger.Count,
                ["demolished"] = m_DemolishedRoads.Count,
                ["ledgerCorrupt"] = m_LedgerCorrupt,
                ["ledgerCorruptReason"] = m_LedgerCorrupt ? (m_LedgerCorruptReason ?? "") : "",
                ["ledgerDirty"] = m_LedgerDirty,
                ["ledgerDirtyReason"] = m_LedgerDirty ? (m_LedgerDirtyReason ?? "") : "",
                ["ledgerSaveError"] = m_LedgerSaveError ?? "",
                ["configIssue"] = CityMakerConfig.LastIssue ?? "",
                ["failures"] = failures,
                ["services"] = BuildServiceStatusObject(maxFailures),
            };
            if (includePlan)
            {
                obj["plan"] = m_PlanInfo;
            }
            return obj;
        }

        public string StatusJson()
        {
            return BuildStatusObject(true, -1).ToString(Newtonsoft.Json.Formatting.None);
        }

        public string PanelStateJson()
        {
            return BuildStatusObject(false, 3).ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
