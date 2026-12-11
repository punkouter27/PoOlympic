using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;

namespace PoOlympic
{
    /// <summary>
    /// The main menu's roster grid (UI Toolkit). One fixed-size slot per manifest slot, in rows of
    /// <see cref="Columns"/> (4 in portrait, up to 8 wide: <see cref="ColumnsFor"/>).
    ///
    /// Zero layout shift: every slot, whatever its state, is the same element tree — a header row (name, status
    /// pill), a meta row (Elo badge, archetype) and a corner validation dot — at the same fixed height
    /// (--po-btn) and flex basis. Changing state only changes text and classes; the grid is rebuilt only when the
    /// slot count or column count changes.
    ///
    /// Slot states:
    ///   Occupied    name · lanes held in the current field ("×3", or "—") · Elo badge · archetype · validation dot
    ///               (shown only for a manifest problem: gold Warning, red Invalid — hidden, not removed, when Valid;
    ///               Invalid also says INVALID in words, and the slot is not tappable)
    ///   Unassigned  an open slot: "Open slot" / "Unassigned", hollow
    ///   Locked      an announced athlete not playable yet: its name / "Locked", dimmed, not tappable
    ///   Loading     the manifest is on its way: "Loading…" placeholders
    /// Every state is named in text (and the tooltip), never by colour alone.
    /// </summary>
    public sealed class RosterGridView
    {
        public enum SlotState { Loading, Unassigned, Locked, Occupied }

        public const string SlotClass = "roster-slot";
        /// <summary>Kept on every slot: the menu's existing layout tests and styles address the cards by it.</summary>
        public const string CardClass = "athlete-card";

        public sealed class Slot
        {
            public Button Root;
            public Label Name, Status, Elo, Archetype;
            public VisualElement Dot;
            public SlotState State;
            public string AgentId;
            public RosterManifest.LoadState Validation;
        }

        readonly VisualElement _container;
        readonly Action<string> _onPick;
        readonly List<Slot> _slots = new();
        public IReadOnlyList<Slot> Slots => _slots;
        public int Columns { get; private set; }

        public RosterGridView(VisualElement container, Action<string> onPick)
        {
            _container = container ?? throw new ArgumentNullException(nameof(container));
            _onPick = onPick;
        }

        /// <summary>Columns for a slot count: 4 per row in portrait, 8 wide, never more than the slots.</summary>
        public static int ColumnsFor(int slots, bool wide) => Math.Max(1, Math.Min(slots, wide ? 8 : 4));

        /// <summary>(Re)build the slot elements when the shape changes; otherwise keep them (no flicker, no shift).</summary>
        public void EnsureShape(int slotCount, bool wide)
        {
            slotCount = Math.Max(1, slotCount);
            int cols = ColumnsFor(slotCount, wide);
            if (slotCount == _slots.Count && cols == Columns && _slots.All(s => s.Root.parent?.parent == _container)) return;
            Columns = cols;
            _container.Clear();
            _slots.Clear();
            VisualElement row = null;
            int rows = (slotCount + cols - 1) / cols;
            for (int i = 0; i < rows * cols; i++)
            {
                if (i % cols == 0)
                {
                    row = new VisualElement();
                    row.AddToClassList("roster-row");
                    row.EnableInClassList("roster-row--gap", i + cols < slotCount);
                    _container.Add(row);
                }
                if (i >= slotCount)
                {
                    var pad = new VisualElement();                 // keeps the last row's slots the same width
                    pad.AddToClassList(CardClass);                 // the card's padding + border too: flex-basis 0 shares only
                    pad.AddToClassList(SlotClass);                 // the space left after them (TONG alone on row 2 was 9 px wider)
                    pad.AddToClassList("roster-slot--pad");
                    pad.EnableInClassList("athlete-card--gap", i % cols < cols - 1);
                    row.Add(pad);
                    continue;
                }
                var slot = MakeSlot();
                slot.Root.EnableInClassList("athlete-card--gap", i % cols < cols - 1);
                row.Add(slot.Root);
                _slots.Add(slot);
            }
        }

        Slot MakeSlot()
        {
            var s = new Slot();
            s.Root = new Button(() => Pick(s));
            s.Root.AddToClassList(CardClass);
            s.Root.AddToClassList(SlotClass);
            var head = new VisualElement();
            head.AddToClassList("athlete-head");
            s.Name = Text("athlete-name");
            s.Status = Text("roster-status");
            head.Add(s.Name);
            head.Add(s.Status);
            var meta = new VisualElement();
            meta.AddToClassList("roster-meta");
            s.Elo = Text("roster-elo");
            s.Archetype = Text("athlete-stats");
            meta.Add(s.Elo);
            meta.Add(s.Archetype);
            s.Dot = new VisualElement { pickingMode = PickingMode.Ignore };
            s.Dot.AddToClassList("roster-dot");
            s.Root.Add(head);
            s.Root.Add(meta);
            s.Root.Add(s.Dot);
            return s;
        }

        /// <summary>A tap on a slot: only a playable athlete (occupied, not invalid) is picked. False otherwise.</summary>
        public bool Pick(int index) => index >= 0 && index < _slots.Count && Pick(_slots[index]);

        bool Pick(Slot s)
        {
            if (s.State != SlotState.Occupied || s.Validation == RosterManifest.LoadState.Invalid) return false;
            _onPick?.Invoke(s.AgentId);
            return true;
        }

