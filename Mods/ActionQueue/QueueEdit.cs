using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Items;

namespace ActionQueue;

/// <summary>
/// 0.21.0 (boboteatea on Nexus): several steps at once (move as a block, remove, paste, save as a queue of their own),
/// how long a step still takes, and whether a step will find its materials. Designed with Codex and Gemini
/// (Ortak-Calisma\aq-arayuz-021\karar.md).
/// </summary>
public static partial class Queue
{
    // ---------------------------------------------------------------- several steps at once

    /// <summary>What a step is, without anything of its run (for Copy, Paste, Duplicate and Save selected).</summary>
    public static Step CopyOf(Step s) => Copy(s);

    /// <summary>
    /// Moves steps as one block, in their list order, before or after <paramref name="anchor"/> (or to the end of
    /// <paramref name="lane"/>, or of the list, when there is none). With <paramref name="lane"/> they also go into that
    /// lane. A running step keeps running wherever it goes; what a step has done stays with it, as with Move up/down.
    /// False when nothing moved (the anchor is one of the steps moved).
    /// </summary>
    public static bool MoveSteps(IReadOnlyCollection<Step> moving, Step? anchor, bool after, int? lane = null)
    {
        var set = new HashSet<Step>(moving.Where(Steps.Contains));
        if (set.Count == 0 || anchor != null && set.Contains(anchor)) return false;
        List<Step> block = Steps.Where(set.Contains).ToList();
        List<Step> before = Steps.ToList();
        Steps.RemoveAll(set.Contains);
        int at;
        if (anchor != null) { at = Steps.IndexOf(anchor); at = at < 0 ? Steps.Count : after ? at + 1 : at; }
        else if (lane is { } l && Steps.Any(s => LaneOf(s) == l)) at = Steps.FindLastIndex(s => LaneOf(s) == l) + 1;
        else at = Steps.Count;
        Steps.InsertRange(at, block);
        bool laneChanged = false;
        bool lanesBefore = before.Select(LaneOf).Distinct().Count() > 1;
        if (lane is { } to)
            foreach (Step s in block)
            {
                int clamped = Math.Clamp(to, 1, MaxLanes);
                if (LaneOf(s) == clamped) continue;
                s.Lane = clamped;
                laneChanged = true;
                if (Running && s.Run == RunState.Waiting) { s.Run = RunState.Idle; Say(s, StepStatus.None, ""); }
                if (s.Ran) s_laneRan.Add(clamped);
            }
        if (Steps.SequenceEqual(before) && !laneChanged) return false;   // (Codex and Gemini: a lane change alone must still be saved)
        LanesLeft(lanesBefore);
        if (Running)
        {
            LineUpAgain();
            Trace($"moved {block.Count} step(s) while running: {string.Join(" | ", Steps.Select(s => $"{s.Name} [{s.Run}]"))}");
        }
        Save();
        RaiseChanged();
        return true;
    }

    /// <summary>Takes these steps out (the window's Remove with several selected); what a running one started stops, as with one.</summary>
    public static int RemoveSteps(IEnumerable<Step> steps)
    {
        var set = new HashSet<Step>(steps.Where(Steps.Contains));
        if (set.Count == 0) return 0;
        foreach (Step s in set) StopOwn(s);
        bool lanesBefore = Steps.Select(LaneOf).Distinct().Count() > 1;
        Steps.RemoveAll(set.Contains);
        if (Steps.Count > 0) LanesLeft(lanesBefore);
        if (Steps.Count == 0) Finish(Lang.T("queue.queue_empty", "The queue is empty."));
        else SetIndex();
        Save();
        RaiseChanged();
        return set.Count;
    }

    /// <summary>
    /// After steps left a lane: one lane that ran once is all that is left -> start over off and the once-list cleared (the
    /// window shows no lane boxes for one lane, so "start over: ON" could never make it go round); lanes with no step drop out.
    /// </summary>
    static void LanesLeft(bool lanesBefore)
    {
        var left = Steps.Select(LaneOf).Distinct().ToList();
        if (lanesBefore && left.Count == 1 && Repeat && s_onceLanes.Contains(left[0]))
        {
            Repeat = false;
            s_onceLanes.Clear();
            Trace($"only lane {left[0]} is left, which ran once: start over is off");
        }
        s_onceLanes.RemoveWhere(l => !left.Contains(l));
    }

