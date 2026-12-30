using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Road changes through BridgeRoadToolSystem: Replace (the road tool's
    /// Replace mode) changes the road type of existing segments, e.g. widen a
    /// highway or turn a two-way street into a one-way one, keeping the nodes,
    /// connections and (where the width allows) the buildings along it; Connect
    /// builds a segment whose ends snap to existing junctions or split existing
    /// segments, so new links, ramps and track spurs are actually joined up.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private BridgeResponse ConnectRoad(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                return BridgeResponse.Error(400, "provide ?prefab=<network prefab name> (see cs2_find_prefabs category road or net)");
            }
            if (!request.TryGetFloat("x1", out float x1) || !request.TryGetFloat("z1", out float z1)
                || !request.TryGetFloat("x2", out float x2) || !request.TryGetFloat("z2", out float z2))
            {
                return BridgeResponse.Error(400, "provide ?x1=&z1=&x2=&z2= world coordinates for both ends");
            }
            float snap = request.TryGetFloat("snap", out float rawSnap) ? math.clamp(rawSnap, 0f, 50f) : 8f;
            if (!TryFindPrefabByName(NetPrefabQuery, prefabName, out Entity prefabEntity, out PrefabBase prefab))
            {
                return BridgeResponse.Error(404, $"unknown network prefab '{prefabName}' (see cs2_find_prefabs category road or net)");
            }
            if (IsLocked(prefabEntity) && !IsForced(request))
            {
                return BridgeResponse.Error(409, $"prefab '{prefab.name}' is locked (milestone not reached); pass force=true to build anyway");
            }
            if (!EntityManager.HasComponent<NetData>(prefabEntity))
            {
                return BridgeResponse.Error(400, $"'{prefab.name}' is not a network prefab");
            }
            NetData netData = EntityManager.GetComponentData<NetData>(prefabEntity);

            TerrainHeightData heightData = World.GetOrCreateSystemManaged<TerrainSystem>().GetHeightData();
            ResolveBuildEnds(new float2(x1, z1), new float2(x2, z2), snap, netData, ref heightData, out BridgeRoadToolSystem.BuildEnd start, out BridgeRoadToolSystem.BuildEnd end);
            // Free ends can be raised (bridges, flyovers) or lowered (tunnels); snapped ends keep the height of what they join.
            if (start.Entity == Entity.Null && request.TryGetFloat("e1", out float e1))
            {
                start.Elevation = math.clamp(e1, -30f, 60f);
                start.Position.y += start.Elevation;
            }
            if (end.Entity == Entity.Null && request.TryGetFloat("e2", out float e2))
            {
                end.Elevation = math.clamp(e2, -30f, 60f);
                end.Position.y += end.Elevation;
            }
            if (start.Entity != Entity.Null && start.Entity == end.Entity)
            {
                return BridgeResponse.Error(400, "both ends snap to the same junction or segment; move an end or lower snap");
            }
            float length = math.distance(start.Position.xz, end.Position.xz);
            if (length < 4f || length > 1500f)
            {
                return BridgeResponse.Error(400, $"segment length after snapping is {length:F0}m; it must be 4-1500m");
            }

            Bezier4x3 bezier;
            if (request.TryGetFloat("cx", out float cx) & request.TryGetFloat("cz", out float cz))
            {
                // Quadratic bezier through the control point, elevated to cubic.
                float3 a = start.Position;
                float3 d = end.Position;
                float3 m = new float3(cx, math.lerp(a.y, d.y, 0.5f), cz);
                bezier = new Bezier4x3(a, a + (m - a) * (2f / 3f), d + (m - d) * (2f / 3f), d);
            }
            else
            {
                bezier = NetUtils.StraightCurve(start.Position, end.Position);
            }
            // Follow the terrain between the ends, then lift the middle by the
            // interpolated end elevations (as cs2_build_road does for bridges).
            Curve raw = new Curve { m_Bezier = bezier, m_Length = MathUtils.Length(bezier) };
            bezier = NetUtils.AdjustPosition(raw, start.Entity != Entity.Null, false, end.Entity != Entity.Null, ref heightData).m_Bezier;
            // Snapped ends already carry their absolute height in Position; only free ends
            // have a terrain-relative elevation offset that must lift the control points.
            float liftStart = start.Entity == Entity.Null ? start.Elevation : 0f;
            float liftEnd = end.Entity == Entity.Null ? end.Elevation : 0f;
            bezier.b.y += math.lerp(liftStart, liftEnd, 1f / 3f);
            bezier.c.y += math.lerp(liftStart, liftEnd, 2f / 3f);
            bezier.a = start.Position;
            bezier.d = end.Position;

            if (request.TryGetBool("dryRun", out bool dryRun) && dryRun)
            {
                return BridgeResponse.Json(new
                {
                    dryRun = true,
                    prefab = prefab.name,
                    start = new { x = start.Position.x, y = start.Position.y, z = start.Position.z },
                    end = new { x = end.Position.x, y = end.Position.y, z = end.Position.z },
                    length,
                    note = "snapping preview only; nothing was built; game collision validation runs when applied",
                });
            }
            if (TransitToolsBusy(out error))
            {
                return error;
            }
            BridgeRoadToolSystem tool = World.GetOrCreateSystemManaged<BridgeRoadToolSystem>();
            if (!tool.TryQueueBuild(prefabEntity, prefab, start, end, bezier, request))
            {
                return BridgeResponse.Error(409, "another road operation is in progress, retry shortly");
            }
            // Completed asynchronously by BridgeRoadToolSystem over the next tool frames.
            return null;
        }

        /// <summary>
        /// Snap like the road tool: the nearest junction of a compatible network
        /// within the snap distance, else the nearest compatible segment (split
        /// there, or its end node when the point is at an end), else a free point
        /// on the terrain. Compatible = the networks' layers can connect (so a
        /// track never joins a road).
        /// </summary>
        /// <summary>
        /// Resolve both connect ends in one pass over the network: bulk component
        /// arrays, prefab layer compatibility cache and a curve-bbox reject so the
        /// per-edge Edge/Node lookups and distance maths only run for nearby edges.
        /// Mirrors the old per-point ResolveBuildEnd exactly (same tie breaking).
        /// </summary>
        private void ResolveBuildEnds(
            float2 pointA,
            float2 pointB,
            float snap,
            NetData netData,
            ref TerrainHeightData heightData,
            out BridgeRoadToolSystem.BuildEnd start,
            out BridgeRoadToolSystem.BuildEnd end)
        {
            Entity bestNodeA = Entity.Null;
            Entity bestEdgeA = Entity.Null;
            float bestNodeDistanceA = snap;
            float bestEdgeDistanceA = snap;
            float bestTA = 0f;
            Entity bestNodeB = Entity.Null;
            Entity bestEdgeB = Entity.Null;
            float bestNodeDistanceB = snap;
            float bestEdgeDistanceB = snap;
            float bestTB = 0f;
            var compatible = new Dictionary<Entity, bool>();
            using (NativeArray<Entity> edges = NetEdgeQuery.ToEntityArray(Allocator.Temp))
            using (NativeArray<Curve> curves = NetEdgeQuery.ToComponentDataArray<Curve>(Allocator.Temp))
            using (NativeArray<PrefabRef> prefabs = NetEdgeQuery.ToComponentDataArray<PrefabRef>(Allocator.Temp))
            {
                for (int i = 0; i < edges.Length; i++)
                {
                    Entity prefabEntity = prefabs[i].m_Prefab;
                    if (!compatible.TryGetValue(prefabEntity, out bool ok))
                    {
                        ok = false;
                        if (EntityManager.HasComponent<NetData>(prefabEntity))
                        {
                            NetData other = EntityManager.GetComponentData<NetData>(prefabEntity);
                            ok = (netData.m_ConnectLayers & other.m_RequiredLayers) != 0
                                || (other.m_ConnectLayers & netData.m_RequiredLayers) != 0;
                        }
                        compatible[prefabEntity] = ok;
                    }
                    if (!ok)
                    {
                        continue;
                    }
                    Bezier4x3 curve = curves[i].m_Bezier;
                    float2 min = math.min(math.min(curve.a.xz, curve.b.xz), math.min(curve.c.xz, curve.d.xz));
                    float2 max = math.max(math.max(curve.a.xz, curve.b.xz), math.max(curve.c.xz, curve.d.xz));
                    bool nearA = !math.any(pointA < min - snap) && !math.any(pointA > max + snap);
                    bool nearB = !math.any(pointB < min - snap) && !math.any(pointB > max + snap);
                    if (!nearA && !nearB)
                    {
                        continue;
                    }
                    Edge ends = EntityManager.GetComponentData<Edge>(edges[i]);
                    if (nearA)
                    {
                        foreach (Entity node in new[] { ends.m_Start, ends.m_End })
                        {
                            float nodeDistance = math.distance(EntityManager.GetComponentData<Node>(node).m_Position.xz, pointA);
                            if (nodeDistance < bestNodeDistanceA)
                            {
                                bestNodeDistanceA = nodeDistance;
                                bestNodeA = node;
                            }
                        }
                        float edgeDistance = MathUtils.Distance(curve.xz, pointA, out float t);
                        if (edgeDistance < bestEdgeDistanceA)
                        {
                            bestEdgeDistanceA = edgeDistance;
                            bestEdgeA = edges[i];
                            bestTA = t;
                        }
                    }
                    if (nearB)
                    {
                        foreach (Entity node in new[] { ends.m_Start, ends.m_End })
                        {
                            float nodeDistance = math.distance(EntityManager.GetComponentData<Node>(node).m_Position.xz, pointB);
                            if (nodeDistance < bestNodeDistanceB)
                            {
                                bestNodeDistanceB = nodeDistance;
                                bestNodeB = node;
                            }
                        }
                        float edgeDistance = MathUtils.Distance(curve.xz, pointB, out float t);
                        if (edgeDistance < bestEdgeDistanceB)
                        {
                            bestEdgeDistanceB = edgeDistance;
                            bestEdgeB = edges[i];
                            bestTB = t;
                        }
                    }
                }
            }
            start = FinishBuildEnd(bestNodeA, bestEdgeA, bestTA, pointA, ref heightData);
            end = FinishBuildEnd(bestNodeB, bestEdgeB, bestTB, pointB, ref heightData);
        }

        private BridgeRoadToolSystem.BuildEnd FinishBuildEnd(
            Entity bestNode,
            Entity bestEdge,
            float bestT,
            float2 point,
            ref TerrainHeightData heightData)
        {
            var result = new BridgeRoadToolSystem.BuildEnd();
            if (bestNode == Entity.Null && bestEdge != Entity.Null && (bestT < 0.02f || bestT > 0.98f))
            {
                Edge ends = EntityManager.GetComponentData<Edge>(bestEdge);
                bestNode = bestT < 0.02f ? ends.m_Start : ends.m_End;
            }
            if (bestNode != Entity.Null)
            {
                result.Entity = bestNode;
                result.Position = EntityManager.GetComponentData<Node>(bestNode).m_Position;
                result.Elevation = EntityManager.HasComponent<Game.Net.Elevation>(bestNode)
                    ? math.csum(EntityManager.GetComponentData<Game.Net.Elevation>(bestNode).m_Elevation) * 0.5f
                    : 0f;
            }
            else if (bestEdge != Entity.Null)
            {
                result.Entity = bestEdge;
                result.Split = bestT;
                result.Position = MathUtils.Position(EntityManager.GetComponentData<Curve>(bestEdge).m_Bezier, bestT);
                result.Elevation = EntityManager.HasComponent<Game.Net.Elevation>(bestEdge)
                    ? math.csum(EntityManager.GetComponentData<Game.Net.Elevation>(bestEdge).m_Elevation) * 0.5f
                    : 0f;
            }
            else
            {
                result.Position = new float3(point.x, 0f, point.y);
                result.Position.y = TerrainUtils.SampleHeight(ref heightData, result.Position);
            }
            return result;
        }

        private BridgeResponse ReplaceRoad(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (!request.Query.TryGetValue("prefab", out string prefabName) || string.IsNullOrEmpty(prefabName))
            {
                return BridgeResponse.Error(400, "provide ?prefab=<road prefab name> (see cs2_find_prefabs category road)");
            }
            if (!request.Query.TryGetValue("roads", out string rawRoads) || string.IsNullOrEmpty(rawRoads))
            {
                return BridgeResponse.Error(400,
                    "provide ?roads=<list separated by ';'>, each 'index:version' of a road segment from cs2_list_roads");
            }
            string[] items = rawRoads.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (items.Length > 50)
            {
                return BridgeResponse.Error(400, "too many segments in one replacement (max 50)");
            }

            var edges = new List<Entity>();
            for (int i = 0; i < items.Length; i++)
            {
                string item = items[i].Trim();
                if (!TryParseEntityRef(item, out Entity edge) || !EntityManager.Exists(edge)
                    || !EntityManager.HasComponent<Edge>(edge) || !EntityManager.HasComponent<Curve>(edge)
                    || !EntityManager.HasComponent<Composition>(edge))
                {
                    return BridgeResponse.Error(404, $"segment #{i + 1} ('{item}') is not an existing road segment (use index:version from cs2_list_roads)");
                }
                if (EntityManager.HasComponent<Temp>(edge) || EntityManager.HasComponent<Deleted>(edge))
                {
                    return BridgeResponse.Error(409, $"segment #{i + 1} ('{item}') is being modified; retry shortly");
                }
                if (EntityManager.HasComponent<Owner>(edge))
                {
                    return BridgeResponse.Error(409,
                        $"segment #{i + 1} ('{item}') belongs to a building or asset (e.g. an interchange); replace the owner instead");
                }
                if (!edges.Contains(edge))
                {
                    edges.Add(edge);
                }
            }

            if (!TryFindPrefabByName(RoadPrefabQuery, prefabName, out Entity prefabEntity, out PrefabBase prefab))
            {
                return BridgeResponse.Error(404, $"no road prefab named '{prefabName}' (see cs2_find_prefabs category road)");
            }
            if (IsLocked(prefabEntity) && !IsForced(request))
            {
                return BridgeResponse.Error(409, $"road prefab '{prefab.name}' is locked (milestone not reached); pass force=true to use it anyway");
            }
            bool invert = request.TryGetBool("invert", out bool rawInvert) && rawInvert;
            if (TransitToolsBusy(out error))
            {
                return error;
            }

            BridgeRoadToolSystem tool = World.GetOrCreateSystemManaged<BridgeRoadToolSystem>();
            if (!tool.TryQueueReplace(edges.ToArray(), prefabEntity, prefab, invert, request))
            {
                return BridgeResponse.Error(409, "another road operation is in progress, retry shortly");
            }
            // Completed asynchronously by BridgeRoadToolSystem over the next tool frames.
            return null;
        }
    }
}