        static Label Text(string cls)
        {
            var l = new Label();
            l.AddToClassList(cls);
            return l;
        }

        /// <summary>Every slot Loading (the manifest has not arrived): same shape as the loaded grid.</summary>
        public void ShowLoading(int slotCount, bool wide)
        {
            EnsureShape(slotCount, wide);
            foreach (var s in _slots) Apply(s, SlotState.Loading, null, null, "Loading…", "", "", "", "Roster loading…");
        }

        /// <summary>Fill from a validated manifest. <paramref name="elo"/> and <paramref name="lanes"/> give the live
        /// values (rounded Elo; lanes this athlete holds in the current field).</summary>
        public void Show(RosterManifest.Report report, bool wide, Func<string, int> elo, Func<string, int> lanes, Func<string, string> streak = null)
        {
            EnsureShape(Math.Max(1, report.Slots), wide);
            for (int i = 0; i < _slots.Count; i++)
            {
                var s = _slots[i];
                if (i >= report.Agents.Count)
                {
                    Apply(s, SlotState.Unassigned, null, null, "Open slot", "", "", "Unassigned", "Unassigned slot: no athlete configured");
                    continue;
                }
                var v = report.Agents[i];
                var a = v.Agent;
                string name = string.IsNullOrWhiteSpace(a.displayName) ? a.id : a.displayName;
                if (a.locked)
                {
                    Apply(s, SlotState.Locked, a.id, v, name, "", "", "Locked", $"{name}: locked (not playable in this build yet)");
                    continue;
                }
                int held = lanes?.Invoke(a.id) ?? 0;
                string form = streak?.Invoke(a.id) ?? "";
                string status = held > 0 ? $"×{held}" : "—";
                bool invalid = v.State == RosterManifest.LoadState.Invalid;
                string meta = invalid ? "INVALID" : a.archetype;
                string tip = $"{name} · {a.archetype} · {a.heightM:0.00} m · {a.massKg:0} kg · rating {elo?.Invoke(a.id) ?? 0} (Elo: up when it beats others, down when it loses)" +
                             (form.Length > 0 ? $" · form {form}" : "") +
                             $" · in {held} of {EventCompetition.EntrantCount} lanes" +
                             (a.brains != null && a.brains.Length > 0 ? $" · brains: {string.Join(", ", a.brains)}" : "") +
                             $" · manifest: {v.State}" + (v.Issues.Count > 0 ? $" ({string.Join("; ", v.Issues)})" : "") +
                             (invalid ? "" : $" · tap: all {EventCompetition.EntrantCount} entrants");
                Apply(s, SlotState.Occupied, a.id, v, name, status, (elo?.Invoke(a.id) ?? 0).ToString(), meta, tip);
            }
        }

        /// <summary>Refresh the live values only (lanes after a slot tap; Elo after a reload).</summary>
        public void UpdateLive(Func<string, int> elo, Func<string, int> lanes)
        {
            foreach (var s in _slots)
            {
                if (s.State != SlotState.Occupied) continue;
                int held = lanes?.Invoke(s.AgentId) ?? 0;
                s.Status.text = held > 0 ? $"×{held}" : "—";
                s.Root.EnableInClassList("roster-slot--benched", held == 0);
                if (elo != null) s.Elo.text = elo(s.AgentId).ToString();
            }
        }

        static readonly string[] AgentClasses = MeetLineup.Roster.Select(r => "roster-slot--" + r.ToLowerInvariant()).ToArray();

        static void Apply(Slot s, SlotState state, string agentId, RosterManifest.AgentValidation v, string name, string status,
                          string elo, string meta, string tooltip)
        {
            s.State = state;
            s.AgentId = agentId;
            s.Validation = v?.State ?? RosterManifest.LoadState.Valid;
            s.Name.text = name;
            s.Status.text = status;
            s.Elo.text = elo;
            s.Archetype.text = meta;
            s.Root.tooltip = tooltip;
            // the elements stay in the tree in every state: an empty one is hidden, not removed (no shift)
            s.Status.EnableInClassList("roster-hidden", string.IsNullOrEmpty(status));
            s.Elo.EnableInClassList("roster-hidden", string.IsNullOrEmpty(elo));
            var r = s.Root;
            r.EnableInClassList("roster-slot--loading", state == SlotState.Loading);
            r.EnableInClassList("roster-slot--unassigned", state == SlotState.Unassigned);
            r.EnableInClassList("roster-slot--locked", state == SlotState.Locked);
            r.EnableInClassList("roster-slot--occupied", state == SlotState.Occupied);
            bool occupied = state == SlotState.Occupied;
            r.EnableInClassList("roster-slot--valid", occupied && s.Validation == RosterManifest.LoadState.Valid);
            r.EnableInClassList("roster-slot--warning", occupied && s.Validation == RosterManifest.LoadState.Warning);
            r.EnableInClassList("roster-slot--invalid", occupied && s.Validation == RosterManifest.LoadState.Invalid);
            r.EnableInClassList("roster-slot--benched", occupied && status == "—");
            foreach (var c in AgentClasses) r.EnableInClassList(c, agentId != null && c == "roster-slot--" + agentId.ToLowerInvariant());
            r.focusable = occupied && s.Validation != RosterManifest.LoadState.Invalid;
        }
    }
}
