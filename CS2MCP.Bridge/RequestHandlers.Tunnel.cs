using System;
using System.Collections.Generic;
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

        private sealed class TunnelZone
        {
            public float RampStart;
            public float TunnelStart;
            public float TunnelEnd;
            public float RampEnd;
            public float TunnelY;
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
                    result.Add(new ObstacleEdge
                    {
                        Kind = kind,
                        Prefab = prefab.name,
                        Bezier = curve.m_Bezier,
                        Length = curve.m_Length,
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

        private BridgeResponse PlanTunnel(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                return BridgeResponse.Error(400, "provide ?prefab=<name from /prefabs?category=road|net>");
            }
            if (!request.TryGetFloat("x1", out float x1) || !request.TryGetFloat("z1", out float z1)
                || !request.TryGetFloat("x2", out float x2) || !request.TryGetFloat("z2", out float z2))
            {
                return BridgeResponse.Error(400, "provide ?x1=&z1=&x2=&z2= world coordinates for both endpoints");
            }
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            float routeLength = math.distance(a, b);
            if (routeLength < 8f)
            {
                return BridgeResponse.Error(400, $"route too short ({routeLength:F1} m); minimum ~8 m");
            }
            if (routeLength > 1500f)
            {
                return BridgeResponse.Error(400, $"route too long ({routeLength:F0} m); plan in sections of <= 1500 m");
            }
            if (!TryFindPrefabByName(NetPrefabQuery, prefabName, out Entity prefabEntity, out PrefabBase prefab))
            {
                return BridgeResponse.Error(404, $"unknown network prefab '{prefabName}'");
            }
            if (!EntityManager.HasComponent<NetGeometryData>(prefabEntity))
            {
                return BridgeResponse.Error(400, $"prefab '{prefab.name}' has no NetGeometryData");
            }

            NetGeometryData geometry = EntityManager.GetComponentData<NetGeometryData>(prefabEntity);
            float limit = geometry.m_ElevationLimit;
            float width = geometry.m_DefaultWidth;
            float prefabMaxSlope = geometry.m_MaxSlopeSteepness;
            float margin = request.TryGetFloat("margin", out float rawMargin) ? math.clamp(rawMargin, 0f, 10f) : 2f;
            float portalMargin = request.TryGetFloat("portalMargin", out float rawPortal)
                ? math.clamp(rawPortal, 5f, 100f)
                : math.max(20f, width * 1.5f + 10f);
            float grade = request.TryGetFloat("maxGrade", out float rawGrade)
                ? math.clamp(rawGrade, 0.02f, 0.25f)
                : (prefabMaxSlope > 0.02f ? math.min(prefabMaxSlope, 0.10f) : 0.08f);
            float waterThreshold = request.TryGetFloat("waterDepth", out float rawWaterDepth)
                ? math.max(0.05f, rawWaterDepth)
                : 0.5f;
            float requiredDepth = limit * 3f + margin;
            float nominalRamp = requiredDepth / grade;
            float defaultMergeGap = math.max(60f, nominalRamp * 2f + 40f);
            float mergeGap = request.TryGetFloat("mergeGap", out float rawMergeGap)
                ? math.max(0f, rawMergeGap)
                : defaultMergeGap;

            float2 dir = (b - a) / routeLength;
            float2 perp = new float2(-dir.y, dir.x);
            int sampleCount = math.max(2, (int)math.ceil(routeLength / kTunnelSampleStep) + 1);
            float step = routeLength / (sampleCount - 1);
            float[] heights = new float[sampleCount];
            TerrainSystem terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            TerrainHeightData heightData = terrain.GetHeightData();
            for (int i = 0; i < sampleCount; i++)
            {
                float s = i * step;
                float2 p = a + dir * s;
                heights[i] = TerrainUtils.SampleHeight(ref heightData, new float3(p.x, 0f, p.y));
            }

            var hits = new List<ObstacleHit>();

            WaterSystem water = World.GetOrCreateSystemManaged<WaterSystem>();
            WaterSurfaceData<SurfaceWater> surface = water.GetSurfaceData(out JobHandle waterDeps);
            waterDeps.Complete();
            int waterRunStart = -1;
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
            if (waterRunStart >= 0)
            {
                AddRiverHit(hits, a, dir, waterRunStart, sampleCount - 1, step);
            }

            const int subSegments = 10;
            float2 routeVec = b - a;
            foreach (ObstacleEdge edge in CollectObstacleEdges())
            {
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

            hits.Sort((left, right) => left.IntervalStart.CompareTo(right.IntervalStart));

            var intervals = new List<ObstacleHit>();
            foreach (ObstacleHit hit in hits)
            {
                if (intervals.Count > 0 && hit.IntervalStart <= intervals[intervals.Count - 1].IntervalEnd + mergeGap)
                {
                    ObstacleHit last = intervals[intervals.Count - 1];
                    last.IntervalEnd = math.max(last.IntervalEnd, hit.IntervalEnd);
                    if (string.Equals(last.Kind, hit.Kind, StringComparison.Ordinal) && last.Kind == "river")
                    {
                        // same river run; keep the merged interval
                    }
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
                zones = ComputeZones(intervals, heights, step, routeLength, requiredDepth, portalMargin, grade, out planError);
                if (zones == null)
                {
                    break;
                }
                int mergeIndex = -1;
                for (int i = 1; i < zones.Count; i++)
                {
                    if (zones[i].RampStart <= zones[i - 1].RampEnd + 1f)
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

            var obstacleResults = new List<object>();
            foreach (ObstacleHit hit in hits)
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

            if (zones == null)
            {
                return BridgeResponse.Json(new
                {
                    ok = false,
                    error = planError ?? "could not fit tunnel ramps within the route",
                    prefab = prefab.name,
                    route = new { x1, z1, x2, z2, length = Round3(routeLength) },
                    geometry = new
                    {
                        elevationLimit = limit,
                        defaultWidth = width,
                        maxSlopeSteepness = prefabMaxSlope,
                        requiredDepth = Round3(requiredDepth),
                        maxGrade = grade,
                        mergeGap = Round3(mergeGap),
                    },
                    obstacles = obstacleResults,
                });
            }

            var zoneResults = new List<object>();
            var segmentResults = new List<object>();
            float cursor = 0f;
            foreach (TunnelZone zone in zones)
            {
                AddSurfaceSegments(segmentResults, a, dir, cursor, zone.RampStart);
                float groundAtStart = GroundAt(heights, step, routeLength, zone.TunnelStart);
                float groundAtEnd = GroundAt(heights, step, routeLength, zone.TunnelEnd);
                AddSegment(segmentResults, "rampDown", a, dir, zone.RampStart, zone.TunnelStart, 0f, zone.TunnelY - groundAtStart);
                AddSegment(segmentResults, "tunnel", a, dir, zone.TunnelStart, zone.TunnelEnd, zone.TunnelY - groundAtStart, zone.TunnelY - groundAtEnd);
                AddSegment(segmentResults, "rampUp", a, dir, zone.TunnelEnd, zone.RampEnd, zone.TunnelY - groundAtEnd, 0f);
                cursor = zone.RampEnd;
                zoneResults.Add(new
                {
                    rampStart = Round3(zone.RampStart),
                    tunnelStart = Round3(zone.TunnelStart),
                    tunnelEnd = Round3(zone.TunnelEnd),
                    rampEnd = Round3(zone.RampEnd),
                    tunnelY = Round3(zone.TunnelY),
                    minGround = Round3(zone.MinGround),
                    obstacles = zone.ObstacleCount,
                });
            }
            AddSurfaceSegments(segmentResults, a, dir, cursor, routeLength);

            return BridgeResponse.Json(new
            {
                ok = true,
                prefab = prefab.name,
                route = new { x1, z1, x2, z2, length = Round3(routeLength) },
                geometry = new
                {
                    elevationLimit = limit,
                    defaultWidth = width,
                    maxSlopeSteepness = prefabMaxSlope,
                    requiredDepth = Round3(requiredDepth),
                    depthMargin = margin,
                    portalMargin = Round3(portalMargin),
                    maxGrade = grade,
                    mergeGap = Round3(mergeGap),
                    waterDepth = waterThreshold,
                },
                needsTunnel = zones.Count > 0,
                obstacles = obstacleResults,
                zones = zoneResults,
                segments = segmentResults,
                note = "e1/e2 are terrain-relative meters for POST /build/road/connect; apply segments in order with snapping",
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

        private static List<TunnelZone> ComputeZones(
            List<ObstacleHit> intervals,
            float[] heights,
            float step,
            float routeLength,
            float requiredDepth,
            float portalMargin,
            float grade,
            out string error)
        {
            error = null;
            var zones = new List<TunnelZone>();
            foreach (ObstacleHit interval in intervals)
            {
                float tunnelStart = math.clamp(interval.IntervalStart - portalMargin, 0f, routeLength);
                float tunnelEnd = math.clamp(interval.IntervalEnd + portalMargin, 0f, routeLength);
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
                float tunnelY = minGround - requiredDepth;

                float rampStart = float.NaN;
                for (float s = tunnelStart - 2f; s >= 0f; s -= 2f)
                {
                    float distance = tunnelStart - s;
                    if (distance < 8f)
                    {
                        continue;
                    }
                    float ground = GroundAt(heights, step, routeLength, s);
                    if (math.abs(tunnelY - ground) <= grade * distance)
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
                    if (distance < 8f)
                    {
                        continue;
                    }
                    float ground = GroundAt(heights, step, routeLength, s);
                    if (math.abs(tunnelY - ground) <= grade * distance)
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

                zones.Add(new TunnelZone
                {
                    RampStart = rampStart,
                    TunnelStart = tunnelStart,
                    TunnelEnd = tunnelEnd,
                    RampEnd = rampEnd,
                    TunnelY = tunnelY,
                    MinGround = minGround,
                    ObstacleCount = 1,
                });
            }
            return zones;
        }

        private static void AddSurfaceSegments(List<object> segments, float2 a, float2 dir, float from, float to)
        {
            if (to - from > 0.5f)
            {
                AddSegment(segments, "surface", a, dir, from, to, 0f, 0f);
            }
        }

        private static void AddSegment(
            List<object> segments,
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
            segments.Add(new
            {
                role,
                x1 = Round3(p1.x),
                z1 = Round3(p1.y),
                x2 = Round3(p2.x),
                z2 = Round3(p2.y),
                e1 = Round3(e1),
                e2 = Round3(e2),
                length = Round3(to - from),
            });
        }

        private static float Round3(float value)
        {
            return math.round(value * 1000f) / 1000f;
        }
    }
}
