using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    public enum FaceMood { Neutral, Happy, Sad, Angry, Hurt, Celebrate }

    [Serializable]
    public sealed class FaceMoodPreset
    {
        public string mood = "Neutral";
        public float smile;
        public float brow;
        public float eyeOpen = 1f;
        public float mouthOpen;
    }

    [Serializable]
    public sealed class AthleteFaceScale
    {
        public string athleteId = "";
        public float amplitude = 1f;
    }

    [Serializable]
    public sealed class FaceExpressionPresetSet
    {
        public FaceMoodPreset[] moods = Array.Empty<FaceMoodPreset>();
        public AthleteFaceScale[] athleteScales = Array.Empty<AthleteFaceScale>();
    }

    /// <summary>
    /// Live facial expression controller driving real 3D ARKit/FACS blendshapes across all SkinnedMeshRenderers on the
    /// athlete (e.g., Matt.glb's body + hair meshes), falling back to a Head-mounted SDF overlay quad only when a rig
    /// has zero blendshapes (or when <see cref="forceOverlay"/> is enabled for comparison in FacialExpressionLab).
    /// Mood targets and per-athlete amplitude load from Resources/FaceExpressionPresets.json. Strictly zero PhysX.
    /// </summary>
    [DefaultExecutionOrder(160)]
    public class FaceExpressionController : MonoBehaviour
    {
        public static bool UsesPhysX => false;

        static FaceExpressionPresetSet s_presets;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_presets = null;

        public static FaceExpressionPresetSet Presets
        {
            get
            {
                if (s_presets == null) ReloadPresets();
                return s_presets;
            }
        }

        public static void ReloadPresets()
        {
            var asset = Resources.Load<TextAsset>("FaceExpressionPresets");
            if (asset != null && !string.IsNullOrWhiteSpace(asset.text))
            {
                try
                {
                    var loaded = JsonUtility.FromJson<FaceExpressionPresetSet>(asset.text);
                    if (loaded != null && loaded.moods != null && loaded.moods.Length > 0)
                    {
                        loaded.athleteScales ??= Array.Empty<AthleteFaceScale>();
                        s_presets = loaded;
                        return;
                    }
                }
                catch { /* fall back to defaults */ }
            }
            s_presets = BuildDefaultPresets();
        }

        public static FaceExpressionPresetSet BuildDefaultPresets() => new()
        {
            moods = new[]
            {
                new FaceMoodPreset { mood = nameof(FaceMood.Neutral),   smile =  0.00f, brow =  0.00f, eyeOpen = 1.00f, mouthOpen = 0.00f },
                new FaceMoodPreset { mood = nameof(FaceMood.Happy),     smile =  0.85f, brow =  0.30f, eyeOpen = 0.94f, mouthOpen = 0.28f },
                new FaceMoodPreset { mood = nameof(FaceMood.Sad),       smile = -0.95f, brow =  0.95f, eyeOpen = 0.62f, mouthOpen = 0.12f },
                new FaceMoodPreset { mood = nameof(FaceMood.Angry),     smile = -0.55f, brow = -1.00f, eyeOpen = 0.78f, mouthOpen = 0.38f },
                new FaceMoodPreset { mood = nameof(FaceMood.Hurt),      smile = -0.82f, brow =  0.80f, eyeOpen = 0.20f, mouthOpen = 0.85f },
                new FaceMoodPreset { mood = nameof(FaceMood.Celebrate), smile =  1.00f, brow =  0.65f, eyeOpen = 1.00f, mouthOpen = 0.72f },
            },
            athleteScales = new[]
            {
                new AthleteFaceScale { athleteId = "MATT",    amplitude = 1.00f },
                new AthleteFaceScale { athleteId = "ZOMBIE",  amplitude = 1.00f },
                new AthleteFaceScale { athleteId = "GRANDMA", amplitude = 1.00f },
                new AthleteFaceScale { athleteId = "KIM",     amplitude = 1.00f },
                new AthleteFaceScale { athleteId = "TONG",    amplitude = 0.90f },
                new AthleteFaceScale { athleteId = "GRANDPA", amplitude = 0.95f },
            },
        };

        public static void DefaultTargetsFor(FaceMood mood, out float smile, out float brow, out float eye, out float mouth)
        {
            switch (mood)
            {
                case FaceMood.Happy:     smile = 0.85f; brow = 0.30f; eye = 0.94f; mouth = 0.28f; break;
                case FaceMood.Celebrate: smile = 1.00f; brow = 0.65f; eye = 1.00f; mouth = 0.72f; break;
                case FaceMood.Sad:       smile = -0.95f; brow = 0.95f; eye = 0.62f; mouth = 0.12f; break;
                case FaceMood.Angry:     smile = -0.55f; brow = -1.00f; eye = 0.78f; mouth = 0.38f; break;
                case FaceMood.Hurt:      smile = -0.82f; brow = 0.80f; eye = 0.20f; mouth = 0.85f; break;
                default:                 smile = 0.00f; brow = 0.00f; eye = 1.00f; mouth = 0.00f; break;
            }
        }

        public static void GetTargetsFor(FaceMood mood, out float smile, out float brow, out float eye, out float mouth)
        {
            string name = mood.ToString();
            var list = Presets.moods;
            if (list != null)
            {
                for (int i = 0; i < list.Length; i++)
                {
                    var p = list[i];
                    if (p != null && string.Equals(p.mood, name, StringComparison.OrdinalIgnoreCase))
                    {
                        smile = p.smile;
                        brow = p.brow;
                        eye = p.eyeOpen;
                        mouth = p.mouthOpen;
                        return;
                    }
                }
            }
            DefaultTargetsFor(mood, out smile, out brow, out eye, out mouth);
        }

        public static void SetLiveMoodTargets(FaceMood mood, float smile, float brow, float eye, float mouth)
        {
            var set = Presets;
            string name = mood.ToString();
            for (int i = 0; i < set.moods.Length; i++)
            {
                var p = set.moods[i];
                if (p != null && string.Equals(p.mood, name, StringComparison.OrdinalIgnoreCase))
                {
                    p.smile = Mathf.Clamp(smile, -1f, 1f);
                    p.brow = Mathf.Clamp(brow, -1f, 1f);
                    p.eyeOpen = Mathf.Clamp01(eye);
                    p.mouthOpen = Mathf.Clamp01(mouth);
                    return;
                }
            }
            var list = new List<FaceMoodPreset>(set.moods)
            {
                new() { mood = name, smile = Mathf.Clamp(smile, -1f, 1f), brow = Mathf.Clamp(brow, -1f, 1f), eyeOpen = Mathf.Clamp01(eye), mouthOpen = Mathf.Clamp01(mouth) }
            };
            set.moods = list.ToArray();
        }

        public static float GetAthleteAmplitude(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return 1f;
            var scales = Presets.athleteScales;
            if (scales != null)
            {
                for (int i = 0; i < scales.Length; i++)
                {
                    var s = scales[i];
                    if (s != null && string.Equals(s.athleteId, id, StringComparison.OrdinalIgnoreCase))
                        return Mathf.Clamp(s.amplitude, 0.25f, 2.0f);
                }
            }
            return 1f;
        }

        public static void SetAthleteAmplitude(string id, float amp)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            amp = Mathf.Clamp(amp, 0.25f, 2.0f);
            var set = Presets;
            for (int i = 0; i < set.athleteScales.Length; i++)
            {
                var s = set.athleteScales[i];
                if (s != null && string.Equals(s.athleteId, id, StringComparison.OrdinalIgnoreCase))
                {
                    s.amplitude = amp;
                    return;
                }
            }
            var list = new List<AthleteFaceScale>(set.athleteScales)
            {
                new() { athleteId = id.ToUpperInvariant(), amplitude = amp }
            };
            set.athleteScales = list.ToArray();
        }

        struct BlendBinding
        {
            public SkinnedMeshRenderer smr;
            public int smile, frown, jaw, browDown, browUp, blink;
            public float sSmile, sFrown, sJaw, sBrowDown, sBrowUp, sBlink;
        }

        public FaceMood CurrentMood { get; private set; } = FaceMood.Neutral;
        public float Smile { get; private set; }
        public float Brow { get; private set; }
        public float EyeOpen { get; private set; } = 1f;
        public float MouthOpen { get; private set; }
        public float CurrentMoodWeight01 => CurrentMood == FaceMood.Neutral ? 0f : 1f;
        public bool HasBlendShapes => _blendBindings.Count > 0;
        public int BlendShapeCount { get; private set; }

        public (float smile, float frown, float jaw, float browDown, float browUp, float blink) AppliedWeights =>
            (Mathf.Clamp01(Smile) * 100f,
             Mathf.Clamp01(-Smile) * 100f,
             Mathf.Clamp01(MouthOpen) * 100f,
             Mathf.Clamp01(-Brow) * 100f,
             Mathf.Clamp01(Brow) * 100f,
             Mathf.Clamp01(1f - EyeOpen) * 100f);

        [Tooltip("Optional character ID for per-athlete expression amplitude from FaceExpressionPresets.json.")]
        public string athleteId = "";
        [Tooltip("Face overlay forward offset (m) in Head local space (used only if GLB has 0 blendshapes or forceOverlay is true).")]
        public float forwardOffset = 0.125f;
        public float overlayScale = 0.18f;
        [Tooltip("Show the SDF overlay quad even when 3D blendshapes are present (for side-by-side lab comparison).")]
        public bool forceOverlay = false;

        static readonly int SmileId = Shader.PropertyToID("_Smile");
        static readonly int BrowId = Shader.PropertyToID("_Brow");
        static readonly int EyeOpenId = Shader.PropertyToID("_EyeOpen");
        static readonly int MouthOpenId = Shader.PropertyToID("_MouthOpen");
        static readonly int BlushId = Shader.PropertyToID("_Blush");

        AthleteTelemetry _tel;
        PolicyRunner _runner;
        Transform _head;
        MeshRenderer _faceRenderer;
        readonly List<BlendBinding> _blendBindings = new();
        MaterialPropertyBlock _mpb;
        float _holdRemaining;
        float _speechPulse;
        float _blinkTimer = 2.6f;

        void Awake()
        {
            _tel = GetComponent<AthleteTelemetry>();
            _runner = GetComponent<PolicyRunner>();
            _mpb ??= new MaterialPropertyBlock();
            if (string.IsNullOrWhiteSpace(athleteId) && _runner != null && _runner.Contract != null)
                athleteId = _runner.Contract.BodyName.ToUpperInvariant();
        }

        void OnEnable()
        {
            ArenaAudio.VoiceSpoken += OnVoiceSpoken;
            AthleteTelemetry.Impact += OnImpact;
            BindBlendShapes();
            if (Application.isPlaying && (!HasBlendShapes || forceOverlay)) EnsureFaceQuad();
        }

        void OnDisable()
        {
            ArenaAudio.VoiceSpoken -= OnVoiceSpoken;
            AthleteTelemetry.Impact -= OnImpact;
        }

        /// <summary>Binds ARKit/FACS 3D blendshapes across every SkinnedMeshRenderer on this athlete.</summary>
        public void BindBlendShapes()
        {
            _blendBindings.Clear();
            BlendShapeCount = 0;
            foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount <= 0) continue;
                int count = smr.sharedMesh.blendShapeCount;
                var b = new BlendBinding { smr = smr, smile = -1, frown = -1, jaw = -1, browDown = -1, browUp = -1, blink = -1 };
                for (int i = 0; i < count; i++)
                {
                    string n = smr.sharedMesh.GetBlendShapeName(i).ToLowerInvariant();
                    if (n.EndsWith("mouthsmile") || n == "smile") b.smile = i;
                    else if (n.EndsWith("mouthfrown") || n == "frown") b.frown = i;
                    else if (n.EndsWith("jawopen")) b.jaw = i;
                    else if (n.EndsWith("browdown")) b.browDown = i;
                    else if (n.EndsWith("browup")) b.browUp = i;
                    else if (n.EndsWith("eyeblink") || n == "blink") b.blink = i;
                }
                if (b.smile >= 0 || b.frown >= 0 || b.jaw >= 0 || b.browDown >= 0 || b.browUp >= 0 || b.blink >= 0)
                {
                    b.sSmile = NativeMaxWeight(smr.sharedMesh, b.smile);
                    b.sFrown = NativeMaxWeight(smr.sharedMesh, b.frown);
                    b.sJaw = NativeMaxWeight(smr.sharedMesh, b.jaw);
                    b.sBrowDown = NativeMaxWeight(smr.sharedMesh, b.browDown);
                    b.sBrowUp = NativeMaxWeight(smr.sharedMesh, b.browUp);
                    b.sBlink = NativeMaxWeight(smr.sharedMesh, b.blink);
                    _blendBindings.Add(b);
                    BlendShapeCount = Mathf.Max(BlendShapeCount, count);
                }
            }
        }

        /// <summary>Returns the mesh's native target frame weight (glTFast uses 1.0, Unity FBX uses 100.0).</summary>
        static float NativeMaxWeight(Mesh mesh, int idx)
        {
            if (idx < 0 || mesh == null) return 100f;
            int fc = mesh.GetBlendShapeFrameCount(idx);
            float fw = fc > 0 ? mesh.GetBlendShapeFrameWeight(idx, fc - 1) : 100f;
            return fw > 0.001f ? fw : 100f;
        }

        public void SetMood(FaceMood mood, float holdSeconds = 2.2f)
        {
            CurrentMood = mood;
            _holdRemaining = Mathf.Max(0.1f, holdSeconds);
            ApplyImmediate(mood);
        }

        /// <summary>Instantly poses this athlete's face without smoothing or expiry (used by Lab &amp; screenshot capture).</summary>
        public void ApplyExpressionNow(FaceMood mood, float speechPulse = 0f)
        {
            _mpb ??= new MaterialPropertyBlock();
            if (_blendBindings.Count == 0) BindBlendShapes();
            CurrentMood = mood;
            _speechPulse = Mathf.Clamp01(speechPulse);
            _holdRemaining = float.PositiveInfinity;
            GetTargetsFor(mood, out float ts, out float tb, out float te, out float tm);
            Smile = ts;
            Brow = tb;
            EyeOpen = te;
            MouthOpen = Mathf.Max(tm, _speechPulse);
            PushWeightsToRenderers();
        }

        public void SetOverlayEnabled(bool enabled)
        {
            forceOverlay = enabled;
            if (enabled && _faceRenderer == null) EnsureFaceQuad();
            if (_faceRenderer != null) _faceRenderer.gameObject.SetActive(enabled || !HasBlendShapes);
            PushWeightsToRenderers();
        }

        public void TriggerSpeechPulse(float strength = 0.85f)
        {
            _speechPulse = Mathf.Clamp01(Mathf.Max(_speechPulse, strength));
            MouthOpen = Mathf.Max(MouthOpen, _speechPulse);
        }

        void OnVoiceSpoken(PolicyRunner r, CharacterEmotion emotion, float intensity01)
        {
            if (_runner == null || r != _runner) return;
            var mood = emotion switch
            {
                CharacterEmotion.Happy => FaceMood.Happy,
                CharacterEmotion.Celebrate => FaceMood.Celebrate,
                CharacterEmotion.Angry => FaceMood.Angry,
                CharacterEmotion.Insult => FaceMood.Angry,
                CharacterEmotion.Hurt => FaceMood.Hurt,
                CharacterEmotion.Sad => FaceMood.Sad,
                _ => FaceMood.Neutral,
            };
            SetMood(mood, 2.0f + intensity01 * 1.2f);
            TriggerSpeechPulse(0.45f + intensity01 * 0.55f);
        }

        void OnImpact(ImpactEvent e)
        {
            if (_runner == null || e.runner != _runner) return;
            if (e.kind == ImpactEvent.Kind.BodySlam && e.weightRatio >= 1.2f)
            {
                SetMood(FaceMood.Hurt, 1.8f);
                TriggerSpeechPulse(0.75f);
            }
            else if (e.kind == ImpactEvent.Kind.CubeHit && e.weightRatio >= 0.35f)
            {
                SetMood(FaceMood.Angry, 1.6f);
            }
        }

        void EnsureFaceQuad()
        {
            if (_faceRenderer != null) return;
            _head = FindHead(transform);
            if (_head == null) return;
            var shader = Shader.Find("PoOlympic/URP/FaceExpression");
            if (shader == null) return;

            var q = new GameObject("FaceExpressionOverlay");
            var mf = q.AddComponent<MeshFilter>();
            mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
            q.transform.SetParent(_head, false);
            q.transform.localPosition = new Vector3(0f, 0.04f, forwardOffset);
            q.transform.localRotation = Quaternion.identity;
            q.transform.localScale = new Vector3(overlayScale, overlayScale, 1f);
            _faceRenderer = q.AddComponent<MeshRenderer>();
            _faceRenderer.sharedMaterial = new Material(shader) { name = "FaceExpression_Runtime" };
            _faceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        public static Transform FindHead(Transform root)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name.Equals("Head", System.StringComparison.OrdinalIgnoreCase) || t.name.EndsWith("_head", System.StringComparison.OrdinalIgnoreCase))
                    return t;
            return null;
        }

        void ApplyImmediate(FaceMood mood)
        {
            GetTargetsFor(mood, out float ts, out float tb, out float te, out float tm);
            Smile = ts;
            Brow = tb;
            EyeOpen = te;
            MouthOpen = Mathf.Max(tm, _speechPulse);
            PushWeightsToRenderers();
        }

        void LateUpdate()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.25f);
            if (_holdRemaining > 0f && !float.IsInfinity(_holdRemaining))
            {
                _holdRemaining -= dt;
                if (_holdRemaining <= 0f && CurrentMood != FaceMood.Neutral)
                    CurrentMood = FaceMood.Neutral;
            }

            GetTargetsFor(CurrentMood, out float ts, out float tb, out float te, out float tm);
            if (CurrentMood == FaceMood.Celebrate)
                tm = Mathf.Clamp01(tm + 0.18f * Mathf.Max(0f, Mathf.Sin(Time.unscaledTime * 5.0f)));
            float k = 1f - Mathf.Exp(-10f * dt);
            _speechPulse = Mathf.Max(0f, _speechPulse - dt * 2.4f);

            // Periodic natural eye blink
            _blinkTimer -= dt;
            float blink = 1f;
            if (_blinkTimer <= 0f)
            {
                if (_blinkTimer > -0.11f) blink = 0.12f;
                else _blinkTimer = 2.4f + (Mathf.Abs(GetHashCode()) % 17) * 0.12f;
            }

            Smile = Mathf.Lerp(Smile, ts, k);
            Brow = Mathf.Lerp(Brow, tb, k);
            EyeOpen = Mathf.Lerp(EyeOpen, te * blink, k * 1.4f);
            MouthOpen = Mathf.Lerp(MouthOpen, Mathf.Max(tm, _speechPulse), k * 1.8f);
            PushWeightsToRenderers();
        }

        void PushWeightsToRenderers()
        {
            float amp = Mathf.Clamp(GetAthleteAmplitude(athleteId), 0.25f, 2.0f);
            float nSmile = Mathf.Clamp(Mathf.Clamp01(Smile) * amp, 0f, 1.5f);
            float nFrown = Mathf.Clamp(Mathf.Clamp01(-Smile) * amp, 0f, 1.5f);
            float nJaw = Mathf.Clamp(Mathf.Clamp01(MouthOpen) * amp, 0f, 1.5f);
            float nBrowDown = Mathf.Clamp(Mathf.Clamp01(-Brow) * amp, 0f, 1.5f);
            float nBrowUp = Mathf.Clamp(Mathf.Clamp01(Brow) * amp, 0f, 1.5f);
            float nBlink = Mathf.Clamp(Mathf.Clamp01(1f - EyeOpen) * amp, 0f, 1.5f);
            for (int i = 0; i < _blendBindings.Count; i++)
            {
                var b = _blendBindings[i];
                if (b.smr == null) continue;
                if (b.smile >= 0) b.smr.SetBlendShapeWeight(b.smile, nSmile * b.sSmile);
                if (b.frown >= 0) b.smr.SetBlendShapeWeight(b.frown, nFrown * b.sFrown);
                if (b.jaw >= 0) b.smr.SetBlendShapeWeight(b.jaw, nJaw * b.sJaw);
                if (b.browDown >= 0) b.smr.SetBlendShapeWeight(b.browDown, nBrowDown * b.sBrowDown);
                if (b.browUp >= 0) b.smr.SetBlendShapeWeight(b.browUp, nBrowUp * b.sBrowUp);
                if (b.blink >= 0) b.smr.SetBlendShapeWeight(b.blink, nBlink * b.sBlink);
            }

            if (_faceRenderer == null || (HasBlendShapes && !forceOverlay)) return;
            _mpb ??= new MaterialPropertyBlock();
            _mpb.Clear();
            _mpb.SetFloat(SmileId, Smile);
            _mpb.SetFloat(BrowId, Brow);
            _mpb.SetFloat(EyeOpenId, EyeOpen);
            _mpb.SetFloat(MouthOpenId, MouthOpen);
            _mpb.SetFloat(BlushId, _tel != null ? Mathf.Clamp01(_tel.Fatigue) : 0f);
            _faceRenderer.SetPropertyBlock(_mpb);
        }
    }
}