    /// <summary>Puts new steps (pasted or duplicated copies) in at this place of the list.</summary>
    public static void InsertSteps(int index, IReadOnlyCollection<Step> steps)
    {
        if (steps.Count == 0) return;
        Steps.InsertRange(Math.Clamp(index, 0, Steps.Count), steps);
        if (Running) LineUpAgain();
        Save();
        RaiseChanged();
    }

    /// <summary>
    /// Saves only these steps as a queue of their own. The queue on screen keeps its name and steps, and the queue's own
    /// stop is not taken along (it belongs to the whole queue). Steps of one lane become one plain list that starts over
    /// as that lane did; steps of several lanes keep their lanes (Codex and Gemini).
    /// </summary>
    public static bool SaveSelected(string? name, IReadOnlyCollection<Step> steps, out string message)
    {
        name = Share.CleanName(name);
        if (name == "") { message = Lang.T("queue.type_name_queue_first", "Type a name for the queue first."); return false; }
        List<Step> chosen = Steps.Where(steps.Contains).ToList();
        if (chosen.Count == 0) { message = Lang.T("queue.select_steps_to_save", "Select the steps to save in the list first."); return false; }
        List<int> lanes = chosen.Select(LaneOf).Distinct().ToList();
        List<Step> copies = chosen.Select(Copy).ToList();
        var preset = new Preset();
        if (lanes.Count == 1)
        {
            foreach (Step c in copies) c.Lane = 1;
            preset.Repeat = LaneRepeats(lanes[0]);
        }
        else
        {
            preset.Repeat = Repeat;
            preset.OnceLanes = s_onceLanes.Where(lanes.Contains).OrderBy(l => l).ToList();
        }
        preset.Steps = copies;
        string? existing = s_presets.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
        s_presets[existing ?? name] = preset;
        s_emptyVisited.Clear();
        Save();
        message = existing != null
            ? Lang.P("queue.saved_selected_over", copies.Count, "Saved the selected step over '{name}'.", "Saved the {count} selected steps over '{name}'.", ("name", Shown(existing)))
            : Lang.P("queue.saved_selected_as", copies.Count, "Saved the selected step as '{name}'.", "Saved the {count} selected steps as '{name}'.", ("name", Shown(name)));
        RaiseChanged();
        return true;
    }

    // ---------------------------------------------------------------- what a step's action makes, uses and gains

    /// <summary>A recipe's numbers for the estimates and the forecast: its maker, looked up by skill and target.</summary>
    static Dictionary<string, Maker> s_makers = new();
    /// <summary>Everything an action gives (a fishing spot's other fish, a chest's drops), by skill and target.</summary>
    static Dictionary<string, List<Item>> s_makes = new();
    static long s_makersAt;

    /// <summary>The key a step and a maker share: the skill (or the Open step for a chest) and the target.</summary>
    static string KeyOf(Maker m) => (m.Opens ? Step.OpenEntity : m.Entity.Id) + "|" + m.Target.Id;

    static Maker? MakerFor(Game game, Step step)
    {
        long now = Environment.TickCount64;
        if (s_makersAt == 0 || now - s_makersAt > 20_000)
        {
            s_makersAt = now;
            var index = new Dictionary<string, Maker>();
            var makes = new Dictionary<string, List<Item>>();
            try
            {
                foreach (Maker m in Planner.Makers(game).Values.SelectMany(l => l).OrderBy(m => m.Main ? 0 : 1))
                {
                    string key = KeyOf(m);
                    index.TryAdd(key, m);
                    index.TryAdd(key + "|" + m.Product.Id, m);   // (the way to the goal's own item: an obstacle's reward, a fishing special)
                    if (!makes.TryGetValue(key, out List<Item>? items)) makes[key] = items = new List<Item>();
                    items.Add(m.Product);
                }
            }
            catch (Exception e) { Log("estimates: the recipes could not be read: " + e.Message); }
            s_makers = index;
            s_makes = makes;
        }
        string at = step.Entity + "|" + step.TargetId;
        return (step.Subject is { Length: > 0 } item ? s_makers.GetValueOrDefault(at + "|" + item) : null) ?? s_makers.GetValueOrDefault(at);
    }

    static List<Item> MakesOf(Step step) => s_makes.GetValueOrDefault(step.Entity + "|" + step.TargetId) ?? new List<Item>();

