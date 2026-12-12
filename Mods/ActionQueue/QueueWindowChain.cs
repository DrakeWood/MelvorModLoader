using System;
using System.Collections.Generic;
using System.Linq;
using CheatMenu;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Entities;
using Godot;

namespace ActionQueue;

/// <summary>
/// 0.22.0: "Level chain", the fourth face of the card. Pick one skill, say how far you want it (Smithing 30 to 60),
/// press "Split" for ranges of a chosen size, pick what to do in each range, and add the whole chain in one go:
/// one "until the skill reaches level N" step per range. Kept apart from the rest of the window on purpose.
/// </summary>
public sealed partial class QueueWindow
{
    sealed class ChainRow
    {
        public HBoxContainer Box = new();
        public Label Range = null!;
        public PickList<Target> Pick = null!;
        public SpinBox End = null!;
        public Button Remove = null!;
    }

    const int MostChainRows = 12;
    readonly Button _chainMode = new() { Text = Lang.T("window.level_chain", "Level chain"), ToggleMode = true };
    readonly VBoxContainer _chainForm = new() { Visible = false };
    readonly OptionButton _chainSkill = new() { CustomMinimumSize = new Vector2(180, 0) };
    readonly SpinBox _chainTo = new() { MinValue = 2, MaxValue = Queue.MaxStopLevel, Step = 1, Value = 60, CustomMinimumSize = new Vector2(100, 0), SelectAllOnFocus = true };
    readonly SpinBox _chainEvery = new() { MinValue = 1, MaxValue = 100, Step = 1, Value = 10, CustomMinimumSize = new Vector2(90, 0), SelectAllOnFocus = true };
    readonly Label _chainFrom = Style.Label("", Style.Muted);
    readonly VBoxContainer _chainRows = new();
    readonly List<ChainRow> _chain = new();
    readonly Button _chainAdd = new() { Text = Lang.T("window.chain.add", "Add the chain to the queue") };
    readonly Button _chainMore = new() { Text = Lang.T("window.chain.add_range", "+ range") };
    bool _chainBuilt;

