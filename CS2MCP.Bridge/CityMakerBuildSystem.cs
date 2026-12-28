using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.SceneFlow;
using Game.Simulation;
using Newtonsoft.Json.Linq;
using Unity.Entities;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// CityMaker whole-map builder controller: plans via /plan/city (pieces=true),
    /// submits the pieces to BridgeGridBuilderSystem, pauses the simulation while
    /// building and restores the previous speed when finished. Keeps an in-memory
    /// ledger of built road segments for "regenerate" (demolish via /build/demolish
    /// then build again). Exposed to the UI bindings and /citymaker/* dev endpoints.
    /// </summary>
    public sealed class CityMakerBuildSystem : GameSystemBase
    {
        private const float CleanupGapSeconds = 0.02f;
        private const float CleanupBusyRetrySeconds = 0.2f;

        private RequestHandlers m_Handlers;
        private BridgeGridBuilderSystem m_GridBuilder;
        private SimulationSystem m_Simulation;

        private GridJob m_Job;
        private bool m_PausedByUs;
        private float m_SavedSpeed = 1f;

        private readonly List<Entity> m_Ledger = new List<Entity>();
        private readonly HashSet<Entity> m_LedgerSet = new HashSet<Entity>();

        private string m_State = "idle";
        private string m_Message = "空闲";
        private int m_LastProcessed;
        private int m_LastTotal;
        private int m_LastBuilt;
        private int m_LastFailed;

        private bool m_RegeneratePending;
        private string m_PendingQuery = "";

        private bool m_Cleaning;
        private List<Entity> m_CleanupQueue = new List<Entity>();
        private int m_CleanupIndex;
        private int m_CleanupRemoved;
        private int m_CleanupFailed;
        private BridgeRequest m_CleanupInFlight;
        private float m_CleanupNotBefore;
        private bool m_StartAfterCleanup;
        private string m_AfterCleanupQuery = "";

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_GridBuilder = World.GetOrCreateSystemManaged<BridgeGridBuilderSystem>();
            m_Simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_Job = null;
            m_Ledger.Clear();
            m_LedgerSet.Clear();
            m_RegeneratePending = false;
            m_Cleaning = false;
            m_CleanupQueue.Clear();
            m_CleanupInFlight = null;
            m_StartAfterCleanup = false;
            m_PausedByUs = false;
            m_State = "idle";
            m_Message = "空闲";
            m_LastProcessed = 0;
            m_LastTotal = 0;
            m_LastBuilt = 0;
            m_LastFailed = 0;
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
            if (m_Cleaning)
            {
                error = "正在清理旧道路，请稍候";
                return false;
            }
            if (m_Job != null && !BridgeGridBuilderSystem.IsFinished(m_Job))
            {
                error = "已有生成任务进行中";
                return false;
            }
            PruneLedger();
            if (m_Ledger.Count > 0)
            {
                error = "已有上次生成的道路，请使用“重新生成”";
                return false;
            }
            return StartBuildInternal(query ?? "", out error);
        }

        public bool Stop(out string error)
        {
            error = null;
            if (m_Cleaning)
            {
                error = "正在清理旧道路，无法停止";
                return false;
            }
            if (m_Job == null || BridgeGridBuilderSystem.IsFinished(m_Job))
            {
                error = "当前没有建设任务";
                return false;
            }
            m_State = "stopping";
            m_Message = "正在停止…";
            m_GridBuilder.Cancel(m_Job);
            return true;
        }

        public bool Regenerate(string query, out string error)
        {
            error = null;
            string safeQuery = query ?? "";
            if (m_Cleaning)
            {
                m_AfterCleanupQuery = safeQuery;
                m_StartAfterCleanup = true;
                m_Message = "清理完成后将重新生成";
                return true;
            }
            if (m_Job != null && !BridgeGridBuilderSystem.IsFinished(m_Job))
            {
                m_RegeneratePending = true;
                m_PendingQuery = safeQuery;
                m_State = "stopping";
                m_Message = "停止当前任务后清理并重新生成…";
                m_GridBuilder.Cancel(m_Job);
                return true;
            }
            BeginCleanup(safeQuery, true);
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
            GridJob job = BuildJobFromPlan(query, out error);
            if (job == null)
            {
                m_State = "failed";
                m_Message = error ?? "规划失败";
                return false;
            }
            PauseSimulation();
            m_Job = job;
            m_LastProcessed = 0;
            m_LastTotal = job.Pieces.Count;
            m_LastBuilt = 0;
            m_LastFailed = 0;
            m_State = "running";
            m_Message = $"开始建设：共 {job.Pieces.Count} 段";
            Mod.Log.Info($"CityMaker build submitted: {job.Pieces.Count} pieces (query='{query}')");
            m_GridBuilder.Submit(job, handlers);
            if (job.Pieces.Count == 0)
            {
                // GridBuilder will finish it as done on the next ToolUpdate.
                m_Message = "规划结果为空（没有可建路段）";
            }
            return true;
        }

        private GridJob BuildJobFromPlan(string query, out string error)
        {
            error = null;
            var request = new BridgeRequest { Method = "GET", Path = "/plan/city" };
            ParseQuery(query, request.Query);
            request.Query["pieces"] = "true";
            request.Query["limit"] = "1";
            BridgeResponse response;
            try
            {
                response = m_Handlers.Handle(request);
            }
            catch (Exception e)
            {
                error = $"规划异常：{e.GetType().Name}: {e.Message}";
                return null;
            }
            if (response == null)
            {
                error = "规划请求未同步返回";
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
            var job = new GridJob
            {
                State = "queued",
                Force = true,
                Snap = 8f,
                GapSeconds = 0.02f,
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

        private void BeginCleanup(string query, bool startAfter)
        {
            PauseSimulation();
            PruneLedger();
            m_CleanupQueue = new List<Entity>(m_Ledger);
            m_CleanupIndex = 0;
            m_CleanupRemoved = 0;
            m_CleanupFailed = 0;
            m_CleanupInFlight = null;
            m_CleanupNotBefore = UnityEngine.Time.realtimeSinceStartup;
            m_Cleaning = true;
            m_StartAfterCleanup = startAfter;
            m_AfterCleanupQuery = query;
            m_State = "cleaning";
            m_Message = $"清理旧道路：0/{m_CleanupQueue.Count}";
            Mod.Log.Info($"CityMaker cleanup started: {m_CleanupQueue.Count} roads");
        }

        private void StepCleanup(float now)
        {
            if (m_CleanupInFlight != null)
            {
                BridgeResponse response = m_CleanupInFlight.WaitForResponse(0);
                if (response == null)
                {
                    return;
                }
                m_CleanupInFlight = null;
                if (response.Status == 200)
                {
                    m_CleanupRemoved++;
                    m_CleanupIndex++;
                    m_CleanupNotBefore = now + CleanupGapSeconds;
                    return;
                }
                string body = Encoding.UTF8.GetString(response.Body);
                if (response.Status == 409 && IsBusyResponse(body))
                {
                    m_CleanupNotBefore = now + CleanupBusyRetrySeconds;
                    return;
                }
                m_CleanupFailed++;
                m_CleanupIndex++;
                m_CleanupNotBefore = now + CleanupGapSeconds;
                return;
            }
            if (now < m_CleanupNotBefore)
            {
                return;
            }
            while (m_CleanupIndex < m_CleanupQueue.Count)
            {
                Entity entity = m_CleanupQueue[m_CleanupIndex];
                if (!EntityManager.Exists(entity)
                    || !EntityManager.HasComponent<Game.Net.Edge>(entity)
                    || EntityManager.HasComponent<Deleted>(entity))
                {
                    m_CleanupIndex++;
                    continue;
                }
                var request = new BridgeRequest { Method = "POST", Path = "/build/demolish" };
                request.Query["index"] = entity.Index.ToString(CultureInfo.InvariantCulture);
                request.Query["version"] = entity.Version.ToString(CultureInfo.InvariantCulture);
                BridgeResponse response = m_Handlers.Handle(request);
                if (response == null)
                {
                    m_CleanupInFlight = request;
                    return;
                }
                if (response.Status == 200)
                {
                    m_CleanupRemoved++;
                    m_CleanupIndex++;
                    m_CleanupNotBefore = now + CleanupGapSeconds;
                    return;
                }
                string body = Encoding.UTF8.GetString(response.Body);
                if (response.Status == 409 && IsBusyResponse(body))
                {
                    m_CleanupNotBefore = now + CleanupBusyRetrySeconds;
                    return;
                }
                m_CleanupFailed++;
                m_CleanupIndex++;
            }
            FinishCleanup();
        }

        private static bool IsBusyResponse(string body)
        {
            return body.IndexOf("in progress", StringComparison.OrdinalIgnoreCase) >= 0
                || body.IndexOf("another build operation", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void FinishCleanup()
        {
            PruneLedger();
            int removed = m_CleanupRemoved;
            int failed = m_CleanupFailed;
            m_Cleaning = false;
            m_CleanupQueue.Clear();
            m_CleanupInFlight = null;
            Mod.Log.Info($"CityMaker cleanup finished: removed={removed} failed={failed} ledger={m_Ledger.Count}");
            if (m_StartAfterCleanup)
            {
                m_StartAfterCleanup = false;
                string nextQuery = m_AfterCleanupQuery;
                m_AfterCleanupQuery = "";
                if (!StartBuildInternal(nextQuery, out string error))
                {
                    m_State = "failed";
                    m_Message = error ?? "重新生成失败";
                    RestoreSimulation();
                }
                return;
            }
            m_State = "done";
            m_Message = $"清理完成：移除 {removed} 段，失败 {failed} 段";
            RestoreSimulation();
        }

        private void FinalizeJob(GridJob job)
        {
            int built = job.Count("ok");
            int failed = job.Count("failed");
            int cancelled = job.Count("cancelled");
            foreach (GridPiece piece in job.Pieces)
            {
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
            m_LastProcessed = job.Pieces.Count;
            m_LastTotal = job.Pieces.Count;
            m_LastBuilt = built;
            m_LastFailed = failed;
            m_Job = null;
            m_State = job.State;
            if (job.State == "done")
            {
                m_Message = $"完成：成功 {built} 段，失败 {failed} 段";
            }
            else if (job.State == "cancelled")
            {
                m_Message = $"已停止：已建 {built} 段，未建 {cancelled} 段，失败 {failed} 段";
            }
            else
            {
                m_Message = $"失败：{job.Error ?? job.Summary ?? "unknown"}";
            }
            Mod.Log.Info($"CityMaker job finished: state={job.State} built={built} failed={failed} cancelled={cancelled} ledger={m_Ledger.Count} note={job.Error}");
            if (m_RegeneratePending)
            {
                m_RegeneratePending = false;
                string query = m_PendingQuery;
                m_PendingQuery = "";
                BeginCleanup(query, true);
                return;
            }
            RestoreSimulation();
        }

        [Preserve]
        protected override void OnUpdate()
        {
            try
            {
                if (m_Job != null && BridgeGridBuilderSystem.IsFinished(m_Job))
                {
                    FinalizeJob(m_Job);
                }
                if (m_Cleaning)
                {
                    StepCleanup(UnityEngine.Time.realtimeSinceStartup);
                }
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"CityMakerBuildSystem error: {e.GetType().Name}: {e.Message}");
            }
        }

        public string StatusJson()
        {
            string state = m_State;
            int processed = m_LastProcessed;
            int total = m_LastTotal;
            int built = m_LastBuilt;
            int failed = m_LastFailed;
            if (m_Cleaning)
            {
                state = "cleaning";
                processed = m_CleanupIndex;
                total = m_CleanupQueue.Count;
                built = m_CleanupRemoved;
                failed = m_CleanupFailed;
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
            var obj = new JObject
            {
                ["state"] = state,
                ["message"] = m_Message ?? "",
                ["processed"] = processed,
                ["total"] = total,
                ["built"] = built,
                ["failed"] = failed,
                ["ledger"] = m_Ledger.Count,
            };
            return obj.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