    /// <summary>
    /// What the steps not done yet will still add to a mastery task (0.24.0): the actions (or, for a task that counts
    /// items, the items) of each step whose recipe the task counts, where that can be told. A step that runs until
    /// this very task is complete is the plan's own and adds nothing here.
    /// </summary>
    internal static double TaskAhead(Game game, IEnumerable<Step> steps, Mastery.Task task)
    {
        double sum = 0;
        foreach (Step step in steps)
        {
            if (step.Run == RunState.Done || step.IsInstant || step.Until == Until.Mastery && step.Subject == task.Id) continue;
            try
            {
                if (MakerFor(game, step) is not { } m) continue;
                Mastery.StepRefs refs = Planner.RefsOf(m);
                if (!Mastery.For(m.Entity.Id, refs).Any(t => t.Id == task.Id && Mastery.Rank(t, refs) is 1 or 2)) continue;
                if (Left(game, step) is not { } rest || rest <= 0 || ActionsFor(game, step, step, m, rest) is not { } n) continue;
                sum += task.CountsItems ? n * m.PerAction : n;
            }
            catch (Exception) { }
        }
        return sum;
    }

    /// <summary>XP per action of a step's action, read through the planner (bonuses as they are now) and kept 10 seconds.</summary>
    static readonly Dictionary<string, (double Xp, long At)> s_xpPerAction = new();

    static double XpEach(Game game, Step step)
    {
        string key = $"{step.Entity}|{step.TargetId}|{step.Extra}";
        long now = Environment.TickCount64;
        if (s_xpPerAction.TryGetValue(key, out var known) && now - known.At <= 10_000) return known.Xp;
        double xp = 0;
        try { if (Targets.Find(game, step.Entity) is { } action) xp = Planner.XpPerAction(game, action, new Target(step.TargetId, step.Name, step.Extra)); } catch (Exception) { }
        s_xpPerAction[key] = (xp, now);
        return xp;
    }

    /// <summary>
    /// The skill a level goal trains, when the step's own action gains that skill's XP (burning logs to a Firemaking
    /// level, not chopping them for it) and its XP can be read; null otherwise. Techniques have levels of their own.
    /// </summary>
    static GamesByMalcs.Melvor2.Components.Experience.ExperienceComponent? TrainedBy(Game game, Step step, IGoal g)
    {
        if (g.Until != Until.Level || Techniques.Is(g.Subject)) return null;
        if (Targets.Find(game, step.Entity) is not { } action || action.Entity.DisplayName.Text != g.Subject) return null;
        return game.LeveledEntities.FirstOrDefault(s => s.DisplayName.Text == g.Subject)?.Experience;
    }

    /// <summary>The XP a skill still needs for a level, counted from <paramref name="from"/> XP (its XP now when null).</summary>
    static double XpToLevel(GamesByMalcs.Melvor2.Components.Experience.ExperienceComponent xp, double level, double? from = null)
    {
        return Math.Max(0, xp.Table.GetXpForLevel(Math.Clamp((int)level, 1, xp.LevelCap)) - (from ?? xp.Xp));
    }

    // ---------------------------------------------------------------- how long a step still takes

    /// <summary>
    /// What is left of a step's own goal, in its own unit (seconds for "for N minutes", XP for a level, counts for a
    /// mastery task); null when it cannot be counted.
    /// </summary>
    static double? Left(Game game, Step step) => step.Until switch
    {
        Until.Minutes => Math.Max(0, step.Amount * 60 - step.Seconds),
        Until.Item => Math.Max(0, step.Amount - Counted(game, step)),
        Until.Made => Math.Max(0, step.Amount - Made(step, step)),
        Until.Times => Math.Max(0, step.Amount - Times(step, step)),
        Until.Spent => Math.Max(0, step.Amount - Spent(step, step)),
        Until.Level => TrainedBy(game, step, step) is { } skill ? XpToLevel(skill, step.Amount) : null,
        Until.Mastery => Mastery.Find(step.Subject) is { Done: false } task ? task.Size - Math.Min(task.Counter?.CurrentProgress ?? 0, task.Size) : null,
        _ => null,
    };

    /// <summary>The pace a running step has kept so far: its running time and what was left when the measuring began.</summary>
    static readonly Dictionary<Step, (double Seconds, double Left)> s_pace = new();

