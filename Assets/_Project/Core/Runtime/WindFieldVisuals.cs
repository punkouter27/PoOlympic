using System;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #6 (GPU-Instanced Aerodynamic Wind Ribbons &amp; Rain Field):
    ///   Visualizes invisible forces acting on MuJoCo athletes — real-world wind/rain from <see cref="Weather"/> and
    ///   gust bursts from <see cref="GustGauntletEvent"/> — as batched GPU-instanced streaks around the active broadcast
    ///   focus so spectators immediately see why athletes lean or stagger.
    /// Zero allocations per frame, 100% WebGL + Android + Desktop compatible, zero PhysX.
    /// </summary>
    [DefaultExecutionOrder(168)]
    public sealed class WindFieldVisuals : MonoBehaviour
    {
        public BroadcastDirector director;
        public Material streakMaterial;
        public Mesh streakMesh;
        [Range(16, 256)] public int windCount = 96;
        [Range(16, 256)] public int rainCount = 128;
        public float volumeRadius = 18f;
        public float volumeHeight = 9f;
        public Color windColor = new(0.82f, 0.92f, 1f, 0.28f);
        public Color rainColor = new(0.70f, 0.82f, 0.95f, 0.35f);

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public int RenderedStreaks { get; private set; }
        public float ExternalGustBoost { get; set; }

        Vector3[] _windPos, _rainPos;
        float[] _windPhase;
        Matrix4x4[] _matrices;
        Vector4[] _colors;
        MaterialPropertyBlock _mpb;

        void Awake()
        {
            if (director == null) director = FindAnyObjectByType<BroadcastDirector>();
            EnsureResources();
            InitParticles();
        }

        void EnsureResources()
        {
            if (streakMesh == null)
                streakMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            if (streakMaterial == null)
            {
                var shader = Shader.Find("PoOlympic/Xray") ?? Shader.Find("Universal Render Pipeline/Unlit");
                if (shader != null)
                {
                    streakMaterial = new Material(shader) { enableInstancing = true };
                    streakMaterial.SetColor(BaseColorId, windColor);
                }
            }
            _mpb ??= new MaterialPropertyBlock();
        }

        void InitParticles()
        {
            var rng = new System.Random(2026);
            int max = Mathf.Max(windCount, rainCount);
            _windPos = new Vector3[windCount];
            _windPhase = new float[windCount];
            _rainPos = new Vector3[rainCount];
            _matrices = new Matrix4x4[max];
            _colors = new Vector4[max];

            for (int i = 0; i < windCount; i++)
            {
                _windPos[i] = RandomOffset(rng);
                _windPhase[i] = (float)(rng.NextDouble() * Math.PI * 2.0);
            }
            for (int i = 0; i < rainCount; i++)
                _rainPos[i] = RandomOffset(rng);
        }

        Vector3 RandomOffset(System.Random rng) => new(
            ((float)rng.NextDouble() * 2f - 1f) * volumeRadius,
            0.3f + (float)rng.NextDouble() * volumeHeight,
            ((float)rng.NextDouble() * 2f - 1f) * volumeRadius);

        void LateUpdate()
        {
            RenderedStreaks = 0;
            if (streakMesh == null || streakMaterial == null || _windPos == null) return;
            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.05f);
            Vector3 center = director != null && director.focusProxy != null ? director.focusProxy.position : Vector3.zero;
            ExternalGustBoost = Mathf.MoveTowards(ExternalGustBoost, 0f, dt * 6f);

            float windSpeed = (Weather.Active ? Weather.WindMps : 0f) + ExternalGustBoost;
            if (windSpeed > 1.2f)
            {
                float rad = (Weather.Active ? Weather.WindFromDeg : 90f) * Mathf.Deg2Rad;
                Vector3 dir = new Vector3(-Mathf.Cos(rad), 0f, -Mathf.Sin(rad)).normalized;
                Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
                float alpha = Mathf.Clamp01((windSpeed - 1.2f) / 10f) * windColor.a;
                float streakLen = Mathf.Lerp(0.8f, 3.2f, Mathf.Clamp01(windSpeed / 12f));
                int count = Application.platform == RuntimePlatform.WebGLPlayer ? windCount / 2 : windCount;

                for (int i = 0; i < count; i++)
                {
                    _windPos[i] += dir * (windSpeed * 1.4f * dt);
                    _windPos[i].y += Mathf.Sin(Time.time * 4f + _windPhase[i]) * 0.3f * dt;
                    Wrap(ref _windPos[i]);
                    Vector3 world = center + _windPos[i];
                    _matrices[i] = Matrix4x4.TRS(world, rot, new Vector3(0.025f, 0.025f, streakLen));
                    _colors[i] = new Vector4(windColor.r, windColor.g, windColor.b, alpha);
                }
                SubmitBatch(count);
            }

            if (Weather.Active && Weather.Wet)
            {
                Vector3 fall = new Vector3(-1.5f, -16f, -0.8f);
                Quaternion rot = Quaternion.LookRotation(fall.normalized, Vector3.up);
                int count = Application.platform == RuntimePlatform.WebGLPlayer ? rainCount / 2 : rainCount;
                for (int i = 0; i < count; i++)
                {
                    _rainPos[i] += fall * dt;
                    Wrap(ref _rainPos[i]);
                    Vector3 world = center + _rainPos[i];
                    _matrices[i] = Matrix4x4.TRS(world, rot, new Vector3(0.012f, 0.012f, 0.75f));
                    _colors[i] = new Vector4(rainColor.r, rainColor.g, rainColor.b, rainColor.a);
                }
                SubmitBatch(count);
            }
        }

        void Wrap(ref Vector3 p)
        {
            if (p.x > volumeRadius) p.x -= volumeRadius * 2f;
            else if (p.x < -volumeRadius) p.x += volumeRadius * 2f;
            if (p.z > volumeRadius) p.z -= volumeRadius * 2f;
            else if (p.z < -volumeRadius) p.z += volumeRadius * 2f;
            if (p.y < 0.1f) p.y += volumeHeight;
            else if (p.y > volumeHeight + 0.3f) p.y -= volumeHeight;
        }

        void SubmitBatch(int count)
        {
            if (count <= 0) return;
            _mpb.Clear();
            _mpb.SetVectorArray(BaseColorId, _colors);
            if (SystemInfo.supportsInstancing && streakMaterial.enableInstancing)
            {
                Graphics.DrawMeshInstanced(streakMesh, 0, streakMaterial, _matrices, count, _mpb,
                    UnityEngine.Rendering.ShadowCastingMode.Off, false, 0, null,
                    UnityEngine.Rendering.LightProbeUsage.Off);
            }
            RenderedStreaks += count;
        }
    }
}
