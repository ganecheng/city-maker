using System;
using Game.Simulation;
using Unity.Collections;
using Unity.Mathematics;

namespace CS2MCP
{
    /// <summary>
    /// Managed snapshot of TerrainHeightData so the heavy city plan computation
    /// can run on a worker thread without reading ECS-native terrain arrays
    /// while the game continues rendering/updating.
    /// </summary>
    internal sealed class TerrainSnapshot
    {
        private const int Downscale = 4;
        private static readonly float3 BackdropScale = new float3(4f, 1f, 4f);

        private readonly ushort[] m_Heights;
        private readonly ushort[] m_Downscaled;
        private readonly int3 m_Resolution;
        private readonly int3 m_DownscaledResolution;
        private readonly float3 m_Scale;
        private readonly float3 m_Offset;
        private readonly bool m_HasBackdrop;

        private TerrainSnapshot(
            ushort[] heights,
            ushort[] downscaled,
            int3 resolution,
            int3 downscaledResolution,
            float3 scale,
            float3 offset,
            bool hasBackdrop)
        {
            m_Heights = heights;
            m_Downscaled = downscaled;
            m_Resolution = resolution;
            m_DownscaledResolution = downscaledResolution;
            m_Scale = scale;
            m_Offset = offset;
            m_HasBackdrop = hasBackdrop;
        }

        public int EstimatedBytes => m_Heights.Length * 2 + m_Downscaled.Length * 2;

        public static TerrainSnapshot Capture(TerrainHeightData data)
        {
            ushort[] heights = data.heights.IsCreated ? data.heights.ToArray() : Array.Empty<ushort>();
            ushort[] downscaled = data.hasBackdrop && data.downscaledHeights.IsCreated
                ? data.downscaledHeights.ToArray()
                : Array.Empty<ushort>();
            int3 downscaledResolution = data.resolution / new int3(Downscale, 1, Downscale);
            return new TerrainSnapshot(
                heights,
                downscaled,
                data.resolution,
                downscaledResolution,
                data.scale,
                data.offset,
                data.hasBackdrop);
        }

        public float SampleHeight(float3 worldPosition)
        {
            float2 xz = ToHeightmapSpace(worldPosition).xz;
            int4 cells = default;
            cells.xy = (int2)math.floor(xz);
            cells.zw = cells.xy + 1;
            if (m_HasBackdrop && !math.clamp(cells, 0, m_Resolution.xzxz - 1).Equals(cells))
            {
                return SampleHeightBackdrop(worldPosition);
            }
            return SampleHeightInternal(worldPosition);
        }

        private float3 ToHeightmapSpace(float3 worldPosition)
        {
            return (worldPosition + m_Offset) * m_Scale;
        }

        private float SampleHeightInternal(float3 worldPosition)
        {
            float2 xz = ToHeightmapSpace(worldPosition).xz;
            int4 valueToClamp = default;
            valueToClamp.xy = (int2)math.floor(xz);
            valueToClamp.zw = valueToClamp.xy + 1;
            int4 clamped = math.clamp(valueToClamp, 0, m_Resolution.xzxz - 1);
            int4 indices = clamped.yyww * m_Resolution.x + clamped.xzxz;
            float4 values = default;
            values.x = SampleRaw(m_Heights, indices.x);
            values.y = SampleRaw(m_Heights, indices.y);
            values.z = SampleRaw(m_Heights, indices.z);
            values.w = SampleRaw(m_Heights, indices.w);
            float2 weights = math.saturate(xz - clamped.xy);
            float2 lerpX = math.lerp(values.xz, values.yw, weights.x);
            float height = math.lerp(lerpX.x, lerpX.y, weights.y);
            return height / m_Scale.y - m_Offset.y;
        }