    /// <summary>
    /// About how many seconds a step still needs at the current speed, and where the number comes from (its own pace so
    /// far, or the recipe's time). Null when it cannot be told honestly: fights, a step that stops by itself.
    /// Time spent waiting is never counted.
    /// </summary>
    public static (double Seconds, EstimateFrom From)? Estimate(Step step)
    {
        Game? game = s_game;
        if (game == null || step.IsInstant || step.Run == RunState.Done || step.HasOthers) { s_pace.Remove(step); return null; }   // (another goal may end it sooner)
        double? left;
        try { left = Left(game, step); } catch { return null; }
        if (left is not { } rest || rest <= 0) return null;
        if (step.Until == Until.Minutes) return (rest, EstimateFrom.Exact);
        if (s_pace.Count > 400) foreach (Step gone in s_pace.Keys.Where(k => !Steps.Contains(k)).ToList()) s_pace.Remove(gone);
        // Its own pace, once it has been at it for a while: what it got done in the time it ran.
        if (step.Run == RunState.Running || step.SecondsBefore > 0)
        {
            if (!s_pace.TryGetValue(step, out var start) || step.Seconds < start.Seconds || rest > start.Left) s_pace[step] = start = (step.Seconds, rest);
            double ran = step.Seconds - start.Seconds, done = start.Left - rest;
            if (ran >= 15 && done > 0) return (rest * ran / done, EstimateFrom.Pace);
        }
        else s_pace.Remove(step);
        Maker? m = MakerFor(game, step);
        return m != null && m.Seconds > 0 && ActionsFor(game, step, step, m, rest) is { } actions ? (actions * m.Seconds, EstimateFrom.Recipe) : null;
    }

    /// <summary>Where a step's time left comes from: its own number of minutes, the pace it kept, or the recipe's time.</summary>
    public enum EstimateFrom { Exact, Pace, Recipe }

    /// <summary>
    /// How many actions <paramref name="rest"/> of a goal still takes, where one counted unit is plainly known (Codex and
    /// Gemini: no guesses): items of the step's own product, actions of a recipe, a material used up, the XP of a level
    /// the step trains, a mastery task. The same count serves the time left, the forecast and "about N more".
    /// </summary>
    static double? ActionsFor(Game game, Step step, IGoal g, Maker m, double rest)
    {
        switch (g.Until)
        {
            case Until.Item or Until.Made:
                return m.PerAction > 0 && m.Product.Id == g.Subject && string.IsNullOrEmpty(step.Mode) ? Math.Ceiling(rest / m.PerAction) : null;
            case Until.Times:
                // Trees and rocks count every hit, Herblore every bottle: one count is not one of these actions.
                // A hunt counts its catches (Counts: the tries for one).
                return step.Entity == HuntingId ? Math.Ceiling(rest / Math.Max(0.01, m.Counts)) : m.Costs.Count > 0 || step.Entity == FishingId ? rest : null;
            case Until.Spent:
                int each = m.Costs.Where(c => c.Item.Id == g.Subject).Sum(c => c.Quantity);
                return each > 0 ? Math.Ceiling(rest / (each * (1 - m.Preservation))) : null;
            case Until.Level:
                double xp = XpEach(game, step);
                return xp > 0 && TrainedBy(game, step, g) != null ? Math.Ceiling(rest / xp) : null;
            case Until.Mastery:
                return Mastery.Find(g.Subject) is { } task ? task.CountsItems ? (m.PerAction > 0 ? Math.Ceiling(rest / m.PerAction) : null) : rest : null;
        }
        return null;
    }

    /// <summary>", about 640 more" after a level goal (0.24.0, asked by Drakorex on Discord): the actions still to go.</summary>
    static string ActionsToLevel(Game game, Step step, IGoal g)
    {
        if (!Targets.OnMainThread) return "";
        try
        {
            if (TrainedBy(game, step, g) is not { } skill) return "";
            double left = XpToLevel(skill, g.Amount);
            if (left <= 0) return "";
            double xp = XpEach(game, step);
            return xp > 0 ? Lang.F("progress.actions_to_level", ", about {count:N0} more", ("count", Math.Ceiling(left / xp))) : "";
        }
        catch (Exception) { return ""; }
    }

    const string FishingId = "MelvorBase:Fishing", HuntingId = "MelvorBase:Hunting";

