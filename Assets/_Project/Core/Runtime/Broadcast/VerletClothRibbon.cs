using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PoOlympic
{
    /// <summary>
    /// PhysX-free Verlet soft-body cloth &amp; finish-line tape ribbon:
    ///   PhysXGuard explicitly forbids UnityEngine.Cloth and Colliders/Rigidbodies. This zero-PhysX Verlet solver
    ///   runs purely on the render layer with:
    ///     - Separate front/back vertices &amp; explicit smooth per-vertex normals (eliminates Z-fighting &amp; normal flicker)
    ///     - Fixed-timestep substeps (120 Hz) for jitter-free cloth drape at any frame rate or SimSpeed
    ///     - Structural + shear + 2-hop bend constraints + ground plane friction
    ///     - Vertical torso-capsule collision with velocity momentum transfer so runners physically push, wrap, and
    ///       stretch the soft-body finish tape before it snaps cleanly at peak bow/strain into two fluttering halves
    ///     - Dynamic triangle rebuild skipping broken columns (zero stretched triangles across the snap gap)
    /// Zero PhysX components, zero runtime Instantiate/Destroy, zero impact on MuJoCo parity.
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class VerletClothRibbon : MonoBehaviour
    {
        public enum RibbonMode { Flag, FinishTape }

        const float SubDt = 1f / 120f;
        const int MaxSubsteps = 4;

        public RibbonMode mode = RibbonMode.FinishTape;
        public MonoBehaviour board;
        public Transform postNorth;
        public Transform postSouth;

        [Min(3)] public int segmentsX = 28;
        [Min(2)] public int segmentsY = 3;
        public float length = 10.5f;
        public float height = 0.22f;
        public float gravity = -7.5f;
        [Range(0.90f, 0.999f)] public float damping = 0.992f;
        [Range(1, 12)] public int solverIterations = 8;
        public float windScale = 0.55f;
        [Tooltip("FinishTape mode: stretch and snap the tape when an athlete runs through it.")]
        public bool snappable = true;
        public float collisionRadius = 0.34f;
        [Tooltip("Forward bow distance (m) at which the soft-body tape cleanly snaps.")]
        public float snapBowMeters = 0.55f;
        [Tooltip("Horizontal link stretch ratio that triggers a clean snap.")]
        public float breakStrainRatio = 1.38f;
        [Tooltip("Floor height (m) so snapped soft-body tails drape onto the track without clipping through it.")]
        public float floorY = 0.03f;
        public Color ribbonColor = new(0.92f, 0.16f, 0.16f, 1f);

        public bool Snapped { get; private set; }
        public int SnapColumn { get; private set; } = -1;
        public int ParticleCount => _pos != null ? _pos.Length : 0;
        public int VertexCount => _verts != null ? _verts.Length : 0;
        public float MaxBowMeters { get; private set; }
        public Mesh RibbonMesh => _mesh;

        Vector3[] _pos, _prev, _verts, _normals;
        float[] _restX;
        bool[] _pinned;
        bool[] _brokenLinkX;
        int[] _tris;
        Vector2[] _uvs;
        Mesh _mesh;
        MeshFilter _mf;
        MeshRenderer _mr;
        Material _runtimeMat;
        float _dx, _dy, _accum, _simTime;
        int _cols, _rows, _lastHeat = -1;
        bool _trisDirty = true;
        bool _hasAligned;
        bool _athleteTouched;
        BoardPhase _lastPhase = BoardPhase.Ready;
        readonly Dictionary<AthleteTelemetry, Vector3> _prevAthPos = new();
        readonly List<int> _triBuf = new(512);

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");
        static readonly int MetallicId = Shader.PropertyToID("_Metallic");

        void Awake()
        {
            InitializeGrid();
        }

        void Start()
        {
            AlignToBoard();
        }

        /// <summary>Aligns the finish-line ribbon and optional stanchion posts to the active race board and resets it.</summary>
        public void AlignToBoard()
        {
            if (mode != RibbonMode.FinishTape) return;

            float finishX = transform.position.x;
            float yPos = transform.position.y;
            float centerZ = transform.position.z;
            float spanLength = length;
            bool foundBounds = false;

            if (board is TrackRaceEvent race && race.runners != null && race.runners.Count > 0)
            {
                var active = new List<PolicyRunner>(race.runners.Count);
                for (int i = 0; i < race.runners.Count; i++)
                {
                    var r = race.runners[i].runner;
                    if (r != null && r.gameObject.activeInHierarchy) active.Add(r);
                }
                if (active.Count == 0)
                {
                    for (int i = 0; i < race.runners.Count; i++)
                        if (race.runners[i].runner != null) active.Add(race.runners[i].runner);
                }
                if (active.Count > 0)
                {
                    float minY = float.MaxValue, maxY = float.MinValue, sumX = 0f;
                    for (int i = 0; i < active.Count; i++)
                    {
                        float oy = (float)active[i].laneOriginY;
                        if (oy < minY) minY = oy;
                        if (oy > maxY) maxY = oy;
                        sumX += (float)active[i].laneOriginX;
                    }
                    float startX = sumX / active.Count;
                    float sign = race.commandSpeed < 0f ? -1f : 1f;
                    finishX = startX + sign * race.EffectiveDistance;
                    centerZ = 0.5f * (minY + maxY);
                    spanLength = Mathf.Max(2.5f, (maxY - minY) + 1.8f);
                    yPos = race.mode == TrackRaceEvent.Mode.AllFours ? 0.45f : 1.05f;
                    foundBounds = true;
                }
            }
            else if (board is SlalomEvent slalom && slalom.racers != null && slalom.racers.Count > 0)
            {
                var active = new List<PolicyRunner>(slalom.racers.Count);
                for (int i = 0; i < slalom.racers.Count; i++)
                {
                    var r = slalom.racers[i].runner;
                    if (r != null && r.gameObject.activeInHierarchy) active.Add(r);
                }
                if (active.Count == 0)
                {
                    for (int i = 0; i < slalom.racers.Count; i++)
                        if (slalom.racers[i].runner != null) active.Add(slalom.racers[i].runner);
                }
                if (active.Count > 0)
                {
                    float minY = float.MaxValue, maxY = float.MinValue, sumX = 0f;
                    for (int i = 0; i < active.Count; i++)
                    {
                        float oy = (float)active[i].laneOriginY;
                        if (oy < minY) minY = oy;
                        if (oy > maxY) maxY = oy;
                        sumX += (float)active[i].laneOriginX;
                    }
                    float startX = sumX / active.Count;
                    finishX = startX + slalom.distance;
                    centerZ = 0.5f * (minY + maxY);
                    spanLength = Mathf.Max(2.5f, (maxY - minY) + 1.8f);
                    yPos = 1.05f;
                    foundBounds = true;
                }
            }

            if (foundBounds)
            {
                transform.SetPositionAndRotation(new Vector3(finishX, yPos, centerZ), Quaternion.identity);
                length = spanLength;
            }

            PositionPosts();
            _prevAthPos.Clear();
            _hasAligned = true;
            InitializeGrid();
        }

        void PositionPosts()
        {
            float half = length * 0.5f;
            float topY = transform.position.y + 0.25f;
            float postHalfH = Mathf.Max(0.35f, topY * 0.5f);
            float localCenterY = postHalfH - transform.position.y;
            if (postNorth != null)
            {
                postNorth.localPosition = new Vector3(0f, localCenterY, half);
                postNorth.localRotation = Quaternion.identity;
                postNorth.localScale = new Vector3(0.07f, postHalfH, 0.07f);
            }
            if (postSouth != null)
            {
                postSouth.localPosition = new Vector3(0f, localCenterY, -half);
                postSouth.localRotation = Quaternion.identity;
                postSouth.localScale = new Vector3(0.07f, postHalfH, 0.07f);
            }
        }

        public void InitializeGrid()
        {
            _cols = Mathf.Max(3, segmentsX);
            _rows = Mathf.Max(2, segmentsY);
            int count = _cols * _rows;
            _pos = new Vector3[count];
            _prev = new Vector3[count];
            _restX = new float[count];
            _pinned = new bool[count];
            _brokenLinkX = new bool[count];
            _verts = new Vector3[count * 2];
            _normals = new Vector3[count * 2];
            _uvs = new Vector2[count * 2];

            _dx = length / (_cols - 1);
            _dy = height / (_rows - 1);
            Snapped = false;
            SnapColumn = -1;
            MaxBowMeters = 0f;
            _accum = 0f;
            _simTime = 0f;
            _athleteTouched = false;
            _trisDirty = true;

            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                var local = mode == RibbonMode.FinishTape
                    ? new Vector3(0f, (y - (_rows - 1) * 0.5f) * _dy, (x - (_cols - 1) * 0.5f) * _dx)
                    : new Vector3(x * _dx, (y - (_rows - 1) * 0.5f) * _dy, 0f);
                var world = transform.TransformPoint(local);
                _pos[i] = _prev[i] = world;
                _restX[i] = world.x;
                _pinned[i] = mode == RibbonMode.FinishTape ? (x == 0 || x == _cols - 1) : (x == 0);
                var uv = new Vector2((float)x / (_cols - 1), (float)y / (_rows - 1));
                _uvs[i] = uv;
                _uvs[count + i] = uv;
            }

            if (_mf == null && !TryGetComponent(out _mf)) _mf = gameObject.AddComponent<MeshFilter>();
            if (_mr == null && !TryGetComponent(out _mr)) _mr = gameObject.AddComponent<MeshRenderer>();
            if (_mr.sharedMaterial == null)
            {
                var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    _runtimeMat = new Material(shader) { name = "PoFinishRibbon_Runtime" };
                    _runtimeMat.color = ribbonColor;
                    if (_runtimeMat.HasProperty(BaseColorId)) _runtimeMat.SetColor(BaseColorId, ribbonColor);
                    if (_runtimeMat.HasProperty(SmoothnessId)) _runtimeMat.SetFloat(SmoothnessId, 0.25f);
                    if (_runtimeMat.HasProperty(MetallicId)) _runtimeMat.SetFloat(MetallicId, 0.0f);
                    _mr.sharedMaterial = _runtimeMat;
                }
            }
            // Prevent thin cloth self-shadow acne flicker
            _mr.shadowCastingMode = ShadowCastingMode.Off;
            _mr.receiveShadows = false;

            if (_mesh == null) _mesh = new Mesh { name = "VerletClothRibbon" };
            _mesh.MarkDynamic();
            UpdateMesh();
            _mf.sharedMesh = _mesh;
        }

        void LateUpdate()
        {
            if (_pos == null) InitializeGrid();

            if (mode == RibbonMode.FinishTape && board is IBroadcastBoard bb)
            {
                var phase = bb.BoardState;
                if (!_hasAligned || (phase == BoardPhase.Ready && (_lastPhase != BoardPhase.Ready || bb.Heat != _lastHeat)))
                {
                    AlignToBoard();
                    _lastHeat = bb.Heat;
                }
                _lastPhase = phase;
            }

            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.05f);
            if (dt <= 0f) return;

            _accum += dt;
            int steps = 0;
            Vector3 wind = CurrentWindVector(_simTime);
            var athletes = AthleteTelemetry.All;
            while (_accum >= SubDt && steps < MaxSubsteps)
            {
                StepSimulation(SubDt, wind, athletes);
                _accum -= SubDt;
                steps++;
            }
            // Cap residual accumulator so pauses or slow frames never spiral
            if (_accum > SubDt * 2f) _accum = 0f;

            // If a frame was slightly faster than 120 Hz and no substep ran, still keep mesh in sync if dirty
            if (steps > 0 || _trisDirty)
                UpdateMesh();
        }

        Vector3 CurrentWindVector(float time)
        {
            float baseSpeed = 1.6f;
            float rad = 28f * Mathf.Deg2Rad;
            float gust = 0.72f + 0.50f * Mathf.PerlinNoise(time * 0.75f, transform.position.x * 0.1f);
            return new Vector3(-Mathf.Cos(rad), 0.04f * Mathf.Sin(time * 2.1f), -Mathf.Sin(rad)) * (baseSpeed * gust * windScale);
        }

        /// <summary>Deterministic Verlet soft-body step: structural + shear + bend constraints, floor clamp, and torso capsule wrap/snap.</summary>
        public void StepSimulation(float dt, Vector3 windAccel, IReadOnlyList<AthleteTelemetry> athletes = null)
        {
            if (_pos == null) InitializeGrid();
            if (dt <= 0f) return;
            _simTime += dt;
            float dt2 = dt * dt;
            float invDt = 1f / dt;
            float effGrav = mode == RibbonMode.FinishTape && !Snapped ? gravity * 0.10f : gravity;
            Vector3 effWind = mode == RibbonMode.FinishTape && !Snapped ? windAccel * 0.15f : windAccel;

            // 1. Verlet integration with smooth, column-coherent breeze wave (no per-vertex tearing flicker)
            for (int y = 0; y < _rows; y++)
            {
                for (int x = 0; x < _cols; x++)
                {
                    int i = y * _cols + x;
                    if (_pinned[i]) continue;
                    Vector3 cur = _pos[i];
                    Vector3 vel = (cur - _prev[i]) * damping;
                    float wave = Mathf.Sin(x * 0.35f - _simTime * 2.2f) * (mode == RibbonMode.FinishTape && !Snapped ? 0.06f : 0.25f);
                    Vector3 accel = new Vector3(effWind.x + wave * windScale, effGrav + effWind.y, effWind.z);
                    _prev[i] = cur;
                    _pos[i] = cur + vel + accel * dt2;
                }
            }

            // 2. Soft-body collision against active athletes' torso capsules (with momentum transfer & elastic wrap before snap)
            int bestCol = -1;
            float bestBow = 0f;
            if (athletes != null && athletes.Count > 0)
            {
                float r = Mathf.Max(0.10f, collisionRadius);
                float r2 = r * r;
                for (int a = 0; a < athletes.Count; a++)
                {
                    var ath = athletes[a];
                    if (ath == null || !ath.Ready || !ath.gameObject.activeInHierarchy) continue;
                    Vector3 pelvis = ath.PelvisPosition;
                    Vector3 athVel = Vector3.zero;
                    if (_prevAthPos.TryGetValue(ath, out var prevP))
                        athVel = Vector3.ClampMagnitude((pelvis - prevP) * invDt, 10f);
                    _prevAthPos[ath] = pelvis;

                    bool isCrawler = ath.Runner != null && ath.Runner.crawlSteering;
                    Vector3 p0 = pelvis - Vector3.up * 0.10f;
                    Vector3 p1 = pelvis + Vector3.up * (isCrawler ? 0.24f : 0.62f);

                    CollideCapsule(p0, p1, r, r2, athVel, dt, ref bestCol, ref bestBow);
                }
            }

            // 3. Structural (horizontal + vertical) + shear (diagonal) + 2-hop bending constraints
            int iters = Application.platform == RuntimePlatform.WebGLPlayer ? Mathf.Min(4, solverIterations) : solverIterations;
            float diagLen = Mathf.Sqrt(_dx * _dx + _dy * _dy);
            float bendLenX = _dx * 2f;
            float maxStrain = 0f;
            int maxStrainCol = -1;

            for (int it = 0; it < iters; it++)
            {
                // Structural
                for (int y = 0; y < _rows; y++)
                for (int x = 0; x < _cols; x++)
                {
                    int i = y * _cols + x;
                    if (x + 1 < _cols && !_brokenLinkX[i])
                    {
                        float strain = SolveLink(i, i + 1, _dx, 1.0f);
                        if (it == 0 && x > 0 && x < _cols - 1 && strain > maxStrain)
                        {
                            maxStrain = strain;
                            maxStrainCol = x;
                        }
                    }
                    if (y + 1 < _rows)
                        SolveLink(i, i + _cols, _dy, 1.0f);
                }

                // Shear (diagonals) — keeps the ribbon from skewing flat or inverting
                for (int y = 0; y < _rows - 1; y++)
                for (int x = 0; x < _cols - 1; x++)
                {
                    int a = y * _cols + x;
                    if (_brokenLinkX[a] || _brokenLinkX[a + _cols]) continue;
                    SolveLink(a, a + _cols + 1, diagLen, 0.55f);
                    SolveLink(a + 1, a + _cols, diagLen, 0.55f);
                }

                // 2-hop horizontal bending — smooth soft-body curvature around runner chests
                for (int y = 0; y < _rows; y++)
                for (int x = 0; x < _cols - 2; x++)
                {
                    int i = y * _cols + x;
                    if (_brokenLinkX[i] || _brokenLinkX[i + 1]) continue;
                    SolveLink(i, i + 2, bendLenX, 0.28f);
                }

                // Floor plane constraint & gentle sliding friction
                for (int i = 0; i < _pos.Length; i++)
                {
                    if (_pinned[i]) continue;
                    if (_pos[i].y < floorY)
                    {
                        _pos[i].y = floorY;
                        Vector3 d = _pos[i] - _prev[i];
                        _prev[i].x = _pos[i].x - d.x * 0.88f;
                        _prev[i].z = _pos[i].z - d.z * 0.88f;
                        _prev[i].y = floorY;
                    }
                }
            }

            // Track maximum forward bow for diagnostics & clean snap trigger
            for (int i = 0; i < _pos.Length; i++)
            {
                if (_pinned[i]) continue;
                float bow = Mathf.Abs(_pos[i].x - _restX[i]);
                if (bow > bestBow)
                {
                    bestBow = bow;
                    bestCol = i % _cols;
                }
            }
            if (bestBow > MaxBowMeters) MaxBowMeters = bestBow;

            if (mode == RibbonMode.FinishTape && snappable && !Snapped && _athleteTouched)
            {
                bool strainSnap = maxStrain >= breakStrainRatio && maxStrainCol > 0 && maxStrainCol < _cols - 1;
                bool bowSnap = bestBow >= snapBowMeters && bestCol > 0 && bestCol < _cols - 1;
                if (strainSnap || bowSnap)
                {
                    int snapX = strainSnap ? maxStrainCol : bestCol;
                    SnapAtColumn(snapX);
                }
            }
        }

        void CollideCapsule(Vector3 p0, Vector3 p1, float radius, float radiusSq, Vector3 bodyVel, float dt,
                            ref int bestCol, ref float bestBow)
        {
            Vector3 seg = p1 - p0;
            float segLenSq = seg.sqrMagnitude;
            Vector3 kick = bodyVel * (dt * 0.35f);
            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                if (_pinned[i]) continue;
                Vector3 p = _pos[i];
                float t = segLenSq > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - p0, seg) / segLenSq) : 0f;
                Vector3 closest = p0 + seg * t;
                Vector3 delta = p - closest;
                float d2 = delta.sqrMagnitude;
                if (d2 >= radiusSq || d2 < 1e-8f) continue;
                float d = Mathf.Sqrt(d2);
                Vector3 pushed = closest + delta * (radius / d);
                _pos[i] = pushed;
                _prev[i] -= kick;
                _athleteTouched = true;

                float bow = Mathf.Abs(pushed.x - _restX[i]);
                if (bow > bestBow)
                {
                    bestBow = bow;
                    bestCol = x;
                }
            }
        }

        /// <summary>Direct sphere push + immediate snap (kept for deterministic unit tests and single-hit triggers).</summary>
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
                    SnapAtColumn(x);
            }
        }

        void SnapAtColumn(int snapX)
        {
            if (Snapped) return;
            snapX = Mathf.Clamp(snapX, 1, _cols - 2);
            Snapped = true;
            SnapColumn = snapX;
            for (int ry = 0; ry < _rows; ry++)
                _brokenLinkX[ry * _cols + snapX] = true;
            _trisDirty = true;
        }

        float SolveLink(int a, int b, float restLen, float stiffness)
        {
            Vector3 diff = _pos[b] - _pos[a];
            float d = diff.magnitude;
            if (d < 1e-6f) return 1f;
            float err = (d - restLen) / d * stiffness;
            bool pa = _pinned[a], pb = _pinned[b];
            if (pa && pb) return d / Mathf.Max(1e-5f, restLen);
            if (pa) _pos[b] -= diff * err;
            else if (pb) _pos[a] += diff * err;
            else
            {
                Vector3 corr = diff * (0.5f * err);
                _pos[a] += corr;
                _pos[b] -= corr;
            }
            return d / Mathf.Max(1e-5f, restLen);
        }

        public Vector3 GetParticleWorldPosition(int index) => _pos[index];

        void RebuildTriangles()
        {
            int count = _cols * _rows;
            _triBuf.Clear();
            for (int y = 0; y < _rows - 1; y++)
            for (int x = 0; x < _cols - 1; x++)
            {
                int a = y * _cols + x;
                if (_brokenLinkX[a] || _brokenLinkX[a + _cols]) continue;
                int b = a + 1, c = a + _cols, d = c + 1;
                // Front face (vertices 0..count-1)
                _triBuf.Add(a); _triBuf.Add(c); _triBuf.Add(b);
                _triBuf.Add(b); _triBuf.Add(c); _triBuf.Add(d);
                // Back face (separate vertices count..2*count-1 so normals never fight or flicker)
                int ba = count + a, bb = count + b, bc = count + c, bd = count + d;
                _triBuf.Add(ba); _triBuf.Add(bb); _triBuf.Add(bc);
                _triBuf.Add(bb); _triBuf.Add(bd); _triBuf.Add(bc);
            }
            _tris = _triBuf.ToArray();
            _trisDirty = false;
        }

        void UpdateMesh()
        {
            if (_mesh == null || _pos == null) return;
            int count = _cols * _rows;

            for (int i = 0; i < count; i++)
            {
                Vector3 lv = transform.InverseTransformPoint(_pos[i]);
                _verts[i] = lv;
                _verts[count + i] = lv;
            }

            Vector3 fallbackNormal = mode == RibbonMode.FinishTape ? Vector3.right : Vector3.back;
            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _cols; x++)
            {
                int i = y * _cols + x;
                bool canL = x > 0 && !_brokenLinkX[i - 1];
                bool canR = x + 1 < _cols && !_brokenLinkX[i];
                Vector3 dX = (canL && canR) ? (_verts[i + 1] - _verts[i - 1])
                           : canR ? (_verts[i + 1] - _verts[i])
                           : canL ? (_verts[i] - _verts[i - 1])
                           : Vector3.zero;
                Vector3 dY = (y > 0 && y + 1 < _rows) ? (_verts[i + _cols] - _verts[i - _cols])
                           : (y + 1 < _rows) ? (_verts[i + _cols] - _verts[i])
                           : (y > 0) ? (_verts[i] - _verts[i - _cols])
                           : Vector3.zero;
                Vector3 n = Vector3.Cross(dY, dX);
                if (n.sqrMagnitude < 1e-8f) n = fallbackNormal;
                else n.Normalize();
                _normals[i] = n;
                _normals[count + i] = -n;
            }

            if (_trisDirty)
            {
                // Clear old triangles before shrinking vertex index refs cleanly
                RebuildTriangles();
                _mesh.vertices = _verts;
                _mesh.uv = _uvs;
                _mesh.triangles = _tris;
            }
            else
            {
                _mesh.vertices = _verts;
            }
            _mesh.normals = _normals;
            _mesh.RecalculateBounds();
        }
    }
}
