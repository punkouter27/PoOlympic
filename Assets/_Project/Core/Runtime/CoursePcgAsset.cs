using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #18 (PCG — Dual-Output Procedural Venue &amp; Course Rule Graph):
    /// Declarative course specification that drives BOTH synchronized Unity URP visuals and MuJoCo MJCF collision
    /// XML (heightfields, stairs, hurdles, sandpit pads) from a single seed so visual geometry and RL physics never drift.
    /// </summary>
    [CreateAssetMenu(menuName = "PoOlympic/PCG/Course Rule Asset", fileName = "CoursePcgRule")]
    public sealed class CoursePcgAsset : ScriptableObject
    {
        public string eventName = "Cross-Country Rubble";
        public ProceduralCourseKernel.CourseKind courseKind = ProceduralCourseKernel.CourseKind.RubbleField;
        public int seed = 42;
        [Min(4)] public int hfieldRows = 24;
        [Min(4)] public int hfieldCols = 64;
        public float lengthMeters = 30f;
        public float widthMeters = 12f;
        public float maxElevationMeters = 0.28f;
        public float roughness = 0.85f;

        [Header("Parametric Obstacles (Stairs / Drops / Hurdles)")]
        [Min(1)] public int obstacleCount = 12;
        public float obstacleStartX = 4f;
        public float obstacleSpacing = 2.2f;
        public float obstacleHeight = 0.30f;

        /// <summary>Emits a valid MuJoCo MJCF &lt;worldbody&gt; snippet matching this procedural course rule.</summary>
        public string EmitMjcfObstaclesXml()
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine($"<!-- PCG Course '{eventName}' ({courseKind}, seed={seed}) -->");
            if (courseKind == ProceduralCourseKernel.CourseKind.RubbleField)
            {
                float rx = lengthMeters * 0.5f;
                float ry = widthMeters * 0.5f;
                sb.AppendLine($"<geom name=\"pcg_rubble_hfield\" type=\"hfield\" hfield=\"pcg_rubble\" pos=\"{rx.ToString("0.###", inv)} 0 0\" rgba=\"0.55 0.45 0.35 1\"/>");
            }
            else
            {
                var obstacles = ProceduralCourseKernel.GenerateObstacles(
                    courseKind, obstacleCount, obstacleStartX, obstacleSpacing, widthMeters, obstacleHeight);
                foreach (var o in obstacles)
                {
                    sb.AppendLine(
                        $"<geom name=\"{o.Name}\" type=\"box\" " +
                        $"pos=\"{o.Center.x.ToString("0.###", inv)} {o.Center.y.ToString("0.###", inv)} {o.Center.z.ToString("0.###", inv)}\" " +
                        $"size=\"{o.HalfSize.x.ToString("0.###", inv)} {o.HalfSize.y.ToString("0.###", inv)} {o.HalfSize.z.ToString("0.###", inv)}\" " +
                        $"rgba=\"0.78 0.32 0.22 1\"/>");
                }
            }
            return sb.ToString();
        }
    }
}
