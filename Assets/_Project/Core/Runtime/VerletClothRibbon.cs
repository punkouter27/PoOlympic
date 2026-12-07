using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #5 (Cloth — PhysX-Free Verlet/XPBD Cloth &amp; Finish-Line Tape Ribbon):
    ///   PhysXGuard explicitly forbids UnityEngine.Cloth. This lightweight, zero-PhysX, allocation-free Verlet cloth
    ///   solver runs purely on the render layer to simulate:
    ///     - Multi-vertex rippling stadium flags driven by live <see cref="Weather"/> wind &amp; gusts
    ///     - A physical finish-line tape stretched across TrackRaceEvent lanes that drapes around the winning athlete's
    ///       MuJoCo torso position and snaps cleanly when crossed!
    /// Zero PhysX components, zero impact on MuJoCo parity, works on Desktop, Android, and WebGL.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class VerletClothRibbon : MonoBehaviour
    {
        public enum RibbonMode { Flag, FinishTape }

        public RibbonMode mode = RibbonMode.FinishTape;
        [Min(3)] public int segmentsX = 16;
        [Min(2)] public int segmentsY = 2;
        public float length = 10f;
        public float height = 0.22f;
        public float gravity = -9.81f;
        [Range(0.90f, 0.999f)] public float damping = 0.985f;
        [Range(1, 8)] public int solverIterations = 4;
        public float windScale = 1.0f;
        [Tooltip("FinishTape mode: break/snap the tape at the crossing particle when an athlete's torso intersects.")]
        public bool snappable = true;
        public float collisionRadius = 0.35f;
        public Color ribbonColor = new(0.95f, 0.22f, 0.22f, 1f);

        public bool Snapped { get; private set; }
        public int SnapColumn { get; private set; } = -1;
        public int ParticleCount => _pos != null ? _pos.Length : 0;

        Vector3[] _pos, _prev, _verts;
        bool[] _pinned;
        bool[] _brokenLinkX;
        int[] _tris;
        Vector2[] _uvs;
        Mesh _mesh;
        MeshFilter _mf;
        MeshRenderer _mr;
        float _dx, _dy;
        int _cols, _rows;

        void Awake()
        {
            InitializeGrid();
        }

        public void InitializeGrid()
        {
            _cols = Mathf.Max(3, segmentsX);
            _rows = Mathf.Max(2, segmentsY);
            int count = _cols * _rows;
            _pos = new Vector3[count];
            _prev = new Vector3[count];
            _pinned = new bool[count];
            _brokenLinkX = new bool[count];
            _verts = new Vector3[count];
            _uvs = new Vector2[count];

            _dx = length / (_cols - 1);
            _dy = height / (_rows - 1);
            Snapped = false;
            SnapColumn = -1;

            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                var local = mode == RibbonMode.FinishTape
                    ? new Vector3(0f, (y - (_rows - 1) * 0.5f) * _dy, (x - (_cols - 1) * 0.5f) * _dx)
                    : new Vector3(x * _dx, (y - (_rows - 1) * 0.5f) * _dy, 0f);
                var world = transform.TransformPoint(local);
                _pos[i] = _prev[i] = world;
                _pinned[i] = mode == RibbonMode.FinishTape ? (x == 0 || x == _cols - 1) : (x == 0);
                _uvs[i] = new Vector2((float)x / (_cols - 1), (float)y / (_rows - 1));
            }

            // Double-sided triangles so ribbon/flag reads from any BroadcastDirector camera angle
            int quadCount = (_cols - 1) * (_rows - 1);
            _tris = new int[quadCount * 12];
            int t = 0;
            for (int y = 0; y < _rows - 1; y++)
            for (int x = 0; x < _cols - 1; x++)
            {
                int a = y * _cols + x, b = a + 1, c = a + _cols, d = c + 1;
                _tris[t++] = a; _tris[t++] = c; _tris[t++] = b;
                _tris[t++] = b; _tris[t++] = c; _tris[t++] = d;
                _tris[t++] = a; _tris[t++] = b; _tris[t++] = c;
                _tris[t++] = b; _tris[t++] = d; _tris[t++] = c;
            }

            if (_mf == null && !TryGetComponent(out _mf)) _mf = gameObject.AddComponent<MeshFilter>();
            if (_mr == null && !TryGetComponent(out _mr))
            {
                _mr = gameObject.AddComponent<MeshRenderer>();
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
                if (shader != null && _mr.sharedMaterial == null)
                {
                    var mat = new Material(shader) { color = ribbonColor };
                    _mr.sharedMaterial = mat;
                }
            }
            if (_mesh == null) _mesh = new Mesh { name = "VerletClothRibbon" };
            _mesh.MarkDynamic();
            UpdateMesh();
            _mf.sharedMesh = _mesh;
        }

        public void ResetRibbon() => InitializeGrid();

        void LateUpdate()
        {
            if (_pos == null) InitializeGrid();
            float dt = Mathf.Clamp(Time.deltaTime, 0f, 1f / 30f);
            if (dt <= 0f) return;

            Vector3 wind = CurrentWindVector(Time.time);
            StepSimulation(dt, wind, AthleteTelemetry.All);
            UpdateMesh();
        }

        Vector3 CurrentWindVector(float time)
        {
            float baseSpeed = Weather.Active ? Mathf.Max(1.5f, Weather.WindMps) : 2.2f;
            float deg = Weather.Active ? Weather.WindFromDeg : 35f;
            float rad = deg * Mathf.Deg2Rad;
            // Gust oscillation via Perlin noise
            float gust = 0.65f + 0.7f * Mathf.PerlinNoise(time * 0.9f, transform.position.x * 0.1f);
            return new Vector3(-Mathf.Cos(rad), 0.08f * Mathf.Sin(time * 3.1f), -Mathf.Sin(rad)) * (baseSpeed * gust * windScale);
        }

        /// <summary>Deterministic Verlet integration + distance constraints + optional athlete torso sphere push/snap.</summary>
        public void StepSimulation(float dt, Vector3 windAccel, IReadOnlyList<AthleteTelemetry> athletes = null)
        {
            if (_pos == null) InitializeGrid();
            float dt2 = dt * dt;
            int count = _pos.Length;

            // 1. Verlet integration
            for (int i = 0; i < count; i++)
            {
                if (_pinned[i]) continue;
                Vector3 cur = _pos[i];
                Vector3 vel = (cur - _prev[i]) * damping;
                float flutter = Mathf.Sin(i * 0.7f + Time.time * 5.2f) * 0.35f;
                Vector3 accel = new Vector3(windAccel.x, gravity + windAccel.y + flutter, windAccel.z);
                _prev[i] = cur;
                _pos[i] = cur + vel + accel * dt2;
            }

            // 2. Kinematic collision against MuJoCo athlete pelvis/torso positions (read-only, zero PhysX)
            if (athletes != null && athletes.Count > 0)
            {
                float r2 = collisionRadius * collisionRadius;
                for (int a = 0; a < athletes.Count; a++)
                {
                    var ath = athletes[a];
                    if (ath == null || !ath.Ready) continue;
                    Vector3 center = ath.PelvisPosition + Vector3.up * 0.28f;
                    PushAndMaybeSnap(center, collisionRadius, r2);
                }
            }

            // 3. Distance constraints
            int iters = Application.platform == RuntimePlatform.WebGLPlayer ? Mathf.Min(2, solverIterations) : solverIterations;
            for (int it = 0; it < iters; it++)
            {
                for (int y = 0; y < _rows; y++)
                for (int x = 0; x < _cols; x++)
                {
                    int i = y * _cols + x;
                    if (x + 1 < _cols && !_brokenLinkX[i])
                        SolveLink(i, i + 1, _dx);
                    if (y + 1 < _rows)
                        SolveLink(i, i + _cols, _dy);
                }
            }
        }

        /// <summary>Resolves spherical torso push and snaps finish-line tape if crossed.</summary>
        public void PushAndMaybeSnap(Vector3 sphereCenter, float radius, float radiusSq)
        {
            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                if (_pinned[i]) continue;
                Vector3 delta = _pos[i] - sphereCenter;
                float d2 = delta.sqrMagnitude;
                if (d2 >= radiusSq || d2 < 1e-8f) continue;
                float d = Mathf.Sqrt(d2);
                _pos[i] = sphereCenter + delta * (radius / d);
                if (mode == RibbonMode.FinishTape && snappable && !Snapped && x > 0 && x < _cols - 1)
                {
                    Snapped = true;
                    SnapColumn = x;
                    for (int ry = 0; ry < _rows; ry++) _brokenLinkX[ry * _cols + x] = true;
                }
            }
        }

        void SolveLink(int a, int b, float restLen)
        {
            Vector3 diff = _pos[b] - _pos[a];
            float d = diff.magnitude;
            if (d < 1e-6f) return;
            float err = (d - restLen) / d;
            bool pa = _pinned[a], pb = _pinned[b];
            if (pa && pb) return;
            if (pa) _pos[b] -= diff * err;
            else if (pb) _pos[a] += diff * err;
            else
            {
                Vector3 corr = diff * (0.5f * err);
                _pos[a] += corr;
                _pos[b] -= corr;
            }
        }

        public Vector3 GetParticleWorldPosition(int index) => _pos[index];

        void UpdateMesh()
        {
            if (_mesh == null || _pos == null) return;
            for (int i = 0; i < _pos.Length; i++)
                _verts[i] = transform.InverseTransformPoint(_pos[i]);
            _mesh.vertices = _verts;
            if (_mesh.triangles == null || _mesh.triangles.Length != _tris.Length)
            {
                _mesh.uv = _uvs;
                _mesh.triangles = _tris;
            }
            _mesh.RecalculateNormals();
            _mesh.RecalculateBounds();
        }
    }
}
