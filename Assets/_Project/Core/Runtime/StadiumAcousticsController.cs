using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #13 (Geometry-Aware Camera-Adaptive Stadium Acoustics):
    /// Morphs listener occlusion/low-pass cutoff and stadium reverb depth dynamically as
    /// <see cref="BroadcastDirector"/> switches between distant wide bowl shots, intimate close-ups, and enclosed
    /// venues (such as Event_TrenchCrawl's glass ceiling).
    /// Zero PhysX; compatible with Desktop, Android, and WebGL.
    /// </summary>
    [DefaultExecutionOrder(174)]
    public sealed class StadiumAcousticsController : MonoBehaviour
    {
        public BroadcastDirector director;
        public StadiumAtmosphere atmosphere;
        public AudioReverbZone stadiumReverb;
        public AudioLowPassFilter listenerLowPass;
        public float smoothSpeed = 4f;

        public float CurrentReverbDecay { get; private set; } = 1.6f;
        public float CurrentCutoffHz { get; private set; } = 22000f;
        public bool EnclosedSpace { get; private set; }

        void Awake()
        {
            if (director == null) director = FindAnyObjectByType<BroadcastDirector>();
            if (atmosphere == null) atmosphere = FindAnyObjectByType<StadiumAtmosphere>();
            if (stadiumReverb == null) stadiumReverb = FindAnyObjectByType<AudioReverbZone>();
            if (listenerLowPass == null && Camera.main != null)
                listenerLowPass = Camera.main.GetComponent<AudioLowPassFilter>();
        }

        /// <summary>Pure acoustic profile resolver based on camera distance, indoor roof, and low-ceiling enclosure.</summary>
        public static (float decaySeconds, float wetDb, float cutoffHz) ResolveAcoustics(float cameraDistanceM, bool indoor, bool lowCeiling)
        {
            if (lowCeiling)
                return (0.95f, -450f, 11500f); // tight glass-trench reflection, slightly damped highs
            float distT = Mathf.Clamp01((cameraDistanceM - 4f) / 28f);
            float decay = indoor ? Mathf.Lerp(1.1f, 2.6f, distT) : Mathf.Lerp(0.45f, 1.35f, distT);
            float wetDb = indoor ? Mathf.Lerp(-900f, -250f, distT) : Mathf.Lerp(-1600f, -800f, distT);
            float cutoff = Mathf.Lerp(21000f, 13500f, distT);
            return (decay, wetDb, cutoff);
        }

        void Update()
        {
            float dist = 12f;
            if (director != null && director.focusProxy != null)
                dist = Vector3.Distance(director.transform.position, director.focusProxy.position);
            bool indoor = atmosphere == null || atmosphere.indoor;
            EnclosedSpace = director != null && director.maxCameraHeight < 5f;

            var (decay, wetDb, cutoff) = ResolveAcoustics(dist, indoor, EnclosedSpace);
            float k = 1f - Mathf.Exp(-smoothSpeed * Time.unscaledDeltaTime);
            CurrentReverbDecay = Mathf.Lerp(CurrentReverbDecay, decay, k);
            CurrentCutoffHz = Mathf.Lerp(CurrentCutoffHz, cutoff, k);

            if (stadiumReverb != null)
            {
                stadiumReverb.decayTime = CurrentReverbDecay;
                stadiumReverb.reverb = Mathf.RoundToInt(Mathf.Lerp(stadiumReverb.reverb, wetDb, k));
            }
            // Only adjust cutoff if ImpactFx hit-stop is not actively closing the filter
            if (listenerLowPass != null && Time.timeScale > 0.1f)
                listenerLowPass.cutoffFrequency = CurrentCutoffHz;
        }
    }
}
