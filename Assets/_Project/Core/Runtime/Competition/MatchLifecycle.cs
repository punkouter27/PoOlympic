using System;
using System.Collections.Generic;

namespace PoOlympic
{
    /// <summary>A match is about to be played (its field is final).</summary>
    public readonly struct MatchStartInfo
    {
        public readonly string MatchId;
        public readonly int EventNumber;
        public readonly IReadOnlyList<string> Participants;
        public MatchStartInfo(string matchId, int eventNumber, IReadOnlyList<string> participants)
        {
            MatchId = matchId ?? "";
            EventNumber = eventNumber;
            Participants = participants ?? Array.Empty<string>();
        }
    }

    /// <summary>One round of a match is over: a heat of an event, or a whole round of a bracket.</summary>
    public readonly struct RoundEndInfo
    {
        public readonly string MatchId;
        public readonly int Round;              // 1-based
        public readonly bool Skipped;           // the round produced no result (stalled heat)
        public readonly IReadOnlyList<(string agent, int score)> Scores;
        public RoundEndInfo(string matchId, int round, bool skipped, IReadOnlyList<(string agent, int score)> scores)
        {
            MatchId = matchId ?? "";
            Round = round;
            Skipped = skipped;
            Scores = scores ?? Array.Empty<(string, int)>();
        }
    }

    /// <summary>A match is complete. Rated = it counted for the ratings (false: skipped / walkover).</summary>
    public readonly struct MatchCompleteInfo
    {
        public readonly string MatchId;
        public readonly int EventNumber;
        public readonly bool Rated;
        /// <summary>Participants best first (ties keep entrant order).</summary>
        public readonly IReadOnlyList<(string agent, int score)> Standings;
        public readonly IReadOnlyDictionary<string, float> EloDeltas;
        public MatchCompleteInfo(string matchId, int eventNumber, bool rated, IReadOnlyList<(string agent, int score)> standings,
                                 IReadOnlyDictionary<string, float> eloDeltas)
        {
            MatchId = matchId ?? "";
            EventNumber = eventNumber;
            Rated = rated;
            Standings = standings ?? Array.Empty<(string, int)>();
            EloDeltas = eloDeltas ?? new Dictionary<string, float>();
        }
    }

    /// <summary>
    /// Match lifecycle hooks — onMatchStart, onRoundEnd, onMatchComplete — with no dependency on rendering, audio,
    /// scenes or frame timing: plain C# events raised synchronously by the competition logic
    /// (<see cref="EventCompetition"/>, <see cref="BracketScheduler"/>), so headless runs and tests see exactly the
    /// same sequence as a watched heat. Presentation (HUD, commentary, audio) subscribes; nothing here calls it.
    ///   - listeners run in subscription order; one that throws is logged and skipped, the rest still run;
    ///   - a hook raised from inside a listener is queued and delivered after the current one (never nested), so every
    ///     listener sees the hooks in the order they happened.
    /// <see cref="Global"/> is the game's instance; tests make their own.
    /// </summary>
    public sealed class MatchLifecycle
    {
        public static MatchLifecycle Global { get; private set; } = new();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Global = new MatchLifecycle();

        public event Action<MatchStartInfo> OnMatchStart;
        public event Action<RoundEndInfo> OnRoundEnd;
        public event Action<MatchCompleteInfo> OnMatchComplete;

        /// <summary>Where a listener's exception goes (default: Debug.LogException).</summary>
        public Action<Exception> OnListenerError = UnityEngine.Debug.LogException;

        readonly Queue<Action> _pending = new();
        bool _dispatching;

        public void RaiseMatchStart(MatchStartInfo info) => Enqueue(() => Invoke(OnMatchStart, info));
        public void RaiseRoundEnd(RoundEndInfo info) => Enqueue(() => Invoke(OnRoundEnd, info));
        public void RaiseMatchComplete(MatchCompleteInfo info) => Enqueue(() => Invoke(OnMatchComplete, info));

        void Enqueue(Action dispatch)
        {
            _pending.Enqueue(dispatch);
            if (_dispatching) return;
            _dispatching = true;
            try { while (_pending.Count > 0) _pending.Dequeue()(); }
            finally { _dispatching = false; _pending.Clear(); }
        }

        void Invoke<T>(Action<T> handlers, T info)
        {
            if (handlers == null) return;
            foreach (var d in handlers.GetInvocationList())
            {
                try { ((Action<T>)d)(info); }
                catch (Exception e) { OnListenerError?.Invoke(e); }
            }
        }
    }
}
