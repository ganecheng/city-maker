using System.Collections.Generic;
using Newtonsoft.Json;

namespace CS2MCP
{
    internal sealed class CityPlanPiece
    {
        [JsonProperty("group")] public string Group { get; set; }
        [JsonProperty("role")] public string Role { get; set; }
        [JsonProperty("prefab")] public string Prefab { get; set; }
        [JsonProperty("x1")] public float X1 { get; set; }
        [JsonProperty("z1")] public float Z1 { get; set; }
        [JsonProperty("x2")] public float X2 { get; set; }
        [JsonProperty("z2")] public float Z2 { get; set; }
        [JsonProperty("e1")] public float E1 { get; set; }
        [JsonProperty("e2")] public float E2 { get; set; }
        [JsonProperty("length")] public float Length { get; set; }
    }

    internal sealed class CityPlanDemolition
    {
        [JsonProperty("prefab")] public string Prefab { get; set; }
        [JsonProperty("index")] public int Index { get; set; }
        [JsonProperty("version")] public int Version { get; set; }
        [JsonProperty("x1")] public float X1 { get; set; }
        [JsonProperty("z1")] public float Z1 { get; set; }
        [JsonProperty("x2")] public float X2 { get; set; }
        [JsonProperty("z2")] public float Z2 { get; set; }
    }

    internal sealed class CityPlanResult
    {
        public List<CityPlanPiece> Pieces { get; set; } = new List<CityPlanPiece>();
        public List<CityPlanDemolition> Demolitions { get; set; } = new List<CityPlanDemolition>();
        public Dictionary<string, int> TunnelFailuresByBlocker { get; set; } = new Dictionary<string, int>();
        public int Surface { get; set; }
        public int TunnelCorridor { get; set; }
        public int TunnelConflictBreak { get; set; }
        public int BlockedObstacle { get; set; }
        public int BlockedObstacleNearby { get; set; }
        public int BlockedBuilding { get; set; }
        public int BlockedExistingRoad { get; set; }
        public int BlockedWaterBank { get; set; }
        public int BlockedRiver { get; set; }
        public int BlockedShoreBigWater { get; set; }
        public int BigWater { get; set; }
        public int Steep { get; set; }
        public int TunnelPlanTotal { get; set; }
        public int TunnelPlanFailures { get; set; }

        public int PieceTotal => Pieces != null ? Pieces.Count : 0;
    }

    internal sealed class CityPlanComputation
    {
        public CityPlanResult Result { get; set; }
        public BridgeResponse JsonResponse { get; set; }
        public BridgeResponse Error { get; set; }
    }
}