        private float SampleHeightBackdrop(float3 worldPosition)
        {
            if (!m_HasBackdrop || m_Downscaled.Length == 0)
            {
                return 0f;
            }
            float3 backdrop = (worldPosition + m_Offset * BackdropScale) * m_Scale
                / BackdropScale / new float3(Downscale, 1f, Downscale);
            float2 xz = backdrop.xz;
            int4 valueToClamp = default;
            valueToClamp.xy = (int2)math.floor(xz);
            valueToClamp.zw = valueToClamp.xy + 1;
            int4 clamped = math.clamp(valueToClamp, 0, m_DownscaledResolution.xzxz - 1);
            int4 indices = clamped.yyww * m_DownscaledResolution.x + clamped.xzxz;
            float4 values = default;
            values.x = SampleRaw(m_Downscaled, indices.x);
            values.y = SampleRaw(m_Downscaled, indices.y);
            values.z = SampleRaw(m_Downscaled, indices.z);
            values.w = SampleRaw(m_Downscaled, indices.w);
            float2 weights = math.saturate(xz - clamped.xy);
            float2 lerpX = math.lerp(values.xz, values.yw, weights.x);
            float height = math.lerp(lerpX.x, lerpX.y, weights.y);
            return height / m_Scale.y - m_Offset.y;
        }

        private static float SampleRaw(ushort[] values, int index)
        {
            return index >= 0 && index < values.Length ? values[index] : 0f;
        }
    }

    /// <summary>
    /// Managed snapshot of WaterSurfaceData&lt;SurfaceWater&gt;. Only depth is
    /// needed by the planner; sampling mirrors WaterUtils.SampleDepth.
    /// </summary>
    internal sealed class WaterDepthSnapshot
    {
        private readonly float[] m_Depths;
        private readonly int3 m_Resolution;
        private readonly float3 m_Scale;
        private readonly float3 m_Offset;

        private WaterDepthSnapshot(float[] depths, int3 resolution, float3 scale, float3 offset)
        {
            m_Depths = depths;
            m_Resolution = resolution;
            m_Scale = scale;
            m_Offset = offset;
        }

        public int EstimatedBytes => m_Depths.Length * 4;

        public static WaterDepthSnapshot Capture(WaterSurfaceData<SurfaceWater> data)
        {
            float[] depths;
            if (data.depths.IsCreated && data.depths.Length > 0)
            {
                depths = new float[data.depths.Length];
                for (int i = 0; i < depths.Length; i++)
                {
                    depths[i] = data.depths[i].m_Depth;
                }
            }
            else
            {
                depths = Array.Empty<float>();
            }
            return new WaterDepthSnapshot(depths, data.resolution, data.scale, data.offset);
        }

        public float SampleDepth(float3 worldPosition)
        {
            if (m_Depths.Length == 0)
            {
                return 0f;
            }
            float2 xz = ((worldPosition + m_Offset) * m_Scale).xz;
            int4 valueToClamp = default;
            valueToClamp.xy = (int2)math.floor(xz);
            valueToClamp.zw = valueToClamp.xy + 1;
            int4 clamped = math.clamp(valueToClamp, 0, m_Resolution.xzxz - 1);
            int4 indices = clamped.yyww * m_Resolution.x + clamped.xzxz;
            float4 values = default;
            values.x = SampleRaw(indices.x);
            values.y = SampleRaw(indices.y);
            values.z = SampleRaw(indices.z);
            values.w = SampleRaw(indices.w);
            float2 weights = math.saturate(xz - clamped.xy);
            float2 lerpX = math.lerp(values.xz, values.yw, weights.x);
            float surfaceDepth = math.lerp(lerpX.x, lerpX.y, weights.y);
            float worldDepth = surfaceDepth / m_Scale.y - m_Offset.y;
            return math.max(worldDepth, 0f);
        }

        private float SampleRaw(int index)
        {
            return index >= 0 && index < m_Depths.Length ? m_Depths[index] : 0f;
        }
    }

    internal sealed class TunnelPrefabInfo
    {
        public string Name;
        public float ElevationLimit;
        public float DefaultWidth;
        public float MaxSlopeSteepness;
    }
}
