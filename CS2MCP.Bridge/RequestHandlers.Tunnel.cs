using System;
using System.Collections.Generic;
using System.Threading;
using Colossal.Mathematics;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Read-only obstacle listing and automatic tunnel profile planning:
    /// finds highway / train track / high-voltage line / river crossings along a
    /// straight route and returns rampDown -> tunnel -> rampUp segments with
    /// terrain-relative elevations for /build/road/connect.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private const float kTunnelSampleStep = 4f;

        private sealed class ObstacleEdge
        {
            public string Kind;
            public string Prefab;
            public Bezier4x3 Bezier;
            public float Length;
            public float HalfWidth;
            public bool IsTunnel;
            public float2 Min;
            public float2 Max;
            public Entity StartNode;
            public Entity EndNode;
        }

        private sealed class ObstacleHit
        {
            public string Kind;
            public string Prefab;
            public float Station;
            public float IntervalStart;
            public float IntervalEnd;
            public float X;
            public float Z;
        }

        private sealed class TunnelProfilePoint
        {
            public float Station;
            public float Y;
        }

        private sealed class TunnelZone
        {
            public float RampStart;
            public float TunnelStart;
            public float TunnelEnd;
            public float RampEnd;
            public float TunnelY;
            public float TunnelYStart;
            public float TunnelYEnd;
            public List<TunnelProfilePoint> Profile;
            public float MinGround;
            public int ObstacleCount;
        }

        private static string ClassifyObstacle(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
            {
                return null;
            }
            if (prefabName.IndexOf("Train Track", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "rail";
            }
            if (prefabName.IndexOf("Highway", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "highway";
            }
            if (prefabName.IndexOf("voltage Line", StringComparison.OrdinalIgnoreCase) >= 0
                || prefabName.IndexOf("Power Line", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "powerline";
            }
            return null;
        }

        private List<ObstacleEdge> CollectObstacleEdges()
        {
            var result = new List<ObstacleEdge>();
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> entities = PlacedRoadQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(prefabRef.m_Prefab);
                    if (prefab == null)
                    {
                        continue;
                    }
                    string kind = ClassifyObstacle(prefab.name);
                    if (kind == null)
                    {
                        continue;
                    }
                    Game.Net.Curve curve = EntityManager.GetComponentData<Game.Net.Curve>(entity);
                    Game.Net.Edge edge = EntityManager.GetComponentData<Game.Net.Edge>(entity);
                    float halfWidth = 8f;
                    if (EntityManager.HasComponent<NetGeometryData>(prefabRef.m_Prefab))
                    {
                        NetGeometryData geometry = EntityManager.GetComponentData<NetGeometryData>(prefabRef.m_Prefab);
                        if (geometry.m_DefaultWidth > 0.1f)
                        {
                            halfWidth = geometry.m_DefaultWidth * 0.5f;
                        }
                    }
                    bool isTunnel = false;
                    if (EntityManager.HasComponent<Game.Net.Composition>(entity))
                    {
                        Game.Net.Composition composition = EntityManager.GetComponentData<Game.Net.Composition>(entity);
                        if (composition.m_Edge != Entity.Null
                            && EntityManager.Exists(composition.m_Edge)
                            && EntityManager.HasComponent<NetCompositionData>(composition.m_Edge))
                        {
                            NetCompositionData compositionData = EntityManager.GetComponentData<NetCompositionData>(composition.m_Edge);
                            isTunnel = (compositionData.m_Flags.m_General & CompositionFlags.General.Tunnel) != 0;
                        }
                    }
                    Bezier4x3 bezier = curve.m_Bezier;
                    float2 min = math.min(math.min(bezier.a.xz, bezier.b.xz), math.min(bezier.c.xz, bezier.d.xz));
                    float2 max = math.max(math.max(bezier.a.xz, bezier.b.xz), math.max(bezier.c.xz, bezier.d.xz));
                    result.Add(new ObstacleEdge
                    {
                        Kind = kind,
                        Prefab = prefab.name,
                        Bezier = bezier,
                        Length = curve.m_Length,
                        HalfWidth = halfWidth,
                        IsTunnel = isTunnel,
                        Min = min,
                        Max = max,
                        StartNode = edge.m_Start,
                        EndNode = edge.m_End,
                    });
                }
            }
            return result;
        }

        private BridgeResponse GetObstacles(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }

            bool hasCenter = request.TryGetFloat("x", out float cx) & request.TryGetFloat("z", out float cz);
            float radius = request.TryGetFloat("radius", out float rawRadius) ? math.clamp(rawRadius, 1f, 3000f) : 300f;
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 500) : 100;
            request.Query.TryGetValue("kind", out string kindFilter);
            float2 center = new float2(cx, cz);

            var results = new List<object>();
            int total = 0;
            foreach (ObstacleEdge edge in CollectObstacleEdges())
            {
                if (!string.IsNullOrEmpty(kindFilter)
                    && !string.Equals(edge.Kind, kindFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                float3 mid = MathUtils.Position(edge.Bezier, 0.5f);
                if (hasCenter && math.distance(mid.xz, center) > radius)
                {
                    continue;
                }
                total++;
                if (results.Count >= limit)
                {
                    continue;
                }
                float3 start = edge.Bezier.a;
                float3 end = edge.Bezier.d;
                results.Add(new
                {
                    kind = edge.Kind,
                    prefab = edge.Prefab,
                    start = new { x = start.x, y = start.y, z = start.z },
                    end = new { x = end.x, y = end.y, z = end.z },
                    length = edge.Length,
                });
            }

            return BridgeResponse.Json(new
            {
                totalMatches = total,
                returned = results.Count,
                kinds = new[] { "highway", "rail", "powerline" },
                note = "surface obstacle network edges (water is sampled along a route by /plan/tunnel)",
                obstacles = results,
            });
        }

        private static float GroundAt(float[] heights, float step, float routeLength, float station)
        {
            if (heights.Length == 1)
            {
                return heights[0];
            }
            float t = math.clamp(station / step, 0f, heights.Length - 1);
            int i0 = (int)math.floor(t);
            int i1 = math.min(i0 + 1, heights.Length - 1);
            return math.lerp(heights[i0], heights[i1], t - i0);
        }

        private sealed class TunnelOptions
        {
            public float Margin = float.NaN;
            public float PortalMargin = float.NaN;
            public float MaxGrade = float.NaN;
            public float WaterDepth = float.NaN;
            public float MergeGap = float.NaN;
            public float MaxRouteLength = float.NaN;
            public float JunctionClearance = float.NaN;
            public float JunctionSpacing = float.NaN;
            public float DepthExtra = float.NaN;
            public bool HasMountainSpan;
            public float MountainX1;
            public float MountainZ1;
            public float MountainX2;
            public float MountainZ2;
        }

        private sealed class TunnelPlanSegment
        {
            public string Role;
            public float X1;
            public float Z1;
            public float X2;
            public float Z2;
            public float E1;
            public float E2;
            public float Length;
        }

        private sealed class TunnelPlanData
        {
            public int ErrorCode;
            public string Error;
            public bool Ok;
            public string PrefabName;
            public float X1;
            public float Z1;
            public float X2;
            public float Z2;
            public float RouteLength;
            public float ElevationLimit;
            public float DefaultWidth;
            public float MaxSlopeSteepness;
            public float RequiredDepth;
            public float DepthExtra;
            public float DepthMargin;
            public float PortalMargin;
            public float MaxGrade;
            public float MergeGap;
            public float WaterDepth;
            public List<ObstacleHit> Hits;
            public List<TunnelZone> Zones;
            public List<TunnelPlanSegment> Segments;
        }

        private BridgeResponse PlanTunnel(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName)
                || !request.TryGetFloat("x1", out float x1) || !request.TryGetFloat("z1", out float z1)
                || !request.TryGetFloat("x2", out float x2) || !request.TryGetFloat("z2", out float z2))
            {
                return BridgeResponse.Error(400, "provide ?prefab=...&x1=&z1=&x2=&z2=<world coordinates for both endpoints>");
            }
            var options = new TunnelOptions();
            if (request.TryGetFloat("margin", out float v)) options.Margin = v;
            if (request.TryGetFloat("portalMargin", out v)) options.PortalMargin = v;
            if (request.TryGetFloat("maxGrade", out v)) options.MaxGrade = v;
            if (request.TryGetFloat("waterDepth", out v)) options.WaterDepth = v;
            if (request.TryGetFloat("mergeGap", out v)) options.MergeGap = v;
            if (request.TryGetFloat("junctionClearance", out v)) options.JunctionClearance = v;
            if (request.TryGetFloat("junctionSpacing", out v)) options.JunctionSpacing = v;
            if (request.TryGetFloat("depthExtra", out v)) options.DepthExtra = v;
            TunnelPlanData plan = ComputeTunnelPlan(prefabName, x1, z1, x2, z2, options, CollectObstacleEdges());
            if (plan.ErrorCode != 0)
            {
                return BridgeResponse.Error(plan.ErrorCode, plan.Error);
            }
            var obstacleResults = new List<object>();
            foreach (ObstacleHit hit in plan.Hits)
            {
                obstacleResults.Add(new
                {
                    kind = hit.Kind,
                    prefab = hit.Prefab,
                    station = Round3(hit.Station),
                    x = Round3(hit.X),
                    z = Round3(hit.Z),
                });
            }
            if (!plan.Ok)
            {
                return BridgeResponse.Json(new
                {
                    ok = false,
                    error = plan.Error,
                    prefab = plan.PrefabName,
                    route = new { x1 = plan.X1, z1 = plan.Z1, x2 = plan.X2, z2 = plan.Z2, length = Round3(plan.RouteLength) },
                    geometry = new
                    {
                        elevationLimit = plan.ElevationLimit,
                        defaultWidth = plan.DefaultWidth,
                        maxSlopeSteepness = plan.MaxSlopeSteepness,
                        requiredDepth = Round3(plan.RequiredDepth),
                        depthExtra = Round3(plan.DepthExtra),
                        maxGrade = plan.MaxGrade,
                        mergeGap = Round3(plan.MergeGap),
                    },
                    obstacles = obstacleResults,
                });
            }
            var zoneResults = new List<object>();
            foreach (TunnelZone zone in plan.Zones)
            {
                zoneResults.Add(new
                {
                    rampStart = Round3(zone.RampStart),
                    tunnelStart = Round3(zone.TunnelStart),
                    tunnelEnd = Round3(zone.TunnelEnd),
                    rampEnd = Round3(zone.RampEnd),
                    tunnelY = Round3(zone.TunnelY),
                    tunnelYStart = Round3(zone.TunnelYStart),
                    tunnelYEnd = Round3(zone.TunnelYEnd),
                    profilePoints = zone.Profile != null ? zone.Profile.Count : 0,
                    minGround = Round3(zone.MinGround),
                    obstacles = zone.ObstacleCount,
                });
            }
            var segmentResults = new List<object>();
            foreach (TunnelPlanSegment seg in plan.Segments)
            {
                segmentResults.Add(new
                {
                    role = seg.Role,
                    x1 = Round3(seg.X1),
                    z1 = Round3(seg.Z1),
                    x2 = Round3(seg.X2),
                    z2 = Round3(seg.Z2),
                    e1 = Round3(seg.E1),
                    e2 = Round3(seg.E2),
                    length = Round3(seg.Length),
                });
            }
            return BridgeResponse.Json(new
            {
                ok = true,
                prefab = plan.PrefabName,
                route = new { x1 = plan.X1, z1 = plan.Z1, x2 = plan.X2, z2 = plan.Z2, length = Round3(plan.RouteLength) },
                geometry = new
                {
                    elevationLimit = plan.ElevationLimit,
                    defaultWidth = plan.DefaultWidth,
                    maxSlopeSteepness = plan.MaxSlopeSteepness,
                    requiredDepth = Round3(plan.RequiredDepth),
                    depthExtra = Round3(plan.DepthExtra),
                    depthMargin = plan.DepthMargin,
                    portalMargin = Round3(plan.PortalMargin),
                    maxGrade = plan.MaxGrade,
                    mergeGap = Round3(plan.MergeGap),
                    waterDepth = plan.WaterDepth,
                },
                needsTunnel = plan.Zones.Count > 0,
                obstacles = obstacleResults,
                zones = zoneResults,
                segments = segmentResults,
                note = "e1/e2 are terrain-relative meters for POST /build/road/connect; apply segments in order with snapping",
            });
        }

        private TunnelPlanData ComputeTunnelPlan(
            string prefabName,
            float x1,
            float z1,
            float x2,
            float z2,
            TunnelOptions options,
            List<ObstacleEdge> obstacleEdges,
            TerrainSnapshot terrainSnapshot = null,
            WaterDepthSnapshot waterSnapshot = null,
            Dictionary<string, TunnelPrefabInfo> prefabInfos = null,
            CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            var plan = new TunnelPlanData
            {
                PrefabName = prefabName,
                X1 = x1,
                Z1 = z1,
                X2 = x2,
                Z2 = z2,
                Hits = new List<ObstacleHit>(),
                Zones = new List<TunnelZone>(),
                Segments = new List<TunnelPlanSegment>(),
            };
            if (string.IsNullOrEmpty(prefabName))
            {
                plan.ErrorCode = 400;
                plan.Error = "provide ?prefab=<name from /prefabs?category=road|net>";
                return plan;
            }
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            float routeLength = math.distance(a, b);
            plan.RouteLength = routeLength;
            if (routeLength < 8f)
            {
                plan.ErrorCode = 400;
                plan.Error = $"route too short ({routeLength:F1} m); minimum ~8 m";
                return plan;
            }
            float maxRouteLength = options != null && !float.IsNaN(options.MaxRouteLength) ? options.MaxRouteLength : 1500f;
            if (routeLength > maxRouteLength)
            {
                plan.ErrorCode = 400;
                plan.Error = $"route too long ({routeLength:F0} m); plan in sections of <= {maxRouteLength:F0} m";
                return plan;
            }
            float limit;
            float width;
            float prefabMaxSlope;
            if (prefabInfos != null)
            {
                if (!prefabInfos.TryGetValue(prefabName, out TunnelPrefabInfo info))
                {
                    plan.ErrorCode = 404;
                    plan.Error = $"unknown network prefab '{prefabName}'";
                    return plan;
                }
                plan.PrefabName = info.Name;
                limit = info.ElevationLimit;
                width = info.DefaultWidth;
                prefabMaxSlope = info.MaxSlopeSteepness;
            }
            else
            {
                if (!TryFindPrefabByName(NetPrefabQuery, prefabName, out Entity prefabEntity, out PrefabBase prefab))
                {
                    plan.ErrorCode = 404;
                    plan.Error = $"unknown network prefab '{prefabName}'";
                    return plan;
                }
                if (!EntityManager.HasComponent<NetGeometryData>(prefabEntity))
                {
                    plan.ErrorCode = 400;
                    plan.Error = $"prefab '{prefab.name}' has no NetGeometryData";
                    return plan;
                }
                plan.PrefabName = prefab.name;
                NetGeometryData geometry = EntityManager.GetComponentData<NetGeometryData>(prefabEntity);
                limit = geometry.m_ElevationLimit;
                width = geometry.m_DefaultWidth;
                prefabMaxSlope = geometry.m_MaxSlopeSteepness;
            }
            float margin = options != null && !float.IsNaN(options.Margin) ? math.clamp(options.Margin, 0f, 10f) : 2f;
            float portalMargin = options != null && !float.IsNaN(options.PortalMargin)
                ? math.clamp(options.PortalMargin, 5f, 100f)
                : math.max(20f, width * 1.5f + 10f);
            float grade = options != null && !float.IsNaN(options.MaxGrade)
                ? math.clamp(options.MaxGrade, 0.02f, 0.25f)
                : (prefabMaxSlope > 0.02f ? math.min(prefabMaxSlope, 0.19f) : 0.08f);
            float waterThreshold = options != null && !float.IsNaN(options.WaterDepth)
                ? math.max(0.05f, options.WaterDepth)
                : 0.5f;
            float extraDepth = options != null && !float.IsNaN(options.DepthExtra)
                ? math.max(0f, options.DepthExtra)
                : 0f;
            float requiredDepth = limit * 3f + margin + extraDepth;
            float junctionClearance = options != null && !float.IsNaN(options.JunctionClearance)
                ? math.clamp(options.JunctionClearance, 0f, 200f)
                : 0f;
            float junctionSpacing = options != null && !float.IsNaN(options.JunctionSpacing) && options.JunctionSpacing > 0.5f
                ? options.JunctionSpacing
                : 0f;
            float nominalRamp = requiredDepth / grade;
            float defaultMergeGap = math.max(60f, nominalRamp * 2f + 40f);
            float mergeGap = options != null && !float.IsNaN(options.MergeGap) ? math.max(0f, options.MergeGap) : defaultMergeGap;
            plan.ElevationLimit = limit;
            plan.DefaultWidth = width;
            plan.MaxSlopeSteepness = prefabMaxSlope;
            plan.RequiredDepth = requiredDepth;
            plan.DepthExtra = extraDepth;
            plan.DepthMargin = margin;
            plan.PortalMargin = portalMargin;
            plan.MaxGrade = grade;
            plan.MergeGap = mergeGap;
            plan.WaterDepth = waterThreshold;

            float2 dir = (b - a) / routeLength;
            int sampleCount = math.max(2, (int)math.ceil(routeLength / kTunnelSampleStep) + 1);
            float step = routeLength / (sampleCount - 1);
            float[] heights = new float[sampleCount];
            if (terrainSnapshot != null)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    if ((i & 63) == 0 && cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    float s = i * step;
                    float2 p = a + dir * s;
                    heights[i] = terrainSnapshot.SampleHeight(new float3(p.x, 0f, p.y));
                }
            }
            else
            {
                TerrainSystem terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
                TerrainHeightData heightData = terrain.GetHeightData();
                for (int i = 0; i < sampleCount; i++)
                {
                    float s = i * step;
                    float2 p = a + dir * s;
                    heights[i] = TerrainUtils.SampleHeight(ref heightData, new float3(p.x, 0f, p.y));
                }
            }

            var hits = plan.Hits;
            int waterRunStart = -1;
            if (waterSnapshot != null)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    if ((i & 63) == 0 && cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    float s = i * step;
                    float2 p = a + dir * s;
                    float waterDepth = waterSnapshot.SampleDepth(new float3(p.x, 0f, p.y));
                    if (waterDepth > waterThreshold)
                    {
                        if (waterRunStart < 0)
                        {
                            waterRunStart = i;
                        }
                    }
                    else if (waterRunStart >= 0)
                    {
                        AddRiverHit(hits, a, dir, waterRunStart, i - 1, step);
                        waterRunStart = -1;
                    }
                }
            }
            else
            {
                WaterSystem water = World.GetOrCreateSystemManaged<WaterSystem>();
                WaterSurfaceData<SurfaceWater> surface = water.GetSurfaceData(out JobHandle waterDeps);
                waterDeps.Complete();
                for (int i = 0; i < sampleCount; i++)
                {
                    float s = i * step;
                    float2 p = a + dir * s;
                    float waterDepth = WaterUtils.SampleDepth(ref surface, new float3(p.x, 0f, p.y));
                    if (waterDepth > waterThreshold)
                    {
                        if (waterRunStart < 0)
                        {
                            waterRunStart = i;
                        }
                    }
                    else if (waterRunStart >= 0)
                    {
                        AddRiverHit(hits, a, dir, waterRunStart, i - 1, step);
                        waterRunStart = -1;
                    }
                }
            }
            if (waterRunStart >= 0)
            {
                AddRiverHit(hits, a, dir, waterRunStart, sampleCount - 1, step);
            }

            const int subSegments = 10;
            float2 routeVec = b - a;
            List<ObstacleEdge> edges = obstacleEdges
                ?? (terrainSnapshot != null ? new List<ObstacleEdge>() : CollectObstacleEdges());
            int obstacleIndex = 0;
            foreach (ObstacleEdge edge in edges)
            {
                if ((obstacleIndex++ & 31) == 0 && cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                float2 prev = MathUtils.Position(edge.Bezier, 0f).xz;
                for (int k = 1; k <= subSegments; k++)
                {
                    float t = k / (float)subSegments;
                    float2 cur = MathUtils.Position(edge.Bezier, t).xz;
                    float2 seg = cur - prev;
                    float denom = routeVec.x * seg.y - routeVec.y * seg.x;
                    if (math.abs(denom) > 1e-6f)
                    {
                        float2 delta = prev - a;
                        float routeT = (delta.x * seg.y - delta.y * seg.x) / denom;
                        float edgeT = (delta.x * routeVec.y - delta.y * routeVec.x) / denom;
                        if (routeT >= 0f && routeT <= 1f && edgeT >= 0f && edgeT <= 1f)
                        {
                            float station = routeT * routeLength;
                            float2 hitPoint = a + dir * station;
                            hits.Add(new ObstacleHit
                            {
                                Kind = edge.Kind,
                                Prefab = edge.Prefab,
                                Station = station,
                                IntervalStart = station,
                                IntervalEnd = station,
                                X = hitPoint.x,
                                Z = hitPoint.y,
                            });
                            break;
                        }
                    }
                    prev = cur;
                }
            }

            if (options != null && options.HasMountainSpan)
            {
                float2 m1 = new float2(options.MountainX1, options.MountainZ1);
                float2 m2 = new float2(options.MountainX2, options.MountainZ2);
                float t1 = math.dot(m1 - a, dir);
                float t2 = math.dot(m2 - a, dir);
                float ms0 = math.clamp(math.min(t1, t2), 0f, routeLength);
                float ms1 = math.clamp(math.max(t1, t2), 0f, routeLength);
                if (ms1 - ms0 > 0.5f)
                {
                    float center = (ms0 + ms1) * 0.5f;
                    float2 point = a + dir * center;
                    hits.Add(new ObstacleHit
                    {
                        Kind = "mountain",
                        Prefab = "mountain",
                        Station = center,
                        IntervalStart = ms0,
                        IntervalEnd = ms1,
                        X = point.x,
                        Z = point.y,
                    });
                }
            }

            hits.Sort((left, right) => left.IntervalStart.CompareTo(right.IntervalStart));
            bool crossesExistingTunnel = false;
            int tunnelEdgeIndex = 0;
            foreach (ObstacleEdge edge in edges)
            {
                if ((tunnelEdgeIndex++ & 31) == 0 && cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                if (!edge.IsTunnel)
                {
                    continue;
                }
                float2 prev = MathUtils.Position(edge.Bezier, 0f).xz;
                for (int k = 1; k <= subSegments && !crossesExistingTunnel; k++)
                {
                    float2 cur = MathUtils.Position(edge.Bezier, k / (float)subSegments).xz;
                    float2 seg = cur - prev;
                    float denom = routeVec.x * seg.y - routeVec.y * seg.x;
                    if (math.abs(denom) > 1e-6f)
                    {
                        float2 delta = prev - a;
                        float routeT = (delta.x * seg.y - delta.y * seg.x) / denom;
                        float edgeT = (delta.x * routeVec.y - delta.y * routeVec.x) / denom;
                        if (routeT >= 0f && routeT <= 1f && edgeT >= 0f && edgeT <= 1f)
                        {
                            crossesExistingTunnel = true;
                        }
                    }
                    prev = cur;
                }
                if (crossesExistingTunnel)
                {
                    break;
                }
            }
            if (crossesExistingTunnel)
            {
                plan.ErrorCode = 409;
                plan.Error = "route crosses an existing underground obstacle tunnel";
                return plan;
            }
            var intervals = new List<ObstacleHit>();
            foreach (ObstacleHit hit in hits)
            {
                if (intervals.Count > 0 && hit.IntervalStart <= intervals[intervals.Count - 1].IntervalEnd + mergeGap)
                {
                    intervals[intervals.Count - 1].IntervalEnd = math.max(intervals[intervals.Count - 1].IntervalEnd, hit.IntervalEnd);
                }
                else
                {
                    intervals.Add(hit);
                }
            }

            List<TunnelZone> zones = null;
            string planError = null;
            for (int attempt = 0; attempt <= intervals.Count + 1; attempt++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                zones = ComputeZones(intervals, heights, step, routeLength, requiredDepth, portalMargin, grade,
                    junctionClearance, junctionSpacing, width, out planError);
                if (zones == null)
                {
                    break;
                }
                int mergeIndex = -1;
                for (int i = 1; i < zones.Count; i++)
                {
                    if (zones[i].RampStart <= zones[i - 1].RampEnd + 20f)
                    {
                        mergeIndex = i - 1;
                        break;
                    }
                }
                if (mergeIndex < 0)
                {
                    break;
                }
                intervals[mergeIndex].IntervalEnd = math.max(intervals[mergeIndex].IntervalEnd, intervals[mergeIndex + 1].IntervalEnd);
                intervals.RemoveAt(mergeIndex + 1);
                zones = null;
                planError = null;
            }
            if (zones == null)
            {
                plan.Ok = false;
                plan.Error = planError ?? "could not fit tunnel ramps within the route";
                return plan;
            }

            plan.Ok = true;
            plan.Zones = zones;
            float cursor = 0f;
            foreach (TunnelZone zone in zones)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                AddPlanSurfaceSegments(plan.Segments, a, dir, cursor, zone.RampStart);
                float groundAtStart = GroundAt(heights, step, routeLength, zone.TunnelStart);
                float groundAtEnd = GroundAt(heights, step, routeLength, zone.TunnelEnd);
                AddPlanSegment(plan.Segments, "rampDown", a, dir, zone.RampStart, zone.TunnelStart, 0f, zone.TunnelYStart - groundAtStart);
                for (int p = 0; p + 1 < zone.Profile.Count; p++)
                {
                    if ((p & 15) == 0 && cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }
                    TunnelProfilePoint p0 = zone.Profile[p];
                    TunnelProfilePoint p1 = zone.Profile[p + 1];
                    float g0 = GroundAt(heights, step, routeLength, p0.Station);
                    float g1 = GroundAt(heights, step, routeLength, p1.Station);
                    AddPlanSegment(plan.Segments, "tunnel", a, dir, p0.Station, p1.Station, p0.Y - g0, p1.Y - g1);
                }
                AddPlanSegment(plan.Segments, "rampUp", a, dir, zone.TunnelEnd, zone.RampEnd, zone.TunnelYEnd - groundAtEnd, 0f);
                cursor = zone.RampEnd;
            }
            AddPlanSurfaceSegments(plan.Segments, a, dir, cursor, routeLength);
            MergeShortSurfaceEnds(plan.Segments);
            return plan;
        }

        private const float kShortSurfaceMerge = 8f;

        private static void MergeShortSurfaceEnds(List<TunnelPlanSegment> segments)
        {
            if (segments.Count >= 2
                && segments[0].Role == "surface"
                && segments[0].Length < kShortSurfaceMerge
                && segments[1].Role == "rampDown")
            {
                TunnelPlanSegment shortSeg = segments[0];
                TunnelPlanSegment ramp = segments[1];
                ramp.X1 = shortSeg.X1;
                ramp.Z1 = shortSeg.Z1;
                ramp.E1 = shortSeg.E1;
                ramp.Length += shortSeg.Length;
                segments.RemoveAt(0);
            }
            int last = segments.Count - 1;
            if (segments.Count >= 2
                && segments[last].Role == "surface"
                && segments[last].Length < kShortSurfaceMerge
                && segments[last - 1].Role == "rampUp")
            {
                TunnelPlanSegment shortSeg = segments[last];
                TunnelPlanSegment ramp = segments[last - 1];
                ramp.X2 = shortSeg.X2;
                ramp.Z2 = shortSeg.Z2;
                ramp.E2 = shortSeg.E2;
                ramp.Length += shortSeg.Length;
                segments.RemoveAt(last);
            }
        }

        private static void AddPlanSurfaceSegments(List<TunnelPlanSegment> segments, float2 a, float2 dir, float from, float to)
        {
            if (to - from > 0.5f)
            {
                AddPlanSegment(segments, "surface", a, dir, from, to, 0f, 0f);
            }
        }

        private static void AddPlanSegment(
            List<TunnelPlanSegment> segments,
            string role,
            float2 a,
            float2 dir,
            float from,
            float to,
            float e1,
            float e2)
        {
            float2 p1 = a + dir * from;
            float2 p2 = a + dir * to;
            segments.Add(new TunnelPlanSegment
            {
                Role = role,
                X1 = p1.x,
                Z1 = p1.y,
                X2 = p2.x,
                Z2 = p2.y,
                E1 = e1,
                E2 = e2,
                Length = to - from,
            });
        }

        private static void AddRiverHit(List<ObstacleHit> hits, float2 a, float2 dir, int fromIndex, int toIndex, float step)
        {
            float s0 = fromIndex * step;
            float s1 = toIndex * step;
            float center = (s0 + s1) * 0.5f;
            float2 point = a + dir * center;
            hits.Add(new ObstacleHit
            {
                Kind = "river",
                Prefab = "water",
                Station = center,
                IntervalStart = s0,
                IntervalEnd = s1,
                X = point.x,
                Z = point.y,
            });
        }

        // Shallowest tunnel profile that keeps `requiredDepth` cover across the
        // tunnel zone while respecting |slope| <= grade. Simplified into a few
        // straight chords that stay below the cover ceiling.
        private static List<TunnelProfilePoint> ComputeTunnelProfile(
            float[] heights,
            float step,
            float routeLength,
            float tunnelStart,
            float tunnelEnd,
            float requiredDepth,
            float grade,
            float junctionSpacing,
            float junctionClearance,
            float minVertexGap)
        {
            var stations = new List<float> { tunnelStart };
            for (int i = 0; i < heights.Length; i++)
            {
                float s = i * step;
                if (s > tunnelStart + 0.05f && s < tunnelEnd - 0.05f)
                {
                    stations.Add(s);
                }
            }
            stations.Add(tunnelEnd);
            int count = stations.Count;
            var ceiling = new float[count];
            var y = new float[count];
            for (int i = 0; i < count; i++)
            {
                ceiling[i] = GroundAt(heights, step, routeLength, stations[i]) - requiredDepth;
                y[i] = ceiling[i];
            }
            for (int i = 1; i < count; i++)
            {
                y[i] = math.min(y[i], y[i - 1] + grade * (stations[i] - stations[i - 1]));
            }
            for (int i = count - 2; i >= 0; i--)
            {
                y[i] = math.min(y[i], y[i + 1] + grade * (stations[i + 1] - stations[i]));
            }
            var profile = new List<TunnelProfilePoint>
            {
                new TunnelProfilePoint { Station = stations[0], Y = y[0] },
            };
            int a = 0;
            float yA = y[0];
            int last = count - 1;
            while (a < last)
            {
                int cleanB = -1;
                float cleanY = 0f;
                int nearB = -1;
                float nearY = 0f;
                for (int b = a + 1; b <= last; b++)
                {
                    if (b != last
                        && (!AwayFromJunction(stations[b], junctionSpacing, junctionClearance)
                            || stations[last] - stations[b] < minVertexGap))
                    {
                        continue;
                    }
                    float span = stations[b] - stations[a];
                    if (b != last && span < minVertexGap)
                    {
                        continue;
                    }
                    if (span < 0.01f)
                    {
                        continue;
                    }
                    float bound = math.min(yA + grade * span, ceiling[b] + 0.5f);
                    for (int k = a + 1; k < b; k++)
                    {
                        float t = (stations[k] - stations[a]) / span;
                        bound = math.min(bound, yA + (ceiling[k] + 0.5f - yA) / t);
                    }
                    float target = math.min(y[b], bound);
                    if (target >= y[b] - 0.5f)
                    {
                        cleanB = b;
                        cleanY = target;
                    }
                    else if (nearB < 0)
                    {
                        nearB = b;
                        nearY = target;
                    }
                }
                int pick;
                float pickY;
                if (cleanB >= 0)
                {
                    pick = cleanB;
                    pickY = cleanY;
                }
                else if (nearB >= 0)
                {
                    pick = nearB;
                    pickY = nearY;
                }
                else
                {
                    pick = last;
                    pickY = math.min(y[last], yA - grade * (stations[last] - stations[a]));
                }
                profile.Add(new TunnelProfilePoint { Station = stations[pick], Y = pickY });
                a = pick;
                yA = pickY;
            }
            return profile;
        }

        private static List<TunnelZone> ComputeZones(
            List<ObstacleHit> intervals,
            float[] heights,
            float step,
            float routeLength,
            float requiredDepth,
            float portalMargin,
            float grade,
            float junctionClearance,
            float junctionSpacing,
            float roadWidth,
            out string error)
        {
            error = null;
            var zones = new List<TunnelZone>();
            foreach (ObstacleHit interval in intervals)
            {
                float tunnelStart;
                float tunnelEnd;
                if (junctionClearance > 0.01f && junctionSpacing > 0.01f)
                {
                    // TunnelStart/TunnelEnd are portal road nodes too; keep them clear of
                    // grid junctions so portal/shoulder geometry does not overlap the
                    // crossing road at a junction.
                    tunnelStart = float.NaN;
                    for (float margin = portalMargin; margin <= portalMargin + junctionSpacing * 2f; margin += 2f)
                    {
                        float station = interval.IntervalStart - margin;
                        if (station < 0f)
                        {
                            break;
                        }
                        if (AwayFromJunction(station, junctionSpacing, junctionClearance))
                        {
                            tunnelStart = station;
                            break;
                        }
                    }
                    if (float.IsNaN(tunnelStart))
                    {
                        error = $"not enough room before the obstacle at station {Round3(interval.Station)} m for a tunnel portal clear of junctions";
                        return null;
                    }
                    tunnelEnd = float.NaN;
                    for (float margin = portalMargin; margin <= portalMargin + junctionSpacing * 2f; margin += 2f)
                    {
                        float station = interval.IntervalEnd + margin;
                        if (station > routeLength)
                        {
                            break;
                        }
                        if (AwayFromJunction(station, junctionSpacing, junctionClearance))
                        {
                            tunnelEnd = station;
                            break;
                        }
                    }
                    if (float.IsNaN(tunnelEnd))
                    {
                        error = $"not enough room after the obstacle at station {Round3(interval.Station)} m for a tunnel portal clear of junctions";
                        return null;
                    }
                }
                else
                {
                    tunnelStart = math.clamp(interval.IntervalStart - portalMargin, 0f, routeLength);
                    tunnelEnd = math.clamp(interval.IntervalEnd + portalMargin, 0f, routeLength);
                }
                if (tunnelEnd - tunnelStart < 2f)
                {
                    error = "tunnel zone is too short";
                    return null;
                }
                float minGround = float.MaxValue;
                int first = math.max(0, (int)math.floor(tunnelStart / step));
                int last = math.min(heights.Length - 1, (int)math.ceil(tunnelEnd / step));
                for (int i = first; i <= last; i++)
                {
                    minGround = math.min(minGround, heights[i]);
                }
                minGround = math.min(minGround, GroundAt(heights, step, routeLength, tunnelStart));
                minGround = math.min(minGround, GroundAt(heights, step, routeLength, tunnelEnd));
                List<TunnelProfilePoint> profile = ComputeTunnelProfile(
                    heights, step, routeLength, tunnelStart, tunnelEnd, requiredDepth, grade,
                    junctionSpacing, junctionClearance, math.max(20f, roadWidth));
                float tunnelYStart = profile[0].Y;
                float tunnelYEnd = profile[profile.Count - 1].Y;
                float tunnelY = tunnelYStart;
                foreach (TunnelProfilePoint point in profile)
                {
                    tunnelY = math.min(tunnelY, point.Y);
                }

                float rampStart = float.NaN;
                for (float s = tunnelStart - 2f; s >= 0f; s -= 2f)
                {
                    float distance = tunnelStart - s;
                    if (distance < 8f || !AwayFromJunction(s, junctionSpacing, junctionClearance))
                    {
                        continue;
                    }
                    float ground = GroundAt(heights, step, routeLength, s);
                    if (math.abs(tunnelYStart - ground) <= grade * distance)
                    {
                        rampStart = s;
                        break;
                    }
                }
                if (float.IsNaN(rampStart))
                {
                    error = $"not enough room before the obstacle at station {Round3(interval.Station)} m for a ramp at {grade:P0} (needs more route length at the start)";
                    return null;
                }

                float rampEnd = float.NaN;
                for (float s = tunnelEnd + 2f; s <= routeLength; s += 2f)
                {
                    float distance = s - tunnelEnd;
                    if (distance < 8f || !AwayFromJunction(s, junctionSpacing, junctionClearance))
                    {
                        continue;
                    }
                    float ground = GroundAt(heights, step, routeLength, s);
                    if (math.abs(tunnelYEnd - ground) <= grade * distance)
                    {
                        rampEnd = s;
                        break;
                    }
                }
                if (float.IsNaN(rampEnd))
                {
                    error = $"not enough room after the obstacle at station {Round3(interval.Station)} m for a ramp at {grade:P0} (needs more route length at the end)";
                    return null;
                }

                // The ramp profile must stay at or below the terrain between its
                // surface connection and the tunnel portal; otherwise the game
                // inserts extra portal nodes (which can land too close to the
                // ramp endpoint or a junction).
                float groundAtRampStart = GroundAt(heights, step, routeLength, rampStart);
                for (float s = rampStart + 2f; s < tunnelStart - 1.99f; s += 2f)
                {
                    float t = (s - rampStart) / (tunnelStart - rampStart);
                    float lineY = math.lerp(groundAtRampStart, tunnelYStart, t);
                    if (lineY > GroundAt(heights, step, routeLength, s) + 0.25f)
                    {
                        error = $"rampDown at station {Round3(interval.Station)} m would emerge above terrain";
                        return null;
                    }
                }
                float groundAtRampEnd = GroundAt(heights, step, routeLength, rampEnd);
                for (float s = rampEnd - 2f; s > tunnelEnd + 1.99f; s -= 2f)
                {
                    float t = (rampEnd - s) / (rampEnd - tunnelEnd);
                    float lineY = math.lerp(groundAtRampEnd, tunnelYEnd, t);
                    if (lineY > GroundAt(heights, step, routeLength, s) + 0.25f)
                    {
                        error = $"rampUp at station {Round3(interval.Station)} m would emerge above terrain";
                        return null;
                    }
                }

                zones.Add(new TunnelZone
                {
                    RampStart = rampStart,
                    TunnelStart = tunnelStart,
                    TunnelEnd = tunnelEnd,
                    RampEnd = rampEnd,
                    TunnelY = tunnelY,
                    TunnelYStart = tunnelYStart,
                    TunnelYEnd = tunnelYEnd,
                    Profile = profile,
                    MinGround = minGround,
                    ObstacleCount = 1,
                });
            }
            return zones;
        }

        private static bool AwayFromJunction(float station, float spacing, float clearance)
        {
            if (clearance <= 0.01f || spacing <= 0.01f)
            {
                return true;
            }
            float mod = station % spacing;
            if (mod < 0f)
            {
                mod += spacing;
            }
            return math.min(mod, spacing - mod) >= clearance - 0.001f;
        }

        private static float Round3(float value)
        {
            return math.round(value * 1000f) / 1000f;
        }
    }
}