    /// <summary>A short time for the list's Time column: "40s", "12m", "2h 5m", "3d 4h".</summary>
    public static string Short(double seconds)
    {
        double s = Math.Max(0, seconds);
        if (s < 59.5) return Lang.F("window.short_s", "{s:0}s", ("s", Math.Max(1, Math.Round(s))));
        if (s < 5370) return Lang.F("window.short_m", "{m:0}m", ("m", Math.Round(s / 60)));
        if (s < 172800) { double h = Math.Floor(s / 3600), m = Math.Round((s - h * 3600) / 60); if (m >= 60) { h++; m = 0; } return Lang.F("window.short_hm", "{h:0}h {m:0}m", ("h", h), ("m", m)); }
        double d = Math.Floor(s / 86400), hours = Math.Round((s - d * 86400) / 3600);
        if (hours >= 24) { d++; hours = 0; }
        return Lang.F("window.short_dh", "{d:0}d {h:0}h", ("d", d), ("h", hours));
    }

    // ---------------------------------------------------------------- the bank, step by step through the queue

    /// <summary>
    /// What the bank holds as the queue's steps run, one after the other, from what it holds now. One forecast serves the
    /// list's "may run short of" warning and the planner (which must not count the ore an earlier step will use).
    /// <see cref="Stock"/> is the best guess for every item a step touched; <see cref="Unsure"/> holds the items whose
    /// number is only a guess (a side product, a step with no plain end, another lane), which are never warned about,
    /// and <see cref="Lost"/> is set once a step may bring in anything at all (a fight, a "go to"): no warning after it
    /// is a fact (Codex and Gemini).
    /// </summary>
    internal sealed class Forecast
    {
        public readonly Dictionary<string, double> Stock = new();
        public readonly HashSet<string> Unsure = new();
        public readonly Dictionary<Step, string> Short = new();
        /// <summary>A skill's XP once the level steps before have run (26 to 28, then 28 to 30 starts at 28).</summary>
        public readonly Dictionary<string, double> XpThen = new();
        public bool Lost;
        /// <summary>Only the bank counts, never what is worn or in a toolbelt (the planner: worn items are not ingredients).</summary>
        public bool BankOnly;
    }

    /// <summary>
    /// Runs the forecast over <paramref name="steps"/>. <paramref name="thisRound"/>: a finished step makes nothing more
    /// (the warnings); otherwise a finished step whose lane starts over counts again (the planner, which adds after the
    /// whole queue). <paramref name="warn"/> fills <see cref="Forecast.Short"/>.
    /// </summary>
    internal static Forecast Foresee(Game game, IEnumerable<Step> steps, bool thisRound, bool warn, Forecast? into = null)
    {
        Forecast f = into ?? new Forecast();
        Walk(game, f, steps, thisRound, warn, 0);
        return f;
    }

    /// <summary>What "the bank holds" by now in the forecast: its number, else what the bank holds (with what is worn, as goals read it, unless <see cref="Forecast.BankOnly"/>).</summary>
    static double Have(Game game, Forecast f, string id) =>
        f.Stock.TryGetValue(id, out double n) ? n : ItemOf(game, id) is { } item ? f.BankOnly ? Bank(game)?.Inventory.GetQuantity(item) ?? 0 : Holds(game, item) : 0;

    static void Walk(Game game, Forecast f, IEnumerable<Step> steps, bool thisRound, bool warn, int depth)
    {
        foreach (Step step in steps)
        {
            // A step that is over makes nothing more this round; after the queue, only when its lane comes round again.
            if (step.Run == RunState.Done && (thisRound || (Running || Paused) && !LaneRepeats(LaneOf(step)))) continue;
            if (step.IsSwitch) { f.Lost = true; return; }   // the queue goes on with another one: nothing after it is this queue's
            // An "only if" by its turn, as far as the forecast knows (a level as it is now); a step that has started carries on.
            bool? taken = step.If is { } condition && !step.Ran && step.SecondsBefore <= 0 ? WouldHold(game, f, condition) : true;
            if (taken == false) continue;
            if (step.IsSell || step.IsOpen)
            {
                // (both keep Amount in the bank and take the rest; what a chest gives is a matter of chance)
                if (step.Amount >= 0) f.Stock[step.TargetId] = Math.Min(Have(game, f, step.TargetId), step.Amount);
                if (step.IsOpen) { MakerFor(game, step); foreach (Item drop in MakesOf(step)) f.Unsure.Add(drop.Id); }
                continue;
            }
            if (step.IsEquip) { Equipped(game, f, step); continue; }
            if (step.IsUnequip) { f.Unsure.Add(step.TargetId); continue; }   // (what comes back to the bank is not foreseen)
            if (step.IsCall) { Called(game, f, step, thisRound, warn, depth); continue; }
            if (step.IsInstant) continue;
            Worked(game, f, step, taken == null, warn);
        }
    }

