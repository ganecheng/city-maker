using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Mathematics;
using Game.Net;
using Game.Objects;
using Game.Prefabs;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Whole-map hierarchical grid plan (planning only): classifies every grid
    /// edge by terrain slope / water / obstacle crossings and picks tunnel
    /// crossing points roughly every crossingSpacing metres along each obstacle
    /// corridor (preferring higher-class roads).
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private sealed class CityGridLine
        {
            public float Coord;
            public int Level;
            public string ClassName;
            public string Prefab;
        }

        private sealed class CityGridEdge
        {
            public int Id;
            public float X1;
            public float Z1;
            public float X2;
            public float Z2;
            public int Level;
            public string ClassName;
            public string Prefab;
            public bool BigWater;
            public bool ShoreBigWater;
            public bool Steep;
            public bool HasRiver;
            public bool HasObstacle;
            public bool Selected;
            public bool TunnelReplaced;
            public bool TunnelConflictRemoved;
            public bool BuildingBlocked;
            public bool ExistingRoadBlocked;
            public bool ObstacleBlocked;
            public bool WaterBankBlocked;
        }

        private sealed class CityBuildingFootprint
        {
            public float X;
            public float Z;
            public float Radius;
        }

        private sealed class CityExistingRoad
        {
            public Entity Entity;
            public string Prefab;
            public float HalfWidth;
            public Bezier4x3 Bezier;
            public float2 Min;
            public float2 Max;
        }

        private sealed class CityWaterRun
        {
            public float Start;
            public float End;
            public bool IsBig;
            public int CorridorId;
        }

        private sealed class CityCorridor
        {
            public int Id;
            public string Kind;
            public float2 Axis;
            public float UMin;
            public float UMax;
            public float Length;
            public int CandidateCount;
            public int SelectedCount;
            public bool HasMountainSpan;
            public float SpanX1;
            public float SpanZ1;
            public float SpanX2;
            public float SpanZ2;
        }

        private sealed class CityCrossingCandidate
        {
            public int EdgeId;
            public int CorridorId;
            public string Kind;
            public float U;
            public float Station;
            public float X;
            public float Z;
            public int Level;
        }

        private sealed class CityTunnelPlan
        {
            public CityCrossingCandidate Crossing;
            public TunnelPlanData Plan;
            public int ConflictEdgesRemoved;
        }

        private sealed class CityPlanInputs
        {
            public int Primary;
            public int Secondary;
            public int Local;
            public int Limit;
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;
            public float MaxTerrainSlope;
            public float WaterDepth;
            public float MaxWaterWidth;
            public float CrossingSpacing;
            public float SampleStep;
            public float BuildingClearance;
            public float JunctionClearance;
            public float EdgeMargin;
            public float ObstacleClearance;
            public float RiverBankClearance;
            public bool IncludeSegments;
            public bool IncludePieces;
            public bool AllowSteepCorridor;
            public bool AvoidBuildings;
            public List<CityGridLine> XLines;
            public List<CityGridLine> ZLines;
            public List<ObstacleEdge> ObstacleEdges;
            public List<CityBuildingFootprint> Buildings;
            public List<CityExistingRoad> ExistingRoads;
            public Dictionary<string, TunnelPrefabInfo> PrefabInfos;
            public TerrainSnapshot Terrain;
            public WaterDepthSnapshot Water;
        }

        private sealed class CityPlanBaseSnapshot
        {
            public TerrainSnapshot Terrain;
            public WaterDepthSnapshot Water;
            public List<ObstacleEdge> ObstacleEdges;
            public List<CityBuildingFootprint> RawBuildings;
            public List<CityExistingRoad> ExistingRoads;
            public Dictionary<string, TunnelPrefabInfo> PrefabInfos;
            public int RoadCount;
            public int BuildingCount;
            public float CapturedAt;
            public long EstimatedBytes;
        }

        private sealed class CityPlanJob
        {
            public string Key;
            public CityPlanInputs Inputs;
            public readonly List<BridgeRequest> Waiters = new List<BridgeRequest>();
            public readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            public bool Sealed;
            public volatile bool NeedsJson;
        }

        private const int MaxPlanJobs = 1;
        private const float SnapshotReuseSeconds = 10f;
        private const long MaxPlanSnapshotBytes = 512L * 1024 * 1024;

        private readonly object m_PlanGate = new object();
        private readonly Dictionary<string, CityPlanJob> m_PlanJobs =
            new Dictionary<string, CityPlanJob>(StringComparer.Ordinal);
        private readonly SemaphoreSlim m_PlanSemaphore = new SemaphoreSlim(1, 1);
        private CityPlanBaseSnapshot m_PlanSnapshot;
        private Entity m_PlanSnapshotCity;

        private const float MinSurfacePieceLength = 20f;
        private const float MaxTunnelPieceLength = 195f;
        private const float HorizontalTunnelDepthExtra = 0f;
        private const float VerticalTunnelDepthExtra = 6f;
        private const float TunnelDepthRetryStep = 4f;
        private const int TunnelDepthRetryCount = 3;
        private const float TunnelMinVerticalSeparation = 4f;
        private const float MinMountainRunLength = 120f;
        private const float MaxTunnelRouteLength = 3200f;
        private const float MaxMountainRunLength = 2400f;
        private const int MinPrimarySpacing = CityPlanLimits.MinPrimarySpacing;
        private const int MinSecondarySpacing = CityPlanLimits.MinSecondarySpacing;
        private const int MinLocalSpacing = CityPlanLimits.MinLocalSpacing;
        private const int MaxGridLinesPerAxis = CityPlanLimits.MaxGridLinesPerAxis;
        private const int MaxGridEdges = CityPlanLimits.MaxGridEdges;
        private const int MaxPlanPieces = CityPlanLimits.MaxPlanPieces;


        private static void AddTunnelSegmentPieces(
            List<CityPlanPiece> pieceResults,
            string group,
            string prefabName,
            TunnelPlanSegment seg,
            List<CityGridLine> xLines,
            List<CityGridLine> zLines,
            TerrainSnapshot heightData,
            float junctionClearance,
            CancellationToken cancellationToken)
        {
            ThrowIfPlanCancelled(cancellationToken);
            bool horizontal = math.abs(seg.Z2 - seg.Z1) <= math.abs(seg.X2 - seg.X1);
            float a0 = horizontal ? seg.X1 : seg.Z1;
            float a1 = horizontal ? seg.X2 : seg.Z2;
            if (math.abs(a1 - a0) < 0.01f)
            {
                return;
            }
            float absY1 = 0f;
            float absY2 = 0f;
            if (seg.Role != "surface")
            {
                float hStart = heightData.SampleHeight(new float3(seg.X1, 0f, seg.Z1));
                float hEnd = heightData.SampleHeight(new float3(seg.X2, 0f, seg.Z2));
                absY1 = hStart + seg.E1;
                absY2 = hEnd + seg.E2;
            }
            float lo = math.min(a0, a1);
            float hi = math.max(a0, a1);
            var rawCuts = new List<float>();
            if (horizontal)
            {
                if (seg.Role == "surface")
                {
                    for (int i = 0; i < xLines.Count; i++)
                    {
                        float c = xLines[i].Coord;
                        if (c > lo + 0.01f && c < hi - 0.01f)
                        {
                            rawCuts.Add(c);
                        }
                    }
                }
                else if (seg.Length > MaxTunnelPieceLength + 0.01f)
                {
                    for (int i = 0; i + 1 < xLines.Count; i++)
                    {
                        float c = (xLines[i].Coord + xLines[i + 1].Coord) * 0.5f;
                        if (c > lo + 0.01f && c < hi - 0.01f)
                        {
                            rawCuts.Add(c);
                        }
                    }
                }
            }
            else
            {
                if (seg.Role == "surface")
                {
                    for (int i = 0; i < zLines.Count; i++)
                    {
                        float c = zLines[i].Coord;
                        if (c > lo + 0.01f && c < hi - 0.01f)
                        {
                            rawCuts.Add(c);
                        }
                    }
                }
                else if (seg.Length > MaxTunnelPieceLength + 0.01f)
                {
                    for (int i = 0; i + 1 < zLines.Count; i++)
                    {
                        float c = (zLines[i].Coord + zLines[i + 1].Coord) * 0.5f;
                        if (c > lo + 0.01f && c < hi - 0.01f)
                        {
                            rawCuts.Add(c);
                        }
                    }
                }
            }
            float minGap = math.max(20f, junctionClearance);
            var cuts = new List<float> { lo };
            foreach (float c in rawCuts)
            {
                if (seg.Role != "surface" && (c - lo < minGap || hi - c < minGap))
                {
                    continue;
                }
                AddTunnelCut(cuts, c);
            }
            AddTunnelCut(cuts, hi);
            for (int i = 0; i + 1 < cuts.Count; i++)
            {
                if ((i & 15) == 0)
                {
                    ThrowIfPlanCancelled(cancellationToken);
                }
                float c1 = cuts[i];
                float c2 = cuts[i + 1];
                float t1 = (c1 - a0) / (a1 - a0);
                float t2 = (c2 - a0) / (a1 - a0);
                float x1 = horizontal ? c1 : seg.X1;
                float z1 = horizontal ? seg.Z1 : c1;
                float x2 = horizontal ? c2 : seg.X2;
                float z2 = horizontal ? seg.Z2 : c2;
                float e1 = 0f;
                float e2 = 0f;
                if (seg.Role != "surface")
                {
                    float y1Abs = math.lerp(absY1, absY2, t1);
                    float y2Abs = math.lerp(absY1, absY2, t2);
                    e1 = y1Abs - heightData.SampleHeight(new float3(x1, 0f, z1));
                    e2 = y2Abs - heightData.SampleHeight(new float3(x2, 0f, z2));
                }
                pieceResults.Add(new CityPlanPiece
                {
                    Group = group,
                    Role = seg.Role,
                    Prefab = prefabName,
                    X1 = Round3(x1),
                    Z1 = Round3(z1),
                    X2 = Round3(x2),
                    Z2 = Round3(z2),
                    E1 = Round3(e1),
                    E2 = Round3(e2),
                    Length = Round3(c2 - c1),
                });
            }
        }

        private static void AddTunnelCut(List<float> cuts, float c)
        {
            float prev = cuts[cuts.Count - 1];
            float len = c - prev;
            if (len <= 0.01f)
            {
                return;
            }
            if (len > MaxTunnelPieceLength)
            {
                int parts = (int)math.ceil(len / MaxTunnelPieceLength);
                for (int k = 1; k < parts; k++)
                {
                    cuts.Add(prev + len * k / parts);
                }
            }
            cuts.Add(c);
        }

        private static int GcdInt(int a, int b)
        {
            while (b != 0)
            {
                int t = a % b;
                a = b;
                b = t;
            }
            return a < 0 ? -a : a;
        }

        private static bool IsMultipleOf(float value, int spacing)
        {
            float q = value / spacing;
            return math.abs(q - math.round(q)) < 1e-4f;
        }

        private static int LineLevelOf(float coord, int primary, int secondary, int local)
        {
            if (primary > 0 && IsMultipleOf(coord, primary))
            {
                return 0;
            }
            if (secondary > 0 && IsMultipleOf(coord, secondary))
            {
                return 1;
            }
            if (local > 0 && IsMultipleOf(coord, local))
            {
                return 2;
            }
            return -1;
        }

        private static string ClassNameOf(int level)
        {
            switch (level)
            {
                case 0: return "primary";
                case 1: return "secondary";
                case 2: return "local";
                default: return "unknown";
            }
        }

        private static string PrefabOf(int level)
        {
            switch (level)
            {
                case 0: return "XL Road Divided";
                case 1: return "Large Road Divided";
                case 2: return "Large Road";
                default: return "Large Road";
            }
        }

        private static List<CityGridLine> BuildCityLines(float min, float max, int primary, int secondary, int local)
        {
            var byCoord = new Dictionary<int, CityGridLine>();
            int[] spacings = { primary, secondary, local };
            foreach (int spacing in spacings)
            {
                if (spacing <= 0)
                {
                    continue;
                }
                int k0 = (int)math.ceil(min / spacing);
                int k1 = (int)math.floor(max / spacing);
                for (int k = k0; k <= k1; k++)
                {
                    int coord = k * spacing;
                    if (byCoord.ContainsKey(coord))
                    {
                        continue;
                    }
                    int level = LineLevelOf(coord, primary, secondary, local);
                    if (level < 0)
                    {
                        continue;
                    }
                    byCoord[coord] = new CityGridLine
                    {
                        Coord = coord,
                        Level = level,
                        ClassName = ClassNameOf(level),
                        Prefab = PrefabOf(level),
                    };
                }
            }
            var lines = new List<CityGridLine>(byCoord.Values);
            lines.Sort((a, b) => a.Coord.CompareTo(b.Coord));
            return lines;
        }

        private static float TerrainSlopeAt(TerrainSnapshot heightData, float x, float z)
        {
            const float d = 8f;
            float gx = (heightData.SampleHeight(new float3(x + d, 0f, z))
                        - heightData.SampleHeight(new float3(x - d, 0f, z))) / (2f * d);
            float gz = (heightData.SampleHeight(new float3(x, 0f, z + d))
                        - heightData.SampleHeight(new float3(x, 0f, z - d))) / (2f * d);
            return math.length(new float2(gx, gz));
        }

        private BridgeResponse PlanCity(BridgeRequest request)
        {
            if (!TryGetCity(out Entity city, out BridgeResponse error))
            {
                return error;
            }
            string planKey = CityPlanKey(city, request);
            if (TryAttachPlanWaiter(planKey, request))
            {
                return null;
            }

            CityMakerConfig config = CityMakerConfig.Load();
            int primary = request.TryGetInt("primary", out int rawPrimary)
                ? CityPlanLimits.ClampPrimary(rawPrimary)
                : CityPlanLimits.ClampPrimary(config.Primary);
            int secondary = request.TryGetInt("secondary", out int rawSecondary)
                ? CityPlanLimits.ClampSecondary(rawSecondary)
                : CityPlanLimits.ClampSecondary(config.Secondary);
            int local = request.TryGetInt("local", out int rawLocal)
                ? CityPlanLimits.ClampLocal(rawLocal)
                : CityPlanLimits.ClampLocal(config.Local);
            if (primary == 0 && secondary == 0 && local == 0)
            {
                return BridgeResponse.Error(400, "at least one of primary/secondary/local spacing must be > 0");
            }
            const float mapHalf = 7168f;
            float minX = request.TryGetFloat("minX", out float rawMinX) ? math.clamp(rawMinX, -mapHalf, mapHalf) : -mapHalf;
            float maxX = request.TryGetFloat("maxX", out float rawMaxX) ? math.clamp(rawMaxX, -mapHalf, mapHalf) : mapHalf;
            float minZ = request.TryGetFloat("minZ", out float rawMinZ) ? math.clamp(rawMinZ, -mapHalf, mapHalf) : -mapHalf;
            float maxZ = request.TryGetFloat("maxZ", out float rawMaxZ) ? math.clamp(rawMaxZ, -mapHalf, mapHalf) : mapHalf;
            if (minX >= maxX || minZ >= maxZ)
            {
                return BridgeResponse.Error(400, "region is empty: require minX < maxX and minZ < maxZ");
            }
            float maxTerrainSlope = request.TryGetFloat("maxTerrainSlope", out float rawSlope)
                ? math.clamp(rawSlope, CityPlanLimits.MinTerrainSlope, CityPlanLimits.MaxTerrainSlope)
                : config.MaxTerrainSlope;
            float waterDepth = request.TryGetFloat("waterDepth", out float rawWaterDepth)
                ? math.clamp(rawWaterDepth, CityPlanLimits.MinWaterDepth, CityPlanLimits.MaxWaterDepth)
                : config.WaterDepth;
            float maxWaterWidth = request.TryGetFloat("maxWaterWidth", out float rawMaxWaterWidth)
                ? math.clamp(rawMaxWaterWidth, CityPlanLimits.MinMaxWaterWidth, CityPlanLimits.MaxMaxWaterWidth)
                : config.MaxWaterWidth;
            float crossingSpacing = request.TryGetFloat("crossingSpacing", out float rawSpacing)
                ? math.clamp(rawSpacing, CityPlanLimits.MinCrossingSpacing, CityPlanLimits.MaxCrossingSpacing)
                : config.CrossingSpacing;
            float sampleStep = request.TryGetFloat("sampleStep", out float rawSampleStep)
                ? math.clamp(rawSampleStep, CityPlanLimits.MinSampleStep, CityPlanLimits.MaxSampleStep)
                : config.SampleStep;
            int limit = request.TryGetInt("limit", out int rawLimit) ? math.clamp(rawLimit, 1, 2000) : 100;
            bool includeSegments = request.TryGetBool("segments", out bool rawSegments) && rawSegments;
            bool includePieces = request.TryGetBool("pieces", out bool rawPieces) && rawPieces;
            bool allowSteepCorridor = request.TryGetBool("allowSteepCorridor", out bool rawAllowSteepCorridor)
                ? rawAllowSteepCorridor
                : config.AllowSteepCorridor;
            float buildingClearance = request.TryGetFloat("buildingClearance", out float rawClearance)
                ? math.clamp(rawClearance, CityPlanLimits.MinBuildingClearance, CityPlanLimits.MaxBuildingClearance)
                : config.BuildingClearance;
            bool avoidBuildings = request.TryGetBool("avoidBuildings", out bool rawAvoidBuildings)
                ? rawAvoidBuildings
                : config.AvoidBuildings;
            float junctionClearance = request.TryGetFloat("junctionClearance", out float rawJunctionClearance)
                ? math.clamp(rawJunctionClearance, CityPlanLimits.MinJunctionClearance, CityPlanLimits.MaxJunctionClearance)
                : config.JunctionClearance;
            float edgeMargin = request.TryGetFloat("edgeMargin", out float rawEdgeMargin)
                ? math.clamp(rawEdgeMargin, CityPlanLimits.MinEdgeMargin, CityPlanLimits.MaxEdgeMargin)
                : config.EdgeMargin;
            float obstacleClearance = request.TryGetFloat("obstacleClearance", out float rawObstacleClearance)
                ? math.clamp(rawObstacleClearance, CityPlanLimits.MinObstacleClearance, CityPlanLimits.MaxObstacleClearance)
                : config.ObstacleClearance;
            float riverBankClearance = request.TryGetFloat("riverBankClearance", out float rawRiverBankClearance)
                ? math.clamp(rawRiverBankClearance, CityPlanLimits.MinRiverBankClearance, CityPlanLimits.MaxRiverBankClearance)
                : config.RiverBankClearance;

            float lineMinX = minX <= -mapHalf + 0.01f ? -mapHalf + edgeMargin : minX;
            float lineMaxX = maxX >= mapHalf - 0.01f ? mapHalf - edgeMargin : maxX;
            float lineMinZ = minZ <= -mapHalf + 0.01f ? -mapHalf + edgeMargin : minZ;
            float lineMaxZ = maxZ >= mapHalf - 0.01f ? mapHalf - edgeMargin : maxZ;
            List<CityGridLine> xLines = BuildCityLines(lineMinX, lineMaxX, primary, secondary, local);
            List<CityGridLine> zLines = BuildCityLines(lineMinZ, lineMaxZ, primary, secondary, local);
            if (xLines.Count < 2 || zLines.Count < 2)
            {
                return BridgeResponse.Error(400, "region needs at least two grid lines per axis");
            }
            long plannedEdgeCount = CityPlanLimits.EdgeCount(xLines.Count, zLines.Count);
            if (CityPlanLimits.ExceedsGrid(xLines.Count, zLines.Count, out plannedEdgeCount))
            {
                return BridgeResponse.Error(400,
                    $"grid too dense: {xLines.Count}x{zLines.Count} lines, {plannedEdgeCount} edges " +
                    $"(limits: {MaxGridLinesPerAxis} lines/axis, {MaxGridEdges} edges); " +
                    "increase primary/secondary/local spacing or edgeMargin");
            }

            if (PlanQueueIsFull())
            {
                return BridgeResponse.Error(503, "plan queue is full; retry later");
            }

            CityPlanBaseSnapshot baseSnapshot = GetOrCapturePlanSnapshot(city);
            var inputs = new CityPlanInputs
            {
                Primary = primary,
                Secondary = secondary,
                Local = local,
                Limit = limit,
                MinX = minX,
                MaxX = maxX,
                MinZ = minZ,
                MaxZ = maxZ,
                MaxTerrainSlope = maxTerrainSlope,
                WaterDepth = waterDepth,
                MaxWaterWidth = maxWaterWidth,
                CrossingSpacing = crossingSpacing,
                SampleStep = sampleStep,
                BuildingClearance = buildingClearance,
                JunctionClearance = junctionClearance,
                EdgeMargin = edgeMargin,
                ObstacleClearance = obstacleClearance,
                RiverBankClearance = riverBankClearance,
                IncludeSegments = includeSegments,
                IncludePieces = includePieces,
                AllowSteepCorridor = allowSteepCorridor,
                AvoidBuildings = avoidBuildings,
                XLines = xLines,
                ZLines = zLines,
                ObstacleEdges = baseSnapshot.ObstacleEdges,
                Buildings = BuildBuildingFootprints(baseSnapshot.RawBuildings, buildingClearance, avoidBuildings),
                ExistingRoads = baseSnapshot.ExistingRoads,
                PrefabInfos = baseSnapshot.PrefabInfos,
                Terrain = baseSnapshot.Terrain,
                Water = baseSnapshot.Water,
            };
            if (!StartCityPlanJob(planKey, inputs, request))
            {
                return BridgeResponse.Error(503, "plan is finishing; retry later");
            }
            return null;
        }

        private static string CityPlanKey(Entity city, BridgeRequest request)
        {
            var builder = new StringBuilder();
            builder.Append(city.Index).Append(':').Append(city.Version);
            if (request.Query.Count > 0)
            {
                var keys = new List<string>(request.Query.Keys);
                keys.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string key in keys)
                {
                    builder.Append('|').Append(key.ToLowerInvariant()).Append('=')
                        .Append(request.Query[key] ?? "");
                }
            }
            return builder.ToString();
        }

        private bool TryAttachPlanWaiter(string key, BridgeRequest request)
        {
            lock (m_PlanGate)
            {
                if (!m_PlanJobs.TryGetValue(key, out CityPlanJob job) || job.Sealed)
                {
                    return false;
                }
                if (!request.IsInternalPlanRequest)
                {
                    job.NeedsJson = true;
                }
                job.Waiters.Add(request);
                request.OnCancel(() => CancelPlanWaiter(job, request));
                return true;
            }
        }

        private bool PlanQueueIsFull()
        {
            lock (m_PlanGate)
            {
                return m_PlanJobs.Count >= MaxPlanJobs;
            }
        }

        private bool StartCityPlanJob(string key, CityPlanInputs inputs, BridgeRequest request)
        {
            var job = new CityPlanJob { Key = key, Inputs = inputs };
            int queued;
            lock (m_PlanGate)
            {
                if (m_PlanJobs.TryGetValue(key, out CityPlanJob existing))
                {
                    if (existing.Sealed)
                    {
                        return false;
                    }
                    if (!request.IsInternalPlanRequest)
                    {
                        existing.NeedsJson = true;
                    }
                    existing.Waiters.Add(request);
                    request.OnCancel(() => CancelPlanWaiter(existing, request));
                    return true;
                }
                job.NeedsJson = !request.IsInternalPlanRequest;
                job.Waiters.Add(request);
                m_PlanJobs[key] = job;
                queued = m_PlanJobs.Count;
            }
            request.OnCancel(() => CancelPlanWaiter(job, request));
            Mod.Log.Info($"city-maker plan job queued (queued/active={queued})");
            Task.Run(() => RunCityPlanJob(job));
            return true;
        }

        private void CancelPlanWaiter(CityPlanJob job, BridgeRequest request)
        {
            lock (m_PlanGate)
            {
                job.Waiters.Remove(request);
                if (!m_PlanJobs.TryGetValue(job.Key, out CityPlanJob current)
                    || !ReferenceEquals(current, job))
                {
                    return;
                }
                if (job.Waiters.Count == 0)
                {
                    m_PlanJobs.Remove(job.Key);
                    try
                    {
                        job.Cancellation.Cancel();
                    }
                    catch
                    {
                        // Cancellation token source may already be disposed/finished.
                    }
                }
            }
        }

        private void RunCityPlanJob(CityPlanJob job)
        {
            bool acquired = false;
            CityPlanComputation computation = null;
            BridgeResponse response;
            try
            {
                m_PlanSemaphore.Wait(job.Cancellation.Token);
                acquired = true;
                computation = CompleteCityPlan(job.Inputs, job.Cancellation.Token, job);
                response = computation.Error ?? computation.JsonResponse;
            }
            catch (OperationCanceledException)
            {
                Mod.Log.Info("city-maker plan job cancelled");
                response = BridgeResponse.Error(503, "plan cancelled");
            }
            catch (Exception e)
            {
                response = BridgeResponse.Error(500, $"plan failed: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                if (acquired)
                {
                    m_PlanSemaphore.Release();
                }
            }

            List<BridgeRequest> waiters;
            lock (m_PlanGate)
            {
                job.Sealed = true;
                if (m_PlanJobs.TryGetValue(job.Key, out CityPlanJob current)
                    && ReferenceEquals(current, job))
                {
                    m_PlanJobs.Remove(job.Key);
                }
                waiters = new List<BridgeRequest>(job.Waiters);
                job.Waiters.Clear();
            }
            if (response == null)
            {
                bool hasExternal = false;
                foreach (BridgeRequest waiter in waiters)
                {
                    if (!waiter.IsInternalPlanRequest)
                    {
                        hasExternal = true;
                        break;
                    }
                }
                response = hasExternal
                    ? BridgeResponse.Error(500, "plan response missing")
                    : new BridgeResponse { Status = 200 };
            }
            Mod.Log.Info($"city-maker plan job finished waiters={waiters.Count} status={response?.Status}");
            CityPlanResult typedResult = computation != null && computation.Error == null
                ? computation.Result
                : null;
            foreach (BridgeRequest waiter in waiters)
            {
                if (waiter.IsInternalPlanRequest)
                {
                    waiter.InternalPlanResult = typedResult;
                }
                waiter.Complete(response);
            }
        }

        private CityPlanBaseSnapshot GetOrCapturePlanSnapshot(Entity city)
        {
            CityPlanBaseSnapshot cached = m_PlanSnapshot;
            if (cached != null && m_PlanSnapshotCity == city && CanReusePlanSnapshot(cached))
            {
                Mod.Log.Info(
                    $"city-maker plan snapshot reused (paused city snapshot, {cached.EstimatedBytes / (1024f * 1024f):F1} MB)");
                return cached;
            }
            // Release the previous cache before copying the new arrays so two full
            // terrain/water snapshots are never kept alive by the cache at once.
            m_PlanSnapshot = null;
            m_PlanSnapshotCity = Entity.Null;
            CityPlanBaseSnapshot snapshot = CapturePlanSnapshot(city);
            if (snapshot.EstimatedBytes > MaxPlanSnapshotBytes)
            {
                throw new InvalidOperationException(
                    $"plan snapshot too large: {snapshot.EstimatedBytes / (1024f * 1024f):F1} MB " +
                    $"exceeds limit {MaxPlanSnapshotBytes / (1024f * 1024f):F0} MB");
            }
            m_PlanSnapshot = snapshot;
            m_PlanSnapshotCity = city;
            Mod.Log.Info(
                $"city-maker plan snapshot captured ({snapshot.EstimatedBytes / (1024f * 1024f):F1} MB)");
            return snapshot;
        }

        private bool CanReusePlanSnapshot(CityPlanBaseSnapshot snapshot)
        {
            if (UnityEngine.Time.realtimeSinceStartup - snapshot.CapturedAt > SnapshotReuseSeconds)
            {
                return false;
            }
            SimulationSystem simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
            if (simulation == null || simulation.selectedSpeed > 0.001f)
            {
                return false;
            }
            if (PlacedRoadQuery.CalculateEntityCount() != snapshot.RoadCount)
            {
                return false;
            }
            if (PlacedBuildingQuery.CalculateEntityCount() != snapshot.BuildingCount)
            {
                return false;
            }
            return true;
        }

        private CityPlanBaseSnapshot CapturePlanSnapshot(Entity city)
        {
            TerrainSystem terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            WaterSystem water = World.GetOrCreateSystemManaged<WaterSystem>();
            WaterSurfaceData<SurfaceWater> surface = water.GetSurfaceData(out JobHandle waterDeps);
            waterDeps.Complete();
            TerrainSnapshot terrainSnapshot = TerrainSnapshot.Capture(terrain.GetHeightData());
            WaterDepthSnapshot waterSnapshot = WaterDepthSnapshot.Capture(surface);
            List<ObstacleEdge> obstacleEdges = CollectObstacleEdges();
            List<CityBuildingFootprint> rawBuildings = CollectBuildingFootprints(0f);
            List<CityExistingRoad> existingRoads = CollectExistingOrdinaryRoads();
            Dictionary<string, TunnelPrefabInfo> prefabInfos = CaptureTunnelPrefabs();
            long estimatedBytes = terrainSnapshot.EstimatedBytes + waterSnapshot.EstimatedBytes
                + obstacleEdges.Count * 96L
                + rawBuildings.Count * 24L
                + existingRoads.Count * 128L
                + 1024L;
            return new CityPlanBaseSnapshot
            {
                Terrain = terrainSnapshot,
                Water = waterSnapshot,
                ObstacleEdges = obstacleEdges,
                RawBuildings = rawBuildings,
                ExistingRoads = existingRoads,
                PrefabInfos = prefabInfos,
                RoadCount = PlacedRoadQuery.CalculateEntityCount(),
                BuildingCount = PlacedBuildingQuery.CalculateEntityCount(),
                CapturedAt = UnityEngine.Time.realtimeSinceStartup,
                EstimatedBytes = estimatedBytes,
            };
        }

        private static List<CityBuildingFootprint> BuildBuildingFootprints(
            List<CityBuildingFootprint> raw,
            float clearance,
            bool avoidBuildings)
        {
            var result = new List<CityBuildingFootprint>();
            if (!avoidBuildings || raw == null)
            {
                return result;
            }
            result.Capacity = raw.Count;
            foreach (CityBuildingFootprint building in raw)
            {
                result.Add(new CityBuildingFootprint
                {
                    X = building.X,
                    Z = building.Z,
                    Radius = building.Radius + clearance,
                });
            }
            return result;
        }

        internal void InvalidateCityPlanSnapshot()
        {
            m_PlanSnapshot = null;
            m_PlanSnapshotCity = Entity.Null;
        }

        internal void TrimCityPlanSnapshotCache()
        {
            CityPlanBaseSnapshot snapshot = m_PlanSnapshot;
            if (snapshot == null)
            {
                return;
            }
            bool running;
            try
            {
                SimulationSystem simulation = World.GetOrCreateSystemManaged<SimulationSystem>();
                running = simulation != null && simulation.selectedSpeed > 0.001f;
            }
            catch
            {
                running = false;
            }
            bool expired = UnityEngine.Time.realtimeSinceStartup - snapshot.CapturedAt > SnapshotReuseSeconds;
            if (!running && !expired)
            {
                return;
            }
            lock (m_PlanGate)
            {
                if (!ReferenceEquals(m_PlanSnapshot, snapshot))
                {
                    return;
                }
                m_PlanSnapshot = null;
                m_PlanSnapshotCity = Entity.Null;
            }
            Mod.Log.Info(
                $"city-maker plan snapshot cache released ({(running ? "simulation running" : "expired")}, " +
                $"{snapshot.EstimatedBytes / (1024f * 1024f):F1} MB)");
        }

        internal void CancelAllCityPlanJobs()
        {
            var waiters = new List<BridgeRequest>();
            lock (m_PlanGate)
            {
                foreach (CityPlanJob job in m_PlanJobs.Values)
                {
                    try
                    {
                        job.Cancellation.Cancel();
                    }
                    catch
                    {
                        // Job may already be finishing; cancellation is best effort.
                    }
                    waiters.AddRange(job.Waiters);
                    job.Waiters.Clear();
                }
                m_PlanJobs.Clear();
                m_PlanSnapshot = null;
                m_PlanSnapshotCity = Entity.Null;
            }
            foreach (BridgeRequest waiter in waiters)
            {
                waiter.Complete(BridgeResponse.Error(503, "game is loading; plan cancelled"));
            }
        }

        private Dictionary<string, TunnelPrefabInfo> CaptureTunnelPrefabs()
        {
            var result = new Dictionary<string, TunnelPrefabInfo>();
            for (int level = 0; level <= 2; level++)
            {
                string name = PrefabOf(level);
                if (string.IsNullOrEmpty(name) || result.ContainsKey(name))
                {
                    continue;
                }
                if (!TryResolveNetPrefab(name, out Entity prefabEntity))
                {
                    continue;
                }
                if (!EntityManager.HasComponent<NetGeometryData>(prefabEntity))
                {
                    continue;
                }
                NetGeometryData geometry = EntityManager.GetComponentData<NetGeometryData>(prefabEntity);
                result[name] = new TunnelPrefabInfo
                {
                    Name = name,
                    ElevationLimit = geometry.m_ElevationLimit,
                    DefaultWidth = geometry.m_DefaultWidth,
                    MaxSlopeSteepness = geometry.m_MaxSlopeSteepness,
                };
            }
            return result;
        }

        private static void ThrowIfPlanCancelled(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        private CityPlanComputation CompleteCityPlan(
            CityPlanInputs inputs,
            CancellationToken cancellationToken,
            CityPlanJob job)
        {
            ThrowIfPlanCancelled(cancellationToken);
            const float mapHalf = 7168f;
            int primary = inputs.Primary;
            int secondary = inputs.Secondary;
            int local = inputs.Local;
            int limit = inputs.Limit;
            float minX = inputs.MinX;
            float maxX = inputs.MaxX;
            float minZ = inputs.MinZ;
            float maxZ = inputs.MaxZ;
            float maxTerrainSlope = inputs.MaxTerrainSlope;
            float waterDepth = inputs.WaterDepth;
            float maxWaterWidth = inputs.MaxWaterWidth;
            float crossingSpacing = inputs.CrossingSpacing;
            float sampleStep = inputs.SampleStep;
            bool includeSegments = inputs.IncludeSegments;
            bool includePieces = inputs.IncludePieces;
            bool allowSteepCorridor = inputs.AllowSteepCorridor;
            bool avoidBuildings = inputs.AvoidBuildings;
            float buildingClearance = inputs.BuildingClearance;
            float junctionClearance = inputs.JunctionClearance;
            float edgeMargin = inputs.EdgeMargin;
            float obstacleClearance = inputs.ObstacleClearance;
            float riverBankClearance = inputs.RiverBankClearance;
            List<CityGridLine> xLines = inputs.XLines;
            List<CityGridLine> zLines = inputs.ZLines;
            TerrainSnapshot heightData = inputs.Terrain;
            WaterDepthSnapshot surface = inputs.Water;
            List<ObstacleEdge> obstacleEdges = inputs.ObstacleEdges;
            List<CityBuildingFootprint> buildings = inputs.Buildings;
            List<CityExistingRoad> existingRoads = inputs.ExistingRoads;
            Dictionary<string, TunnelPrefabInfo> prefabInfos = inputs.PrefabInfos;

            // Coarse water mask for grouping crossings into river/lake bodies.
            const int waterRes = 256;
            float waterCell = (2f * mapHalf) / waterRes;
            int[] waterLabels = new int[waterRes * waterRes];
            var waterComponents = new List<CityCorridor>();
            var labelToComponent = new List<int> { -1 };
            int nextLabel = 1;
            var queue = new Queue<int>();
            for (int iz = 0; iz < waterRes; iz++)
            {
                if ((iz & 7) == 0)
                {
                    ThrowIfPlanCancelled(cancellationToken);
                }
                for (int ix = 0; ix < waterRes; ix++)
                {
                    int startIndex = iz * waterRes + ix;
                    if (waterLabels[startIndex] != 0)
                    {
                        continue;
                    }
                    float wx = -mapHalf + (ix + 0.5f) * waterCell;
                    float wz = -mapHalf + (iz + 0.5f) * waterCell;
                    if (surface.SampleDepth(new float3(wx, 0f, wz)) <= waterDepth)
                    {
                        continue;
                    }
                    var cells = new List<int>();
                    int label = nextLabel++;
                    waterLabels[startIndex] = label;
                    queue.Enqueue(startIndex);
                    while (queue.Count > 0)
                    {
                        int index = queue.Dequeue();
                        cells.Add(index);
                        int cx = index % waterRes;
                        int cz = index / waterRes;
                        if (cx > 0) EnqueueWater(index - 1, label, cells, queue, waterLabels, waterRes, surface, waterDepth, waterCell);
                        if (cx < waterRes - 1) EnqueueWater(index + 1, label, cells, queue, waterLabels, waterRes, surface, waterDepth, waterCell);
                        if (cz > 0) EnqueueWater(index - waterRes, label, cells, queue, waterLabels, waterRes, surface, waterDepth, waterCell);
                        if (cz < waterRes - 1) EnqueueWater(index + waterRes, label, cells, queue, waterLabels, waterRes, surface, waterDepth, waterCell);
                    }
                    if (cells.Count < 4)
                    {
                        labelToComponent.Add(-1);
                        continue;
                    }
                    float sx = 0f, sz = 0f;
                    foreach (int cell in cells)
                    {
                        sx += -mapHalf + (cell % waterRes + 0.5f) * waterCell;
                        sz += -mapHalf + (cell / waterRes + 0.5f) * waterCell;
                    }
                    float mx = sx / cells.Count;
                    float mz = sz / cells.Count;
                    float sxx = 0f, sxz = 0f, szz = 0f;
                    foreach (int cell in cells)
                    {
                        float dx = -mapHalf + (cell % waterRes + 0.5f) * waterCell - mx;
                        float dz = -mapHalf + (cell / waterRes + 0.5f) * waterCell - mz;
                        sxx += dx * dx;
                        sxz += dx * dz;
                        szz += dz * dz;
                    }
                    float angle = 0.5f * math.atan2(2f * sxz, sxx - szz);
                    float2 axis = new float2(math.cos(angle), math.sin(angle));
                    float2 minor = new float2(-axis.y, axis.x);
                    float uMin = float.MaxValue, uMax = float.MinValue;
                    float vMin = float.MaxValue, vMax = float.MinValue;
                    foreach (int cell in cells)
                    {
                        float x = -mapHalf + (cell % waterRes + 0.5f) * waterCell;
                        float z = -mapHalf + (cell / waterRes + 0.5f) * waterCell;
                        float u = x * axis.x + z * axis.y;
                        float v = x * minor.x + z * minor.y;
                        uMin = math.min(uMin, u);
                        uMax = math.max(uMax, u);
                        vMin = math.min(vMin, v);
                        vMax = math.max(vMax, v);
                    }
                    float minorWidth = vMax - vMin;
                    float majorLength = uMax - uMin;
                    // Keep the minimum river length independent from maxWaterWidth so
                    // widening the allowed river width never rejects existing rivers.
                    const float riverMinLength = 270f;
                    bool isRiver = minorWidth <= maxWaterWidth && majorLength >= riverMinLength;
                    if (isRiver)
                    {
                        var corridor = new CityCorridor
                        {
                            Id = -1,
                            Kind = "river",
                            Axis = axis,
                            UMin = uMin,
                            UMax = uMax,
                            Length = majorLength,
                        };
                        labelToComponent.Add(waterComponents.Count);
                        waterComponents.Add(corridor);
                    }
                    else
                    {
                        labelToComponent.Add(-1);
                    }
                }
            }

            // River corridors + two orientation fallbacks for narrow rivers missed by the coarse mask.
            var corridors = new List<CityCorridor>();
            foreach (CityCorridor river in waterComponents)
            {
                river.Id = corridors.Count;
                corridors.Add(river);
            }
            int fallbackHorizontal = -1;
            int fallbackVertical = -1;
            int fallbackShoreHorizontal = -1;
            int fallbackShoreVertical = -1;

            // Network obstacle corridors: union-find over obstacle edges sharing an end node (same kind).
            int[] parent = new int[obstacleEdges.Count];
            for (int i = 0; i < parent.Length; i++)
            {
                parent[i] = i;
            }
            var nodeOwner = new Dictionary<string, int>();
            for (int i = 0; i < obstacleEdges.Count; i++)
            {
                ObstacleEdge edge = obstacleEdges[i];
                foreach (Entity node in new[] { edge.StartNode, edge.EndNode })
                {
                    string key = edge.Kind + ":" + node.Index + ":" + node.Version;
                    if (nodeOwner.TryGetValue(key, out int other))
                    {
                        int ra = FindRoot(parent, i);
                        int rb = FindRoot(parent, other);
                        if (ra != rb)
                        {
                            parent[ra] = rb;
                        }
                    }
                    else
                    {
                        nodeOwner[key] = i;
                    }
                }
            }
            var rootToCorridor = new Dictionary<int, int>();
            var edgeCorridor = new int[obstacleEdges.Count];
            for (int i = 0; i < obstacleEdges.Count; i++)
            {
                int root = FindRoot(parent, i);
                if (!rootToCorridor.TryGetValue(root, out int corridorIndex))
                {
                    CollectCorridorBounds(obstacleEdges, parent, root, out float2 axis, out float uMin, out float uMax, out float length);
                    var corridor = new CityCorridor
                    {
                        Id = corridors.Count,
                        Kind = obstacleEdges[i].Kind,
                        Axis = axis,
                        UMin = uMin,
                        UMax = uMax,
                        Length = length,
                    };
                    corridorIndex = corridor.Id;
                    rootToCorridor[root] = corridorIndex;
                    corridors.Add(corridor);
                }
                edgeCorridor[i] = corridorIndex;
            }

            // Water runs along every grid line.
            var horizontalRuns = new Dictionary<int, List<CityWaterRun>>();
            foreach (CityGridLine line in zLines)
            {
                ThrowIfPlanCancelled(cancellationToken);
                horizontalRuns[(int)line.Coord] = BuildWaterRuns(
                    surface, waterDepth, maxWaterWidth, sampleStep, minX, maxX, line.Coord, true,
                    waterLabels, labelToComponent, corridors, ref fallbackHorizontal, ref fallbackVertical,
                    ref fallbackShoreHorizontal, ref fallbackShoreVertical, cancellationToken);
            }
            var verticalRuns = new Dictionary<int, List<CityWaterRun>>();
            foreach (CityGridLine line in xLines)
            {
                ThrowIfPlanCancelled(cancellationToken);
                verticalRuns[(int)line.Coord] = BuildWaterRuns(
                    surface, waterDepth, maxWaterWidth, sampleStep, minZ, maxZ, line.Coord, false,
                    waterLabels, labelToComponent, corridors, ref fallbackHorizontal, ref fallbackVertical,
                    ref fallbackShoreHorizontal, ref fallbackShoreVertical, cancellationToken);
            }

            // Build grid edges, classify terrain/water, and find obstacle crossings.
            var edges = new List<CityGridEdge>();
            var candidates = new List<CityCrossingCandidate>();
            for (int j = 0; j < zLines.Count; j++)
            {
                ThrowIfPlanCancelled(cancellationToken);
                CityGridLine line = zLines[j];
                List<CityWaterRun> runs = horizontalRuns[(int)line.Coord];
                for (int i = 0; i < xLines.Count - 1; i++)
                {
                    float x1 = xLines[i].Coord;
                    float x2 = xLines[i + 1].Coord;
                    var edge = AddCityEdge(edges, candidates, x1, line.Coord, x2, line.Coord, line, runs, true,
                        heightData, obstacleEdges, edgeCorridor, maxTerrainSlope, buildings, existingRoads,
                        obstacleClearance, riverBankClearance);
                    ClassifyEdgeAgainstObstacles(edge, candidates, obstacleEdges, edgeCorridor, x1, line.Coord, x2, line.Coord);
                }
            }
            for (int i = 0; i < xLines.Count; i++)
            {
                ThrowIfPlanCancelled(cancellationToken);
                CityGridLine line = xLines[i];
                List<CityWaterRun> runs = verticalRuns[(int)line.Coord];
                for (int j = 0; j < zLines.Count - 1; j++)
                {
                    float z1 = zLines[j].Coord;
                    float z2 = zLines[j + 1].Coord;
                    var edge = AddCityEdge(edges, candidates, line.Coord, z1, line.Coord, z2, line, runs, false,
                        heightData, obstacleEdges, edgeCorridor, maxTerrainSlope, buildings, existingRoads,
                        obstacleClearance, riverBankClearance);
                    ClassifyEdgeAgainstObstacles(edge, candidates, obstacleEdges, edgeCorridor, line.Coord, z1, line.Coord, z2);
                }
            }

            AddMountainCorridors(edges, candidates, corridors, xLines, zLines);

            // Project candidate points onto their corridor axis for ~1 km binning.
            foreach (CityCrossingCandidate candidate in candidates)
            {
                CityCorridor corridor = corridors[candidate.CorridorId];
                candidate.Kind = corridor.Kind;
                candidate.U = candidate.X * corridor.Axis.x + candidate.Z * corridor.Axis.y;
            }

            // Group crossings by corridor and crossingSpacing bin, keeping every candidate
            // ordered by preference so failed crossings can fall back to alternatives.
            var candidatesByCorridor = new Dictionary<int, Dictionary<int, List<CityCrossingCandidate>>>();
            foreach (CityCrossingCandidate candidate in candidates)
            {
                CityCorridor corridor = corridors[candidate.CorridorId];
                corridor.CandidateCount++;
                int bin = (int)math.floor((candidate.U - corridor.UMin) / crossingSpacing);
                if (!candidatesByCorridor.TryGetValue(candidate.CorridorId, out Dictionary<int, List<CityCrossingCandidate>> bins))
                {
                    bins = new Dictionary<int, List<CityCrossingCandidate>>();
                    candidatesByCorridor[candidate.CorridorId] = bins;
                }
                if (!bins.TryGetValue(bin, out List<CityCrossingCandidate> binCandidates))
                {
                    binCandidates = new List<CityCrossingCandidate>();
                    bins[bin] = binCandidates;
                }
                binCandidates.Add(candidate);
            }
            foreach (KeyValuePair<int, Dictionary<int, List<CityCrossingCandidate>>> corridorPair in candidatesByCorridor)
            {
                CityCorridor corridor = corridors[corridorPair.Key];
                foreach (KeyValuePair<int, List<CityCrossingCandidate>> binPair in corridorPair.Value)
                {
                    float binCenter = corridor.UMin + (binPair.Key + 0.5f) * crossingSpacing;
                    binPair.Value.Sort((a, b) =>
                    {
                        int byLevel = a.Level.CompareTo(b.Level);
                        if (byLevel != 0)
                        {
                            return byLevel;
                        }
                        float aOffset = math.abs(a.U - binCenter);
                        float bOffset = math.abs(b.U - binCenter);
                        int byOffset = aOffset.CompareTo(bOffset);
                        return byOffset != 0 ? byOffset : a.U.CompareTo(b.U);
                    });
                }
            }
            var selectedRecords = new List<CityCrossingCandidate>();
            float minSelectedGap = crossingSpacing * 0.6f;
            foreach (KeyValuePair<int, Dictionary<int, List<CityCrossingCandidate>>> kv in candidatesByCorridor)
            {
                CityCorridor corridor = corridors[kv.Key];
                var chosenList = new List<CityCrossingCandidate>();
                foreach (List<CityCrossingCandidate> binCandidates in kv.Value.Values)
                {
                    chosenList.Add(binCandidates[0]);
                }
                chosenList.Sort((a, b) => a.U.CompareTo(b.U));
                float lastU = float.MinValue;
                foreach (CityCrossingCandidate chosen in chosenList)
                {
                    bool tooClose = lastU > float.MinValue && chosen.U - lastU < minSelectedGap;
                    lastU = chosen.U;
                    if (tooClose)
                    {
                        continue;
                    }
                    if (!edges[chosen.EdgeId].Selected)
                    {
                        edges[chosen.EdgeId].Selected = true;
                        corridor.SelectedCount++;
                        selectedRecords.Add(chosen);
                    }
                }
            }
            selectedRecords.Sort((a, b) => a.CorridorId != b.CorridorId ? a.CorridorId.CompareTo(b.CorridorId) : a.U.CompareTo(b.U));

            // Build tunnel profiles for selected crossings along their grid lines,
            // replacing the covered grid edges and breaking perpendicular grid roads
            // where the ramp/tunnel footprint passes their vertex.
            var xLineIndex = new Dictionary<int, int>();
            for (int i = 0; i < xLines.Count; i++)
            {
                xLineIndex[(int)xLines[i].Coord] = i;
            }
            var zLineIndex = new Dictionary<int, int>();
            for (int j = 0; j < zLines.Count; j++)
            {
                zLineIndex[(int)zLines[j].Coord] = j;
            }
            int xIntervals = xLines.Count - 1;
            int zIntervals = zLines.Count - 1;
            int verticalEdgeOffset = zLines.Count * xIntervals;
            int gridStep = 0;
            foreach (int spacing in new[] { primary, secondary, local })
            {
                if (spacing > 0)
                {
                    gridStep = gridStep == 0 ? spacing : GcdInt(gridStep, spacing);
                }
            }
            if (gridStep <= 0)
            {
                gridStep = 125;
            }
            var tunnelOptions = new TunnelOptions
            {
                WaterDepth = waterDepth,
                MaxRouteLength = MaxTunnelRouteLength,
                JunctionSpacing = gridStep,
            };
            var tunnelPlans = new List<CityTunnelPlan>();
            var demolitionRoads = new List<CityExistingRoad>();
            var demolitionSet = new HashSet<Entity>();
            var tunnelFailures = new List<object>();
            var tunnelFailureBlockerCounts = new SortedDictionary<string, int>();
            var tunnelFailureCombos = new SortedDictionary<string, int>();
            for (int selectedIndex = 0; selectedIndex < selectedRecords.Count; selectedIndex++)
            {
                ThrowIfPlanCancelled(cancellationToken);
                CityCrossingCandidate crossing = selectedRecords[selectedIndex];
                if (edges[crossing.EdgeId].TunnelReplaced)
                {
                    // Already covered by an earlier tunnel corridor on the same line/zone.
                    continue;
                }
                CityCorridor crossingCorridor = corridors[crossing.CorridorId];
                int crossingBin = (int)math.floor((crossing.U - crossingCorridor.UMin) / crossingSpacing);
                var attempts = new List<CityCrossingCandidate> { crossing };
                if (candidatesByCorridor.TryGetValue(crossing.CorridorId, out Dictionary<int, List<CityCrossingCandidate>> crossingBins)
                    && crossingBins.TryGetValue(crossingBin, out List<CityCrossingCandidate> crossingBinCandidates))
                {
                    foreach (CityCrossingCandidate alternative in crossingBinCandidates)
                    {
                        if (alternative.EdgeId != crossing.EdgeId)
                        {
                            attempts.Add(alternative);
                        }
                    }
                }
                bool planned = false;
                string firstReason = null;
                List<string> firstBlockers = null;
                List<object> firstBlockingEdges = null;
                int alternativesTried = 0;
                for (int attemptIndex = 0; attemptIndex < attempts.Count && !planned; attemptIndex++)
                {
                    CityCrossingCandidate attempt = attempts[attemptIndex];
                    if (attemptIndex > 0)
                    {
                        if (edges[attempt.EdgeId].Selected || edges[attempt.EdgeId].TunnelReplaced
                            || edges[attempt.EdgeId].TunnelConflictRemoved)
                        {
                            continue;
                        }
                        bool tooClose = false;
                        for (int otherIndex = 0; otherIndex < selectedRecords.Count; otherIndex++)
                        {
                            if (otherIndex == selectedIndex)
                            {
                                continue;
                            }
                            CityCrossingCandidate other = selectedRecords[otherIndex];
                            if (other.CorridorId == attempt.CorridorId && math.abs(other.U - attempt.U) < minSelectedGap)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                        if (tooClose)
                        {
                            continue;
                        }
                        alternativesTried++;
                    }
                    CityGridEdge crossingEdge = edges[attempt.EdgeId];
                    bool horizontal = math.abs(crossingEdge.Z1 - crossingEdge.Z2) < 0.01f;
                    int lineIndex;
                    int edgeStartIndex;
                    if (horizontal)
                    {
                        lineIndex = zLineIndex[(int)math.round(crossingEdge.Z1)];
                        edgeStartIndex = xLineIndex[(int)math.round(math.min(crossingEdge.X1, crossingEdge.X2))];
                    }
                    else
                    {
                        lineIndex = xLineIndex[(int)math.round(crossingEdge.X1)];
                        edgeStartIndex = zLineIndex[(int)math.round(math.min(crossingEdge.Z1, crossingEdge.Z2))];
                    }
                    string lastReason = null;
                    List<string> lastBlockers = null;
                    List<object> lastBlockingEdges = null;
                    int lineCount = horizontal ? xLines.Count : zLines.Count;
                    int lastStart = -1;
                    int lastEnd = -1;
                    int leftExtra = 1;
                    int rightExtra = 1;
                    for (int iteration = 0; iteration < lineCount * 2 && !planned; iteration++)
                    {
                    int startIndex = math.max(0, edgeStartIndex - leftExtra);
                    int endIndex = math.min(lineCount - 1, edgeStartIndex + 1 + rightExtra);
                    if (startIndex == lastStart && endIndex == lastEnd)
                    {
                        lastReason = lastReason ?? "span reached map boundary";
                        lastBlockers = lastBlockers ?? new List<string> { "spanRange" };
                        lastBlockingEdges = lastBlockingEdges ?? new List<object>();
                        break;
                    }
                    lastStart = startIndex;
                    lastEnd = endIndex;
                    float routeStartCoord = horizontal ? xLines[startIndex].Coord : zLines[startIndex].Coord;
                    float routeEndCoord = horizontal ? xLines[endIndex].Coord : zLines[endIndex].Coord;
                    float routeLength = routeEndCoord - routeStartCoord;
                    if (routeLength < 8f || routeLength > tunnelOptions.MaxRouteLength)
                    {
                        lastReason = "span length outside allowed range";
                        lastBlockers = new List<string> { "spanRange" };
                        lastBlockingEdges = new List<object>();
                        break;
                    }
                    bool overlaps = false;
                    var blockers = new List<string>();
                    var blockingEdges = new List<object>();
                    for (int k = startIndex; k < endIndex; k++)
                    {
                        int edgeId = horizontal
                            ? lineIndex * xIntervals + k
                            : verticalEdgeOffset + lineIndex * zIntervals + k;
                        CityGridEdge spanEdge = edges[edgeId];
                        string blockerKind = null;
                        if (spanEdge.Steep && !allowSteepCorridor)
                        {
                            blockerKind = "steep";
                        }
                        else if (spanEdge.BuildingBlocked)
                        {
                            blockerKind = "building";
                        }
                        if (blockerKind != null && !blockers.Contains(blockerKind))
                        {
                            blockers.Add(blockerKind);
                            blockingEdges.Add(new
                            {
                                kind = blockerKind,
                                roadClass = spanEdge.ClassName,
                                x1 = Round3(spanEdge.X1),
                                z1 = Round3(spanEdge.Z1),
                                x2 = Round3(spanEdge.X2),
                                z2 = Round3(spanEdge.Z2),
                            });
                        }
                        if (spanEdge.TunnelReplaced || spanEdge.TunnelConflictRemoved)
                        {
                            overlaps = true;
                        }
                    }
                    if (blockers.Count > 0)
                    {
                        lastReason = "tunnel corridor blocked by " + string.Join("+", blockers);
                        lastBlockers = blockers;
                        lastBlockingEdges = blockingEdges;
                        break;
                    }
                    if (overlaps)
                    {
                        lastReason = "route overlaps another tunnel corridor";
                        lastBlockers = new List<string> { "overlap" };
                        lastBlockingEdges = new List<object>();
                        break;
                    }
                    float rx1, rz1, rx2, rz2;
                    if (horizontal)
                    {
                        rx1 = routeStartCoord;
                        rz1 = crossingEdge.Z1;
                        rx2 = routeEndCoord;
                        rz2 = crossingEdge.Z1;
                    }
                    else
                    {
                        rx1 = crossingEdge.X1;
                        rz1 = routeStartCoord;
                        rx2 = crossingEdge.X1;
                        rz2 = routeEndCoord;
                    }
                    tunnelOptions.JunctionClearance = math.max(junctionClearance,
                        RoadHalfWidthOf(crossingEdge.Level) + MaxRoadHalfWidth + 12f);
                    tunnelOptions.HasMountainSpan = crossingCorridor.HasMountainSpan;
                    if (crossingCorridor.HasMountainSpan)
                    {
                        tunnelOptions.MountainX1 = crossingCorridor.SpanX1;
                        tunnelOptions.MountainZ1 = crossingCorridor.SpanZ1;
                        tunnelOptions.MountainX2 = crossingCorridor.SpanX2;
                        tunnelOptions.MountainZ2 = crossingCorridor.SpanZ2;
                    }
                    float baseDepthExtra = horizontal ? HorizontalTunnelDepthExtra : VerticalTunnelDepthExtra;
                    TunnelPlanData tp = null;
                    bool depthConflict = false;
                    for (int depthAttempt = 0; depthAttempt <= TunnelDepthRetryCount; depthAttempt++)
                    {
                        tunnelOptions.DepthExtra = baseDepthExtra + depthAttempt * TunnelDepthRetryStep;
                        tp = ComputeTunnelPlan(
                            crossingEdge.Prefab, rx1, rz1, rx2, rz2, tunnelOptions, obstacleEdges,
                            heightData, surface, prefabInfos, cancellationToken);
                        depthConflict = false;
                        if (tp.ErrorCode != 0 || !tp.Ok || tp.Zones.Count == 0)
                        {
                            break;
                        }
                        if (!TunnelPlansConflict(tp, tunnelPlans, heightData))
                        {
                            break;
                        }
                        depthConflict = true;
                        if (depthAttempt == TunnelDepthRetryCount)
                        {
                            break;
                        }
                    }
                    if (tp.ErrorCode != 0)
                    {
                        lastReason = tp.Error;
                        lastBlockers = new List<string> { "tunnelPlan" };
                        lastBlockingEdges = new List<object>();
                        break;
                    }
                    if (!tp.Ok || tp.Zones.Count == 0)
                    {
                        string planError = tp.Error ?? "no tunnel zone";
                        lastReason = planError;
                        lastBlockers = new List<string> { "tunnelPlan" };
                        lastBlockingEdges = new List<object>();
                        bool needLeft = planError.IndexOf("before the obstacle", StringComparison.OrdinalIgnoreCase) >= 0
                            || planError.IndexOf("rampDown", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool needRight = planError.IndexOf("after the obstacle", StringComparison.OrdinalIgnoreCase) >= 0
                            || planError.IndexOf("rampUp", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (needLeft && !needRight)
                        {
                            leftExtra++;
                        }
                        else if (needRight && !needLeft)
                        {
                            rightExtra++;
                        }
                        else
                        {
                            leftExtra++;
                            rightExtra++;
                        }
                        continue;
                    }
                    if (depthConflict)
                    {
                        lastReason = "tunnel depth conflict with an earlier tunnel after depth retries";
                        lastBlockers = new List<string> { "depthConflict" };
                        lastBlockingEdges = new List<object>();
                        break;
                    }
                    bool planHitsObstacle = false;
                    if (obstacleEdges != null && obstacleEdges.Count > 0)
                    {
                        float planHalfWidth = RoadHalfWidthOf(crossingEdge.Level);
                        foreach (TunnelPlanSegment planSeg in tp.Segments)
                        {
                            if (planSeg.Role == "tunnel")
                            {
                                continue;
                            }
                            if (SegmentNearObstacle(planSeg.X1, planSeg.Z1, planSeg.X2, planSeg.Z2,
                                planHalfWidth, obstacleEdges, obstacleClearance))
                            {
                                planHitsObstacle = true;
                                break;
                            }
                        }
                    }
                    if (planHitsObstacle)
                    {
                        lastReason = "planned ramp/surface overlaps a nearby obstacle";
                        lastBlockers = new List<string> { "obstacleOverlap" };
                        lastBlockingEdges = new List<object>();
                        break;
                    }
                    if (existingRoads != null && existingRoads.Count > 0)
                    {
                        var inWay = new List<CityExistingRoad>();
                        CollectExistingRoadsInPlanWay(tp, RoadHalfWidthOf(crossingEdge.Level), existingRoads, inWay);
                        foreach (CityExistingRoad road in inWay)
                        {
                            if (demolitionSet.Add(road.Entity))
                            {
                                demolitionRoads.Add(road);
                            }
                        }
                    }
                    for (int k = startIndex; k < endIndex; k++)
                    {
                        int edgeId = horizontal
                            ? lineIndex * xIntervals + k
                            : verticalEdgeOffset + lineIndex * zIntervals + k;
                        edges[edgeId].TunnelReplaced = true;
                    }
                    int conflicts = 0;
                    int vertexCount = endIndex - startIndex + 1;
                    for (int v = 0; v < vertexCount; v++)
                    {
                        float vertexCoord = horizontal ? xLines[startIndex + v].Coord : zLines[startIndex + v].Coord;
                        float station = vertexCoord - routeStartCoord;
                        bool inside = false;
                        foreach (TunnelZone zone in tp.Zones)
                        {
                            bool inRampDown = station >= zone.RampStart - 0.01f && station < zone.TunnelStart - 0.01f;
                            bool inRampUp = station > zone.TunnelEnd + 0.01f && station <= zone.RampEnd + 0.01f;
                            if (inRampDown || inRampUp)
                            {
                                inside = true;
                                break;
                            }
                        }
                        if (!inside)
                        {
                            continue;
                        }
                        if (horizontal)
                        {
                            int iV = startIndex + v;
                            if (lineIndex > 0)
                            {
                                int eid = verticalEdgeOffset + iV * zIntervals + (lineIndex - 1);
                                if (!edges[eid].TunnelReplaced && !edges[eid].TunnelConflictRemoved)
                                {
                                    edges[eid].TunnelConflictRemoved = true;
                                    conflicts++;
                                }
                            }
                            if (lineIndex < zIntervals)
                            {
                                int eid = verticalEdgeOffset + iV * zIntervals + lineIndex;
                                if (!edges[eid].TunnelReplaced && !edges[eid].TunnelConflictRemoved)
                                {
                                    edges[eid].TunnelConflictRemoved = true;
                                    conflicts++;
                                }
                            }
                        }
                        else
                        {
                            int jV = startIndex + v;
                            if (lineIndex > 0)
                            {
                                int eid = jV * xIntervals + (lineIndex - 1);
                                if (!edges[eid].TunnelReplaced && !edges[eid].TunnelConflictRemoved)
                                {
                                    edges[eid].TunnelConflictRemoved = true;
                                    conflicts++;
                                }
                            }
                            if (lineIndex < xIntervals)
                            {
                                int eid = jV * xIntervals + lineIndex;
                                if (!edges[eid].TunnelReplaced && !edges[eid].TunnelConflictRemoved)
                                {
                                    edges[eid].TunnelConflictRemoved = true;
                                    conflicts++;
                                }
                            }
                        }
                    }
                    tunnelPlans.Add(new CityTunnelPlan { Crossing = attempt, Plan = tp, ConflictEdgesRemoved = conflicts });
                    planned = true;
                    }
                    if (!planned && attemptIndex == 0)
                    {
                        firstReason = lastReason;
                        firstBlockers = lastBlockers ?? new List<string> { "unknown" };
                        firstBlockingEdges = lastBlockingEdges ?? new List<object>();
                    }
                    if (planned && attemptIndex > 0)
                    {
                        edges[crossing.EdgeId].Selected = false;
                        crossingCorridor.SelectedCount--;
                        edges[attempt.EdgeId].Selected = true;
                        crossingCorridor.SelectedCount++;
                        selectedRecords[selectedIndex] = attempt;
                        crossing = attempt;
                    }
                }
                if (!planned)
                {
                    List<string> failureBlockers = firstBlockers ?? new List<string> { "unknown" };
                    foreach (string blocker in failureBlockers)
                    {
                        tunnelFailureBlockerCounts.TryGetValue(blocker, out int blockerCount);
                        tunnelFailureBlockerCounts[blocker] = blockerCount + 1;
                    }
                    string combo = string.Join("+", failureBlockers);
                    tunnelFailureCombos.TryGetValue(combo, out int comboCount);
                    tunnelFailureCombos[combo] = comboCount + 1;
                    tunnelFailures.Add(new
                    {
                        corridor = crossing.CorridorId,
                        kind = crossing.Kind,
                        roadClass = ClassNameOf(crossing.Level),
                        prefab = PrefabOf(crossing.Level),
                        x = Round3(crossing.X),
                        z = Round3(crossing.Z),
                        blockers = failureBlockers,
                        blockingEdges = firstBlockingEdges ?? new List<object>(),
                        alternativesTried,
                        reason = firstReason ?? "no plan",
                    });
                }
            }

            int countSurface = 0, countTunnelCrossing = 0, countTunnelCorridor = 0, countTunnelConflict = 0;
            int countBlockedObstacle = 0, countBlockedObstacleNearby = 0, countBlockedWaterBank = 0, countBlockedRiver = 0, countBlockedBuilding = 0, countBlockedExistingRoad = 0, countBigWater = 0, countShoreBigWater = 0, countSteep = 0;
            float lengthSurface = 0f, lengthTunnel = 0f;
            int statEdgeIndex = 0;
            foreach (CityGridEdge edge in edges)
            {
                if ((statEdgeIndex++ & 31) == 0)
                {
                    ThrowIfPlanCancelled(cancellationToken);
                }
                float length = math.distance(new float2(edge.X1, edge.Z1), new float2(edge.X2, edge.Z2));
                if (edge.TunnelReplaced)
                {
                    countTunnelCorridor++;
                    lengthTunnel += length;
                }
                else if (edge.TunnelConflictRemoved)
                {
                    countTunnelConflict++;
                }
                else if (edge.BigWater)
                {
                    countBigWater++;
                }
                else if (edge.Steep)
                {
                    countSteep++;
                }
                else if (edge.BuildingBlocked)
                {
                    countBlockedBuilding++;
                }
                else if (edge.ExistingRoadBlocked)
                {
                    countBlockedExistingRoad++;
                }
                else if (edge.Selected)
                {
                    countTunnelCrossing++;
                    lengthTunnel += length;
                }
                else if (edge.HasObstacle)
                {
                    countBlockedObstacle++;
                }
                else if (edge.HasRiver)
                {
                    countBlockedRiver++;
                }
                else if (edge.ShoreBigWater)
                {
                    countShoreBigWater++;
                }
                else if (edge.ObstacleBlocked)
                {
                    countBlockedObstacleNearby++;
                }
                else if (edge.WaterBankBlocked)
                {
                    countBlockedWaterBank++;
                }
                else
                {
                    countSurface++;
                    lengthSurface += length;
                }
            }

            var corridorResults = new List<object>();
            foreach (CityCorridor corridor in corridors)
            {
                if (corridor.CandidateCount == 0)
                {
                    continue;
                }
                corridorResults.Add(new
                {
                    id = corridor.Id,
                    kind = corridor.Kind,
                    length = Round3(corridor.Length),
                    candidates = corridor.CandidateCount,
                    selected = corridor.SelectedCount,
                });
            }
            var selectedResults = new List<object>();
            foreach (CityCrossingCandidate candidate in selectedRecords)
            {
                if (selectedResults.Count >= limit)
                {
                    break;
                }
                CityGridEdge edge = edges[candidate.EdgeId];
                selectedResults.Add(new
                {
                    corridor = candidate.CorridorId,
                    kind = candidate.Kind,
                    roadClass = ClassNameOf(candidate.Level),
                    prefab = PrefabOf(candidate.Level),
                    x = Round3(candidate.X),
                    z = Round3(candidate.Z),
                    station = Round3(candidate.Station),
                    edge = new { x1 = Round3(edge.X1), z1 = Round3(edge.Z1), x2 = Round3(edge.X2), z2 = Round3(edge.Z2) },
                });
            }

            var tunnelPlanResults = new List<object>();
            foreach (CityTunnelPlan cityPlan in tunnelPlans)
            {
                ThrowIfPlanCancelled(cancellationToken);
                TunnelPlanData tp = cityPlan.Plan;
                object tunnelSegments = null;
                if (includeSegments)
                {
                    var segmentList = new List<object>();
                    foreach (TunnelPlanSegment seg in tp.Segments)
                    {
                        segmentList.Add(new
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
                    tunnelSegments = segmentList;
                }
                tunnelPlanResults.Add(new
                {
                    corridor = cityPlan.Crossing.CorridorId,
                    kind = cityPlan.Crossing.Kind,
                    roadClass = ClassNameOf(cityPlan.Crossing.Level),
                    prefab = PrefabOf(cityPlan.Crossing.Level),
                    x = Round3(cityPlan.Crossing.X),
                    z = Round3(cityPlan.Crossing.Z),
                    route = new
                    {
                        x1 = Round3(tp.X1),
                        z1 = Round3(tp.Z1),
                        x2 = Round3(tp.X2),
                        z2 = Round3(tp.Z2),
                        length = Round3(tp.RouteLength),
                    },
                    zones = tp.Zones.Count,
                    depthExtra = Round3(tp.DepthExtra),
                    requiredDepth = Round3(tp.RequiredDepth),
                    conflictEdgesRemoved = cityPlan.ConflictEdgesRemoved,
                    segments = tunnelSegments,
                });
            }

            List<CityPlanPiece> pieceResults = null;
            int existingRoadJunctionCount = 0;
            if (includePieces)
            {
                pieceResults = new List<CityPlanPiece>();
                int pieceEdgeIndex = 0;
                foreach (CityGridEdge edge in edges)
                {
                    if ((pieceEdgeIndex++ & 31) == 0)
                    {
                        ThrowIfPlanCancelled(cancellationToken);
                    }
                    if (edge.BigWater || edge.ShoreBigWater || edge.Steep || edge.BuildingBlocked || edge.ExistingRoadBlocked
                        || edge.ObstacleBlocked || edge.WaterBankBlocked || edge.TunnelReplaced
                        || edge.TunnelConflictRemoved || edge.Selected || edge.HasObstacle || edge.HasRiver)
                    {
                        continue;
                    }
                    float length = math.distance(new float2(edge.X1, edge.Z1), new float2(edge.X2, edge.Z2));
                    List<float> splits = FindExistingRoadCrossings(edge, existingRoads);
                    float minJunctionGap = math.max(
                        math.max(junctionClearance, MinSurfacePieceLength),
                        RoadHalfWidthOf(edge.Level) + MaxRoadHalfWidth + 12f);
                    bool nearJunctionSplit = false;
                    for (int i = 0; i < splits.Count; i++)
                    {
                        float split = splits[i];
                        if (split < minJunctionGap || length - split < minJunctionGap
                            || (i > 0 && split - splits[i - 1] < minJunctionGap))
                        {
                            nearJunctionSplit = true;
                            break;
                        }
                    }
                    if (nearJunctionSplit)
                    {
                        // Splitting this close to a grid vertex would leave two nodes
                        // whose junction/shoulder geometry overlaps; skip the whole edge.
                        continue;
                    }
                    existingRoadJunctionCount += splits.Count;
                    float from = 0f;
                    foreach (float split in splits)
                    {
                        if (split - from >= MinSurfacePieceLength)
                        {
                            pieceResults.Add(MakeSurfacePiece(edge, from, split, length));
                        }
                        from = split;
                    }
                    if (length - from >= MinSurfacePieceLength)
                    {
                        pieceResults.Add(MakeSurfacePiece(edge, from, length, length));
                    }
                }
                foreach (CityTunnelPlan cityPlan in tunnelPlans)
                {
                    ThrowIfPlanCancelled(cancellationToken);
                    string prefabName = PrefabOf(cityPlan.Crossing.Level);
                    string group = "tunnel:" + cityPlan.Crossing.Kind;
                    float planJunctionClearance = math.max(junctionClearance,
                        RoadHalfWidthOf(cityPlan.Crossing.Level) + MaxRoadHalfWidth + 12f);
                    foreach (TunnelPlanSegment seg in cityPlan.Plan.Segments)
                    {
                        AddTunnelSegmentPieces(pieceResults, group, prefabName, seg, xLines, zLines,
                            heightData, planJunctionClearance, cancellationToken);
                    }
                }
                if (CityPlanLimits.ExceedsPieceLimit(pieceResults.Count))
                {
                    return new CityPlanComputation
                    {
                        Error = BridgeResponse.Error(400,
                            $"plan too large: {pieceResults.Count} pieces exceeds the limit of {MaxPlanPieces}; " +
                            "increase spacing or edgeMargin"),
                    };
                }
            }

            ThrowIfPlanCancelled(cancellationToken);
            var demolitionResults = new List<CityPlanDemolition>();
            foreach (CityExistingRoad road in demolitionRoads)
            {
                demolitionResults.Add(new CityPlanDemolition
                {
                    Prefab = road.Prefab,
                    Index = road.Entity.Index,
                    Version = road.Entity.Version,
                    X1 = Round3(road.Bezier.a.x),
                    Z1 = Round3(road.Bezier.a.z),
                    X2 = Round3(road.Bezier.d.x),
                    Z2 = Round3(road.Bezier.d.z),
                });
            }

            var typedResult = new CityPlanResult
            {
                Pieces = pieceResults ?? new List<CityPlanPiece>(),
                Demolitions = demolitionResults,
                Surface = countSurface,
                TunnelCorridor = countTunnelCorridor,
                TunnelConflictBreak = countTunnelConflict,
                BlockedObstacle = countBlockedObstacle,
                BlockedObstacleNearby = countBlockedObstacleNearby,
                BlockedBuilding = countBlockedBuilding,
                BlockedExistingRoad = countBlockedExistingRoad,
                BlockedWaterBank = countBlockedWaterBank,
                BlockedRiver = countBlockedRiver,
                BlockedShoreBigWater = countShoreBigWater,
                BigWater = countBigWater,
                Steep = countSteep,
                TunnelPlanTotal = tunnelPlans.Count,
                TunnelPlanFailures = tunnelFailures.Count,
            };
            foreach (KeyValuePair<string, int> pair in tunnelFailureBlockerCounts)
            {
                typedResult.TunnelFailuresByBlocker[pair.Key] = pair.Value;
            }

            bool needJson;
            lock (m_PlanGate)
            {
                job.Sealed = true;
                needJson = job.NeedsJson;
            }
            BridgeResponse jsonResponse = null;
            if (needJson)
            {
                jsonResponse = BridgeResponse.Json(new
                {
                ok = true,
                region = new { minX, minZ, maxX, maxZ },
                grid = new
                {
                    primary,
                    secondary,
                    local,
                    xLines = xLines.Count,
                    zLines = zLines.Count,
                    edges = edges.Count,
                    prefabs = new { primary = "XL Road Divided", secondary = "Large Road Divided", local = "Large Road" },
                },
                parameters = new { maxTerrainSlope, waterDepth, maxWaterWidth, crossingSpacing, sampleStep, buildingClearance, avoidBuildings, allowSteepCorridor, junctionClearance, edgeMargin, obstacleClearance, riverBankClearance },
                counts = new
                {
                    surface = countSurface,
                    tunnelCorridor = countTunnelCorridor,
                    tunnelConflictBreak = countTunnelConflict,
                    tunnelCrossing = countTunnelCrossing,
                    blockedObstacle = countBlockedObstacle,
                    blockedObstacleNearby = countBlockedObstacleNearby,
                    blockedWaterBank = countBlockedWaterBank,
                    blockedRiver = countBlockedRiver,
                    blockedBuilding = countBlockedBuilding,
                    blockedExistingRoad = countBlockedExistingRoad,
                    blockedShoreBigWater = countShoreBigWater,
                    bigWater = countBigWater,
                    steep = countSteep,
                    demolitions = demolitionRoads.Count,
                },
                buildingCount = buildings.Count,
                existingRoadJunctionTotal = existingRoadJunctionCount,
                lengths = new
                {
                    surface = Round3(lengthSurface),
                    tunnelCrossing = Round3(lengthTunnel),
                },
                corridors = corridorResults,
                selectedCrossings = selectedResults,
                selectedCrossingTotal = selectedRecords.Count,
                tunnelPlanTotal = tunnelPlans.Count,
                tunnelPlanFailures = tunnelFailures.Count,
                tunnelFailuresByBlocker = tunnelFailureBlockerCounts,
                tunnelFailureCombos = tunnelFailureCombos,
                tunnelFailures = tunnelFailures,
                tunnelPlans = tunnelPlanResults,
                demolitions = demolitionResults,
                pieceTotal = pieceResults != null ? pieceResults.Count : 0,
                pieces = pieceResults,
                note = "tunnel segments when segments=true; buildable items when pieces=true; building/executor and UI are next",
                });
            }
            return new CityPlanComputation
            {
                Result = typedResult,
                JsonResponse = jsonResponse,
            };
        }

        private static void EnqueueWater(
            int index,
            int label,
            List<int> cells,
            Queue<int> queue,
            int[] labels,
            int res,
            WaterDepthSnapshot surface,
            float waterDepth,
            float cell)
        {
            if (labels[index] != 0)
            {
                return;
            }
            float x = -7168f + (index % res + 0.5f) * cell;
            float z = -7168f + (index / res + 0.5f) * cell;
            if (surface.SampleDepth(new float3(x, 0f, z)) <= waterDepth)
            {
                return;
            }
            labels[index] = label;
            queue.Enqueue(index);
        }

        private static int FindRoot(int[] parent, int index)
        {
            while (parent[index] != index)
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }
            return index;
        }

        private static void CollectCorridorBounds(
            List<ObstacleEdge> edges,
            int[] parent,
            int root,
            out float2 axis,
            out float uMin,
            out float uMax,
            out float length)
        {
            float sx = 0f, sz = 0f, sxx = 0f, sxz = 0f, szz = 0f;
            int count = 0;
            length = 0f;
            for (int i = 0; i < edges.Count; i++)
            {
                if (FindRoot(parent, i) != root)
                {
                    continue;
                }
                length += edges[i].Length;
                float3 start = edges[i].Bezier.a;
                float3 end = edges[i].Bezier.d;
                foreach (float3 p in new[] { start, end })
                {
                    sx += p.x;
                    sz += p.z;
                    sxx += p.x * p.x;
                    sxz += p.x * p.z;
                    szz += p.z * p.z;
                    count++;
                }
            }
            if (count < 2)
            {
                axis = new float2(1f, 0f);
                uMin = 0f;
                uMax = 0f;
                return;
            }
            float mx = sx / count;
            float mz = sz / count;
            float cxx = sxx - count * mx * mx;
            float cxz = sxz - count * mx * mz;
            float czz = szz - count * mz * mz;
            float angle = 0.5f * math.atan2(2f * cxz, cxx - czz);
            axis = new float2(math.cos(angle), math.sin(angle));
            uMin = float.MaxValue;
            uMax = float.MinValue;
            for (int i = 0; i < edges.Count; i++)
            {
                if (FindRoot(parent, i) != root)
                {
                    continue;
                }
                foreach (float3 p in new[] { edges[i].Bezier.a, edges[i].Bezier.d })
                {
                    float u = p.x * axis.x + p.z * axis.y;
                    uMin = math.min(uMin, u);
                    uMax = math.max(uMax, u);
                }
            }
        }

        private static List<CityWaterRun> BuildWaterRuns(
            WaterDepthSnapshot surface,
            float waterDepth,
            float maxWaterWidth,
            float sampleStep,
            float from,
            float to,
            float fixedCoord,
            bool horizontal,
            int[] waterLabels,
            List<int> labelToComponent,
            List<CityCorridor> corridors,
            ref int fallbackHorizontal,
            ref int fallbackVertical,
            ref int fallbackShoreHorizontal,
            ref int fallbackShoreVertical,
            CancellationToken cancellationToken)
        {
            var runs = new List<CityWaterRun>();
            int sampleCount = math.max(2, (int)math.ceil((to - from) / sampleStep) + 1);
            float step = (to - from) / (sampleCount - 1);
            int runStart = -1;
            for (int i = 0; i < sampleCount; i++)
            {
                if ((i & 63) == 0)
                {
                    ThrowIfPlanCancelled(cancellationToken);
                }
                float s = from + i * step;
                float x = horizontal ? s : fixedCoord;
                float z = horizontal ? fixedCoord : s;
                bool wet = surface.SampleDepth(new float3(x, 0f, z)) > waterDepth;
                if (wet && runStart < 0)
                {
                    runStart = i;
                }
                else if (!wet && runStart >= 0)
                {
                    AddCityWaterRun(runs, runStart, i - 1, from, step, fixedCoord, horizontal, maxWaterWidth,
                        waterLabels, labelToComponent, corridors, ref fallbackHorizontal, ref fallbackVertical,
                        ref fallbackShoreHorizontal, ref fallbackShoreVertical);
                    runStart = -1;
                }
            }
            if (runStart >= 0)
            {
                AddCityWaterRun(runs, runStart, sampleCount - 1, from, step, fixedCoord, horizontal, maxWaterWidth,
                    waterLabels, labelToComponent, corridors, ref fallbackHorizontal, ref fallbackVertical,
                    ref fallbackShoreHorizontal, ref fallbackShoreVertical);
            }
            return runs;
        }

        private static void AddCityWaterRun(
            List<CityWaterRun> runs,
            int firstIndex,
            int lastIndex,
            float from,
            float step,
            float fixedCoord,
            bool horizontal,
            float maxWaterWidth,
            int[] waterLabels,
            List<int> labelToComponent,
            List<CityCorridor> corridors,
            ref int fallbackHorizontal,
            ref int fallbackVertical,
            ref int fallbackShoreHorizontal,
            ref int fallbackShoreVertical)
        {
            float start = from + firstIndex * step - step * 0.5f;
            float end = from + lastIndex * step + step * 0.5f;
            float mid = (start + end) * 0.5f;
            float wx = horizontal ? mid : fixedCoord;
            float wz = horizontal ? fixedCoord : mid;
            float cell = 14336f / 256f;
            int ix = (int)math.floor((wx + 7168f) / cell);
            int iz = (int)math.floor((wz + 7168f) / cell);
            bool isBig = false;
            int corridorId = -1;
            if (ix >= 0 && ix < 256 && iz >= 0 && iz < 256)
            {
                int label = waterLabels[iz * 256 + ix];
                if (label > 0 && label < labelToComponent.Count)
                {
                    int component = labelToComponent[label];
                    if (component >= 0)
                    {
                        corridorId = component;
                    }
                    else
                    {
                        isBig = true;
                    }
                }
            }
            if (!isBig && corridorId < 0)
            {
                // Narrow river missed by the coarse mask: keep orientation-based fallback corridor.
                if (horizontal)
                {
                    if (fallbackHorizontal < 0)
                    {
                        fallbackHorizontal = corridors.Count;
                        corridors.Add(new CityCorridor { Id = fallbackHorizontal, Kind = "river", Axis = new float2(0f, 1f), UMin = -7168f, UMax = 7168f, Length = 14336f });
                    }
                    corridorId = fallbackHorizontal;
                }
                else
                {
                    if (fallbackVertical < 0)
                    {
                        fallbackVertical = corridors.Count;
                        corridors.Add(new CityCorridor { Id = fallbackVertical, Kind = "river", Axis = new float2(1f, 0f), UMin = -7168f, UMax = 7168f, Length = 14336f });
                    }
                    corridorId = fallbackVertical;
                }
            }
            if (isBig)
            {
                // Big water runs still keep a fallback corridor so shoreline edges
                // (grid edges partially covered by big water) can become tunnel candidates.
                int shoreCorridor;
                if (horizontal)
                {
                    if (fallbackShoreHorizontal < 0)
                    {
                        fallbackShoreHorizontal = corridors.Count;
                        corridors.Add(new CityCorridor { Id = fallbackShoreHorizontal, Kind = "bigWater", Axis = new float2(0f, 1f), UMin = -7168f, UMax = 7168f, Length = 14336f });
                    }
                    shoreCorridor = fallbackShoreHorizontal;
                }
                else
                {
                    if (fallbackShoreVertical < 0)
                    {
                        fallbackShoreVertical = corridors.Count;
                        corridors.Add(new CityCorridor { Id = fallbackShoreVertical, Kind = "bigWater", Axis = new float2(1f, 0f), UMin = -7168f, UMax = 7168f, Length = 14336f });
                    }
                    shoreCorridor = fallbackShoreVertical;
                }
                runs.Add(new CityWaterRun { Start = start, End = end, IsBig = true, CorridorId = shoreCorridor });
            }
            else if (end - start <= maxWaterWidth * 4f || corridorId >= 0)
            {
                runs.Add(new CityWaterRun { Start = start, End = end, IsBig = false, CorridorId = corridorId });
            }
        }

        private static CityGridEdge AddCityEdge(
            List<CityGridEdge> edges,
            List<CityCrossingCandidate> candidates,
            float x1,
            float z1,
            float x2,
            float z2,
            CityGridLine line,
            List<CityWaterRun> runs,
            bool horizontal,
            TerrainSnapshot heightData,
            List<ObstacleEdge> obstacleEdges,
            int[] edgeCorridor,
            float maxTerrainSlope,
            List<CityBuildingFootprint> buildings,
            List<CityExistingRoad> existingRoads,
            float obstacleClearance,
            float riverBankClearance)
        {
            var edge = new CityGridEdge
            {
                Id = edges.Count,
                X1 = x1,
                Z1 = z1,
                X2 = x2,
                Z2 = z2,
                Level = line.Level,
                ClassName = line.ClassName,
                Prefab = line.Prefab,
            };
            edges.Add(edge);
            if (buildings != null && buildings.Count > 0
                && SegmentNearBuildings(x1, z1, x2, z2, RoadHalfWidthOf(line.Level), buildings))
            {
                edge.BuildingBlocked = true;
            }
            if (existingRoads != null && existingRoads.Count > 0
                && (SegmentOverlapsExistingRoad(x1, z1, x2, z2, RoadHalfWidthOf(line.Level), existingRoads)
                    || EdgeEndpointNearExistingRoad(edge, 10f, existingRoads)
                    || FindExistingRoadCrossings(edge, existingRoads).Count > 0))
            {
                edge.ExistingRoadBlocked = true;
            }
            if (obstacleEdges != null && obstacleEdges.Count > 0
                && SegmentNearObstacle(x1, z1, x2, z2, RoadHalfWidthOf(line.Level), obstacleEdges, obstacleClearance))
            {
                edge.ObstacleBlocked = true;
            }
            float a = horizontal ? x1 : z1;
            float b = horizontal ? x2 : z2;
            float lo = math.min(a, b);
            float hi = math.max(a, b);
            float bankPadding = RoadHalfWidthOf(line.Level) + riverBankClearance;
            bool shoreBig = false;
            float shoreStart = 0f;
            float shoreEnd = 0f;
            int shoreCorridor = -1;
            foreach (CityWaterRun run in runs)
            {
                if (run.End <= lo || run.Start >= hi)
                {
                    if (riverBankClearance > 0f && run.End + bankPadding > lo && run.Start - bankPadding < hi)
                    {
                        edge.WaterBankBlocked = true;
                    }
                    continue;
                }
                if (run.IsBig)
                {
                    bool coversEdge = run.Start <= lo + 1f && run.End >= hi - 1f;
                    if (coversEdge)
                    {
                        edge.BigWater = true;
                    }
                    else
                    {
                        // Shoreline edge: big water only covers part of this grid edge.
                        edge.ShoreBigWater = true;
                        shoreBig = true;
                        shoreStart = math.max(lo, run.Start);
                        shoreEnd = math.min(hi, run.End);
                        shoreCorridor = run.CorridorId;
                    }
                }
                else if (!edge.BigWater)
                {
                    edge.HasRiver = true;
                    if (run.CorridorId >= 0 && !edge.BuildingBlocked)
                    {
                        float overlapStart = math.max(lo, run.Start);
                        float overlapEnd = math.min(hi, run.End);
                        float center = (overlapStart + overlapEnd) * 0.5f;
                        candidates.Add(new CityCrossingCandidate
                        {
                            EdgeId = edge.Id,
                            CorridorId = run.CorridorId,
                            Kind = "river",
                            U = 0f,
                            Station = center - lo,
                            X = horizontal ? center : x1,
                            Z = horizontal ? z1 : center,
                            Level = line.Level,
                        });
                    }
                }
            }
            if (shoreBig && !edge.BigWater && !edge.HasRiver && shoreCorridor >= 0 && !edge.BuildingBlocked)
            {
                float center = (shoreStart + shoreEnd) * 0.5f;
                candidates.Add(new CityCrossingCandidate
                {
                    EdgeId = edge.Id,
                    CorridorId = shoreCorridor,
                    Kind = "bigWater",
                    U = 0f,
                    Station = center - lo,
                    X = horizontal ? center : x1,
                    Z = horizontal ? z1 : center,
                    Level = line.Level,
                });
            }
            if (!edge.BigWater && !edge.ShoreBigWater && !edge.BuildingBlocked && !edge.ExistingRoadBlocked)
            {
                float sampleLength = math.distance(new float2(x1, z1), new float2(x2, z2));
                int slopeSamples = math.max(2, (int)math.ceil(sampleLength / 10f));
                for (int i = 0; i <= slopeSamples; i++)
                {
                    float t = i / (float)slopeSamples;
                    float sx = math.lerp(x1, x2, t);
                    float sz = math.lerp(z1, z2, t);
                    if (TerrainSlopeAt(heightData, sx, sz) > maxTerrainSlope)
                    {
                        edge.Steep = true;
                        break;
                    }
                }
            }
            return edge;
        }

        private static void AddMountainCorridors(
            List<CityGridEdge> edges,
            List<CityCrossingCandidate> candidates,
            List<CityCorridor> corridors,
            List<CityGridLine> xLines,
            List<CityGridLine> zLines)
        {
            int xIntervals = xLines.Count - 1;
            int zIntervals = zLines.Count - 1;
            if (xIntervals <= 0 || zIntervals <= 0)
            {
                return;
            }
            int verticalOffset = zLines.Count * xIntervals;

            for (int j = 0; j < zLines.Count; j++)
            {
                int i = 0;
                while (i < xIntervals)
                {
                    int edgeId = j * xIntervals + i;
                    if (!IsMountainEdge(edges[edgeId]))
                    {
                        i++;
                        continue;
                    }
                    int startEdge = i;
                    while (i < xIntervals && IsMountainEdge(edges[j * xIntervals + i]))
                    {
                        i++;
                    }
                    int endEdge = i;
                    float startCoord = xLines[startEdge].Coord;
                    float endCoord = xLines[endEdge].Coord;
                    AddMountainRun(edges, candidates, corridors, true,
                        zLines[j].Coord, startCoord, endCoord, j * xIntervals, startEdge, endEdge, xLines);
                }
            }

            for (int i = 0; i < xLines.Count; i++)
            {
                int j = 0;
                while (j < zIntervals)
                {
                    int edgeId = verticalOffset + i * zIntervals + j;
                    if (!IsMountainEdge(edges[edgeId]))
                    {
                        j++;
                        continue;
                    }
                    int startEdge = j;
                    while (j < zIntervals && IsMountainEdge(edges[verticalOffset + i * zIntervals + j]))
                    {
                        j++;
                    }
                    int endEdge = j;
                    float startCoord = zLines[startEdge].Coord;
                    float endCoord = zLines[endEdge].Coord;
                    AddMountainRun(edges, candidates, corridors, false,
                        xLines[i].Coord, startCoord, endCoord, verticalOffset + i * zIntervals, startEdge, endEdge, zLines);
                }
            }
        }

        private static bool IsMountainEdge(CityGridEdge edge)
        {
            return edge.Steep && !edge.HasRiver && !edge.WaterBankBlocked;
        }

        private static void AddMountainRun(
            List<CityGridEdge> edges,
            List<CityCrossingCandidate> candidates,
            List<CityCorridor> corridors,
            bool horizontal,
            float fixedCoord,
            float startCoord,
            float endCoord,
            int edgeOffset,
            int startEdge,
            int endEdge,
            List<CityGridLine> lineCoords)
        {
            float length = endCoord - startCoord;
            if (length < MinMountainRunLength || length > MaxMountainRunLength)
            {
                return;
            }
            float center = (startCoord + endCoord) * 0.5f;
            int centerEdge = startEdge;
            while (centerEdge + 1 < endEdge && lineCoords[centerEdge + 1].Coord < center)
            {
                centerEdge++;
            }
            int edgeIndex = edgeOffset + centerEdge;
            CityGridEdge edge = edges[edgeIndex];
            var corridor = new CityCorridor
            {
                Id = corridors.Count,
                Kind = "mountain",
                Axis = horizontal ? new float2(1f, 0f) : new float2(0f, 1f),
                UMin = startCoord,
                UMax = endCoord,
                Length = length,
                HasMountainSpan = true,
                SpanX1 = horizontal ? startCoord : fixedCoord,
                SpanZ1 = horizontal ? fixedCoord : startCoord,
                SpanX2 = horizontal ? endCoord : fixedCoord,
                SpanZ2 = horizontal ? fixedCoord : endCoord,
            };
            corridors.Add(corridor);
            float edgeStart = lineCoords[centerEdge].Coord;
            candidates.Add(new CityCrossingCandidate
            {
                EdgeId = edgeIndex,
                CorridorId = corridor.Id,
                Kind = "mountain",
                U = 0f,
                Station = center - edgeStart,
                X = horizontal ? center : fixedCoord,
                Z = horizontal ? fixedCoord : center,
                Level = edge.Level,
            });
        }

        private static bool TunnelPlansConflict(
            TunnelPlanData candidate,
            List<CityTunnelPlan> planned,
            TerrainSnapshot heightData)
        {
            if (candidate?.Segments == null || planned == null)
            {
                return false;
            }
            foreach (CityTunnelPlan existing in planned)
            {
                if (existing?.Plan?.Segments == null)
                {
                    continue;
                }
                foreach (TunnelPlanSegment newSeg in candidate.Segments)
                {
                    if (newSeg.Role == "surface")
                    {
                        continue;
                    }
                    foreach (TunnelPlanSegment oldSeg in existing.Plan.Segments)
                    {
                        if (oldSeg.Role == "surface")
                        {
                            continue;
                        }
                        if (!TrySegmentIntersectionXZ(newSeg, oldSeg,
                            out float tNew, out float tOld, out float ix, out float iz))
                        {
                            continue;
                        }
                        float ground = heightData.SampleHeight(new float3(ix, 0f, iz));
                        float yNew = ground + math.lerp(newSeg.E1, newSeg.E2, tNew);
                        float yOld = ground + math.lerp(oldSeg.E1, oldSeg.E2, tOld);
                        if (math.abs(yNew - yOld) < TunnelMinVerticalSeparation)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool TrySegmentIntersectionXZ(
            TunnelPlanSegment a,
            TunnelPlanSegment b,
            out float tA,
            out float tB,
            out float ix,
            out float iz)
        {
            tA = 0f;
            tB = 0f;
            ix = 0f;
            iz = 0f;
            float2 p = new float2(a.X1, a.Z1);
            float2 p2 = new float2(a.X2, a.Z2);
            float2 q = new float2(b.X1, b.Z1);
            float2 q2 = new float2(b.X2, b.Z2);
            float2 r = p2 - p;
            float2 s = q2 - q;
            float denom = r.x * s.y - r.y * s.x;
            if (math.abs(denom) < 1e-6f)
            {
                return false;
            }
            float2 qp = q - p;
            float t = (qp.x * s.y - qp.y * s.x) / denom;
            float u = (qp.x * r.y - qp.y * r.x) / denom;
            const float eps = 1e-4f;
            if (t < -eps || t > 1f + eps || u < -eps || u > 1f + eps)
            {
                return false;
            }
            tA = math.clamp(t, 0f, 1f);
            tB = math.clamp(u, 0f, 1f);
            ix = p.x + r.x * tA;
            iz = p.y + r.y * tA;
            return true;
        }

        private void ClassifyEdgeAgainstObstacles(
            CityGridEdge edge,
            List<CityCrossingCandidate> candidates,
            List<ObstacleEdge> obstacleEdges,
            int[] edgeCorridor,
            float x1,
            float z1,
            float x2,
            float z2)
        {
            if (edge.BigWater || edge.ShoreBigWater || edge.Steep || edge.BuildingBlocked)
            {
                return;
            }
            float2 a = new float2(x1, z1);
            float2 routeVec = new float2(x2 - x1, z2 - z1);
            float routeLen = math.length(routeVec);
            if (routeLen < 1e-4f)
            {
                return;
            }
            float minX = math.min(x1, x2);
            float maxX = math.max(x1, x2);
            float minZ = math.min(z1, z2);
            float maxZ = math.max(z1, z2);
            for (int i = 0; i < obstacleEdges.Count; i++)
            {
                ObstacleEdge obs = obstacleEdges[i];
                float3 oa = obs.Bezier.a;
                float3 od = obs.Bezier.d;
                if (math.max(oa.x, od.x) < minX - 1f || math.min(oa.x, od.x) > maxX + 1f
                    || math.max(oa.z, od.z) < minZ - 1f || math.min(oa.z, od.z) > maxZ + 1f)
                {
                    continue;
                }
                float2 prev = oa.xz;
                for (int k = 1; k <= 4; k++)
                {
                    float2 cur = MathUtils.Position(obs.Bezier, k / 4f).xz;
                    float2 seg = cur - prev;
                    float denom = routeVec.x * seg.y - routeVec.y * seg.x;
                    if (math.abs(denom) > 1e-6f)
                    {
                        float2 delta = prev - a;
                        float routeT = (delta.x * seg.y - delta.y * seg.x) / denom;
                        float obsT = (delta.x * routeVec.y - delta.y * routeVec.x) / denom;
                        if (routeT >= 0f && routeT <= 1f && obsT >= 0f && obsT <= 1f)
                        {
                            edge.HasObstacle = true;
                            int corridorId = edgeCorridor[i];
                            candidates.Add(new CityCrossingCandidate
                            {
                                EdgeId = edge.Id,
                                CorridorId = corridorId,
                                Kind = obs.Kind,
                                U = 0f,
                                Station = routeT * routeLen,
                                X = a.x + routeVec.x * routeT,
                                Z = a.y + routeVec.y * routeT,
                                Level = edge.Level,
                            });
                            break;
                        }
                    }
                    prev = cur;
                }
            }
        }


        private static bool SegmentCrossesExistingRoad(
            float x1,
            float z1,
            float x2,
            float z2,
            List<CityExistingRoad> roads)
        {
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            float2 routeVec = b - a;
            float minX = math.min(x1, x2);
            float maxX = math.max(x1, x2);
            float minZ = math.min(z1, z2);
            float maxZ = math.max(z1, z2);
            foreach (CityExistingRoad road in roads)
            {
                if (road.Max.x < minX || road.Min.x > maxX || road.Max.y < minZ || road.Min.y > maxZ)
                {
                    continue;
                }
                float2 prev = MathUtils.Position(road.Bezier, 0f).xz;
                for (int k = 1; k <= 16; k++)
                {
                    float2 cur = MathUtils.Position(road.Bezier, k / 16f).xz;
                    float2 seg = cur - prev;
                    float denom = routeVec.x * seg.y - routeVec.y * seg.x;
                    if (math.abs(denom) > 1e-6f)
                    {
                        float2 delta = prev - a;
                        float routeT = (delta.x * seg.y - delta.y * seg.x) / denom;
                        float roadT = (delta.x * routeVec.y - delta.y * routeVec.x) / denom;
                        if (routeT >= 0f && routeT <= 1f && roadT >= 0f && roadT <= 1f)
                        {
                            return true;
                        }
                    }
                    prev = cur;
                }
            }
            return false;
        }

        private static void CollectExistingRoadsInPlanWay(
            TunnelPlanData plan,
            float halfWidth,
            List<CityExistingRoad> roads,
            List<CityExistingRoad> result)
        {
            if (plan?.Segments == null || roads == null)
            {
                return;
            }
            foreach (TunnelPlanSegment seg in plan.Segments)
            {
                if (seg.Role == "tunnel")
                {
                    continue;
                }
                float2 a = new float2(seg.X1, seg.Z1);
                float2 b = new float2(seg.X2, seg.Z2);
                float minX = math.min(seg.X1, seg.X2);
                float maxX = math.max(seg.X1, seg.X2);
                float minZ = math.min(seg.Z1, seg.Z2);
                float maxZ = math.max(seg.Z1, seg.Z2);
                foreach (CityExistingRoad road in roads)
                {
                    if (result.Contains(road))
                    {
                        continue;
                    }
                    float clearance = halfWidth + road.HalfWidth + 2f;
                    if (road.Max.x < minX - clearance || road.Min.x > maxX + clearance
                        || road.Max.y < minZ - clearance || road.Min.y > maxZ + clearance)
                    {
                        continue;
                    }
                    float2 prev = MathUtils.Position(road.Bezier, 0f).xz;
                    for (int k = 1; k <= 12; k++)
                    {
                        float2 cur = MathUtils.Position(road.Bezier, k / 12f).xz;
                        float d = math.min(
                            math.min(PointSegmentDistance(prev, a, b), PointSegmentDistance(cur, a, b)),
                            math.min(PointSegmentDistance(a, prev, cur), PointSegmentDistance(b, prev, cur)));
                        if (d < clearance)
                        {
                            result.Add(road);
                            break;
                        }
                        prev = cur;
                    }
                }
            }
        }

        private static bool SegmentOverlapsExistingRoad(
            float x1,
            float z1,
            float x2,
            float z2,
            float halfWidth,
            List<CityExistingRoad> roads)
        {
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            if (math.lengthsq(b - a) < 1e-8f)
            {
                return false;
            }
            float minX = math.min(x1, x2);
            float maxX = math.max(x1, x2);
            float minZ = math.min(z1, z2);
            float maxZ = math.max(z1, z2);
            foreach (CityExistingRoad road in roads)
            {
                float clearance = halfWidth + road.HalfWidth + 1.5f;
                if (road.Max.x < minX - clearance || road.Min.x > maxX + clearance
                    || road.Max.y < minZ - clearance || road.Min.y > maxZ + clearance)
                {
                    continue;
                }
                float2 prev = MathUtils.Position(road.Bezier, 0f).xz;
                for (int k = 1; k <= 8; k++)
                {
                    float2 cur = MathUtils.Position(road.Bezier, k / 8f).xz;
                    float d = math.min(
                        math.min(PointSegmentDistance(prev, a, b), PointSegmentDistance(cur, a, b)),
                        math.min(PointSegmentDistance(a, prev, cur), PointSegmentDistance(b, prev, cur)));
                    if (d < clearance)
                    {
                        return true;
                    }
                    prev = cur;
                }
            }
            return false;
        }

        private static bool EdgeEndpointNearExistingRoad(CityGridEdge edge, float radius, List<CityExistingRoad> roads)
        {
            float2 a = new float2(edge.X1, edge.Z1);
            float2 b = new float2(edge.X2, edge.Z2);
            float minX = math.min(edge.X1, edge.X2) - radius;
            float maxX = math.max(edge.X1, edge.X2) + radius;
            float minZ = math.min(edge.Z1, edge.Z2) - radius;
            float maxZ = math.max(edge.Z1, edge.Z2) + radius;
            foreach (CityExistingRoad road in roads)
            {
                if (road.Max.x < minX || road.Min.x > maxX || road.Max.y < minZ || road.Min.y > maxZ)
                {
                    continue;
                }
                float2 prev = MathUtils.Position(road.Bezier, 0f).xz;
                for (int k = 1; k <= 16; k++)
                {
                    float2 cur = MathUtils.Position(road.Bezier, k / 16f).xz;
                    if (math.min(PointSegmentDistance(a, prev, cur), PointSegmentDistance(b, prev, cur)) < radius)
                    {
                        return true;
                    }
                    prev = cur;
                }
            }
            return false;
        }

        private static bool SegmentNearObstacle(
            float x1,
            float z1,
            float x2,
            float z2,
            float halfWidth,
            List<ObstacleEdge> obstacles,
            float margin)
        {
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            float minX = math.min(x1, x2);
            float maxX = math.max(x1, x2);
            float minZ = math.min(z1, z2);
            float maxZ = math.max(z1, z2);
            foreach (ObstacleEdge obstacle in obstacles)
            {
                float clearance = halfWidth + obstacle.HalfWidth + margin;
                if (obstacle.Max.x < minX - clearance || obstacle.Min.x > maxX + clearance
                    || obstacle.Max.y < minZ - clearance || obstacle.Min.y > maxZ + clearance)
                {
                    continue;
                }
                float2 prev = MathUtils.Position(obstacle.Bezier, 0f).xz;
                for (int k = 1; k <= 8; k++)
                {
                    float2 cur = MathUtils.Position(obstacle.Bezier, k / 8f).xz;
                    float d = math.min(
                        math.min(PointSegmentDistance(prev, a, b), PointSegmentDistance(cur, a, b)),
                        math.min(PointSegmentDistance(a, prev, cur), PointSegmentDistance(b, prev, cur)));
                    if (d < clearance)
                    {
                        return true;
                    }
                    prev = cur;
                }
            }
            return false;
        }

        private static float PointSegmentDistance(float2 point, float2 a, float2 b)
        {
            float2 delta = b - a;
            float lengthSq = math.lengthsq(delta);
            if (lengthSq < 1e-6f)
            {
                return math.distance(point, a);
            }
            float t = math.clamp(math.dot(point - a, delta) / lengthSq, 0f, 1f);
            return math.distance(point, a + delta * t);
        }

        private const float MaxRoadHalfWidth = 20f;

        private static float RoadHalfWidthOf(int level)
        {
            switch (level)
            {
                case 0: return 20f;
                case 1: return 16f;
                default: return 16f;
            }
        }

        private static bool SegmentNearBuildings(
            float x1,
            float z1,
            float x2,
            float z2,
            float halfWidth,
            List<CityBuildingFootprint> buildings)
        {
            float2 a = new float2(x1, z1);
            float2 b = new float2(x2, z2);
            float2 delta = b - a;
            float lengthSq = math.lengthsq(delta);
            if (lengthSq < 1e-6f)
            {
                return false;
            }
            foreach (CityBuildingFootprint building in buildings)
            {
                float2 center = new float2(building.X, building.Z);
                float t = math.clamp(math.dot(center - a, delta) / lengthSq, 0f, 1f);
                float2 nearest = a + delta * t;
                if (math.distance(center, nearest) <= building.Radius + halfWidth)
                {
                    return true;
                }
            }
            return false;
        }

        private List<CityBuildingFootprint> CollectBuildingFootprints(float clearance)
        {
            var result = new List<CityBuildingFootprint>();
            using (NativeArray<Entity> entities = PlacedBuildingQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    if (!EntityManager.HasComponent<Transform>(entity) || !EntityManager.HasComponent<PrefabRef>(entity))
                    {
                        continue;
                    }
                    Transform transform = EntityManager.GetComponentData<Transform>(entity);
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
                    float radius = 4f;
                    if (EntityManager.HasComponent<ObjectGeometryData>(prefabRef.m_Prefab))
                    {
                        ObjectGeometryData geometry = EntityManager.GetComponentData<ObjectGeometryData>(prefabRef.m_Prefab);
                        float3 size = geometry.m_Bounds.max - geometry.m_Bounds.min;
                        radius = 0.5f * math.length(size.xz);
                    }
                    result.Add(new CityBuildingFootprint
                    {
                        X = transform.m_Position.x,
                        Z = transform.m_Position.z,
                        Radius = radius + clearance,
                    });
                }
            }
            return result;
        }

        private List<CityExistingRoad> CollectExistingOrdinaryRoads()
        {
            var result = new List<CityExistingRoad>();
            PrefabSystem prefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();
            using (NativeArray<Entity> entities = PlacedRoadQuery.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity entity in entities)
                {
                    PrefabRef prefabRef = EntityManager.GetComponentData<PrefabRef>(entity);
                    PrefabBase prefab = prefabSystem.GetPrefab<PrefabBase>(prefabRef.m_Prefab);
                    if (prefab == null || !(prefab is RoadPrefab))
                    {
                        continue;
                    }
                    if (prefab.name.IndexOf("Highway", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                    if (!EntityManager.HasComponent<Curve>(entity))
                    {
                        continue;
                    }
                    Bezier4x3 bezier = EntityManager.GetComponentData<Curve>(entity).m_Bezier;
                    float halfWidth = 12f;
                    if (EntityManager.HasComponent<NetGeometryData>(prefabRef.m_Prefab))
                    {
                        NetGeometryData geometry = EntityManager.GetComponentData<NetGeometryData>(prefabRef.m_Prefab);
                        if (geometry.m_DefaultWidth > 0.1f)
                        {
                            halfWidth = geometry.m_DefaultWidth * 0.5f;
                        }
                    }
                    float2 min = math.min(math.min(bezier.a.xz, bezier.b.xz), math.min(bezier.c.xz, bezier.d.xz));
                    float2 max = math.max(math.max(bezier.a.xz, bezier.b.xz), math.max(bezier.c.xz, bezier.d.xz));
                    result.Add(new CityExistingRoad
                    {
                        Entity = entity,
                        Prefab = prefab.name,
                        HalfWidth = halfWidth,
                        Bezier = bezier,
                        Min = min,
                        Max = max,
                    });
                }
            }
            return result;
        }

        private static List<float> FindExistingRoadCrossings(CityGridEdge edge, List<CityExistingRoad> roads)
        {
            var result = new List<float>();
            if (roads == null || roads.Count == 0)
            {
                return result;
            }
            bool horizontal = math.abs(edge.Z2 - edge.Z1) <= math.abs(edge.X2 - edge.X1);
            float fixedCoord = horizontal ? edge.Z1 : edge.X1;
            float axisStart = horizontal ? edge.X1 : edge.Z1;
            float axisEnd = horizontal ? edge.X2 : edge.Z2;
            float length = math.abs(axisEnd - axisStart);
            if (length < 1e-4f)
            {
                return result;
            }
            float lo = math.min(axisStart, axisEnd);
            float hi = math.max(axisStart, axisEnd);
            float minX = math.min(edge.X1, edge.X2) - 1f;
            float maxX = math.max(edge.X1, edge.X2) + 1f;
            float minZ = math.min(edge.Z1, edge.Z2) - 1f;
            float maxZ = math.max(edge.Z1, edge.Z2) + 1f;
            foreach (CityExistingRoad road in roads)
            {
                if (road.Max.x < minX || road.Min.x > maxX || road.Max.y < minZ || road.Min.y > maxZ)
                {
                    continue;
                }
                const int samples = 48;
                float2 prev = MathUtils.Position(road.Bezier, 0f).xz;
                float prevF = (horizontal ? prev.y : prev.x) - fixedCoord;
                for (int k = 1; k <= samples; k++)
                {
                    float t1 = k / (float)samples;
                    float2 cur = MathUtils.Position(road.Bezier, t1).xz;
                    float curF = (horizontal ? cur.y : cur.x) - fixedCoord;
                    float rootT = float.NaN;
                    if (math.abs(prevF) < 1e-5f)
                    {
                        rootT = (k - 1) / (float)samples;
                    }
                    else if (math.abs(curF) < 1e-5f)
                    {
                        rootT = t1;
                    }
                    else if (prevF * curF < 0f)
                    {
                        float r0 = 0f;
                        float r1 = 1f;
                        float f0 = prevF;
                        for (int it = 0; it < 24; it++)
                        {
                            float mid = (r0 + r1) * 0.5f;
                            float2 pm = MathUtils.Position(road.Bezier, math.lerp((k - 1) / (float)samples, t1, mid)).xz;
                            float fm = (horizontal ? pm.y : pm.x) - fixedCoord;
                            if (fm * f0 <= 0f)
                            {
                                r1 = mid;
                            }
                            else
                            {
                                r0 = mid;
                                f0 = fm;
                            }
                        }
                        rootT = math.lerp((k - 1) / (float)samples, t1, (r0 + r1) * 0.5f);
                    }
                    if (!float.IsNaN(rootT))
                    {
                        float2 hit = MathUtils.Position(road.Bezier, rootT).xz;
                        float axis = horizontal ? hit.x : hit.y;
                        if (axis > lo + 0.01f && axis < hi - 0.01f)
                        {
                            float station = horizontal
                                ? (axisEnd >= axisStart ? axis - axisStart : axisStart - axis)
                                : (axisEnd >= axisStart ? axis - axisStart : axisStart - axis);
                            result.Add(station);
                        }
                    }
                    prev = cur;
                    prevF = curF;
                }
            }
            if (result.Count > 1)
            {
                result.Sort();
                for (int i = result.Count - 1; i > 0; i--)
                {
                    if (result[i] - result[i - 1] < 0.25f)
                    {
                        result.RemoveAt(i);
                    }
                }
            }
            return result;
        }

        private static CityPlanPiece MakeSurfacePiece(CityGridEdge edge, float from, float to, float length)
        {
            float2 a = new float2(edge.X1, edge.Z1);
            float2 b = new float2(edge.X2, edge.Z2);
            float2 dir = (b - a) / length;
            float2 p1 = a + dir * from;
            float2 p2 = a + dir * to;
            return new CityPlanPiece
            {
                Group = "surface:" + edge.ClassName,
                Role = "surface",
                Prefab = edge.Prefab,
                X1 = Round3(p1.x),
                Z1 = Round3(p1.y),
                X2 = Round3(p2.x),
                Z2 = Round3(p2.y),
                E1 = 0f,
                E2 = 0f,
                Length = Round3(to - from),
            };
        }
    }
}
