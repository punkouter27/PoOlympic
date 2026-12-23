using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Tiredness you can see (AthleteTelemetry.Fatigue, display only): the athlete's mesh flushes and picks up a
    /// sweat sheen as the fatigue fills, through a MaterialPropertyBlock (no material is instantiated or written).
    /// A rested athlete carries no block, so its renderers keep batching. Added per athlete by the FX upgrade.
    /// </summary>
    [RequireComponent(typeof(AthleteTelemetry))]
    public class FatigueLook : MonoBehaviour
    {
        public Renderer[] skins;
        [Tooltip("Colour the base colour is multiplied towards at full fatigue (epidermal subsurface flush).")]
        public Color flush = new(1f, 0.8f, 0.76f, 1f);
        [Tooltip("Feature 2: high-load joint strain thermal tint when actuators approach torque/speed limits.")]
        public Color strainFlush = new(1f, 0.62f, 0.45f, 1f);
        [Range(0f, 1f)] public float sheen = 0.35f;
        [Tooltip("Fatigue below this shows nothing.")]
        public float from = 0.25f;
        [Tooltip("Dusty scuff tint mixed onto limbs after BodySlam impacts (GFX realism #9).")]
        public Color dirtTint = new(0.62f, 0.44f, 0.34f, 1f);
        [Tooltip("Enable lightweight grounded contact-shadow quad under the pelvis (zero PhysX, GFX realism #1).")]
        public bool enableContactShadow = true;

        // glTFast materials (the athletes) and URP Lit name the same things differently: set whichever exists
        static readonly int[] ColorIds = { Shader.PropertyToID("baseColorFactor"), Shader.PropertyToID("_BaseColor") };
        static readonly int Roughness = Shader.PropertyToID("roughnessFactor"), Smoothness = Shader.PropertyToID("_Smoothness");
        static readonly int ContactOpacityId = Shader.PropertyToID("_Opacity");

        AthleteTelemetry _telemetry;
        MaterialPropertyBlock _block;
        MaterialPropertyBlock _shadowMpb;
        Transform _contactShadow;
        MeshRenderer _contactRenderer;
        float _shown, _strainShown, _dirt, _dirtShown;

        /// <summary>0..1 as shown (tests).</summary>
        public float Shown => _shown;
        /// <summary>0..1 accumulated fall dust/scuffs (tests).</summary>
        public float Dirt => _dirt;
        public void ResetDirt() => _dirt = _dirtShown = 0f;

        void Awake()
        {
            _telemetry = GetComponent<AthleteTelemetry>();
            _block = new MaterialPropertyBlock();
            _shadowMpb = new MaterialPropertyBlock();
        }

        void OnEnable()
        {
            AthleteTelemetry.Impact += OnImpact;
            if (Application.isPlaying && enableContactShadow) EnsureContactShadow();
            if (Application.isPlaying && GetComponent<FaceExpressionController>() == null)
                gameObject.AddComponent<FaceExpressionController>();
            if (Application.isPlaying && GetComponent<VictoryDanceController>() == null)
                gameObject.AddComponent<VictoryDanceController>();
        }

        void OnDisable() => AthleteTelemetry.Impact -= OnImpact;

        void OnImpact(ImpactEvent e)
        {
            if (e.runner == null || _telemetry == null || e.runner != _telemetry.Runner) return;
            if (e.kind == ImpactEvent.Kind.BodySlam)
                _dirt = Mathf.Clamp01(_dirt + Mathf.Lerp(0.18f, 0.42f, Mathf.Clamp01(e.weightRatio / 4f)));
            else if (e.kind == ImpactEvent.Kind.FootStrike && e.speedMps > 3.0f)
                _dirt = Mathf.Clamp01(_dirt + 0.01f);
        }

        void EnsureContactShadow()
        {
            if (_contactShadow != null) return;
            var shader = Shader.Find("PoOlympic/URP/ContactShadow");
            if (shader == null) return;
            var q = new GameObject("ContactShadowBlob");
            var mf = q.AddComponent<MeshFilter>();
            mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            q.transform.SetParent(transform, false);
            q.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            q.transform.localScale = new Vector3(0.85f, 0.85f, 1f);
            _contactRenderer = q.AddComponent<MeshRenderer>();
            _contactRenderer.sharedMaterial = new Material(shader) { name = "ContactShadow_Runtime" };
            _contactRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _contactShadow = q.transform;
        }

        void UpdateContactShadow()
        {
            if (_contactShadow == null || _telemetry == null || !_telemetry.Ready) return;
            var p = _telemetry.PelvisPosition;
            float groundY = Mathf.Max(0f, p.y - 0.88f);
            _contactShadow.position = new Vector3(p.x, groundY + 0.012f, p.z);
            float heightGap = Mathf.Clamp01((p.y - 0.85f) / 0.8f);
            float s = Mathf.Lerp(0.85f, 1.35f, heightGap);
            _contactShadow.localScale = new Vector3(s, s, 1f);
            _shadowMpb.Clear();
            _shadowMpb.SetFloat(ContactOpacityId, Mathf.Lerp(0.46f, 0.10f, heightGap));
            _contactRenderer.SetPropertyBlock(_shadowMpb);
        }

        void LateUpdate()
        {
            UpdateContactShadow();
            float f = Mathf.InverseLerp(from, 1f, _telemetry.Fatigue);
            float th = GameSettings.ColliderView ? _telemetry.ThermalLoad : Mathf.InverseLerp(0.82f, 1f, _telemetry.StressMax) * 0.5f;
            bool dirty = Mathf.Abs(f - _shown) >= 0.02f || Mathf.Abs(th - _strainShown) >= 0.03f || Mathf.Abs(_dirt - _dirtShown) >= 0.02f;
            if (!dirty && (f > 0f || th > 0f || _dirt > 0f || (_shown == 0f && _strainShown == 0f && _dirtShown == 0f))) return;
            _shown = f;
            _strainShown = th;
            _dirtShown = _dirt;
            if (skins == null) return;
            var tint = Color.Lerp(Color.Lerp(Color.Lerp(Color.white, flush, f), strainFlush, th * 0.65f), dirtTint, _dirt * 0.45f);
            float wet = Mathf.Clamp01(f + th * 0.35f - _dirt * 0.4f);
            foreach (var r in skins)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if ((f <= 0f && th <= 0f && _dirt <= 0f) || m == null) { r.SetPropertyBlock(null, i); continue; }
                    _block.Clear();
                    foreach (int id in ColorIds)
                        if (m.HasProperty(id)) _block.SetColor(id, m.GetColor(id) * tint);
                    if (m.HasProperty(Roughness)) _block.SetFloat(Roughness, Mathf.Clamp01(m.GetFloat(Roughness) * (1f - sheen * wet) + _dirt * 0.22f));
                    if (m.HasProperty(Smoothness)) _block.SetFloat(Smoothness, Mathf.Clamp01(Mathf.Lerp(m.GetFloat(Smoothness), 1f, sheen * wet) - _dirt * 0.25f));
                    r.SetPropertyBlock(_block, i);
                }
            }
        }
    }
}