    /// <summary>An "only if" as the forecast sees it: null when it reads an item whose number is only a guess.</summary>
    static bool? WouldHold(Game game, Forecast f, Goal c)
    {
        if (IfReadsNow(c.Until)) return IfHolds(game, c);
        if (f.Unsure.Contains(c.Subject) || IfIsRelative(c.Until) && f.Unsure.Contains(c.Than ?? "")) return null;
        if (ItemOf(game, c.Subject) == null || IfIsRelative(c.Until) && ItemOf(game, c.Than ?? "") == null) return false;   // (something this game lacks never holds)
        return Holds(c.Until, Have(game, f, c.Subject), IfIsRelative(c.Until) ? Have(game, f, c.Than ?? "") : c.Amount);
    }

    /// <summary>
    /// An Equip step: with "worn counts as in the bank" nothing the goals read changes; otherwise a stack or a toolbelt
    /// leaves its kept number in the bank and one piece of gear leaves one fewer. Food, bait and loadouts take what
    /// their box takes: not foreseen.
    /// </summary>
    static void Equipped(Game game, Forecast f, Step step)
    {
        if (step.IsFood || step.IsBait || step.TargetId.StartsWith(Step.LoadoutPrefix, StringComparison.Ordinal)) { f.Unsure.Add(step.TargetId); return; }
        if (CountWorn && !f.BankOnly) return;
        double have = Have(game, f, step.TargetId);
        f.Stock[step.TargetId] = step.Subject is "stack" or Step.ToolbeltStack ? Math.Min(have, Math.Max(0, step.Amount)) : Math.Max(0, have - 1);
    }

    /// <summary>
    /// A "Run a saved queue" step: its queue's steps, as many times as its goal says when that is a number of times (once
    /// otherwise, and then what comes after is not judged: how many runs a goal on the bank or a level takes is not foreseen).
    /// </summary>
    static void Called(Game game, Forecast f, Step step, bool thisRound, bool warn, int depth)
    {
        if (depth >= MaxCalls || GetPreset(step.TargetId) is not { } preset) { f.Lost = true; return; }
        int runs = step.Until == Until.Times ? (int)Math.Clamp(step.Amount - Times(step, step), 0, 100) : 1;
        for (int r = 0; r < runs; r++) Walk(game, f, preset.Steps.Select(Copy), thisRound: true, warn: false, depth + 1);
        if (step.Until is not (Until.Stops or Until.Times) || step.HasOthers) f.Lost = true;
    }

