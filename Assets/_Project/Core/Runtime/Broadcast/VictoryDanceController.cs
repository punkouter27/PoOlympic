using System;
using System.Collections.Generic;
using UnityEngine;

namespace PoOlympic
{
    [Serializable]
    public sealed class VictoryDanceBoneRot
    {
        public string bone = "";
        public float x, y, z, w = 1f;

        public Quaternion ToQuaternion()
        {
            var q = new Quaternion(x, y, z, w);
            float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return mag > 1e-5f ? new Quaternion(q.x / mag, q.y / mag, q.z / mag, q.w / mag) : Quaternion.identity;
        }
    }

    [Serializable]
    public sealed class VictoryDanceFrame
    {
        public float hipY;
        public VictoryDanceBoneRot[] bones = Array.Empty<VictoryDanceBoneRot>();
    }

    [Serializable]
    public sealed class VictoryDanceClip
    {
        public string name = "victory_groove";
        public float fps = 30f;
        public bool loop = true;
        public VictoryDanceFrame[] frames = Array.Empty<VictoryDanceFrame>();
    }

    /// <summary>
    /// Display-only Victory Dance player driving any Mixamo-named rig (Matt, Kim, Grandma, Zombie, Tong, Grandpa)
    /// from canonical JSON clips stored in Resources/VictoryDances/ (or a built-in procedural fallback).
    /// Runs inside BoneBinder.LateUpdate() before Gaze(), so winners dance freely while still making eye contact
    /// with post-race close-up cameras and keeping FaceExpressionController active. Strictly zero PhysX, zero Instantiate/Destroy.
    /// </summary>
    public sealed class VictoryDanceController : MonoBehaviour
    {
        public static bool UsesPhysX => false;

        static List<VictoryDanceClip> s_clips;
        static Dictionary<string, VictoryDanceClip> s_clipMap;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_clips = null;
            s_clipMap = null;
        }

        public static IReadOnlyList<VictoryDanceClip> LoadedClips
        {
            get
            {
                if (s_clips == null) ReloadClips();
                return s_clips;
            }
        }

