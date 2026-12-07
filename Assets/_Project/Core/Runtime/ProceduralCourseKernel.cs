using System;
using System.Collections.Generic;
using Mujoco;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #11 (Seeded MuJoCo &lt;hfield&gt; &amp; Procedural Obstacle Physics Kernel):
    /// Deterministic seeded generator shared conceptually with <c>Training/poolympic/course_pcg.py</c>:
    ///   - Rubble heightfield (Event 15: Cross-Country Rubble) with flat start/finish aprons
    ///   - Stepped stairs / platform drop profile (Events 16 &amp; 17)
    ///   - Low hurdles layout (Event 20: Low Hurdle Dash)
    /// Can push heightfield values directly into MuJoCo's <c>m-&gt;hfield_data</c> and construct an exact matching
    /// Unity URP Mesh (zero PhysX Colliders!).
    /// </summary>
    public static unsafe class ProceduralCourseKernel
    {
        public enum CourseKind { RubbleField, StairClimb, PlatformDrop, LowHurdles, SandpitRunway }

        public readonly struct ObstacleSpec
        {
            public readonly string Name;
            public readonly Vector3 Center;   // MuJoCo world (x, y, z)
            public readonly Vector3 HalfSize; // MuJoCo box half-extents (hx, hy, hz)
            public ObstacleSpec(string name, Vector3 center, Vector3 halfSize)
            {
                Name = name; Center = center; HalfSize = halfSize;
            }
        }

        /// <summary>
        /// Generates a deterministic normalized [0, 1] heightfield (row-major, nrow × ncol) matching
        /// <c>Training/poolympic/course_pcg.py::generate_rubble_heightfield</c>.
        /// </summary>
        public static float[] GenerateRubbleHeightfield(int rows, int cols, int seed, float roughness = 1f, float flatStartFrac = 0.12f, float flatEndFrac = 0.10f)
        {
            rows = Math.Max(4, rows);
            cols = Math.Max(4, cols);
            var data = new float[rows * cols];
            // Deterministic trigonometric multi-octave field (identical in C# and Python numpy!)
            double p1 = ((seed * 1103515245 + 12345) & 0x7fffffff) / (double)0x7fffffff * Math.PI * 2.0;
            double p2 = ((seed * 214013 + 2531011) & 0x7fffffff) / (double)0x7fffffff * Math.PI * 2.0;
            double p3 = ((seed * 48271 + 997) & 0x7fffffff) / (double)0x7fffffff * Math.PI * 2.0;

            for (int r = 0; r < rows; r++)
            {
                double v = r / (double)(rows - 1);
                for (int c = 0; c < cols; c++)
                {
                    double u = c / (double)(cols - 1);
                    // Smooth blend to 0 on start and finish aprons so athletes start cleanly
                    double mask = 1.0;
                    if (u < flatStartFrac) mask = SmoothStep(0.0, flatStartFrac, u);
                    else if (u > 1.0 - flatEndFrac) mask = SmoothStep(1.0, 1.0 - flatEndFrac, u);

                    double h =
                        0.50 * Math.Sin(u * 16.0 + p1) * Math.Cos(v * 9.0 + p2) +
                        0.32 * Math.Sin(u * 33.0 - v * 21.0 + p2) +
                        0.18 * Math.Cos(u * 57.0 + v * 41.0 + p3);
                    double norm = (0.5 + 0.5 * h) * roughness * mask;
                    data[r * cols + c] = (float)Math.Clamp(norm, 0.0, 1.0);
                }
            }
            return data;
        }

        static double SmoothStep(double e0, double e1, double x)
        {
            double t = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        /// <summary>Generates deterministic parametric box obstacles for Stair Climb, Platform Drop, or Low Hurdles.</summary>
        public static List<ObstacleSpec> GenerateObstacles(CourseKind kind, int count, float startX, float spacing, float widthY, float stepHeight = 0.18f)
        {
            var list = new List<ObstacleSpec>(Math.Max(1, count));
            switch (kind)
            {
                case CourseKind.StairClimb:
                    for (int i = 0; i < count; i++)
                    {
                        float h = (i + 1) * stepHeight;
                        list.Add(new ObstacleSpec($"step_{i:00}", new Vector3(startX + i * spacing, 0f, h * 0.5f), new Vector3(spacing * 0.5f, widthY * 0.5f, h * 0.5f)));
                    }
                    break;
                case CourseKind.PlatformDrop:
                    for (int i = 0; i < count; i++)
                    {
                        float h = Math.Max(stepHeight, (count - i) * stepHeight);
                        list.Add(new ObstacleSpec($"drop_{i:00}", new Vector3(startX + i * spacing, 0f, h * 0.5f), new Vector3(spacing * 0.5f, widthY * 0.5f, h * 0.5f)));
                    }
                    break;
                case CourseKind.LowHurdles:
                    for (int i = 0; i < count; i++)
                    {
                        float hx = 0.04f;
                        float hz = Math.Max(0.15f, stepHeight * 0.5f); // default 0.30 m hurdle -> hz = 0.15 m
                        list.Add(new ObstacleSpec($"hurdle_{i:00}", new Vector3(startX + i * spacing, 0f, hz), new Vector3(hx, widthY * 0.5f, hz)));
                    }
                    break;
            }
            return list;
        }

        /// <summary>Writes normalized heightfield data directly into a MuJoCo model's hfield slot at runtime.</summary>
        public static bool ApplyToMuJoCoHeightfield(MujocoLib.mjModel_* m, int hfieldId, float[] normalizedData)
        {
            if (m == null || hfieldId < 0 || hfieldId >= (int)m->nhfield) return false;
            int rows = m->hfield_nrow[hfieldId];
            int cols = m->hfield_ncol[hfieldId];
            if (normalizedData == null || normalizedData.Length != rows * cols) return false;
            int adr = m->hfield_adr[hfieldId];
            for (int i = 0; i < normalizedData.Length; i++)
                m->hfield_data[adr + i] = normalizedData[i];
            return true;
        }

        /// <summary>Builds a Unity render Mesh (MuJoCo x,y,z -> Unity x,z,y) matching the exact MuJoCo heightfield.</summary>
        public static Mesh BuildHeightfieldMesh(float[] normalizedData, int rows, int cols, float radiusX, float radiusY, float maxHeightZ, Vector3 originUnity)
        {
            var mesh = new Mesh { name = "ProceduralHeightfield" };
            int vCount = rows * cols;
            var verts = new Vector3[vCount];
            var uvs = new Vector2[vCount];
            for (int r = 0; r < rows; r++)
            {
                float v = r / (float)(rows - 1);
                float mjY = (v * 2f - 1f) * radiusY;
                for (int c = 0; c < cols; c++)
                {
                    float u = c / (float)(cols - 1);
                    float mjX = (u * 2f - 1f) * radiusX;
                    float mjZ = normalizedData[r * cols + c] * maxHeightZ;
                    int idx = r * cols + c;
                    verts[idx] = originUnity + new Vector3(mjX, mjZ, mjY);
                    uvs[idx] = new Vector2(u, v);
                }
            }
            var tris = new int[(rows - 1) * (cols - 1) * 6];
            int t = 0;
            for (int r = 0; r < rows - 1; r++)
            for (int c = 0; c < cols - 1; c++)
            {
                int a = r * cols + c, b = a + 1, d = a + cols, e = d + 1;
                tris[t++] = a; tris[t++] = d; tris[t++] = b;
                tris[t++] = b; tris[t++] = d; tris[t++] = e;
            }
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