    /// <summary>
    /// A skill's step: how many actions it still takes by its own goal (<see cref="ActionsFor"/>), its materials taken
    /// off (preservation counted) and its product added, as far as the materials go. A step with a second goal, or an
    /// "only if" that may or may not hold, may end sooner: its materials are counted in full (never too few) and what it
    /// makes is not counted on.
    /// </summary>
    static void Worked(Game game, Forecast f, Step step, bool maybe, bool warn)
    {
        Maker? m = MakerFor(game, step);
        if (m == null) { f.Lost = true; return; }   // a step that may bring in anything at all (a fight's drops)
        string product = m.Product.Id;
        foreach (Item made in MakesOf(step))
            if (made.Id != product) f.Unsure.Add(made.Id);   // (a spot's other fish, side products: amounts not known)
        double? actions = null;
        if (step.Entity != HuntingId)   // (a hunt: any trap will do, and the catch is a matter of chance)
        {
            double? rest = step.Until switch
            {
                Until.Item when product == step.Subject => Math.Max(0, step.Amount - (step.Ran ? Counted(game, step) : Have(game, f, product))),
                Until.Level when TrainedBy(game, step, step) is { } skill => XpLeft(f, skill, step),
                _ => Left(game, step),
            };
            if (rest is { } r) actions = r <= 0 ? 0 : ActionsFor(game, step, step, m, r);
        }
        if (actions is not { } n)
        {
            // No plain end: what it makes and uses is not judged from here on.
            f.Unsure.Add(product);
            foreach (string id in UsedBy(game, step, m)) f.Unsure.Add(id);   // (a hunt: also its own trap and bait)
            return;
        }
        bool exact = !maybe && !step.HasOthers;
        double possible = n;
        string? warning = null;
        foreach ((Item item, int quantity) in m.Costs)
        {
            double need = n * quantity * (1 - m.Preservation), have = Have(game, f, item.Id);
            // (one batch needs the whole cost however lucky the preservation is)
            if (warn && exact && !f.Lost && !f.Unsure.Contains(item.Id) && warning == null && (have + 0.5 < need || n >= 1 && have < quantity))
                warning = Lang.F("queue.may_run_short", "may run short of {item}: ~{need:N0} needed, ~{have:N0} by then",
                    ("item", item.DisplayName.GetPluralText(2)), ("need", Math.Max(quantity, Math.Ceiling(need))), ("have", Math.Floor(have)));
            if (exact && quantity > 0) possible = Math.Min(possible, have / (quantity * (1 - m.Preservation)));
        }
        if (warning != null) f.Short[step] = warning;
        possible = Math.Max(0, possible);
        foreach ((Item item, int quantity) in m.Costs)
            f.Stock[item.Id] = Math.Max(0, Have(game, f, item.Id) - possible * quantity * (1 - m.Preservation));
        if (!exact || !string.IsNullOrEmpty(step.Mode)) { f.Unsure.Add(product); return; }   // (the anvil's way of making gives none of the product)
        double gained = Have(game, f, product) + possible * m.PerAction;
        f.Stock[product] = step.Until == Until.Item && product == step.Subject ? Math.Min(gained, Math.Max(step.Amount, Have(game, f, product))) : gained;
    }

    /// <summary>What a step uses up: a hunt its own trap and bait (its maker's trap is any one), anything else its costs.</summary>
    static IEnumerable<string> UsedBy(Game game, Step s, Maker m) => s.Entity == HuntingId && Targets.Find(game, s.Entity) is { } hunt
        ? Targets.Ingredients(hunt, s.Target) : m.Costs.Select(c => c.Item.Id);

    /// <summary>The XP a level step still needs, starting where the level steps before it for the same skill end.</summary>
    static double XpLeft(Forecast f, GamesByMalcs.Melvor2.Components.Experience.ExperienceComponent skill, Step step)
    {
        double from = Math.Max(skill.Xp, f.XpThen.GetValueOrDefault(step.Subject));
        double left = XpToLevel(skill, step.Amount, from);
        f.XpThen[step.Subject] = from + left;
        return left;
    }

    // ---------------------------------------------------------------- will a step find its materials?

    /// <summary>
    /// Steps that may run short of a material this round, with the line to show: the steps still to come in each lane,
    /// in order, from what the bank holds now (<see cref="Foresee"/>). Only what can be counted is judged; anything
    /// another lane makes or uses runs beside this one and is not judged at all, so a warning is never a guess.
    /// </summary>
    public static Dictionary<Step, string> Shortages()
    {
        var found = new Dictionary<Step, string>();
        Game? game = s_game;
        if (game == null || Steps.Count == 0) return found;
        try
        {
            foreach (int lane in Steps.Select(LaneOf).Distinct())
            {
                var f = new Forecast();
                foreach (Step other in Steps.Where(s => LaneOf(s) != lane && !s.IsInstant))
                {
                    if (MakerFor(game, other) is not { } om) { f.Lost = true; continue; }
                    foreach (Item made in MakesOf(other)) f.Unsure.Add(made.Id);
                    foreach (string id in UsedBy(game, other, om)) f.Unsure.Add(id);
                }
                // (0.25.0, Gemini) A step that runs now comes first, also when a step was put above it ("Add at the top", a move):
                // it finishes before that one starts, so what it makes counts for it. Not in a paused queue (Start goes from the top).
                bool running = Running;
                Foresee(game, Steps.Where(s => LaneOf(s) == lane).OrderBy(s => running && s.Run == RunState.Running ? 0 : 1), thisRound: true, warn: true, f);
                foreach (var (step, line) in f.Short) found[step] = line;
            }
        }
        catch (Exception e) { Trace("shortages: " + e.Message); }
        return found;
    }
}
