using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    public struct CityMakerDefinition : IComponentData
    {
    }

    /// <summary>
    /// Batch CreationDefinition + NetCourse path for city-maker: queues all road
    /// definitions in one frame (so the game treats them as one set and merges
    /// shared endpoints into junctions), waits until consumed, then matches the
    /// newly created edges back to plan pieces for the ledger. Also implements
    /// batch cleanup by marking ledger edges Deleted + Updated in one frame.
    /// </summary>
    public sealed partial class CityMakerBuildSystem
    {
        private const float BatchSettleSeconds = 0.5f;
        private const float BatchMaxWaitSeconds = 60f;
        private const float BatchMatchTolerance = 3.5f;
        private const string BatchNotAppliedMessage = "batch definition not applied by game (blocked by validation or overlapping)";
        private const float BatchCellSize = 32f;

        private EntityArchetype m_DefinitionArchetype;
        private EntityQuery m_PendingDefinitionQuery;
        private readonly Dictionary<string, Entity> m_ResolvedPrefabs = new Dictionary<string, Entity>();
        private readonly HashSet<Entity> m_BeforeEdges = new HashSet<Entity>();
        private readonly List<GridPiece> m_BatchPieces = new List<GridPiece>();
        private bool m_BatchNeedsSubmit;
        private bool m_BatchWaiting;
        private bool m_BatchStopRequested;
        private int m_BatchWaitFrames;
        private float m_BatchWaitStartedAt;
        private float m_BatchSettleStartedAt;
        private int m_BatchProcessed;
        private int m_BatchTotal;
        private int m_BatchSubmitted;
        private bool m_FallbackOverBatch;

        private void InitializeBatch()
        {
            m_PendingDefinitionQuery = GetEntityQuery(
                ComponentType.ReadOnly<CreationDefinition>(),
                ComponentType.ReadOnly<NetCourse>(),
                ComponentType.ReadOnly<Updated>(),
                ComponentType.ReadOnly<CityMakerDefinition>());
        }

        private void ResetBatchState()
        {
            m_BatchPieces.Clear();
            m_BatchNeedsSubmit = false;
            m_BatchWaiting = false;
            m_BatchStopRequested = false;
            m_BatchWaitFrames = 0;
            m_BatchWaitStartedAt = 0f;
            m_BatchSettleStartedAt = -1f;
            m_BatchProcessed = 0;
            m_BatchTotal = 0;
            m_BatchSubmitted = 0;
            m_BeforeEdges.Clear();
        }

        private bool ResolveBatchPrefab(string prefabName, out Entity prefabEntity)
        {
            if (!string.IsNullOrEmpty(prefabName)
                && m_ResolvedPrefabs.TryGetValue(prefabName, out prefabEntity)
                && EntityManager.Exists(prefabEntity))
            {
                return true;
            }
            prefabEntity = Entity.Null;
            if (m_Handlers == null || string.IsNullOrEmpty(prefabName))
            {
                return false;
            }
            if (m_Handlers.TryResolveNetPrefab(prefabName, out prefabEntity))
            {
                m_ResolvedPrefabs[prefabName] = prefabEntity;
                return true;
            }
            return false;
        }

        private static float ElevationValue(float elevation)
        {
            return math.abs(elevation) < 1f ? 0f : elevation;
        }

        private static long BatchCellKey(float x, float z)
        {
            return BatchCellKeyOf((int)math.floor(x / BatchCellSize), (int)math.floor(z / BatchCellSize));
        }

        private static long BatchCellKeyOf(int ix, int iz)
        {
            return ((long)(ix + 4096) << 32) | (uint)(iz + 4096);
        }

        private static float DistanceToPieceXZ(float2 point, GridPiece piece)
        {
            float2 a = new float2(piece.X1, piece.Z1);
            float2 b = new float2(piece.X2, piece.Z2);
            float2 delta = b - a;
            float lengthSq = math.lengthsq(delta);
            if (lengthSq < 1e-6f)
            {
                return math.distance(point, a);
            }
            float t = math.clamp(math.dot(point - a, delta) / lengthSq, 0f, 1f);
            return math.distance(point, a + delta * t);
        }

        private void BeginBatchBuild(GridJob job)
        {
            m_BatchPieces.Clear();
            m_BatchPieces.AddRange(job.Pieces);
            m_BatchTotal = m_BatchPieces.Count;
            m_BatchSubmitted = 0;
            m_BatchProcessed = 0;
            m_BatchWaitFrames = 0;
            m_BatchWaitStartedAt = 0f;
            m_BatchSettleStartedAt = -1f;
            m_BatchWaiting = false;
            m_BatchStopRequested = false;
            m_BatchNeedsSubmit = true;
            m_Failures = new JArray();
            m_LastProcessed = 0;
            m_LastTotal = m_BatchTotal;
            m_LastBuilt = 0;
            m_LastFailed = 0;
            m_State = "running";
            m_Message = $"准备批量提交：共 {m_BatchTotal} 段";
            NotifyStatusChanged();
            Mod.Log.Info($"city-maker batch prepared: {m_BatchTotal} pieces (query plan)");
        }

        private void SubmitBatchDefinitions()
        {
            m_BatchNeedsSubmit = false;
            if (m_Handlers == null)
            {
                m_Handlers = GetHandlers();
            }
            if (m_Handlers == null)
            {
                FailBatch("bridge 尚未就绪");
                return;
            }
            if (m_BatchPieces.Count == 0)
            {
                FinalizeBatch();
                return;
            }
            TerrainSystem terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            TerrainHeightData heightData = terrain.GetHeightData();
            m_BeforeEdges.Clear();
            using (NativeArray<Entity> existing = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < existing.Length; i++)
                {
                    m_BeforeEdges.Add(existing[i]);
                }
            }

            var validPieces = new List<GridPiece>();
            var validPrefabs = new List<Entity>();
            var starts = new List<float3>();
            var ends = new List<float3>();
            foreach (GridPiece piece in m_BatchPieces)
            {
                piece.Status = "pending";
                piece.BuiltRoads.Clear();
                piece.Message = null;
                if (!ResolveBatchPrefab(piece.Prefab, out Entity prefabEntity))
                {
                    piece.Status = "failed";
                    piece.Message = $"unknown prefab '{piece.Prefab}'";
                    continue;
                }
                float3 start = new float3(
                    piece.X1,
                    TerrainUtils.SampleHeight(ref heightData, new float3(piece.X1, 0f, piece.Z1)) + piece.E1,
                    piece.Z1);
                float3 end = new float3(
                    piece.X2,
                    TerrainUtils.SampleHeight(ref heightData, new float3(piece.X2, 0f, piece.Z2)) + piece.E2,
                    piece.Z2);
                if (math.distance(start, end) < 0.5f)
                {
                    piece.Status = "failed";
                    piece.Message = "piece too short";
                    continue;
                }
                validPieces.Add(piece);
                validPrefabs.Add(prefabEntity);
                starts.Add(start);
                ends.Add(end);
            }
            if (validPieces.Count == 0)
            {
                FinalizeBatch();
                return;
            }
            if (!m_DefinitionArchetype.Valid)
            {
                m_DefinitionArchetype = EntityManager.CreateArchetype(
                    ComponentType.ReadWrite<CreationDefinition>(),
                    ComponentType.ReadWrite<NetCourse>(),
                    ComponentType.ReadWrite<Updated>(),
                    ComponentType.ReadWrite<CityMakerDefinition>());
            }
            using (NativeArray<Entity> definitions = EntityManager.CreateEntity(m_DefinitionArchetype, validPieces.Count, Allocator.Temp))
            {
                for (int i = 0; i < validPieces.Count; i++)
                {
                    GridPiece piece = validPieces[i];
                    float3 start = starts[i];
                    float3 end = ends[i];
                    float3 delta = end - start;
                    float length = math.length(delta);
                    float3 tangent = length > 0.001f ? delta / 3f : float3.zero;
                    float e1 = ElevationValue(piece.E1);
                    float e2 = ElevationValue(piece.E2);
                    int seed = unchecked(
                        ((int)math.round(piece.X1 * 31f) * 73856093)
                        ^ ((int)math.round(piece.Z1 * 31f) * 19349663)
                        ^ ((int)math.round(piece.X2 * 31f) * 83492791)
                        ^ ((int)math.round(piece.Z2 * 31f) * 297121507));
                    Entity definition = definitions[i];
                    EntityManager.SetComponentData(definition, new CreationDefinition
                    {
                        m_Prefab = validPrefabs[i],
                        m_SubPrefab = Entity.Null,
                        m_Original = Entity.Null,
                        m_Owner = Entity.Null,
                        m_Attached = Entity.Null,
                        m_Flags = CreationFlags.Permanent,
                        m_RandomSeed = seed,
                    });
                    EntityManager.SetComponentData(definition, new NetCourse
                    {
                        m_StartPosition = new CoursePos
                        {
                            m_Entity = Entity.Null,
                            m_Position = start,
                            m_Rotation = quaternion.identity,
                            m_Elevation = new float2(e1, e1),
                            m_CourseDelta = 0f,
                            m_SplitPosition = 0f,
                            m_Flags = CoursePosFlags.IsFirst,
                            m_ParentMesh = -1,
                        },
                        m_EndPosition = new CoursePos
                        {
                            m_Entity = Entity.Null,
                            m_Position = end,
                            m_Rotation = quaternion.identity,
                            m_Elevation = new float2(e2, e2),
                            m_CourseDelta = 1f,
                            m_SplitPosition = 1f,
                            m_Flags = CoursePosFlags.IsLast,
                            m_ParentMesh = -1,
                        },
                        m_Curve = new Bezier4x3(start, start + tangent, end - tangent, end),
                        m_Elevation = new float2(e1, e2),
                        m_Length = length,
                    });
                }
            }
            m_BatchSubmitted = validPieces.Count;
            m_BatchProcessed = 0;
            m_BatchWaiting = true;
            m_BatchWaitFrames = 0;
            m_BatchWaitStartedAt = UnityEngine.Time.realtimeSinceStartup;
            m_BatchSettleStartedAt = -1f;
            m_Message = $"已提交 {m_BatchSubmitted} 条道路定义，等待游戏应用…";
            Mod.Log.Info($"city-maker batch submitted: {m_BatchSubmitted} definitions (pre-submit failed: {m_BatchTotal - m_BatchSubmitted})");
        }

        private void StepBatchCreate()
        {
            m_BatchWaitFrames++;
            float now = UnityEngine.Time.realtimeSinceStartup;
            int pending = m_PendingDefinitionQuery.CalculateEntityCount();
            m_BatchProcessed = math.clamp(m_BatchSubmitted - pending, 0, m_BatchSubmitted);
            if (m_BatchWaitFrames % 30 == 0 || pending == 0)
            {
                m_Message = $"等待游戏应用：{m_BatchProcessed}/{m_BatchSubmitted}";
            }
            if (pending == 0)
            {
                if (m_BatchSettleStartedAt < 0f)
                {
                    m_BatchSettleStartedAt = now;
                }
                if (now - m_BatchSettleStartedAt >= BatchSettleSeconds)
                {
                    FinalizeBatch();
                }
                return;
            }
            m_BatchSettleStartedAt = -1f;
            float elapsed = now - m_BatchWaitStartedAt;
            if (elapsed > BatchMaxWaitSeconds)
            {
                Mod.Log.Warn($"city-maker batch apply timeout: {pending} definitions still pending after {elapsed:F1}s");
                FinalizeBatch();
            }
        }

        private void FinalizeBatch()
        {
            var cellMap = new Dictionary<long, List<int>>();
            for (int i = 0; i < m_BatchPieces.Count; i++)
            {
                GridPiece piece = m_BatchPieces[i];
                if (piece.Status != "pending")
                {
                    continue;
                }
                float2 a = new float2(piece.X1, piece.Z1);
                float2 b = new float2(piece.X2, piece.Z2);
                float length = math.distance(a, b);
                int samples = math.max(2, (int)math.ceil(length / 8f) + 1);
                for (int s = 0; s < samples; s++)
                {
                    float2 p = math.lerp(a, b, s / (float)(samples - 1));
                    long key = BatchCellKey(p.x, p.y);
                    if (!cellMap.TryGetValue(key, out List<int> list))
                    {
                        list = new List<int>();
                        cellMap[key] = list;
                    }
                    if (!list.Contains(i))
                    {
                        list.Add(i);
                    }
                }
            }

            using (NativeArray<Entity> edges = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < edges.Length; i++)
                {
                    Entity edge = edges[i];
                    if (m_BeforeEdges.Contains(edge) || !EntityManager.HasComponent<Curve>(edge))
                    {
                        continue;
                    }
                    string prefabName = GetRoadPrefabName(edge);
                    if (string.IsNullOrEmpty(prefabName))
                    {
                        continue;
                    }
                    Bezier4x3 curve = EntityManager.GetComponentData<Curve>(edge).m_Bezier;
                    float2 p0 = curve.a.xz;
                    float2 p1 = MathUtils.Position(curve, 0.5f).xz;
                    float2 p2 = curve.d.xz;
                    // Game-created midpoints can drift across a 32 m cell boundary
                    // (e.g. x = -4000), so fall back to the neighbouring cells.
                    int p1x = (int)math.floor(p1.x / BatchCellSize);
                    int p1z = (int)math.floor(p1.y / BatchCellSize);
                    int matched = -1;
                    for (int ring = 0; ring <= 1 && matched < 0; ring++)
                    {
                        for (int dz = -ring; dz <= ring && matched < 0; dz++)
                        {
                            for (int dx = -ring; dx <= ring && matched < 0; dx++)
                            {
                                if (ring == 1 && dx == 0 && dz == 0)
                                {
                                    continue;
                                }
                                if (!cellMap.TryGetValue(BatchCellKeyOf(p1x + dx, p1z + dz), out List<int> candidates))
                                {
                                    continue;
                                }
                                foreach (int index in candidates)
                                {
                                    GridPiece piece = m_BatchPieces[index];
                                    if (!string.Equals(piece.Prefab, prefabName, StringComparison.Ordinal))
                                    {
                                        continue;
                                    }
                                    if (DistanceToPieceXZ(p0, piece) > BatchMatchTolerance
                                        || DistanceToPieceXZ(p1, piece) > BatchMatchTolerance
                                        || DistanceToPieceXZ(p2, piece) > BatchMatchTolerance)
                                    {
                                        continue;
                                    }
                                    matched = index;
                                    break;
                                }
                            }
                        }
                    }
                    if (matched < 0)
                    {
                        continue;
                    }
                    GridPiece matchedPiece = m_BatchPieces[matched];
                    if (matchedPiece.Status == "pending")
                    {
                        matchedPiece.Status = "ok";
                    }
                    matchedPiece.BuiltRoads.Add(edge);
                    if (m_LedgerSet.Add(edge))
                    {
                        m_Ledger.Add(edge);
                    }
                }
            }

            foreach (GridPiece piece in m_BatchPieces)
            {
                if (piece.Status == "pending")
                {
                    piece.Status = "failed";
                    piece.Message = BatchNotAppliedMessage;
                }
            }
            int built = 0;
            int failed = 0;
            var missing = new List<GridPiece>();
            foreach (GridPiece piece in m_BatchPieces)
            {
                if (piece.Status == "ok")
                {
                    built++;
                }
                else
                {
                    failed++;
                    if (piece.Status == "failed" && piece.Message == BatchNotAppliedMessage)
                    {
                        missing.Add(piece);
                    }
                }
            }
            if (missing.Count > 0 && !m_BatchStopRequested && m_Handlers != null)
            {
                var fallbackJob = new GridJob
                {
                    State = "queued",
                    Force = true,
                    Snap = 8f,
                    GapSeconds = 0f,
                };
                foreach (GridPiece piece in missing)
                {
                    piece.Status = "pending";
                    piece.Message = null;
                    piece.BuiltRoads.Clear();
                    fallbackJob.Pieces.Add(piece);
                }
                m_FallbackOverBatch = true;
                m_Job = fallbackJob;
                m_BatchWaiting = false;
                m_BatchNeedsSubmit = false;
                m_State = "running";
                m_Message = $"批量已应用 {built} 段，{missing.Count} 段改走原生管线重试…";
                Mod.Log.Info($"city-maker batch: {built} applied, retrying {missing.Count} via native pipeline");
                m_GridBuilder.Submit(fallbackJob, m_Handlers);
                return;
            }
            var failures = new JArray();
            var failureGroups = new Dictionary<string, int>();
            foreach (GridPiece piece in m_BatchPieces)
            {
                if (piece.Status == "ok")
                {
                    continue;
                }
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
            m_Failures = failures;
            if (failureGroups.Count > 0)
            {
                var lines = new List<string>();
                foreach (KeyValuePair<string, int> pair in failureGroups)
                {
                    lines.Add($"{pair.Value}x {pair.Key}");
                }
                lines.Sort();
                Mod.Log.Warn($"city-maker batch failures ({failed}): " + string.Join(" | ", lines.GetRange(0, System.Math.Min(5, lines.Count))));
            }
            SaveLedger();
            m_LastTotal = m_BatchTotal;
            m_LastProcessed = m_BatchTotal;
            bool stopped = m_BatchStopRequested;
            m_LastBuilt = built;
            m_LastFailed = failed;
            m_Job = null;
            m_BatchWaiting = false;
            m_BatchNeedsSubmit = false;
            m_FallbackOverBatch = false;
            m_BatchPieces.Clear();
            m_BatchTotal = 0;
            m_BatchStopRequested = false;
            m_State = stopped ? "cancelled" : (built == 0 && failed > 0 ? "failed" : "done");
            m_Message = stopped
                ? $"已停止（批量已应用）：成功 {built} 段，失败 {failed} 段"
                : $"完成：成功 {built} 段，失败 {failed} 段";
            Mod.Log.Info($"city-maker batch finished: built={built} failed={failed} ledger={m_Ledger.Count}");
            NotifyStatusChanged();
            RestoreSimulation();
        }

        private void FailBatch(string error)
        {
            m_BatchWaiting = false;
            m_BatchNeedsSubmit = false;
            m_State = "failed";
            m_Message = error ?? "批量提交失败";
            m_LastTotal = m_BatchTotal;
            m_LastProcessed = 0;
            m_LastBuilt = 0;
            m_LastFailed = m_BatchTotal;
            m_Job = null;
            NotifyStatusChanged();
            RestoreSimulation();
        }

        private bool BatchActive => m_BatchNeedsSubmit || m_BatchWaiting;
    }
}