        public static void ReloadClips()
        {
            s_clips = new List<VictoryDanceClip>();
            s_clipMap = new Dictionary<string, VictoryDanceClip>(StringComparer.OrdinalIgnoreCase);
            var assets = Resources.LoadAll<TextAsset>("VictoryDances");
            if (assets != null)
            {
                Array.Sort(assets, (a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
                for (int i = 0; i < assets.Length; i++)
                {
                    var ta = assets[i];
                    if (ta == null || string.IsNullOrWhiteSpace(ta.text)) continue;
                    try
                    {
                        var clip = JsonUtility.FromJson<VictoryDanceClip>(ta.text);
                        if (clip != null && clip.frames != null && clip.frames.Length > 0)
                        {
                            if (string.IsNullOrWhiteSpace(clip.name)) clip.name = ta.name;
                            if (clip.fps <= 0.1f) clip.fps = 30f;
                            s_clips.Add(clip);
                            s_clipMap[clip.name] = clip;
                        }
                    }
                    catch { /* skip invalid JSON clip */ }
                }
            }
        }

        public static VictoryDanceClip FindClip(string clipName)
        {
            if (s_clipMap == null) ReloadClips();
            if (!string.IsNullOrWhiteSpace(clipName) && s_clipMap.TryGetValue(clipName, out var found))
                return found;
            return s_clips != null && s_clips.Count > 0 ? s_clips[0] : null;
        }

        public bool IsDancing { get; private set; }
        public bool IsActiveForDance => IsDancing || Blend01 > 0.001f;
        public string ActiveClipName { get; private set; } = "";
        public float DanceTime { get; private set; }
        public float Blend01 { get; private set; }
        public int AppliedBoneCount { get; private set; }

        [Tooltip("Seconds to blend smoothly from physics pose into the dance (and back out on reset).")]
        public float blendSeconds = 0.35f;

        PolicyRunner _runner;
        VictoryDanceClip _activeClip;
        bool _manualDance;
        bool _anchored;
        Vector3 _anchorPos;
        Quaternion _rootYaw = Quaternion.identity;
        BoardPhase _lastBoardPhase = BoardPhase.Ready;
        readonly Dictionary<string, Quaternion> _frameRotBuf = new(24, StringComparer.OrdinalIgnoreCase);

        void Awake()
        {
            _runner = GetComponent<PolicyRunner>();
        }

        public void StartDance(string clipName = null)
        {
            _activeClip = FindClip(clipName);
            ActiveClipName = _activeClip != null ? _activeClip.name : "VictoryPump";
            IsDancing = true;
            _manualDance = true;
            DanceTime = 0f;
            _anchored = false;
        }

        public void StopDance()
        {
            IsDancing = false;
            _manualDance = false;
            _anchored = false;
            AppliedBoneCount = 0;
        }

        void UpdateBoardTrigger()
        {
            if (_manualDance || _runner == null) return;
            var tm = TensionMeter.Instance;
            if (tm == null || tm.board is not IBroadcastBoard board) return;

            var phase = board.BoardState;
            if (phase == BoardPhase.Result && _lastBoardPhase != BoardPhase.Result)
            {
                bool isTug = board is TugOfWarEvent;
                bool isWinner = false;
                foreach (var row in board.Rows)
                {
                    if (row.runner == _runner)
                    {
                        isWinner = isTug ? (row.place >= 1 && row.place <= 4) : (row.place == 1);
                        break;
                    }
                }
                if (isWinner)
                {
                    _activeClip = FindClip(null);
                    ActiveClipName = _activeClip != null ? _activeClip.name : "VictoryPump";
                    IsDancing = true;
                    DanceTime = 0f;
                    _anchored = false;
                }
            }
            else if (phase != BoardPhase.Result && IsDancing)
            {
                IsDancing = false;
                _anchored = false;
                AppliedBoneCount = 0;
            }
            _lastBoardPhase = phase;
        }

        /// <summary>Called by BoneBinder.LateUpdate() after physics sync and before Gaze().</summary>
        public void ApplyDancePose(List<BoneBinder.Binding> bindings, float dt)
        {
            if (bindings == null || bindings.Count == 0) return;
            UpdateBoardTrigger();

            float step = Mathf.Min(Mathf.Max(dt, 0f), 0.1f);
            float blendStep = blendSeconds > 0.01f ? step / blendSeconds : 1f;
            Blend01 = IsDancing ? Mathf.Clamp01(Blend01 + blendStep) : Mathf.Clamp01(Blend01 - blendStep * 2f);
            if (Blend01 <= 0.001f)
            {
                AppliedBoneCount = 0;
                return;
            }

            if (IsDancing) DanceTime += step;

            // Capture horizontal finish anchor & upright facing yaw once at dance start
            if (!_anchored)
            {
                Transform hipBone = null, hipL = null, hipR = null;
                for (int i = 0; i < bindings.Count; i++)
                {
                    var bn = bindings[i].bone;
                    if (bn == null) continue;
                    if (bn.name == "Hips") hipBone = bn;
                    else if (bn.name == "LeftUpLeg") hipL = bn;
                    else if (bn.name == "RightUpLeg") hipR = bn;
                }
                _anchorPos = hipBone != null ? hipBone.position : transform.position;
                Vector3 fwd = Vector3.right;
                if (hipL != null && hipR != null)
                {
                    var f = Vector3.Cross(hipR.position - hipL.position, Vector3.up);
                    f.y = 0f;
                    if (f.sqrMagnitude > 1e-4f) fwd = f.normalized;
                }
                // Canonical clip deltas assume T-pose facing Unity +X
                _rootYaw = Quaternion.FromToRotation(Vector3.right, fwd);
                _anchored = true;
            }

            float hipY;
            _frameRotBuf.Clear();
            if (_activeClip != null && _activeClip.frames != null && _activeClip.frames.Length > 0)
            {
                SampleClip(_activeClip, DanceTime, _frameRotBuf, out hipY);
            }
            else
            {
                SampleProceduralFallback(DanceTime, _frameRotBuf, out hipY);
            }
            hipY = Mathf.Clamp(hipY, -0.06f, 0.08f);

            int applied = 0;
            for (int i = 0; i < bindings.Count; i++)
            {
                var b = bindings[i];
                if (b == null || b.bone == null) continue;
                if (b.bone.name == "Hips")
                {
                    var targetPos = new Vector3(_anchorPos.x, _anchorPos.y + hipY, _anchorPos.z);
                    b.bone.position = Vector3.Lerp(b.bone.position, targetPos, Blend01);
                }
                if (_frameRotBuf.TryGetValue(b.bone.name, out var delta))
                {
                    var targetRot = _rootYaw * delta * b.offsetRot;
                    b.bone.rotation = Quaternion.Slerp(b.bone.rotation, targetRot, Blend01);
                    applied++;
                }
            }
            AppliedBoneCount = applied;
        }

        public static void SampleClip(VictoryDanceClip clip, float timeSec, Dictionary<string, Quaternion> outRots, out float hipY)
        {
            outRots.Clear();
            hipY = 0f;
            if (clip == null || clip.frames == null || clip.frames.Length == 0) return;

            int n = clip.frames.Length;
            float fps = clip.fps > 0.1f ? clip.fps : 30f;
            float fPos = timeSec * fps;
            if (clip.loop && n > 1)
                fPos = Mathf.Repeat(fPos, n);
            else
                fPos = Mathf.Clamp(fPos, 0f, n - 1);

            int i0 = Mathf.FloorToInt(fPos) % n;
            int i1 = clip.loop ? (i0 + 1) % n : Mathf.Min(i0 + 1, n - 1);
            float t = fPos - Mathf.Floor(fPos);

            var f0 = clip.frames[i0];
            var f1 = clip.frames[i1];
            hipY = Mathf.Lerp(f0.hipY, f1.hipY, t);

            if (f0.bones == null) return;
            for (int i = 0; i < f0.bones.Length; i++)
            {
                var b0 = f0.bones[i];
                if (b0 == null || string.IsNullOrEmpty(b0.bone)) continue;
                var q0 = b0.ToQuaternion();
                var q1 = q0;
                if (f1.bones != null && i < f1.bones.Length && f1.bones[i] != null && f1.bones[i].bone == b0.bone)
                    q1 = f1.bones[i].ToQuaternion();
                outRots[b0.bone] = Quaternion.Slerp(q0, q1, t);
            }
        }

        /// <summary>Built-in procedural victory groove fallback when no JSON clips are loaded.</summary>
        public static void SampleProceduralFallback(float t, Dictionary<string, Quaternion> outRots, out float hipY)
        {
            outRots.Clear();
            float beat = t * Mathf.PI * 2f * 2.0f; // 120 BPM
            float s = Mathf.Sin(beat);
            float c = Mathf.Cos(beat);
            float sway = Mathf.Sin(beat * 0.5f);

            hipY = -0.025f * (1f - Mathf.Abs(s));
            outRots["Hips"] = Quaternion.FromToRotation(Vector3.up, new Vector3(0.04f * Mathf.Abs(s), 1f, 0.08f * sway).normalized);
            outRots["Spine"] = Quaternion.FromToRotation(Vector3.up, new Vector3(0.06f * Mathf.Abs(s), 1f, -0.06f * sway).normalized);
            outRots["Spine2"] = Quaternion.FromToRotation(Vector3.up, new Vector3(-0.04f + 0.06f * c, 1f, 0.08f * sway).normalized);
            outRots["Neck"] = Quaternion.FromToRotation(Vector3.up, new Vector3(0.02f, 1f, -0.06f * sway).normalized);

            float pumpL = 0.5f + 0.5f * s;
            float pumpR = 0.5f - 0.5f * s;
            outRots["LeftArm"] = Quaternion.FromToRotation(Vector3.forward, new Vector3(0.22f + 0.12f * pumpL, -0.35f + 1.25f * pumpL, 0.85f - 0.42f * pumpL).normalized);
            outRots["LeftForeArm"] = Quaternion.FromToRotation(Vector3.forward, new Vector3(0.38f + 0.20f * pumpL, 0.30f + 0.65f * pumpL, 0.45f - 0.28f * pumpL).normalized);
            outRots["RightArm"] = Quaternion.FromToRotation(Vector3.back, new Vector3(0.22f + 0.12f * pumpR, -0.35f + 1.25f * pumpR, -(0.85f - 0.42f * pumpR)).normalized);
            outRots["RightForeArm"] = Quaternion.FromToRotation(Vector3.back, new Vector3(0.38f + 0.20f * pumpR, 0.30f + 0.65f * pumpR, -(0.45f - 0.28f * pumpR)).normalized);

            outRots["LeftUpLeg"] = Quaternion.FromToRotation(Vector3.down, new Vector3(0.16f * Mathf.Abs(s), -0.96f, 0.10f + 0.06f * sway).normalized);
            outRots["LeftLeg"] = Quaternion.FromToRotation(Vector3.down, new Vector3(-0.26f * Mathf.Abs(s), -0.95f, 0.06f).normalized);
            outRots["RightUpLeg"] = Quaternion.FromToRotation(Vector3.down, new Vector3(0.16f * Mathf.Abs(c), -0.96f, -(0.10f - 0.06f * sway)).normalized);
            outRots["RightLeg"] = Quaternion.FromToRotation(Vector3.down, new Vector3(-0.26f * Mathf.Abs(c), -0.95f, -0.06f).normalized);
        }

        void Update() => UpdateBoardTrigger();
    }
}
