using System;
using System.Collections.Generic;
using System.Text;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Phase 2: public service buildings placed beside surface roads. Types come
    /// strictly from CityMakerServiceTypes.All and each type uses its own
    /// configured spacing interval; placement reuses BridgeToolSystem's object
    /// tool pipeline.
    /// </summary>
    public sealed partial class CityMakerBuildSystem
    {
        private const float ServiceSpatialCellSize = 64f;
        private const float ServiceRoadOverlapTolerance = 0.05f;
        private const float ServiceBuildingClearance = 1f;
        private const float ServiceTunnelClearance = 2f;
        private const float ServiceCrossTypeClearance = 400f;
        private const float ServiceWorldHalfExtent = 7160f;
        private const int ServiceCandidatesPerCell = 8;
        private const int ServiceCandidateBudgetPerType = 600;

        private sealed class ServiceTypeAsset
        {
            public string PrefabName;
            public string Label;
            public Entity PrefabEntity;
            public PrefabBase Prefab;
            public float Width;
            public float Depth;
            public float Radius;
            public bool Missing;
        }

        private sealed class ServiceSlot
        {
            public Entity Edge;
            public Bezier4x3 Bezier;
            public float Length;
            public float RoadWidth;
            public float MidX;
            public float MidZ;
            public int TypeIndex;
        }

        private sealed class ServiceRoadCandidateEntry
        {
            public Entity Edge;
            public Bezier4x3 Bezier;
            public float Length;
            public float RoadWidth;
            public float MidX;
            public float MidZ;
        }

        private sealed class ServiceRoadSample
        {
            public Entity Edge;
            public float2 Position;
            public float HalfWidth;
        }

        private sealed class ServiceBuildingCircle
        {
            public float2 Center;
            public float Radius;
        }

        private sealed class ServicePlacedPoint
        {
            public float2 Center;
            public int TypeIndex;
        }

        private sealed class ServicePlacementAttempt
        {
            public ServiceTypeAsset Type;
            public ServiceSlot Slot;
            public float3 Position;
            public quaternion Rotation;
            public float RotationDegrees;
            public bool Left;
        }

        private sealed class ServiceJob
        {
            public List<ServiceSlot> Slots = new List<ServiceSlot>();
            public int SlotIndex;
            public int Processed;
            public int Built;
            public int Failed;
            public bool StopRequested;
            public string Message = "";
            public JArray Failures = new JArray();
            public List<ServicePlacementAttempt> Attempts = new List<ServicePlacementAttempt>();
            public int AttemptIndex;
            public BridgeRequest Request;
            public int WaitFrames;
            public bool SlotPrepared;
            public Dictionary<long, List<ServiceRoadSample>> RoadSamples = new Dictionary<long, List<ServiceRoadSample>>();
            public Dictionary<long, List<ServiceRoadSample>> Tunnels = new Dictionary<long, List<ServiceRoadSample>>();
            public Dictionary<long, List<ServiceBuildingCircle>> Buildings = new Dictionary<long, List<ServiceBuildingCircle>>();
            public List<ServicePlacedPoint> PlacedServices = new List<ServicePlacedPoint>();
            public int[] TypeSpacings;
        }

        private EntityQuery m_ServiceBuildingQuery;
        private readonly Dictionary<string, ServiceTypeAsset> m_ServiceAssets =
            new Dictionary<string, ServiceTypeAsset>(StringComparer.OrdinalIgnoreCase);
        private ServiceJob m_ServiceJob;
        private string m_ServiceState = "idle";
        private string m_ServiceMessage = "空闲";
        private int m_ServiceProcessed;
        private int m_ServiceTotal;
        private int m_ServiceFailed;
        private int m_ServiceBuiltTotal;
        private JArray m_ServiceFailures = new JArray();
        private JArray m_ServiceRecords = new JArray();
        private bool m_ServicesGenerated;

        private void InitializeServices()
        {
            m_ServiceBuildingQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<Game.Buildings.Building>(),
                    ComponentType.ReadOnly<Game.Objects.Transform>(),
                    ComponentType.ReadOnly<PrefabRef>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Game.Tools.Temp>(),
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Owner>(),
                },
            });
        }

        private void ResetServiceState()
        {
            m_ServiceJob = null;
            m_ServiceAssets.Clear();
            m_ServiceState = "idle";
            m_ServiceMessage = "空闲";
            m_ServiceProcessed = 0;
            m_ServiceTotal = 0;
            m_ServiceFailed = 0;
            m_ServiceBuiltTotal = 0;
            m_ServiceFailures = new JArray();
            m_ServiceRecords = new JArray();
            m_ServicesGenerated = false;
        }

        private void ResetLoadedServiceLedger()
        {
            m_ServiceRecords = new JArray();
            m_ServicesGenerated = false;
            m_ServiceBuiltTotal = 0;
        }

        public bool StartServices(string query, out string error)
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
            if (m_ServicesGenerated)
            {
                error = "当前城市已生成过公共服务，请重开新地图再次生成";
                return false;
            }
            if (IsBusy)
            {
                error = "已有生成任务进行中";
                return false;
            }
            PruneLedger();
            if (m_Ledger.Count == 0)
            {
                error = "请先在「道路」页生成道路";
                return false;
            }
            RequestHandlers handlers = GetHandlers();
            if (handlers == null)
            {
                error = "bridge 尚未就绪";
                return false;
            }
            m_Handlers = handlers;

            CityMakerConfig config = CityMakerConfig.Load();
            var spacings = new int[CityMakerServiceTypes.All.Length];
            for (int i = 0; i < CityMakerServiceTypes.All.Length; i++)
            {
                CityMakerServiceTypes.ServiceType type = CityMakerServiceTypes.All[i];
                int value = config != null ? config.GetServiceSpacing(type.ConfigKey) : 0;
                if (value <= 0)
                {
                    value = type.DefaultSpacing;
                }
                spacings[i] = CityPlanLimits.ClampServiceSpacing(value);
            }
            if (!string.IsNullOrEmpty(query))
            {
                var queryRequest = new BridgeRequest();
                ParseQuery(query, queryRequest.Query);
                if (queryRequest.TryGetInt("serviceSpacing", out int overrideSpacing) && overrideSpacing > 0)
                {
                    for (int i = 0; i < spacings.Length; i++)
                    {
                        spacings[i] = overrideSpacing;
                    }
                }
                for (int i = 0; i < CityMakerServiceTypes.All.Length; i++)
                {
                    if (queryRequest.TryGetInt(CityMakerServiceTypes.All[i].ConfigKey, out int typeSpacing)
                        && typeSpacing > 0)
                    {
                        spacings[i] = typeSpacing;
                    }
                }
            }
            for (int i = 0; i < spacings.Length; i++)
            {
                spacings[i] = CityPlanLimits.ClampServiceSpacing(spacings[i]);
            }

            PauseSimulation();
            try
            {
                ServiceJob job = BuildServiceJob(spacings);
                if (job == null || job.Slots.Count == 0)
                {
                    error = "未找到可用的地面道路";
                    RestoreSimulation();
                    return false;
                }
                m_ServiceJob = job;
                m_ServiceState = "running";
                m_ServiceMessage = $"正在建设公共服务 0/{job.Slots.Count}…";
                job.Message = m_ServiceMessage;
                m_ServiceProcessed = 0;
                m_ServiceTotal = job.Slots.Count;
                m_ServiceFailed = 0;
                m_ServiceFailures = new JArray();
                MarkLedgerDirty("services started");
                if (!string.IsNullOrEmpty(m_LedgerSaveError))
                {
                    error = $"当前城市账本保存失败，已阻止生成：{m_LedgerSaveError}";
                    m_ServiceJob = null;
                    m_ServiceState = "failed";
                    m_ServiceMessage = error;
                    RestoreSimulation();
                    NotifyStatusChanged();
                    return false;
                }
                Mod.Log.Info($"city-maker services started: {job.Slots.Count} slots");
                NotifyStatusChanged();
                return true;
            }
            catch (Exception e)
            {
                m_ServiceJob = null;
                m_ServiceState = "failed";
                m_ServiceMessage = $"公共服务规划异常：{e.GetType().Name}: {e.Message}";
                RestoreSimulation();
                NotifyStatusChanged();
                error = m_ServiceMessage;
                Mod.Log.Warn($"city-maker services start error: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        private ServiceJob BuildServiceJob(int[] spacings)
        {
            var job = new ServiceJob
            {
                TypeSpacings = spacings,
            };
            var entries = new List<ServiceRoadCandidateEntry>();
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            using (NativeArray<Entity> edges = m_RoadEdgeQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity edge in edges)
                {
                    if (EntityManager.HasComponent<Deleted>(edge)
                        || EntityManager.HasComponent<Owner>(edge)
                        || !EntityManager.HasComponent<Curve>(edge)
                        || !EntityManager.HasComponent<PrefabRef>(edge))
                    {
                        continue;
                    }
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(edge);
                    Entity prefabEntity = prefabRef.m_Prefab;
                    if (prefabEntity == Entity.Null
                        || !EntityManager.Exists(prefabEntity)
                        || !EntityManager.HasComponent<RoadData>(prefabEntity))
                    {
                        continue;
                    }
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(prefabEntity);
                    string prefabName = prefab != null ? prefab.name : "";
                    Curve curve = EntityManager.GetComponentData<Curve>(edge);
                    float length = curve.m_Length;
                    if (!(length > 4f))
                    {
                        continue;
                    }
                    float roadWidth = 16f;
                    if (EntityManager.HasComponent<NetGeometryData>(prefabEntity))
                    {
                        roadWidth = EntityManager.GetComponentData<NetGeometryData>(prefabEntity).m_DefaultWidth;
                        if (!(roadWidth > 4f))
                        {
                            roadWidth = 16f;
                        }
                    }

                    bool tunnel = false;
                    bool elevated = false;
                    if (EntityManager.HasComponent<Composition>(edge))
                    {
                        Composition composition = EntityManager.GetComponentData<Composition>(edge);
                        if (composition.m_Edge != Entity.Null
                            && EntityManager.Exists(composition.m_Edge)
                            && EntityManager.HasComponent<NetCompositionData>(composition.m_Edge))
                        {
                            CompositionFlags flags =
                                EntityManager.GetComponentData<NetCompositionData>(composition.m_Edge).m_Flags;
                            tunnel = (flags.m_General & CompositionFlags.General.Tunnel) != 0;
                            elevated = (flags.m_General & CompositionFlags.General.Elevated) != 0;
                        }
                    }
                    if (EntityManager.HasComponent<Game.Net.Elevation>(edge))
                    {
                        float2 elevation = EntityManager.GetComponentData<Game.Net.Elevation>(edge).m_Elevation;
                        if (elevation.x < -0.5f || elevation.y < -0.5f)
                        {
                            tunnel = true;
                        }
                        if (elevation.x > 0.5f || elevation.y > 0.5f)
                        {
                            elevated = true;
                        }
                    }

                    if (tunnel)
                    {
                        AddRoadSamples(job.Tunnels, edge, curve.m_Bezier, length, roadWidth);
                    }
                    else
                    {
                        AddRoadSamples(job.RoadSamples, edge, curve.m_Bezier, length, roadWidth);
                    }
                    if (tunnel || elevated || length < 30f)
                    {
                        continue;
                    }
                    if (prefabName.IndexOf("Highway", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    Bezier4x3 bezier = curve.m_Bezier;
                    float3 mid = MathUtils.Position(bezier, 0.5f);
                    entries.Add(new ServiceRoadCandidateEntry
                    {
                        Edge = edge,
                        Bezier = bezier,
                        Length = length,
                        RoadWidth = roadWidth,
                        MidX = mid.x,
                        MidZ = mid.z,
                    });
                }
            }

            int typeCount = System.Math.Min(spacings.Length, CityMakerServiceTypes.All.Length);
            for (int typeIndex = 0; typeIndex < typeCount; typeIndex++)
            {
                int spacingValue = spacings[typeIndex];
                if (spacingValue <= 0)
                {
                    continue;
                }
                float spacing = spacingValue;
                float2 anchor = ServiceTypeAnchor(typeIndex);
                var cells = new Dictionary<long, List<ServiceRoadCandidateEntry>>();
                foreach (ServiceRoadCandidateEntry entry in entries)
                {
                    int cx = (int)math.floor((entry.MidX - anchor.x) / spacing);
                    int cz = (int)math.floor((entry.MidZ - anchor.y) / spacing);
                    long key = ServiceCellKey(cx, cz);
                    if (!cells.TryGetValue(key, out List<ServiceRoadCandidateEntry> cell))
                    {
                        cell = new List<ServiceRoadCandidateEntry>();
                        cells[key] = cell;
                    }
                    cell.Add(entry);
                }
                float minCandidateGap = spacing / 5f;
                int maxPerCell = System.Math.Max(1,
                    System.Math.Min(ServiceCandidatesPerCell,
                        ServiceCandidateBudgetPerType / System.Math.Max(1, cells.Count)));
                foreach (List<ServiceRoadCandidateEntry> cell in cells.Values)
                {
                    cell.Sort((a, b) =>
                    {
                        float da = math.distance(new float2(a.MidX, a.MidZ), anchor);
                        float db = math.distance(new float2(b.MidX, b.MidZ), anchor);
                        return da.CompareTo(db);
                    });
                    var chosen = new List<ServiceRoadCandidateEntry>();
                    foreach (ServiceRoadCandidateEntry entry in cell)
                    {
                        float2 point = new float2(entry.MidX, entry.MidZ);
                        bool dispersed = true;
                        foreach (ServiceRoadCandidateEntry picked in chosen)
                        {
                            if (math.distance(point, new float2(picked.MidX, picked.MidZ)) < minCandidateGap)
                            {
                                dispersed = false;
                                break;
                            }
                        }
                        if (!dispersed)
                        {
                            continue;
                        }
                        chosen.Add(entry);
                        job.Slots.Add(new ServiceSlot
                        {
                            Edge = entry.Edge,
                            Bezier = entry.Bezier,
                            Length = entry.Length,
                            RoadWidth = entry.RoadWidth,
                            MidX = entry.MidX,
                            MidZ = entry.MidZ,
                            TypeIndex = typeIndex,
                        });
                        if (chosen.Count >= maxPerCell)
                        {
                            break;
                        }
                    }
                }
            }

            var typeRadii = new float[CityMakerServiceTypes.All.Length];
            for (int i = 0; i < CityMakerServiceTypes.All.Length; i++)
            {
                ServiceTypeAsset asset = ResolveServiceAsset(CityMakerServiceTypes.All[i]);
                typeRadii[i] = asset.Missing ? 0f : asset.Radius;
            }
            job.Slots.Sort((a, b) =>
            {
                int spacingA = job.TypeSpacings != null && a.TypeIndex >= 0 && a.TypeIndex < job.TypeSpacings.Length
                    ? job.TypeSpacings[a.TypeIndex]
                    : 0;
                int spacingB = job.TypeSpacings != null && b.TypeIndex >= 0 && b.TypeIndex < job.TypeSpacings.Length
                    ? job.TypeSpacings[b.TypeIndex]
                    : 0;
                int bySpacing = spacingB.CompareTo(spacingA);
                if (bySpacing != 0)
                {
                    return bySpacing;
                }
                float radiusA = a.TypeIndex >= 0 && a.TypeIndex < typeRadii.Length ? typeRadii[a.TypeIndex] : 0f;
                float radiusB = b.TypeIndex >= 0 && b.TypeIndex < typeRadii.Length ? typeRadii[b.TypeIndex] : 0f;
                int byRadius = radiusB.CompareTo(radiusA);
                if (byRadius != 0)
                {
                    return byRadius;
                }
                float2 anchorA = ServiceTypeAnchor(a.TypeIndex);
                float2 anchorB = ServiceTypeAnchor(b.TypeIndex);
                float distanceA = math.distance(new float2(a.MidX, a.MidZ), anchorA);
                float distanceB = math.distance(new float2(b.MidX, b.MidZ), anchorB);
                int byAnchor = distanceA.CompareTo(distanceB);
                if (byAnchor != 0)
                {
                    return byAnchor;
                }
                int byZ = a.MidZ.CompareTo(b.MidZ);
                if (byZ != 0)
                {
                    return byZ;
                }
                int byX = a.MidX.CompareTo(b.MidX);
                return byX != 0 ? byX : a.TypeIndex.CompareTo(b.TypeIndex);
            });

            AddExistingBuildingsToServiceIndex(job.Buildings);
            return job;
        }

        private static float2 ServiceTypeAnchor(int typeIndex)
        {
            float fx = ((typeIndex + 0.5f) * 0.6180339887f) % 1f;
            float fz = ((typeIndex + 0.5f) * 0.3819660113f) % 1f;
            if (fx < 0f) fx += 1f;
            if (fz < 0f) fz += 1f;
            return new float2((fx - 0.5f) * 10000f, (fz - 0.5f) * 10000f);
        }

        private static float2 ServiceTangentOf(Bezier4x3 bezier)
        {
            return math.normalizesafe(MathUtils.Tangent(bezier, 0.5f).xz);
        }

        private void AddRoadSamples(
            Dictionary<long, List<ServiceRoadSample>> index,
            Entity edge,
            Bezier4x3 bezier,
            float length,
            float roadWidth)
        {
            int steps = math.clamp((int)math.ceil(length / 25f), 3, 17);
            for (int i = 0; i < steps; i++)
            {
                float t = steps > 1 ? i / (float)(steps - 1) : 0.5f;
                float3 p = MathUtils.Position(bezier, t);
                var sample = new ServiceRoadSample
                {
                    Edge = edge,
                    Position = new float2(p.x, p.z),
                    HalfWidth = roadWidth * 0.5f,
                };
                long key = ServiceCellKey((int)math.floor(p.x / ServiceSpatialCellSize), (int)math.floor(p.z / ServiceSpatialCellSize));
                if (!index.TryGetValue(key, out List<ServiceRoadSample> list))
                {
                    list = new List<ServiceRoadSample>();
                    index[key] = list;
                }
                list.Add(sample);
            }
        }

        private void AddExistingBuildingsToServiceIndex(Dictionary<long, List<ServiceBuildingCircle>> index)
        {
            using (NativeArray<Entity> entities = m_ServiceBuildingQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!EntityManager.HasComponent<Game.Objects.Transform>(entity)
                        || !EntityManager.HasComponent<PrefabRef>(entity))
                    {
                        continue;
                    }
                    Game.Objects.Transform transform = EntityManager.GetComponentData<Game.Objects.Transform>(entity);
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
                    float radius = 8f;
                    if (prefabRef.m_Prefab != Entity.Null
                        && EntityManager.Exists(prefabRef.m_Prefab)
                        && EntityManager.HasComponent<BuildingData>(prefabRef.m_Prefab))
                    {
                        int2 lot = EntityManager.GetComponentData<BuildingData>(prefabRef.m_Prefab).m_LotSize;
                        if (lot.x > 0 && lot.y > 0)
                        {
                            radius = 0.5f * math.length(new float2(lot.x * 8f, lot.y * 8f));
                        }
                    }
                    AddServiceBuildingCircle(index, new ServiceBuildingCircle
                    {
                        Center = new float2(transform.m_Position.x, transform.m_Position.z),
                        Radius = radius + 0.5f,
                    });
                }
            }
        }

        private static long ServiceCellKey(int ix, int iz)
        {
            return ((long)(ix + 2048) << 32) | (uint)(iz + 2048);
        }

        private static void AddServiceBuildingCircle(
            Dictionary<long, List<ServiceBuildingCircle>> index,
            ServiceBuildingCircle circle)
        {
            int ix0 = (int)math.floor((circle.Center.x - circle.Radius) / ServiceSpatialCellSize);
            int ix1 = (int)math.floor((circle.Center.x + circle.Radius) / ServiceSpatialCellSize);
            int iz0 = (int)math.floor((circle.Center.y - circle.Radius) / ServiceSpatialCellSize);
            int iz1 = (int)math.floor((circle.Center.y + circle.Radius) / ServiceSpatialCellSize);
            for (int ix = ix0; ix <= ix1; ix++)
            {
                for (int iz = iz0; iz <= iz1; iz++)
                {
                    long key = ServiceCellKey(ix, iz);
                    if (!index.TryGetValue(key, out List<ServiceBuildingCircle> list))
                    {
                        list = new List<ServiceBuildingCircle>();
                        index[key] = list;
                    }
                    list.Add(circle);
                }
            }
        }

        private ServiceTypeAsset ResolveServiceAsset(CityMakerServiceTypes.ServiceType type)
        {
            if (m_ServiceAssets.TryGetValue(type.Prefab, out ServiceTypeAsset cached))
            {
                if (cached.Missing || (cached.PrefabEntity != Entity.Null && EntityManager.Exists(cached.PrefabEntity)))
                {
                    return cached;
                }
            }
            var asset = new ServiceTypeAsset
            {
                PrefabName = type.Prefab,
                Label = type.Label,
            };
            m_ServiceAssets[type.Prefab] = asset;
            RequestHandlers handlers = m_Handlers ?? GetHandlers();
            if (handlers != null
                && handlers.TryResolveBuildingPrefab(type.Prefab, out Entity prefabEntity, out PrefabBase prefab)
                && EntityManager.HasComponent<BuildingData>(prefabEntity))
            {
                BuildingData buildingData = EntityManager.GetComponentData<BuildingData>(prefabEntity);
                int2 lot = buildingData.m_LotSize;
                if (lot.x <= 0 || lot.y <= 0)
                {
                    lot = new int2(4, 4);
                }
                asset.PrefabEntity = prefabEntity;
                asset.Prefab = prefab;
                asset.Width = lot.x * 8f;
                asset.Depth = lot.y * 8f;
                asset.Radius = 0.5f * math.length(new float2(asset.Width, asset.Depth));
                return asset;
            }
            asset.Missing = true;
            return asset;
        }

        private static void ServiceFootprintBounds(
            float3 center,
            float2 tangent,
            float2 normal,
            float width,
            float depth,
            out float minX,
            out float maxX,
            out float minZ,
            out float maxZ)
        {
            float hw = width * 0.5f;
            float hd = depth * 0.5f;
            minX = float.MaxValue;
            maxX = float.MinValue;
            minZ = float.MaxValue;
            maxZ = float.MinValue;
            for (int ix = -1; ix <= 1; ix += 2)
            {
                for (int iz = -1; iz <= 1; iz += 2)
                {
                    float2 corner = new float2(center.x, center.z)
                        + tangent * (ix * hw)
                        + normal * (iz * hd);
                    minX = math.min(minX, corner.x);
                    maxX = math.max(maxX, corner.x);
                    minZ = math.min(minZ, corner.y);
                    maxZ = math.max(maxZ, corner.y);
                }
            }
        }

        private static bool ServiceFootprintHasWater(
            ref WaterSurfaceData<SurfaceWater> surface,
            float3 center,
            float2 tangent,
            float2 normal,
            float width,
            float depth)
        {
            float hw = width * 0.5f;
            float hd = depth * 0.5f;
            float2 c = new float2(center.x, center.z);
            for (int ix = -1; ix <= 1; ix++)
            {
                for (int iz = -1; iz <= 1; iz++)
                {
                    float2 p = c + tangent * (ix * hw) + normal * (iz * hd);
                    if (WaterUtils.SampleDepth(ref surface, new float3(p.x, 0f, p.y)) > 0.05f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool ServiceFootprintBlockedByRoad(
            ServiceSlot slot,
            float3 center,
            float2 tangent,
            float2 normal,
            ServiceTypeAsset asset,
            Dictionary<long, List<ServiceRoadSample>> index)
        {
            if (index == null || index.Count == 0)
            {
                return false;
            }
            ServiceFootprintBounds(center, tangent, normal, asset.Width, asset.Depth,
                out float minX, out float maxX, out float minZ, out float maxZ);
            float pad = 26f;
            int ix0 = (int)math.floor((minX - pad) / ServiceSpatialCellSize);
            int ix1 = (int)math.floor((maxX + pad) / ServiceSpatialCellSize);
            int iz0 = (int)math.floor((minZ - pad) / ServiceSpatialCellSize);
            int iz1 = (int)math.floor((maxZ + pad) / ServiceSpatialCellSize);
            float hw = asset.Width * 0.5f;
            float hd = asset.Depth * 0.5f;
            float2 c = new float2(center.x, center.z);
            for (int ix = ix0; ix <= ix1; ix++)
            {
                for (int iz = iz0; iz <= iz1; iz++)
                {
                    if (!index.TryGetValue(ServiceCellKey(ix, iz), out List<ServiceRoadSample> samples))
                    {
                        continue;
                    }
                    foreach (ServiceRoadSample sample in samples)
                    {
                        if (sample.Edge == slot.Edge)
                        {
                            continue;
                        }
                        float2 delta = sample.Position - c;
                        float du = math.abs(math.dot(delta, tangent)) - hw;
                        float dv = math.abs(math.dot(delta, normal)) - hd;
                        float distance;
                        if (du <= 0f && dv <= 0f)
                        {
                            distance = 0f;
                        }
                        else
                        {
                            float ox = math.max(du, 0f);
                            float oz = math.max(dv, 0f);
                            distance = math.sqrt(ox * ox + oz * oz);
                        }
                        if (distance < sample.HalfWidth - ServiceRoadOverlapTolerance)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool ServiceFootprintBlockedByTunnel(
            float3 center,
            float2 tangent,
            float2 normal,
            ServiceTypeAsset asset,
            Dictionary<long, List<ServiceRoadSample>> tunnels)
        {
            if (tunnels == null || tunnels.Count == 0)
            {
                return false;
            }
            ServiceFootprintBounds(center, tangent, normal, asset.Width, asset.Depth,
                out float minX, out float maxX, out float minZ, out float maxZ);
            float pad = 26f;
            int ix0 = (int)math.floor((minX - pad) / ServiceSpatialCellSize);
            int ix1 = (int)math.floor((maxX + pad) / ServiceSpatialCellSize);
            int iz0 = (int)math.floor((minZ - pad) / ServiceSpatialCellSize);
            int iz1 = (int)math.floor((maxZ + pad) / ServiceSpatialCellSize);
            float hw = asset.Width * 0.5f;
            float hd = asset.Depth * 0.5f;
            float2 c = new float2(center.x, center.z);
            for (int ix = ix0; ix <= ix1; ix++)
            {
                for (int iz = iz0; iz <= iz1; iz++)
                {
                    if (!tunnels.TryGetValue(ServiceCellKey(ix, iz), out List<ServiceRoadSample> samples))
                    {
                        continue;
                    }
                    foreach (ServiceRoadSample sample in samples)
                    {
                        float2 delta = sample.Position - c;
                        float du = math.abs(math.dot(delta, tangent)) - hw;
                        float dv = math.abs(math.dot(delta, normal)) - hd;
                        float distance;
                        if (du <= 0f && dv <= 0f)
                        {
                            distance = 0f;
                        }
                        else
                        {
                            float ox = math.max(du, 0f);
                            float oz = math.max(dv, 0f);
                            distance = math.sqrt(ox * ox + oz * oz);
                        }
                        if (distance < sample.HalfWidth + ServiceTunnelClearance)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool ServiceFootprintBlockedByBuilding(
            float3 center,
            float2 tangent,
            float2 normal,
            ServiceTypeAsset asset,
            Dictionary<long, List<ServiceBuildingCircle>> index)
        {
            if (index == null || index.Count == 0)
            {
                return false;
            }
            ServiceFootprintBounds(center, tangent, normal, asset.Width, asset.Depth,
                out float minX, out float maxX, out float minZ, out float maxZ);
            float expand = asset.Radius;
            int ix0 = (int)math.floor((minX - expand) / ServiceSpatialCellSize);
            int ix1 = (int)math.floor((maxX + expand) / ServiceSpatialCellSize);
            int iz0 = (int)math.floor((minZ - expand) / ServiceSpatialCellSize);
            int iz1 = (int)math.floor((maxZ + expand) / ServiceSpatialCellSize);
            float2 c = new float2(center.x, center.z);
            for (int ix = ix0; ix <= ix1; ix++)
            {
                for (int iz = iz0; iz <= iz1; iz++)
                {
                    if (!index.TryGetValue(ServiceCellKey(ix, iz), out List<ServiceBuildingCircle> circles))
                    {
                        continue;
                    }
                    foreach (ServiceBuildingCircle circle in circles)
                    {
                        if (math.distance(c, circle.Center) < asset.Radius + circle.Radius + ServiceBuildingClearance)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool ServicePositionBlockedBySpacing(
            ServiceJob job,
            float3 position,
            int typeIndex,
            int spacing)
        {
            if (job.PlacedServices == null || job.PlacedServices.Count == 0)
            {
                return false;
            }
            float2 point = new float2(position.x, position.z);
            foreach (ServicePlacedPoint placed in job.PlacedServices)
            {
                float distance = math.distance(point, placed.Center);
                if (placed.TypeIndex == typeIndex)
                {
                    if (distance < spacing - 0.5f)
                    {
                        return true;
                    }
                }
                else if (distance < ServiceCrossTypeClearance)
                {
                    return true;
                }
            }
            return false;
        }

        private void PrepareServiceSlot(ServiceJob job)
        {
            job.Attempts.Clear();
            job.AttemptIndex = 0;
            if (job.SlotIndex >= job.Slots.Count || job.SlotIndex < 0)
            {
                return;
            }
            ServiceSlot slot = job.Slots[job.SlotIndex];
            if (slot.TypeIndex < 0 || slot.TypeIndex >= CityMakerServiceTypes.All.Length)
            {
                return;
            }
            CityMakerServiceTypes.ServiceType type = CityMakerServiceTypes.All[slot.TypeIndex];
            ServiceTypeAsset asset = ResolveServiceAsset(type);
            if (asset.Missing)
            {
                RecordServiceFailure(job, asset.PrefabName, asset.Label, slot.MidX, slot.MidZ, "预制体不存在");
                job.Failed++;
                return;
            }
            if (asset.Width <= 0f || asset.Depth <= 0f)
            {
                return;
            }
            float2 tangent = ServiceTangentOf(slot.Bezier);
            if (math.lengthsq(tangent) < 0.25f)
            {
                return;
            }
            float2 leftNormal = new float2(-tangent.y, tangent.x);
            float3 mid = MathUtils.Position(slot.Bezier, 0.5f);

            TerrainSystem terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            TerrainHeightData heightData = terrain.GetHeightData();
            WaterSystem water = World.GetOrCreateSystemManaged<WaterSystem>();
            WaterSurfaceData<SurfaceWater> surfaceData = water.GetSurfaceData(out JobHandle waterDeps);
            waterDeps.Complete();

            int typeSpacing = job.TypeSpacings != null && slot.TypeIndex < job.TypeSpacings.Length
                ? job.TypeSpacings[slot.TypeIndex]
                : CityPlanLimits.MinServiceSpacing;
            bool preferLeft = (job.SlotIndex & 1) == 0;
            for (int pass = 0; pass < 2; pass++)
            {
                bool left = (pass == 0) == preferLeft;
                float2 normal = left ? leftNormal : -leftNormal;
                float distance = slot.RoadWidth * 0.5f + asset.Depth * 0.5f;
                float3 position = new float3(
                    mid.x + normal.x * distance,
                    0f,
                    mid.z + normal.y * distance);
                ServiceFootprintBounds(position, tangent, normal, asset.Width, asset.Depth,
                    out float minX, out float maxX, out float minZ, out float maxZ);
                if (minX < -ServiceWorldHalfExtent || maxX > ServiceWorldHalfExtent
                    || minZ < -ServiceWorldHalfExtent || maxZ > ServiceWorldHalfExtent)
                {
                    continue;
                }
                if (ServicePositionBlockedBySpacing(job, position, slot.TypeIndex, typeSpacing))
                {
                    continue;
                }
                position.y = TerrainUtils.SampleHeight(ref heightData, position);
                if (ServiceFootprintHasWater(ref surfaceData, position, tangent, normal, asset.Width, asset.Depth))
                {
                    continue;
                }
                if (ServiceFootprintBlockedByRoad(slot, position, tangent, normal, asset, job.RoadSamples))
                {
                    continue;
                }
                if (ServiceFootprintBlockedByTunnel(position, tangent, normal, asset, job.Tunnels))
                {
                    continue;
                }
                if (ServiceFootprintBlockedByBuilding(position, tangent, normal, asset, job.Buildings))
                {
                    continue;
                }
                float2 facing = -normal;
                quaternion rotation = Game.Tools.ToolUtils.CalculateRotation(facing);
                float rotationDegrees = math.degrees(math.atan2(facing.x, facing.y));
                job.Attempts.Add(new ServicePlacementAttempt
                {
                    Type = asset,
                    Slot = slot,
                    Position = position,
                    Rotation = rotation,
                    RotationDegrees = rotationDegrees,
                    Left = left,
                });
            }
        }

        private void RecordServiceFailure(ServiceJob job, string prefab, string label, float x, float z, string error)
        {
            if (job.Failures.Count >= 20)
            {
                return;
            }
            job.Failures.Add(new JObject
            {
                ["prefab"] = prefab ?? "",
                ["label"] = label ?? "",
                ["x"] = System.Math.Round(x, 1),
                ["z"] = System.Math.Round(z, 1),
                ["error"] = Truncate(error ?? "", 160),
            });
        }

        private static string ServiceResponseError(BridgeResponse response)
        {
            if (response == null)
            {
                return "无响应";
            }
            try
            {
                if (response.Body != null && response.Body.Length > 0)
                {
                    JObject obj = JObject.Parse(Encoding.UTF8.GetString(response.Body));
                    string error = obj.Value<string>("error");
                    if (!string.IsNullOrEmpty(error))
                    {
                        return error;
                    }
                }
            }
            catch
            {
                // Fall back to the HTTP status below.
            }
            return $"HTTP {response.Status}";
        }

        private void FinishServiceSlot(ServiceJob job)
        {
            job.Processed++;
            job.SlotIndex++;
            job.SlotPrepared = false;
            job.Attempts.Clear();
            job.AttemptIndex = 0;
            job.Message = $"正在建设公共服务 {job.Processed}/{job.Slots.Count}…";
        }

        private void RecordServiceSuccess(ServiceJob job, ServicePlacementAttempt attempt)
        {
            job.Built++;
            m_ServiceRecords.Add(new JObject
            {
                ["prefab"] = attempt.Type.PrefabName,
                ["label"] = attempt.Type.Label,
                ["x"] = System.Math.Round(attempt.Position.x, 2),
                ["z"] = System.Math.Round(attempt.Position.z, 2),
                ["rotation"] = System.Math.Round(attempt.RotationDegrees, 1),
            });
            AddServiceBuildingCircle(job.Buildings, new ServiceBuildingCircle
            {
                Center = new float2(attempt.Position.x, attempt.Position.z),
                Radius = attempt.Type.Radius + 0.5f,
            });
            job.PlacedServices.Add(new ServicePlacedPoint
            {
                Center = new float2(attempt.Position.x, attempt.Position.z),
                TypeIndex = attempt.Slot.TypeIndex,
            });
        }

        private void StepServices()
        {
            ServiceJob job = m_ServiceJob;
            if (job == null)
            {
                return;
            }
            if (job.Request != null)
            {
                job.WaitFrames++;
                if (!job.Request.IsCompleted)
                {
                    if (job.WaitFrames < 600)
                    {
                        return;
                    }
                    ServicePlacementAttempt timedOut = job.Attempts[job.AttemptIndex];
                    job.Request.Cancel();
                    job.Request = null;
                    RecordServiceFailure(job, timedOut.Type.PrefabName, timedOut.Type.Label,
                        timedOut.Position.x, timedOut.Position.z, "放置超时");
                    job.Failed++;
                    job.AttemptIndex++;
                    if (job.AttemptIndex >= job.Attempts.Count)
                    {
                        FinishServiceSlot(job);
                        NotifyStatusChanged();
                        return;
                    }
                }
                else
                {
                    BridgeResponse response = job.Request.Result;
                    job.Request = null;
                    ServicePlacementAttempt attempt = job.Attempts[job.AttemptIndex];
                    if (response != null && response.Status == 200)
                    {
                        RecordServiceSuccess(job, attempt);
                        FinishServiceSlot(job);
                        NotifyStatusChanged();
                        return;
                    }
                    RecordServiceFailure(job, attempt.Type.PrefabName, attempt.Type.Label,
                        attempt.Position.x, attempt.Position.z, ServiceResponseError(response));
                    job.Failed++;
                    job.AttemptIndex++;
                    if (job.AttemptIndex >= job.Attempts.Count)
                    {
                        FinishServiceSlot(job);
                        NotifyStatusChanged();
                        return;
                    }
                    NotifyStatusChanged();
                }
            }
            if (job.StopRequested)
            {
                FinalizeServiceJob(job, "cancelled", "已停止");
                return;
            }

            BridgeToolSystem tool = World.GetOrCreateSystemManaged<BridgeToolSystem>();
            int emptySlotsThisFrame = 0;
            while (job.SlotIndex < job.Slots.Count)
            {
                if (!job.SlotPrepared)
                {
                    job.Attempts.Clear();
                    job.AttemptIndex = 0;
                    PrepareServiceSlot(job);
                    job.SlotPrepared = true;
                    if (job.Attempts.Count == 0)
                    {
                        FinishServiceSlot(job);
                        if (++emptySlotsThisFrame >= 8)
                        {
                            NotifyStatusChanged();
                            return;
                        }
                        if ((job.Processed & 7) == 0)
                        {
                            NotifyStatusChanged();
                        }
                        continue;
                    }
                }
                if (job.AttemptIndex >= job.Attempts.Count)
                {
                    FinishServiceSlot(job);
                    if (++emptySlotsThisFrame >= 8)
                    {
                        NotifyStatusChanged();
                        return;
                    }
                    continue;
                }
                if (tool.IsBusy)
                {
                    return;
                }
                ServicePlacementAttempt attempt = job.Attempts[job.AttemptIndex];
                var request = new BridgeRequest
                {
                    Method = "POST",
                    Path = "/build/place",
                };
                bool queued;
                try
                {
                    queued = tool.TryQueuePlacement(
                        attempt.Type.PrefabEntity,
                        attempt.Type.Prefab,
                        attempt.Position,
                        attempt.Rotation,
                        request);
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"city-maker service placement queue failed: {e.GetType().Name}: {e.Message}");
                    queued = false;
                }
                if (!queued)
                {
                    return;
                }
                job.Request = request;
                job.WaitFrames = 0;
                return;
            }
            FinalizeServiceJob(job, "done", "已完成");
        }

        private void FinalizeServiceJob(ServiceJob job, string state, string message)
        {
            if (job == null || !ReferenceEquals(job, m_ServiceJob))
            {
                return;
            }
            m_ServiceJob = null;
            m_ServiceState = state;
            m_ServiceMessage = message;
            m_ServiceProcessed = job.Processed;
            m_ServiceTotal = job.Slots.Count;
            m_ServiceFailed = job.Failed;
            m_ServiceFailures = job.Failures;
            if (job.Built > 0)
            {
                m_ServicesGenerated = true;
            }
            m_ServiceBuiltTotal = m_ServiceRecords.Count;
            SaveLedger();
            if (!string.IsNullOrEmpty(m_LedgerSaveError) && state != "failed")
            {
                m_ServiceState = "failed";
                m_ServiceMessage = $"账本保存失败：{m_LedgerSaveError}";
            }
            RestoreSimulation();
            NotifyStatusChanged();
            Mod.Log.Info(
                $"city-maker services {state}: {job.Built} built, {job.Failed} failed, " +
                $"{job.Processed}/{job.Slots.Count} slots processed");
        }

        private JObject BuildServiceStatusObject(int maxFailures)
        {
            bool active = m_ServiceJob != null;
            string state = active ? (m_ServiceJob.StopRequested ? "stopping" : "running") : m_ServiceState;
            int processed = active ? m_ServiceJob.Processed : m_ServiceProcessed;
            int total = active ? m_ServiceJob.Slots.Count : m_ServiceTotal;
            int built = active ? m_ServiceJob.Built : m_ServiceBuiltTotal;
            int failed = active ? m_ServiceJob.Failed : m_ServiceFailed;
            string message = active ? m_ServiceJob.Message : m_ServiceMessage;
            JArray sourceFailures = active ? m_ServiceJob.Failures : m_ServiceFailures;
            var failures = new JArray();
            int failureCount = maxFailures < 0
                ? sourceFailures.Count
                : System.Math.Min(maxFailures, sourceFailures.Count);
            for (int i = 0; i < failureCount; i++)
            {
                failures.Add(sourceFailures[i].DeepClone());
            }
            return new JObject
            {
                ["state"] = state,
                ["stage"] = active ? "services" : state,
                ["message"] = message ?? "",
                ["processed"] = processed,
                ["total"] = total,
                ["built"] = built,
                ["failed"] = failed,
                ["generated"] = m_ServicesGenerated,
                ["failures"] = failures,
            };
        }
    }
}
