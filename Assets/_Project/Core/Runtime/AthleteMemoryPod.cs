using System.Runtime.InteropServices;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// Item #14 (Cache-Aligned EMA Biomechanics &amp; Critic-Drop State Pod):
    /// Compact 64-byte blittable POD struct holding one athlete's real-time EMA telemetry, critic drop, 6-group
    /// fatigue summary, and balance margin (16 lanes = 1 KB total, zero GC, ready for Burst / SharedArrayBuffer).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AthleteMemoryPod
    {
        public float SpeedEma;
        public float CriticEma;
        public float CriticDrop;
        public float BalanceMarginEma;
        public float FatigueAbdomen;
        public float FatigueShoulder;
        public float FatigueElbow;
        public float FatigueHip;
        public float FatigueKnee;
        public float FatigueAnkle;
        public float PeakFatigue;
        public float DangerScore;
        public float X;
        public float Y;
        public uint Flags;
        public int CriticStride;

        public void UpdateFrom(float speed, float criticVal, float balanceMargin, float dt, double[] bioLevels, float x, float y, uint flags)
        {
            float alpha = 1f - Mathf.Exp(-4f * Mathf.Clamp(dt, 0f, 0.25f));
            SpeedEma = Mathf.Lerp(SpeedEma, speed, alpha);
            if (!float.IsNaN(criticVal))
            {
                float prev = CriticEma;
                CriticEma = prev == 0f ? criticVal : Mathf.Lerp(prev, criticVal, alpha);
                CriticDrop = Mathf.Max(0f, prev - criticVal);
            }
            if (!float.IsNaN(balanceMargin))
                BalanceMarginEma = Mathf.Lerp(BalanceMarginEma, balanceMargin, alpha);

            if (bioLevels != null && bioLevels.Length >= 6)
            {
                FatigueAbdomen = (float)bioLevels[0];
                FatigueShoulder = (float)bioLevels[1];
                FatigueElbow = (float)bioLevels[2];
                FatigueHip = (float)bioLevels[3];
                FatigueKnee = (float)bioLevels[4];
                FatigueAnkle = (float)bioLevels[5];
                PeakFatigue = Mathf.Max(Mathf.Max(FatigueAbdomen, FatigueShoulder),
                    Mathf.Max(Mathf.Max(FatigueElbow, FatigueHip), Mathf.Max(FatigueKnee, FatigueAnkle)));
            }
            X = x;
            Y = y;
            Flags = flags;
            DangerScore = Mathf.Clamp01(CriticDrop * 2.2f + (balanceMargin < 0.02f ? 0.5f : 0f));
        }
    }

    /// <summary>Contiguous 16-lane POD bank updated read-only from AthleteTelemetry (1 KB total RAM).</summary>
    [DefaultExecutionOrder(152)]
    public sealed class AthleteMemoryPodBank : MonoBehaviour
    {
        public const int MaxLanes = 16;
        readonly AthleteMemoryPod[] _pods = new AthleteMemoryPod[MaxLanes];
        public AthleteMemoryPod[] Pods => _pods;
        public int ActiveCount { get; private set; }

        void LateUpdate()
        {
            var runners = PolicyRunner.Live;
            int n = Mathf.Min(MaxLanes, runners.Count);
            ActiveCount = n;
            float dt = Time.unscaledDeltaTime;
            for (int i = 0; i < n; i++)
            {
                var r = runners[i];
                var tel = r.GetComponent<AthleteTelemetry>();
                float spd = tel != null ? tel.SpeedMps : 0f;
                float crit = tel != null ? tel.Confidence : float.NaN;
                float bal = tel != null ? tel.BalanceMargin : float.NaN;
                Vector3 pos = r.PelvisTransform != null ? r.PelvisTransform.position : Vector3.zero;
                uint flags = (r.Recovering ? 2u : 1u);
                _pods[i].UpdateFrom(spd, crit, bal, dt, r.BioLimits?.Levels, pos.x, pos.z, flags);
            }
        }
    }
}