    void BuildChainForm(VBoxContainer form)
    {
        _chainForm.AddThemeConstantOverride("separation", 8);
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 10);
        top.AddChild(_chainSkill);
        top.AddChild(_chainFrom);
        top.AddChild(Style.Label(Lang.T("window.chain.to_level", "to level"), Style.Muted));
        top.AddChild(_chainTo);
        top.AddChild(Style.Label(Lang.T("window.chain.in_steps_of", "in ranges of"), Style.Muted));
        top.AddChild(_chainEvery);
        var split = new Button { Text = Lang.T("window.chain.split", "Split") };
        split.TooltipText = Lang.T("window.chain.split_tip", "Makes one range for every few levels from where the skill is now up to the level you want. Then choose what to do in each range.");
        split.Pressed += ChainSplit;
        top.AddChild(split);
        _chainSkill.ItemSelected += _ => { ChainPaintFrom(); ChainSplit(); };
        _chainForm.AddChild(top);
        _chainForm.AddChild(_chainRows);
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 10);
        _chainMore.TooltipText = Lang.T("window.chain.add_range_tip", "One more range at the end.");
        _chainMore.Pressed += () => { ChainAddRow(null); ChainPaint(); };
        foot.AddChild(_chainMore);
        foot.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        StyleBoxFlat go = Style.Box(Style.GoodDim, 5, Style.Good, 1, 12, 5);
        _chainAdd.AddThemeStyleboxOverride("normal", go);
        _chainAdd.TooltipText = Lang.T("window.chain.add_tip", "Adds one step per range: do it until the skill reaches the range's last level.");
        _chainAdd.Pressed += AddChain;
        foot.AddChild(_chainAdd);
        _chainForm.AddChild(foot);
        form.AddChild(_chainForm);
    }

    /// <summary>The skill picked on the chain face: the entity and its action.</summary>
    (GameEntity Entity, ActionComponent Action)? ChainSkill =>
        _chainSkill.Selected >= 0 && _chainSkill.Selected < _skills.Count ? _skills[_chainSkill.Selected] : null;

    int ChainLevel() => ChainSkill is { } s && _game != null
        ? _game.LeveledEntities.FirstOrDefault(e => e.DisplayName.Text == s.Entity.DisplayName.Text)?.Experience.Level ?? 1
        : 1;

    void ChainShown()
    {
        if (_game == null) return;
        if (!_chainBuilt || _chainSkill.ItemCount != _skills.Count)
        {
            int keep = Math.Max(0, _chainSkill.Selected);
            Fill(_chainSkill, _skills.Select(s => s.Entity.DisplayName.Text), keep);
            // (the skill the main form is on is the likely one)
            if (!_chainBuilt && _skillPick.Selected >= 0 && _skillPick.Selected < _chainSkill.ItemCount) _chainSkill.Select(_skillPick.Selected);
            _chainBuilt = true;
            ChainPaintFrom();
            ChainSplit();
        }
        else ChainPaintFrom();
    }

    void ChainPaintFrom() => _chainFrom.Text = Lang.F("window.chain.from", "now level {level}", ("level", ChainLevel()));

    /// <summary>One range for every "ranges of" levels, from the skill's level now up to the level asked for.</summary>
    void ChainSplit()
    {
        if (ChainSkill == null) return;
        int from = ChainLevel(), to = (int)_chainTo.Value, every = Math.Max(1, (int)_chainEvery.Value);
        foreach (ChainRow r in _chain) r.Box.QueueFree();
        _chain.Clear();
        for (int end = from + every; ; end += every)
        {
            ChainAddRow(Math.Min(end, to));
            if (end >= to || _chain.Count >= MostChainRows) break;
        }
        ChainPaint();
    }

    void ChainAddRow(int? end)
    {
        if (ChainSkill is not { } skill || _game == null || _chain.Count >= MostChainRows) return;
        int last = _chain.Count > 0 ? (int)_chain[^1].End.Value : ChainLevel();
        var row = new ChainRow();
        row.Box.AddThemeConstantOverride("separation", 10);
        row.Range = Style.Label("", Style.Muted);
        row.Range.CustomMinimumSize = new Vector2(80, 0);
        row.Box.AddChild(row.Range);
        row.Pick = new PickList<Target>(Lang.T("window.chain.choose_action", "Choose what to do"), s_theme);
        row.Pick.Control.CustomMinimumSize = new Vector2(340, 0);
        row.Box.AddChild(row.Pick.Control);
        row.Box.AddChild(Style.Label(Lang.T("window.chain.until_level", "until level"), Style.Muted));
        row.End = new SpinBox { MinValue = 2, MaxValue = Queue.MaxStopLevel, Step = 1, Value = end ?? Math.Min(Queue.MaxStopLevel, last + (int)_chainEvery.Value), CustomMinimumSize = new Vector2(90, 0), SelectAllOnFocus = true };
        row.End.ValueChanged += _ => { foreach (ChainRow r in _chain) ChainFillPick(r); ChainPaint(); };
        row.Box.AddChild(row.End);
        row.Remove = new Button { Text = "x", TooltipText = Lang.T("window.chain.remove_range", "Takes this range away.") };
        row.Remove.Pressed += () => { _chain.Remove(row); row.Box.QueueFree(); ChainPaint(); };
        row.Box.AddChild(row.Remove);
        _chainRows.AddChild(row.Box);
        _chain.Add(row);
        ChainFillPick(row);
    }

    /// <summary>The level a range starts at: the one before ends there (the first: the skill's level now).</summary>
    int ChainStart(ChainRow row)
    {
        int at = _chain.IndexOf(row);
        return at <= 0 ? ChainLevel() : Math.Max(ChainLevel(), (int)_chain[at - 1].End.Value);
    }

    /// <summary>A range's list: what can be made from the range's first level on (so all through it), the highest level first; the choice stays if it still fits.</summary>
    void ChainFillPick(ChainRow row)
    {
        if (ChainSkill is not { } skill || _game == null) return;
        string? kept = row.Pick.SelectedKey;
        List<PickEntry<Target>> entries = Catalog.ForLevel(_game, skill.Entity, skill.Action, ChainStart(row));
        row.Pick.SetEntries(entries, kept != null && entries.Any(e => e.Key == kept) ? kept : entries.FirstOrDefault()?.Key);
    }

    /// <summary>Every row says which levels it covers: from where the one before ends.</summary>
    void ChainPaint()
    {
        int from = ChainLevel();
        foreach (ChainRow r in _chain)
        {
            int end = (int)r.End.Value;
            r.Range.Text = $"{from} > {end}";
            from = Math.Max(from, end);
        }
        _chainMore.Disabled = _chain.Count >= MostChainRows;
    }

    void AddChain()
    {
        if (ChainSkill is not { } skill || _game == null) return;
        if (_chain.Count == 0) { Say(Lang.T("window.chain.nothing", "There is nothing to add: press Split first.")); return; }
        int level = _levelSkills.IndexOf(skill.Entity.DisplayName.Text);
        if (level < 0) { Say(Lang.T("window.chain.no_level", "This skill has no level to wait for.")); return; }
        var steps = new List<Step>();
        int previous = 0;
        foreach (ChainRow r in _chain)
        {
            if (r.Pick.Selected is not { } chosen) { Say(Lang.T("window.chain.pick_first", "Choose what to do in every range first.")); return; }
            int end = (int)r.End.Value;
            if (end <= previous) { Say(Lang.T("window.chain.ascending", "Every range must end at a higher level than the one before.")); return; }
            previous = end;
            Target target = chosen.Value;
            var step = new Step
            {
                Entity = skill.Entity.Id, TargetId = target.Id, Extra = target.Extra,
                Name = $"{skill.Entity.DisplayName.Text}: {target.Name}",
                Until = Until.Level, Amount = end, Lane = NewLane,
            };
            var goal = new Goal();
            SetLevelSubject(goal, level);
            step.Subject = goal.Subject;
            step.SubjectName = goal.SubjectName;
            steps.Add(step);
        }
        PutNew(steps);   // (at the end, or at the top with "Add at the top")
        Say(Lang.P("window.chain.added", steps.Count, "Chain added: {count} step, up to level {level}.", "Chain added: {count} steps, up to level {level}.", ("level", previous)));
    }
}
