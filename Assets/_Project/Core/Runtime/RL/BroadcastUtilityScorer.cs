namespace PoOlympic
{
    /// <summary>
    /// Budgeted critic inference: how often a lane's ONNX critic (brain confidence) is evaluated
    /// (50 Hz for a lane in danger / on camera / leading vs. 5 Hz for safe trailers → 60-75% less CPU).
    /// </summary>
    public static class BroadcastUtilityScorer
    {
        /// <summary>
        /// Computes the critic evaluation stride (ticks between ONNX critic passes) for a lane.
        /// High-priority lanes (leader or low confidence) evaluate every 1–2 ticks; safe trailing lanes every 10 ticks.
        /// </summary>
        public static int ComputeCriticStride(bool isCameraFocus, bool isLeader, float lastConfidence)
        {
            bool danger = !float.IsNaN(lastConfidence) && lastConfidence < 0.55f;
            if (danger) return 1;
            if (isCameraFocus || isLeader) return 2;
            return 10;
        }
    }
}
