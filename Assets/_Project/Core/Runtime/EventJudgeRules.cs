using System;

namespace PoOlympic
{
    /// <summary>
    /// Item #3 (Bitmask Event Judge &amp; Transition-Only Rule Engine):
    /// Zero-allocation Struct-of-Arrays bitmask rule evaluator for up to 16 lanes. Emits callbacks ONLY when a
    /// lane's bitmask actually transitions (elimination, fall, DQ, finish, photo-finish cross), eliminating
    /// per-frame LINQ allocations and UI diff churn.
    /// Equivalent to UE 5.8 MassEntity <c>UMassProcessor</c> and .NET 10 Blazor WASM SoA <c>BitVector32</c> worker.
    /// </summary>
    public sealed class EventJudgeRules
    {
        [Flags]
        public enum LaneFlags : uint
        {
            None = 0,
            Active = 1 << 0,
            Fallen = 1 << 1,
            DriftDq = 1 << 2,
            StandDq = 1 << 3,
            Finished = 1 << 4,
            PhotoCrossed = 1 << 5,
            Eliminated = DriftDq | StandDq,
        }

        public event Action<int, LaneFlags, LaneFlags> OnLaneTransition;

        readonly LaneFlags[] _flags;
        public int LaneCount => _flags.Length;
        public int TransitionCount { get; private set; }

        public EventJudgeRules(int lanes = 8)
        {
            _flags = new LaneFlags[Math.Max(1, lanes)];
            ResetAll();
        }

        public void ResetAll()
        {
            for (int i = 0; i < _flags.Length; i++) _flags[i] = LaneFlags.Active;
            TransitionCount = 0;
        }

        public LaneFlags GetFlags(int lane) => (lane >= 0 && lane < _flags.Length) ? _flags[lane] : LaneFlags.None;

        /// <summary>Updates bitmask flags for a lane; fires <see cref="OnLaneTransition"/> only if bits changed.</summary>
        public bool EvaluateLane(int lane, bool fallen, bool driftDq, bool standDq, bool finished, bool photoCrossed)
        {
            if (lane < 0 || lane >= _flags.Length) return false;
            LaneFlags prev = _flags[lane];
            LaneFlags next = prev;

            if (fallen) next |= LaneFlags.Fallen;
            else next &= ~LaneFlags.Fallen;

            if (driftDq) next |= LaneFlags.DriftDq;
            if (standDq) next |= LaneFlags.StandDq;
            if (finished) next |= LaneFlags.Finished;
            if (photoCrossed) next |= LaneFlags.PhotoCrossed;

            if ((next & (LaneFlags.Eliminated | LaneFlags.Finished)) != 0)
                next &= ~LaneFlags.Active;

            if (next == prev) return false;
            _flags[lane] = next;
            TransitionCount++;
            OnLaneTransition?.Invoke(lane, prev, next);
            return true;
        }

        public int ActiveCount()
        {
            int c = 0;
            for (int i = 0; i < _flags.Length; i++)
                if ((_flags[i] & LaneFlags.Active) != 0) c++;
            return c;
        }
    }
}
