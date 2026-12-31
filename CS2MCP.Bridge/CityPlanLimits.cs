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
        public const int MinSecondarySpacing = 200;
        public const int MinLocalSpacing = 200;
        public const int MaxSpacing = 5000;
        public const int MaxGridLinesPerAxis = 100;
        public const int MaxGridEdges = 15000;
        public const int MaxPlanPieces = 30000;

        public static int ClampSpacing(int value, int min)
        {
            if (value <= 0)
            {
                return 0;
            }
            return Math.Max(min, Math.Min(MaxSpacing, value));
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
    }
}
