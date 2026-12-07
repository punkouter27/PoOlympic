using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PoOlympic
{
    /// <summary>
    /// The roster grid's configuration: <c>Data/Resources/RosterManifest.json</c> (schema po-roster/1). One entry per
    /// athlete card plus the number of grid slots; slots past the entries render as Unassigned. Validated by
    /// <see cref="Validate"/> against what this build can actually run (<see cref="MeetLineup.Roster"/>): every entry
    /// gets a <see cref="LoadState"/> that the card shows, so a broken entry is visible instead of silently missing.
    /// </summary>
    [Serializable]
    public class RosterManifest
    {
        public const string Schema = "po-roster/1";
        public const string ResourceName = "RosterManifest";
        public const int MaxSlots = 16;

        [Serializable]
        public class Agent
        {
            public string id = "";
            public string displayName = "";
            public string archetype = "";
            public float heightM;
            public float massKg;
            /// <summary>Skills with a trained brain ("Rung 0/2", "Crawl"), for the tooltip.</summary>
            public string[] brains = Array.Empty<string>();
            /// <summary>Announced but not playable yet: a Locked slot.</summary>
            public bool locked;
        }

        public string schema = "";
        public int slots;
        public Agent[] agents = Array.Empty<Agent>();

        public static RosterManifest Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonUtility.FromJson<RosterManifest>(json); }
            catch (ArgumentException) { return null; }
        }

        public enum LoadState { Valid, Warning, Invalid }

        public sealed class AgentValidation
        {
            public Agent Agent;
            public LoadState State;
            public readonly List<string> Issues = new();
            public bool Playable => State != LoadState.Invalid && !Agent.locked;
        }

        public sealed class Report
        {
            /// <summary>Problems with the file as a whole (schema, slot count, duplicates, roster coverage).</summary>
            public readonly List<string> Errors = new();
            public readonly List<AgentValidation> Agents = new();
            public int Slots;
            public bool Ok => Errors.Count == 0 && Agents.All(a => a.State != LoadState.Invalid);
        }

        static readonly Regex IdPattern = new(@"^[A-Z][A-Z0-9_]{0,11}$");

        /// <summary>Check the manifest. <paramref name="buildRoster"/>: athletes this build has bodies and brains for
        /// (defaults to <see cref="MeetLineup.Roster"/>).</summary>
        public static Report Validate(RosterManifest m, IReadOnlyList<string> buildRoster = null)
        {
            buildRoster ??= MeetLineup.Roster;
            var r = new Report();
            if (m == null) { r.Errors.Add("manifest missing or unparsable"); return r; }
            if (m.schema != Schema) r.Errors.Add($"schema '{m.schema}' (expected {Schema})");
            var agents = m.agents ?? Array.Empty<Agent>();
            r.Slots = Math.Max(agents.Length, Math.Min(MaxSlots, m.slots));
            if (m.slots < agents.Length) r.Errors.Add($"slots {m.slots} < {agents.Length} agents");
            if (m.slots > MaxSlots) r.Errors.Add($"slots {m.slots} > {MaxSlots}");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in agents)
            {
                var a = entry ?? new Agent();
                var v = new AgentValidation { Agent = a };
                if (!IdPattern.IsMatch(a.id ?? "")) v.Issues.Add($"id '{a.id}' must be A-Z/0-9/_ and start with a letter (max 12)");
                else if (!seen.Add(a.id)) v.Issues.Add($"duplicate id {a.id}");
                if (AgentElo.IsBye(a.id)) v.Issues.Add("BYE is not an agent");
                if (string.IsNullOrWhiteSpace(a.displayName) || a.displayName.Length > 12) v.Issues.Add("displayName must be 1-12 characters");
                if (string.IsNullOrWhiteSpace(a.archetype) || a.archetype.Length > 14) v.Issues.Add("archetype must be 1-14 characters");
                if (a.heightM < 0.3f || a.heightM > 3f) v.Issues.Add($"heightM {a.heightM} outside 0.3-3");
                if (a.massKg < 5f || a.massKg > 300f) v.Issues.Add($"massKg {a.massKg} outside 5-300");
                bool inBuild = buildRoster.Contains(a.id);
                if (!a.locked && !inBuild) v.Issues.Add($"{a.id} is not in this build's roster (lock it until it is)");
                bool fatal = v.Issues.Count > 0;
                if (!fatal && (a.brains == null || a.brains.Length == 0)) v.Issues.Add("no brains listed");
                v.State = fatal ? LoadState.Invalid : v.Issues.Count > 0 ? LoadState.Warning : LoadState.Valid;
                r.Agents.Add(v);
            }
            foreach (var id in buildRoster)
                if (!agents.Any(a => a != null && a.id == id)) r.Errors.Add($"roster athlete {id} has no manifest entry");
            return r;
        }

        /// <summary>The shipped manifest (Resources), parsed; null if missing.</summary>
        public static RosterManifest LoadDefault() => Parse(Resources.Load<TextAsset>(ResourceName)?.text);
    }
}
