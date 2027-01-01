using System;

namespace CS2MCP
{
    /// <summary>
    /// Hard bounds shared by the planner and its regression tests. Kept free
    /// of Unity types so the p0 test script can compile it offline.
    /// </summary>
    internal static class CityPlanLimits
    {
        public const int MinPrimarySpacing = 200;
        public const int MaxPrimarySpacing = 3000;
        public const int MinSecondarySpacing = 200;
        public const int MaxSecondarySpacing = 2000;
        public const int MinLocalSpacing = 200;
        public const int MaxLocalSpacing = 1000;
        public const int MaxGridLinesPerAxis = 100;
        public const int MaxGridEdges = 15000;
        public const int MaxPlanPieces = 30000;

        public const int MinTerrainSlopePercent = 2;
        public const int MaxTerrainSlopePercent = 50;
        public const float MinTerrainSlope = 0.02f;
        public const float MaxTerrainSlope = 0.5f;
        public const int MinJunctionClearance = 20;
        public const int MaxJunctionClearance = 120;
        public const int MinEdgeMargin = 0;
        public const int MaxEdgeMargin = 1000;
        public const int MinBuildingClearance = 0;
        public const int MaxBuildingClearance = 20;
        public const int MinCrossingSpacing = 100;
        public const int MaxCrossingSpacing = 3000;
        public const int MinObstacleClearance = 0;
        public const int MaxObstacleClearance = 50;
        public const int MinRiverBankClearance = 0;
        public const int MaxRiverBankClearance = 50;
        public const float MinWaterDepth = 0.05f;
        public const float MaxWaterDepth = 5f;
        public const int MinWaterDepthCm = 5;
        public const int MaxWaterDepthCm = 500;
        public const float MinMaxWaterWidth = 20f;
        public const float MaxMaxWaterWidth = 2000f;
        public const int MinSampleStep = 5;
        public const int MaxSampleStep = 100;
        public const int MinServiceSpacing = 200;
        public const int MaxServiceSpacing = 5000;
        public const int DefaultServiceSpacing = 1000;

        public static float Clamp(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return min;
            }
            return Math.Max(min, Math.Min(max, value));
        }

        public static int ClampSpacing(int value, int min, int max)
        {
            if (value <= 0)
            {
                return 0;
            }
            return Math.Max(min, Math.Min(max, value));
        }

        public static int ClampPrimary(int value)
        {
            return ClampSpacing(value, MinPrimarySpacing, MaxPrimarySpacing);
        }

        public static int ClampSecondary(int value)
        {
            return ClampSpacing(value, MinSecondarySpacing, MaxSecondarySpacing);
        }

        public static int ClampLocal(int value)
        {
            return ClampSpacing(value, MinLocalSpacing, MaxLocalSpacing);
        }

        public static int ClampServiceSpacing(int value)
        {
            return Math.Max(MinServiceSpacing, Math.Min(MaxServiceSpacing, value));
        }

        public static long EdgeCount(int xLines, int zLines)
        {
            if (xLines < 2 || zLines < 2)
            {
                return 0;
            }
            return 2L * (xLines - 1) * (zLines - 1);
        }

        public static bool ExceedsGrid(int xLines, int zLines, out long edgeCount)
        {
            edgeCount = EdgeCount(xLines, zLines);
            return xLines < 2 || zLines < 2
                || xLines > MaxGridLinesPerAxis || zLines > MaxGridLinesPerAxis
                || edgeCount > MaxGridEdges;
        }

        public static bool ExceedsPieceLimit(int pieces)
        {
            return pieces > MaxPlanPieces;
        }

        public static bool IsPlanTimedOut(float startedAt, float now, float timeoutSeconds)
        {
            return now - startedAt >= timeoutSeconds;
        }
    }
}
