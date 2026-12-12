using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Components.Actions;
using GamesByMalcs.Melvor2.Components.CombatAreas;
using GamesByMalcs.Melvor2.Components.CombatLoot;
using GamesByMalcs.Melvor2.Components.ArtisanAction;
using GamesByMalcs.Melvor2.Components.CraftingAction;
using GamesByMalcs.Melvor2.Components.Statistics;
using GamesByMalcs.Melvor2.Conditions;
using GamesByMalcs.Melvor2.Data;
using GamesByMalcs.Melvor2.Data.DropTables;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;
using GamesByMalcs.Melvor2.Entities.Bank;
using GamesByMalcs.Melvor2.Entities.Combat;
using GamesByMalcs.Melvor2.Entities.Cooking;
using GamesByMalcs.Melvor2.Entities.Firemaking;
using GamesByMalcs.Melvor2.Entities.Fishing;
using GamesByMalcs.Melvor2.Entities.Herblore;
using GamesByMalcs.Melvor2.Entities.Hunting;
using GamesByMalcs.Melvor2.Entities.Mining;
using GamesByMalcs.Melvor2.Entities.Thieving;
using GamesByMalcs.Melvor2.Entities.Woodcutting;

namespace ActionQueue;

/// <summary>One way to get an item: a tree, a rock, a fishing spot, a recipe. All numbers are per action.</summary>
public sealed class Maker
{
    public GameEntity Entity = null!;
    public ActionComponent Action = null!;
    public Target Target = null!;
    public Item Product = null!;
    /// <summary>How many of the product one action gives on average, with the character's current bonuses.</summary>
    public double PerAction;
    public List<(Item Item, int Quantity)> Costs = new();
    public List<(string Currency, long Quantity)> Money = new();
    /// <summary>Seconds one action takes at normal game speed; 0 when it cannot be told in advance.</summary>
    public double Seconds;
    /// <summary>XP one try gives on average, with the character's current bonuses (0.24.0); 0 when not known (only
    /// crafting recipes know it: what gathering gives per tree or rock is not the same thing as one action here).</summary>
    public double Xp;
    /// <summary>False when the yield is a matter of chance (fishing, cooking that can fail...).</summary>
    public bool Certain = true;
    /// <summary>
    /// The chance that one action gives anything at all (a hunt's try that catches the animal and the item drops);
    /// 1 when unknown. <see cref="PerAction"/> already counts it in; the planner also uses it to plan enough tries.
    /// </summary>
    public double Chance = 1;
    /// <summary>
    /// How many of the game's "times" one action is (0.24.0): a hunt's try counts only when it catches the animal, so
    /// its catch chance; 1 for everything else. "Done this many times" and a plan by times count in those.
    /// </summary>
    public double Counts = 1;
    /// <summary>True when the product is what this action is mainly for (not a side product).</summary>
    public bool Main = true;
    /// <summary>
    /// True while the game does not show this action on its skill page (a quest target outside its quest step).
    /// A plan never uses it; it is still known, so a step already in the queue can be followed.
    /// </summary>
    public bool Hidden;
    /// <summary>The chance that an action keeps its materials (0..1), with the character's current bonuses (0.21.0).</summary>
    public double Preservation;
    /// <summary>
    /// True for a chest, bag or other item that is opened from the bank (0.24.0): <see cref="Target"/> is the chest,
    /// its one cost the chest itself, and <see cref="Action"/> is null (no skill does it; an Open step does).
    /// </summary>
    public bool Opens;
    /// <summary>The chest when <see cref="Opens"/>; its requirements decide whether it can be opened now.</summary>
    public Item? Chest;

    public string Name => Opens ? "Open: " + Target.Name : $"{Entity.DisplayName.Text}: {Target.Name}";
    /// <summary>
    /// A chest or a fight (0.24.0): used for the plan's own item when picked under "made with", or when nothing else gets
    /// it; never chosen by itself for a material (a fight is not started for some bones, nor a chest hunted for sticks).
    /// </summary>
    public bool OnlyAsked => Opens || Action is CombatActionComponent;
    /// <summary>Names this way of making across calls to <see cref="Planner.Makers"/> (each call makes new makers).</summary>
    public string Key => (Opens ? Step.OpenEntity : Entity.Id) + "|" + Target.Id + "|" + Target.Extra;
}

/// <summary>One item of a plan: how many the bank must hold, how many it holds, and how the rest is made.</summary>
public sealed class PlanLine
{
    public Item Item = null!;
    public Maker? Maker;
    public long Need, Have, Missing, Actions;
    public double Seconds;
    /// <summary>What this step adds to the bank's worth in gold (what it makes less what it uses up), at sell prices.</summary>
    public double Net;
    /// <summary>Why this line may not work as it is (its action is still locked); empty when fine.</summary>
    public string Problem = "";
    /// <summary>
    /// A material needed again by a step that comes before it (the plan goes round: snares for the hunt that brings the
    /// sticks for the snares). The bank has to hold it from the start.
    /// </summary>
    public bool Loop;
    /// <summary>The last line of a "Use up" plan: the action that uses the item up (0.24.0).</summary>
    public bool Consumes;
    /// <summary>
    /// An Open step that is not needed by the numbers but helps (0.24.0): the hunt before it brings back survey finds
    /// that can hold what the plan needs (seeds), so opening them may save hunting. It plans nothing itself.
    /// </summary>
    public bool Bonus;

    public string ItemName => Item.DisplayName.GetPluralText(1);
}

public sealed class PlanResult
{
    public Item Item = null!;
    /// <summary>How many the bank must hold in the end.</summary>
    public long Own;
    /// <summary>The number the player typed, and whether it meant "this many more" (true) or "this many in total".</summary>
    public long Asked;
    public bool More;
    /// <summary>The steps in the order they must run: what is gathered first, the wanted item last.</summary>
    public List<PlanLine> Steps = new();
    /// <summary>Missing items that no skill on the queue can make: the player has to bring them.</summary>
    public List<PlanLine> Supply = new();
    /// <summary>Materials the plan needs and the bank already holds enough of: no step, but worth showing.</summary>
    public List<PlanLine> Covered = new();
    /// <summary>Planned from nothing: the bank was not counted, every material has its step.</summary>
    public bool Everything;
    /// <summary>What the bank held (and the queue would make) of the item before the plan: a "then sell them" keeps it.</summary>
    public long StockBefore;
    public Dictionary<string, long> Money = new();
    public double Seconds;
    public int UnknownTimes;
    /// <summary>What the plan adds to the bank's worth in gold (all steps together), and whether it could be worked out.</summary>
    public double Net;
    public bool NetKnown;
    /// <summary>Set when there is nothing to add (already owned, cannot be made).</summary>
    public string Problem = "";
    /// <summary>"Made with": the way the item itself is got (a <see cref="Maker.Key"/>), null for the best way.</summary>
    public string? Via;
    /// <summary>
    /// "Use up" (0.24.0): the plan is to use up <see cref="Asked"/> of the item (burn 10,000 Oak Logs), by the action
    /// in its last line; the steps before it get the item (and the action's other materials).
    /// </summary>
    public bool UseUp;
    /// <summary>Ways the player picked for materials (item id to a <see cref="Maker.Key"/>; 0.24.0), null for none.</summary>
    public IReadOnlyDictionary<string, string>? Ways;
    /// <summary>The way the item itself is got in this plan (a <see cref="Maker.Key"/>; null when nothing makes it).</summary>
    public string? Made;
    /// <summary>
    /// A plan for a mastery task (0.24.0): the item is made until the task is complete, and <see cref="Times"/> is
    /// how many more times its recipe has to be done (what the task counts), whatever doubling adds.
    /// </summary>
    public Mastery.Task? Task;
    /// <summary>
    /// "Make" counted in times the recipe is done (0.24.0, "doubles don't count"): the item's step runs that many times,
    /// so what doubling adds comes on top instead of ending it early. <see cref="Times"/> is the number asked for.
    /// </summary>
    public bool ByTimes;
    /// <summary>With <see cref="Task"/>, <see cref="ByTimes"/> or <see cref="Level"/>: how many more times the item's recipe is done.</summary>
    public long Times;
    /// <summary>
    /// A plan to a skill level (0.24.0, asked by Drakorex on Discord): the item is made until <see cref="Skill"/> (its
    /// name, as a level goal names it) reaches this level, and <see cref="Times"/> is how many times its recipe gives
    /// the XP for it, counted from the level the queue's earlier steps for that skill reach. 0 for other plans.
    /// </summary>
    public int Level;
    public string Skill = "";
    /// <summary>With <see cref="Level"/>: the way gives XP the plan cannot tell (gathering): one step until the level, no count.</summary>
    public bool XpUnknown;
    /// <summary>An unlock checkpoint the plan works to (0.24.0; its words): the item's step is "make N more" (what the
    /// checkpoint counts is what is gained, not what the bank holds).</summary>
    public string? Unlock;
}

/// <summary>
/// Works out what it takes to own N of an item: follows the recipes back to what is gathered, takes off what the
/// bank already holds (and what the steps already in the queue will leave behind), and turns the result into
/// ordinary queue steps. Nothing here changes the game; it only reads it.
/// </summary>
public static class Planner
{
    /// <summary>Extra actions planned when the yield is a matter of chance, so a little bad luck does not leave the plan short.</summary>
    const double LuckMargin = 1.10;

    // ---------------------------------------------------------------- what makes what

    /// <summary>
    /// XP one action gives with the character's bonuses, as the game's "Skill XP gained per action" tooltip shows it
    /// (0.24.0). The live value reads 0 for a recipe that is not selected (Firemaking): then base XP plus the flat and
    /// percent XP bonuses, and the given base XP if even that cannot be read.
    /// </summary>
    static double XpOf(GamesByMalcs.Melvor2.Components.Experience.ExperienceStats? e, double baseXp)
    {
        if (e == null) return baseXp;
        try { if (e.XpToAdd.Value is > 0 and var live) return live; } catch (Exception) { }
        try
        {
            double b = e.BaseXp.Value > 0 ? e.BaseXp.Value : baseXp;
            // the game's own sum: the percent bonus is a share (0.13 for +13%)
            return (b + e.FlatXPGained.Total.Value) * (1 + e.PercentXPGained.Total.Value);
        }
        catch (Exception) { return baseXp; }
    }

    /// <summary>
    /// XP one action of a step gives now, with the character's bonuses (0.24.0), or 0 when it cannot be told. The same
    /// reading the planner's "Skill level" uses, for any action: also Astrology, which makes no item for a plan to start
    /// from (a study of a constellation). Not used by the window yet: kept for a step's "until level" forecast.
    /// </summary>
    public static double XpPerAction(Game game, ActionComponent action, Target target)
    {
        if (action is GamesByMalcs.Melvor2.Entities.Astrology.AstrologyActionComponent astrology)
        {
            var star = astrology.ActiveConstellations.FirstOrDefault(c => c.Key.Id == target.Id);
            if (star.Value == null) return 0;
            try { return XpOf(star.Value.Stats.Experience, star.Key.BaseExperience); } catch (Exception) { return 0; }
        }
        return Makers(game).Values.SelectMany(l => l).Where(m => m.Action == action && m.Target.Id == target.Id).Select(m => m.Xp).DefaultIfEmpty(0).Max();
    }

    /// <summary>
    /// The smallest chance a try is planned with. Since 0.24.0 the same tiny floor everywhere (it was 1% for most
    /// sources): with 1% a 0.1% chest drop was planned with ten times too few tries.
    /// </summary>
    const double MinChance = 1e-6;

    static Game? s_makersGame;
    static long s_makersAt;
    static Dictionary<Item, List<Maker>>? s_makers;

    /// <summary>
    /// Every way to get every item. Kept for two seconds (0.24.0): the open planner works its plan out every second and
    /// each step that rechecks its number does it again, and reading every enemy's drops and every chest is not cheap.
    /// Bonuses and unlocks change slowly; whether a way is locked is looked at by each plan anyway.
    /// </summary>
    public static Dictionary<Item, List<Maker>> Makers(Game game)
    {
        long now = Environment.TickCount64;
        if (s_makers != null && ReferenceEquals(s_makersGame, game) && now - s_makersAt < 2000) return s_makers;
        Dictionary<Item, List<Maker>> made = BuildMakers(game);
        (s_makers, s_makersGame, s_makersAt) = (made, game, now);
        return made;
    }

    static Dictionary<Item, List<Maker>> BuildMakers(Game game)
    {
        var all = new List<Maker>();
        foreach ((GameEntity entity, ActionComponent action) in Targets.Skills(game))
        {
            int from = all.Count;
            try { Collect(entity, action, all); }
            catch (Exception e) { Queue.Log($"Planner: {entity.DisplayName.Text} could not be read: {e.Message}"); }
            HashSet<string> hidden = Catalog.HiddenIds(game, action);
            for (int i = from; i < all.Count; i++) all[i].Hidden = hidden.Contains(all[i].Target.Id);
        }
        try { Chests(game, all); }
        catch (Exception e) { Queue.Log($"Planner: the chests could not be read: {e.Message}"); }
        var index = new Dictionary<Item, List<Maker>>();
        foreach (Maker m in all)
        {
            if (m.PerAction <= 0) continue;
            if (!index.TryGetValue(m.Product, out List<Maker>? list)) index[m.Product] = list = new List<Maker>();
            list.Add(m);
        }
        return index;
    }

    static void Collect(GameEntity entity, ActionComponent action, List<Maker> list)
    {
        Maker New(string id, string name, Item product, double perAction, double seconds, bool certain = true, bool main = true) =>
            new() { Entity = entity, Action = action, Target = new Target(id, name), Product = product, PerAction = perAction, Seconds = seconds, Certain = certain, Main = main };

        // What an action gives now and then besides its product (each with its chance), <paramref name="per"/> times an action.
        void Extras(string id, string name, IEnumerable<ItemQuantityChance>? products, double per, double seconds)
        {
            foreach (ItemQuantityChance p in products ?? Array.Empty<ItemQuantityChance>())
            {
                double chance = Math.Clamp(p.Chance, 0, 1);
                if (chance <= 0) continue;
                Maker maker = New(id, name, p.Item, p.Quantity * chance * per, seconds, certain: false, main: false);
                maker.Chance = Math.Clamp(1 - Math.Pow(1 - chance, Math.Max(1, per)), MinChance, 1);
                list.Add(maker);
            }
        }

        switch (action)
        {
            case WoodcuttingActionComponent c:
                // A tree takes one hit per point of health (bonus damage only makes it faster), then gives its logs.
                // Since 0.24.0 also what a tree gives now and then (Sticks from a Flax Bush), per cut and per hit.
                foreach ((WoodcuttingRecipe recipe, WoodcuttingTree tree) in c.Trees)
                {
                    double health = tree.Stats.MaxHealth.Value, seconds = health * tree.Stats.Interval.Value / 1000.0;
                    Maker cut = New(recipe.Id, recipe.DisplayName.Text, recipe.Product.Item, tree.Stats.ProductQuantity.Value, seconds);
                    // XP per full cut (0.24.0, for "Skill level"): the game's "Skill XP gained per action" (96 for a Yew
                    // Tree at Drakorex's bonuses; per hit it would be ~345k/hr, so it is per cut). The base XP if the live value reads 0.
                    cut.Xp = XpOf(tree.Stats.Experience, recipe.BaseExperience);
                    list.Add(cut);
                    Extras(recipe.Id, recipe.DisplayName.Text, recipe.RandomProductsPerCut, 1, seconds);
                    Extras(recipe.Id, recipe.DisplayName.Text, recipe.RandomProductsPerHit, health, seconds);
                }
                break;

            case MiningActionComponent c:
                foreach ((MiningRecipe recipe, MiningRock rock) in c.Rocks)
                {
                    double hits = MiningHits(rock.Stats.RockBreakChance.Value, rock.Stats.MinimumProspecting.Value);
                    Maker ore = New(recipe.Id, recipe.DisplayName.Text, recipe.Product.Item, rock.Stats.ProductQuantity.Value,
                        hits <= 0 ? 0 : hits * rock.Stats.Interval.Value / 1000.0);
                    ore.Xp = XpOf(rock.Stats.Experience, recipe.BaseExperience);   // (per rock broken, like a tree: Drakorex)
                    list.Add(ore);
                    if (hits > 0) Extras(recipe.Id, recipe.DisplayName.Text, recipe.RandomProductsPerHit, hits, hits * rock.Stats.Interval.Value / 1000.0);   // (gems, since 0.24.0)
                }
                break;

            case CombatActionComponent { Entity: CombatEntity combat }:
                // A fight (0.24.0): what a kill drops, as the monster's page shows it. The time of a kill depends on the
                // fight, so none is promised; and a fight is only planned when asked for (see Maker.OnlyAsked).
                foreach (BaseCombatArea area in combat.Areas.ActiveAreas.Keys)
                {
                    if (area is not CombatArea normal) continue;
                    foreach (Enemy enemy in normal.Enemies)
                    {
                        string id = enemy.Id, name = $"{enemy.DisplayName.Text}  ({area.DisplayName.Text})";
                        foreach (var (item, perKill, chance) in Drops(enemy.Drops))
                        {
                            if (perKill <= 0) continue;
                            Maker maker = New(id, name, item, perKill, 0, certain: chance >= 1, main: false);
                            maker.Target = new Target(id, name, area.Id);
                            maker.Chance = Math.Clamp(chance, MinChance, 1);
                            list.Add(maker);
                        }
                    }
                }
                // A dungeon (0.24.0): what a clear gives (Hobgolbin Chests from the Hobgolbin Camp), one clear per action.
                foreach (Dungeon dungeon in combat.Areas.ActiveAreas.Keys.OfType<Dungeon>())
                    foreach (var (item, perClear, chance) in Drops(dungeon.Rewards))
                    {
                        Maker maker = New(dungeon.Id, $"Dungeon: {dungeon.DisplayName.Text}", item, perClear, 0, certain: chance >= 1, main: false);
                        maker.Target = new Target(dungeon.Id, $"Dungeon: {dungeon.DisplayName.Text}", Targets.Dungeon);
                        maker.Chance = Math.Clamp(chance, MinChance, 1);
                        list.Add(maker);
                    }
                break;

            case FishingActionComponent c:
                foreach (ActiveFishingRecipe recipe in c.Locations.Values.SelectMany(l => l.Recipes))
                {
                    var products = recipe.Recipe.RandomProducts.Items.ToList();
                    double weights = products.Sum(p => (double)p.Weight);
                    if (weights <= 0) continue;
                    (double min, double max) = recipe.Stats.Interval.Value;
                    double top = products.Max(p => (double)p.Weight);
                    // XP per try (0.24.0): the game gives it for every try, junk too. A try that misses the fish brings junk,
                    // unless the junk re-roll chance turns it into a fish after all.
                    double fishXp = XpOf(recipe.Stats.Experience, recipe.Recipe.BaseExperience);
                    double fishChance = Math.Clamp(recipe.Stats.FishChance.Value, 0, 1), reroll = 0;
                    try { reroll = Math.Clamp(recipe.Stats.JunkRerollChance.Total.Value, 0, 1); } catch (Exception) { }
                    double fishes = fishChance + (1 - fishChance) * reroll;
                    foreach (FishingProduct p in products)
                    {
                        Maker fish = New(recipe.Recipe.Id, recipe.Recipe.DisplayName.Text, p.Item,
                            fishes * p.Weight / weights * (p.MinQuantity + p.MaxQuantity) / 2.0,
                            (min + max) / 2000.0, certain: false, main: p.Weight >= top);
                        fish.Xp = fishXp;
                        list.Add(fish);
                    }
                    // Since 0.24.0 also the spot's special finds (Rope...) and its junk. The game tries the specials from the
                    // rarest up and stops at the first found, then may find a second the same way (its own code).
                    double second = 0, notYet = 1;
                    try { second = Math.Clamp(recipe.Stats.SecondSpecialItemChance.Total.Value, 0, 1); } catch (Exception) { }
                    foreach (ItemQuantityChance sp in (recipe.Stats.SpecialProductChances?.Values.Select(v => v.Value) ?? Array.Empty<ItemQuantityChance>()).OrderBy(v => v.Chance))
                    {
                        double found = notYet * Math.Clamp(sp.Chance, 0, 1);
                        notYet -= found;
                        if (found <= 0) continue;
                        Maker special = New(recipe.Recipe.Id, recipe.Recipe.DisplayName.Text, sp.Item, found * sp.Quantity * (1 + (1 - notYet) * second), (min + max) / 2000.0, certain: false, main: false);
                        special.Chance = Math.Clamp(found, MinChance, 1);
                        list.Add(special);
                    }
                    double junk = 1 - fishes;
                    if (recipe.Recipe.JunkItem is { } junkItem && junk > 0)
                    {
                        Maker j = New(recipe.Recipe.Id, recipe.Recipe.DisplayName.Text, junkItem, junk, (min + max) / 2000.0, certain: false, main: false);
                        j.Chance = Math.Clamp(junk, MinChance, 1);
                        list.Add(j);
                    }
                }
                break;

            case ThievingActionComponent c:
                // Thieving (0.24.0): what a successful steal drops, common and rare (as the target's page shows it). A
                // heist's completion drops count once per its stages.
                // A try's time (0.24.0, asked by Drakorex on Discord): the interval, plus a stun after a failed try
                // unless it is avoided, on average. Food eaten and hitpoints are not counted.
                foreach ((ThievingRecipe recipe, ActiveThievingRecipe active) in c.ActiveRecipes)
                {
                    double success = 1, common = recipe.BaseCommonLootChance, rare = recipe.BaseRareLootChance, stages = Math.Max(1, recipe.Stages), seconds = 0;
                    try { success = Math.Clamp(active.Stats.SuccessChance.Value, 0, 1); common = active.Stats.CommonLootChance.Value; rare = active.Stats.RareLootChance.Value; stages = Math.Max(1, active.Stats.MaxStages.Value); } catch (Exception) { }
                    // A heist's stages: a skip chance moves two on (the game's code), so fewer steals end one.
                    try { if (stages > 1) stages = Math.Max(1, stages / (1 + Math.Clamp(active.Stats.SkipStageChance.Total.Value, 0, 1))); } catch (Exception) { }
                    try
                    {
                        double avoid = active.Stats.StunAvoidanceChance.Total.Value;   // (a share, 0.1 for 10%)
                        seconds = (active.Stats.Interval.Value + (1 - success) * (1 - Math.Clamp(avoid, 0, 1)) * active.Stats.StunInterval.Value) / 1000.0;
                    }
                    catch (Exception) { seconds = 0; }
                    // XP only when a steal ends the target's last stage (the game's code): every successful steal for a
                    // one-stage target, once a heist for the others.
                    double thievingXp = 0;
                    try { thievingXp = XpOf(active.Stats.Experience, recipe.BaseExperience) * success / stages; } catch (Exception) { }
                    var drops = new List<(Item Item, double Per, double Chance)>();
                    void Table(GamesByMalcs.Melvor2.Random.IReadOnlyWeightedTable<WeightedItemDrop>? table, double chance)
                    {
                        double total = table?.TotalWeight ?? 0;
                        if (total <= 0 || chance <= 0) return;
                        foreach (WeightedItemDrop d in table!.Items)
                            drops.Add((d.Item, success * chance * d.Weight / total * (d.MinQuantity + d.MaxQuantity) / 2.0, success * chance * d.Weight / total));
                    }
                    Table(recipe.CommonDropTable, Math.Clamp(common, 0, 1));
                    Table(recipe.RareDropTable, Math.Clamp(rare, 0, 1));
                    Table(recipe.CompletionDropTable, 1 / stages);
                    foreach (var (item, per, chance) in drops.GroupBy(d => d.Item).Select(g => (g.Key, g.Sum(d => d.Per), Math.Min(1, g.Sum(d => d.Chance)))))
                    {
                        if (per <= 0) continue;
                        Maker m = New(recipe.Id, recipe.DisplayName.Text, item, per, seconds, certain: false, main: false);
                        m.Xp = thievingXp;
                        m.Chance = Math.Clamp(chance, MinChance, 1);
                        list.Add(m);
                    }
                }
                break;

            case AgilityActionComponent c:
                // Agility (0.24.0): what a lap of a course gives (Arena Reward Tokens), once per lap.
                foreach (AgilityCourse course in c.Courses.Keys)
                    foreach (ItemQuantity reward in course.CompletionRewards?.Items ?? (IEnumerable<ItemQuantity>)Array.Empty<ItemQuantity>())
                    {
                        if (reward.Quantity <= 0) continue;
                        // A lap's time: each obstacle's interval, tried again until it is passed (the game's code).
                        double lapTime = 0;
                        try { if (c.Courses[course].SelectedPath is { } run) lapTime = run.Obstacles.Sum(o => o.Stats.Interval.Value / Math.Max(0.05, o.GetSuccessChance())) / 1000.0; } catch (Exception) { lapTime = 0; }
                        Maker lap = New(course.Id, course.DisplayName.Text, reward.Item, reward.Quantity, lapTime, main: false);
                        // XP per lap completed (0.24.0, Drakorex): the path chosen on the course
                        try { if (c.Courses[course].SelectedPath is { } path) lap.Xp = XpOf(path.Stats.Experience, path.Path.BaseExperience); } catch (Exception) { }
                        list.Add(lap);
                    }
                // An obstacle's reward (0.24.0, read from the game's code): a lap ends by picking one of the path's
                // obstacles at random and rolling its rewards. Only the commonest can come out (the roll keeps the last
                // that fits), with the rewards' chances added up. It is handed over when that obstacle is passed next lap,
                // and lost if any obstacle up to it fails first, unless that obstacle keeps rewards on a fail.
                foreach (AgilityCourse course in c.Courses.Keys)
                {
                    var rewards = new Dictionary<Item, (double Per, double Chance)>();
                    double lapTime = 0, lapXp = 0;
                    try
                    {
                        if (c.Courses[course].SelectedPath is not { } run || run.Obstacles.Count == 0) continue;
                        lapTime = run.Obstacles.Sum(o => o.Stats.Interval.Value / Math.Max(0.05, o.GetSuccessChance())) / 1000.0;
                        try { lapXp = XpOf(run.Stats.Experience, run.Path.BaseExperience); } catch (Exception) { }
                        double kept = 1;
                        foreach (ActiveAgilityObstacle o in run.Obstacles)
                        {
                            if (o.Stats.KeepObstacleRewardOnFail.Total.Value <= 0) kept *= Math.Clamp(o.GetSuccessChance(), 0, 1);
                            var table = o.Stats.ObstacleRewards.Values.Select(v => v.Value).OrderBy(v => v.Chance).ToList();
                            if (table.Count == 0) continue;
                            double chance = Math.Clamp(table.Sum(v => v.Chance), 0, 1) * kept / run.Obstacles.Count;
                            ItemQuantityChance top = table[^1];
                            var was = rewards.GetValueOrDefault(top.Item);
                            rewards[top.Item] = (was.Per + chance * top.Quantity, Math.Min(1, was.Chance + chance));
                        }
                    }
                    catch (Exception) { continue; }
                    foreach ((Item item, (double per, double chance)) in rewards)
                    {
                        if (per <= 0) continue;
                        Maker obstacle = New(course.Id, course.DisplayName.Text, item, per, lapTime, certain: false, main: false);
                        obstacle.Chance = Math.Clamp(chance, MinChance, 1);
                        obstacle.Xp = lapXp;
                        list.Add(obstacle);
                    }
                }
                break;

            case ArtisanActionComponent c: Crafting(entity, c, list, r => r.Stats.Steps.Value, _ => 1); break;
            case CookingActionComponent c: Crafting(entity, c, list, _ => 1, r => r.Stats.SuccessChance.Value); break;
            case FiremakingActionComponent c: Crafting(entity, c, list, _ => 1, _ => 1); break;
            // Herblore brews ten potions a batch: preparing, heating and stirring once, then bottling each (the game's code).
            case HerbloreActionComponent c: Crafting(entity, c, list, _ => 1, _ => 1, r => (r.Stats.PreparingInterval.Value + r.Stats.HeatingInterval.Value + r.Stats.StirringInterval.Value) / r.MaxBottledCount + r.Stats.BottlingInterval.Value); break;

            case HuntingActionComponent c:
                // Every try to
                // trap the animal uses up a trap (unless the animal is hunted without one), and only some tries catch
                // it: one action here is one try, so the traps are planned like any other material.
                // Since 0.24.0 the bait the animal is set to use (its own box on the Hunting page) is planned like the
                // trap, one per try, and so are the survey finds a hunt brings back (Small Survey Findings...), at most
                // one per hunt, as side products: a plan can open them for the seeds inside (Drakorex on Discord).
                foreach (ActiveHuntingAnimal animal in c.Locations.Values.SelectMany(l => l.Animals))
                {
                    Item? trap = animal.TraplessEnabled ? null : Targets.TrapFor(c, animal);
                    Item? bait = animal.UseBait ? animal.Animal.PreferredBait : null;
                    var costs = new List<(Item Item, int Quantity)>();
                    if (trap != null) costs.Add((trap, 1));
                    if (bait != null) costs.Add((bait, 1));
                    double catches = 1;
                    try { catches = Math.Clamp(animal.Stats.TrappingSuccessChance.Value, 0.01, 1); } catch (Exception) { }
                    // A try's time, as the game runs a hunt (0.24.0, read from its code): surveys until one finds tracks (the
                    // third always does), the tracking steps (a skip chance jumps two), then a trap. A trap that fails is
                    // tried again (the re-attempt chance) or sends the hunt back the fewest tracking steps first. Spread
                    // over the tries one catch takes, as one action here is one try (a trap and a bait each).
                    double tryTime = 0, surveys = 1;
                    try
                    {
                        HuntingActionStats st = animal.Stats;
                        double Secs(double v) => v > 100 ? v / 1000.0 : v;   // (milliseconds or seconds: both read)
                        (double tLo, double tHi) = st.TrackingInterval.Value;
                        (int sLo, int sHi) = st.TrackingSteps.Value;
                        (double pLo, double pHi) = st.TrappingInterval.Value;
                        double track = Secs((tLo + tHi) / 2), set = Secs((pLo + pHi) / 2);
                        double miss = 1 - Math.Clamp(st.TrackingSuccessChance.Value, 0, 1);
                        double skip = 1 + Math.Clamp(st.SkipTrackingStepChance.Total.Value, 0, 1);
                        double again = Math.Clamp(st.TrappingReattemptChance.Total.Value, 0, 1);
                        double steps = animal.JournalEntry.IsDiscovered ? (sLo + sHi) / 2.0 : sHi * 4;
                        surveys = 1 + miss + miss * miss;
                        double catchTime = surveys * Secs(st.SurveyInterval.Value) + steps / skip * track + set
                            + (1 / catches - 1) * (again * set + (1 - again) * (sLo / skip * track + set));
                        tryTime = catchTime * catches;
                    }
                    catch (Exception) { tryTime = 0; }
                    // What a catch gives: each product times the catch's size and weight (on average 0.9 + journal level %,
                    // at least 1), twice for a rare species; XP likewise, and only for a catch.
                    double size = 0.9, rare = Math.Clamp(animal.Animal.BaseRareSpeciesChance, 0, 1), huntXp = 0;
                    try { size = 0.9 + animal.JournalEntry.Experience.Level / 100.0; } catch (Exception) { }
                    try { rare = Math.Clamp(animal.Stats.RareSpeciesChance.Value, 0, 1); } catch (Exception) { }
                    try { huntXp = animal.Stats.Experience.XpToAdd.Value * size * catches; } catch (Exception) { }
                    if (animal.Animal.RareSpecies is not { TotalWeight: > 0 }) rare = 0;
                    bool first = true;
                    foreach (ItemQuantityChance p in animal.Animal.Products)
                    {
                        double each = Math.Max(1, Math.Floor(p.Quantity * size)) * (1 + rare);
                        Maker maker = New(animal.Animal.Id, animal.Animal.DisplayName.Text, p.Item, each * Math.Clamp(p.Chance, 0, 1) * catches, tryTime, certain: false, main: first);
                        maker.Chance = Math.Clamp(catches * Math.Clamp(p.Chance, 0, 1), MinChance, 1);
                        maker.Costs = costs.ToList();
                        maker.Xp = huntXp;
                        maker.Counts = catches;
                        list.Add(maker);
                        first = false;
                    }
                    // Survey finds: rolled on every survey, but no more than one a catch.
                    foreach (ItemQuantityChance p in animal.Animal.SurveyingProducts ?? (IEnumerable<ItemQuantityChance>)Array.Empty<ItemQuantityChance>())
                    {
                        double chance = Math.Clamp(1 - Math.Pow(1 - Math.Clamp(p.Chance, 0, 1), surveys), 0, 1) * catches;
                        if (chance <= 0) continue;
                        Maker maker = New(animal.Animal.Id, animal.Animal.DisplayName.Text, p.Item, p.Quantity * chance, tryTime, certain: false, main: false);
                        maker.Chance = Math.Clamp(chance, MinChance, 1);
                        maker.Costs = costs.ToList();
                        maker.Xp = huntXp;
                        list.Add(maker);
                    }
                    // A rare species (0.24.0): now and then a catch is one, with its own extra drops (the Golden Chicken's egg).
                    double species = animal.Animal.RareSpecies?.TotalWeight ?? 0;
                    if (rare > 0 && species > 0)
                        foreach (WeightedHuntingAnimalSpecies w in animal.Animal.RareSpecies!.Items)
                            foreach (ItemQuantityChance p in w.Species.ExtraProducts ?? (IEnumerable<HuntingAnimalSpeciesProduct>)Array.Empty<HuntingAnimalSpeciesProduct>())
                            {
                                double chance = catches * rare * w.Weight / species * Math.Clamp(p.Chance, 0, 1);
                                if (chance <= 0) continue;
                                Maker maker = New(animal.Animal.Id, animal.Animal.DisplayName.Text, p.Item, Math.Max(1, p.Quantity) * chance, tryTime, certain: false, main: false);
                                maker.Chance = Math.Clamp(chance, MinChance, 1);
                                maker.Costs = costs.ToList();
                                list.Add(maker);
                            }
                }
                break;
        }
    }

    /// <summary>What a kill or a dungeon clear drops (0.24.0): each item, how many on average, and the chance of getting any.</summary>
    static IEnumerable<(Item Item, double Per, double Chance)> Drops(CombatDrops? loot)
    {
        var drops = new List<(Item Item, double Per, double Chance)>();
        foreach (ItemQuantityRange fixedDrop in loot?.FixedItems ?? (IEnumerable<ItemQuantityRange>)Array.Empty<ItemQuantityRange>())
            drops.Add((fixedDrop.Item, (fixedDrop.MinQuantity + fixedDrop.MaxQuantity) / 2.0, 1));
        foreach (ItemDropTableChance table in loot?.ItemTables ?? (IEnumerable<ItemDropTableChance>)Array.Empty<ItemDropTableChance>())
        {
            double total = table.Table?.TotalWeight ?? 0;
            if (total <= 0) continue;
            foreach (WeightedItemDrop d in table.Table!.Items)
                drops.Add((d.Item, table.Chance * d.Weight / total * (d.MinQuantity + d.MaxQuantity) / 2.0, table.Chance * d.Weight / total));
        }
        return drops.GroupBy(d => d.Item).Select(g => (g.Key, g.Sum(d => d.Per), Math.Min(1, g.Sum(d => d.Chance)))).Where(d => d.Item2 > 0);
    }

    /// <summary>
    /// Chests, bags and other items the bank opens (0.24.0): one maker per thing that can come out, the chest its one
    /// cost. What always comes out counts in full; a drop from the table counts with its share of the table's weight.
    /// A chest that holds itself is left out (the plan would go round).
    /// </summary>
    static void Chests(Game game, List<Maker> list)
    {
        if (!game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? bank) || bank == null) return;
        foreach (Item chest in game.Data.GetDataRegistryOutput<Item>().GetAllObjects())
        {
            if (!chest.Capabilities.TryGet<OpenableCapability>(out OpenableCapability? open)) continue;
            var drops = new List<(Item Item, double PerOpen, double Chance)>();
            foreach (ItemQuantity always in open.AlwaysDrops ?? (IEnumerable<ItemQuantity>)Array.Empty<ItemQuantity>())
                drops.Add((always.Item, always.Quantity, 1));
            double total = open.DropTable?.TotalWeight ?? 0;
            if (total > 0)
                foreach (WeightedItemDrop d in open.DropTable!.Items)
                    drops.Add((d.Item, d.Weight / total * (d.MinQuantity + d.MaxQuantity) / 2.0, d.Weight / total));
            foreach (var (item, perOpen, chance) in drops.GroupBy(d => d.Item).Select(g => (g.Key, g.Sum(d => d.PerOpen), Math.Min(1, g.Sum(d => d.Chance)))))
            {
                if (item == chest || perOpen <= 0) continue;
                list.Add(new Maker
                {
                    Entity = bank, Action = null!, Target = new Target(chest.Id, chest.DisplayName.GetPluralText(2)), Product = item,
                    PerAction = perOpen, Chance = Math.Clamp(chance, MinChance, 1), Certain = chance >= 1, Main = false, Seconds = 0,
                    Opens = true, Chest = chest, Costs = new List<(Item Item, int Quantity)> { (chest, 1) },
                });
            }
        }
    }

    static void Crafting<TRecipe, TActive>(GameEntity entity, CraftingActionComponent<TRecipe, TActive> c, List<Maker> list,
        Func<TActive, double> steps, Func<TActive, double> success, Func<TActive, double>? interval = null)
        where TRecipe : class, ICraftingRecipe, INamespacedDataClass<TRecipe> where TActive : class, IActiveCraftingRecipe
    {
        foreach ((TRecipe recipe, TActive active) in c.ActiveRecipes)
        {
            ICraftingActionStats stats = active.Stats;
            var products = new List<(Item Item, double Quantity, double Chance)>();
            if (stats.Product != null) products.Add((stats.Product.Value.Item, stats.Product.Value.Quantity, 1));
            if (stats.Products != null)
                products.AddRange(stats.Products.Values.Select(v => (v.Value.Item, (double)v.Value.Quantity, Math.Clamp(v.Value.Chance, 0, 1))));
            // Firemaking (0.24.0): what burning gives now and then (Ash, Charcoal) is in its own list.
            if (stats is FiremakingActionStats fire && fire.ProductChances != null)
                products.AddRange(fire.ProductChances.Values.Select(v => (v.Value.Item, (double)v.Value.Quantity, Math.Clamp(v.Value.Chance, 0, 1))));
            if (products.Count == 0) continue;

            var costs = stats.ItemCost.Values.Select(v => (v.Value.Item, v.Value.Quantity)).ToList();
            var money = stats.CurrencyCost.Values.Select(v => (v.Value.Currency.DisplayName.Text, v.Value.Quantity)).ToList();
            double works = Math.Clamp(success(active), 0, 1);
            double seconds = 0;
            try { seconds = (interval?.Invoke(active) ?? stats.Interval.Value) * Math.Max(1, steps(active)) / 1000.0; } catch (Exception) { }
            double best = products.Max(p => p.Chance);
            double preserved = 0;
            try { double v = stats.PreservationChance.Total.Value; preserved = Math.Clamp(v > 1 ? v / 100 : v, 0, 0.95); } catch (Exception) { }
            double baseXp = 0;
            try { baseXp = Convert.ToDouble(recipe.GetType().GetProperty("BaseExperience")?.GetValue(recipe) ?? 0); } catch (Exception) { }
            double xp = XpOf(stats.Experience, baseXp) * works;
            foreach ((Item item, double quantity, double chance) in products)
                list.Add(new Maker
                {
                    Entity = entity, Action = c, Target = new Target(recipe.Id, recipe.DisplayName.Text), Product = item,
                    PerAction = quantity * chance * works, Costs = costs, Money = money, Seconds = seconds, Xp = xp,
                    Certain = chance >= 1 && works >= 1, Main = chance >= best, Preservation = preserved,
                    // (a product that comes now and then, Ash from a fire: planned as tries that may give nothing)
                    Chance = chance < 1 ? Math.Clamp(chance * works, MinChance, 1) : 1,
                });
        }
    }

    /// <summary>
    /// Mining: every hit breaks the rock with the given chance; a hit that does not, adds that chance to the
    /// rock's progress, and a full bar breaks it for sure. Returns the average number of hits per break.
    /// </summary>
    static double MiningHits(double chance, double start)
    {
        if (chance <= 0) return 0;
        if (chance >= 1) return 1;
        int last = Math.Max(1, (int)Math.Ceiling((0.9999 - start) / chance));
        double expected = 0, stillWhole = 1;
        for (int hit = 1; hit < last && stillWhole > 1e-9; hit++)
        {
            expected += hit * stillWhole * chance;
            stillWhole *= 1 - chance;
        }
        return expected + last * stillWhole;
    }

    /// <summary>
    /// The mastery tasks a plan can work to for an item (0.24.0): the counted tasks of a recipe that makes it ("Create
    /// 500 Copper Gear Melee Weapons" for a Copper Sword), not the ones about its materials. Unfinished ones first.
    /// </summary>
    /// <summary>The items with an unfinished mastery task a plan can work to (0.24.0): the list of "Mastery task".</summary>
    public static List<Item> TaskItems(Game game)
    {
        var unlocks = Checkpoints(game).Select(c => c.Item).ToHashSet();
        // (what a fire burns for an open Firemaking task: Teak Logs for "Burn 500 Teak Logs")
        unlocks.UnionWith(Makers(game).Values.SelectMany(l => l).Where(m => m.Action is FiremakingActionComponent && !m.Hidden && OpenTask(m))
            .SelectMany(m => m.Costs.Select(c => c.Item)));
        return Makers(game).Where(kv => unlocks.Contains(kv.Key) || kv.Value.Any(m => !m.Hidden && !m.OnlyAsked && OpenTask(m))).Select(kv => kv.Key)
            .OrderBy(i => i.DisplayName.GetPluralText(1), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// An unlock checkpoint (0.24.0, asked by Drakorex on Discord): a locked recipe that needs so many of an item gained
    /// first ("Gain 750 Astrology Potion P1-A from Herblore" for the next potency). <see cref="Key"/> is
    /// "unlock|skill|recipe|item"; <see cref="Left"/> how many are still to gain.
    /// </summary>
    public sealed record Checkpoint(string Key, Item Item, string Text, string Skill, string Progress, long Left);

    /// <summary>Every unlock checkpoint not reached yet, of every crafting recipe still locked.</summary>
    public static List<Checkpoint> Checkpoints(Game game)
    {
        var list = new List<Checkpoint>();
        var seen = new HashSet<string>();
        foreach (Maker m in Makers(game).Values.SelectMany(l => l))
        {
            if (m.Opens || m.Action == null || !seen.Add(m.Entity.Id + "|" + m.Target.Id)) continue;
            ConditionGroup? needs;
            try { needs = Targets.RecipeRequirements(m.Action, m.Target); } catch (Exception) { continue; }
            if (needs == null || needs.AreMet) continue;
            foreach (ItemStatisticCondition c in needs.Conditions.OfType<ItemStatisticCondition>())
            {
                if (c.IsMet || c.Item is not { } item) continue;
                double now = c.Statistic.GetValue(item);
                long left = (long)Math.Ceiling(c.Value - now - 1e-9);
                if (left <= 0) continue;
                list.Add(new Checkpoint($"unlock|{m.Entity.Id}|{m.Target.Id}|{item.Id}", item,
                    Lang.F("planner.unlock_text", "Unlock {recipe}: gain {count:N0} {item}", ("recipe", m.Target.Name), ("count", c.Value), ("item", item.DisplayName.GetPluralText(2))),
                    m.Entity.DisplayName.Text, $"{Math.Floor(now):N0} / {c.Value:N0}", left));
            }
        }
        return list;
    }

    static bool OpenTask(Maker m)
    {
        Mastery.StepRefs refs = RefsOf(m);
        return Mastery.For(m.Entity.Id, refs).Any(t => !t.Done && Mastery.Rank(t, refs) is 1 or 2 && t.Counter != null && t.Size > 0);
    }

    /// <summary>
    /// How many more times a mastery task counts (0.24.0): its size less its progress and less what the queue's steps
    /// not done yet will still add to it (a step brewing a potion the task counts). True, with the reason in the
    /// result, when there is nothing left to plan.
    /// </summary>
    static bool TaskTimes(Game game, Mastery.Task task, IEnumerable<Step>? queued, PlanResult result)
    {
        double progress = task.Counter?.CurrentProgress ?? 0, ahead = task.Done ? 0 : Queue.TaskAhead(game, queued ?? Queue.Steps, task);
        result.Times = (long)Math.Ceiling(task.Size - Math.Min(progress + ahead, task.Size) - 1e-9);
        if (result.Times > 0) return false;
        result.Problem = task.Done || progress >= task.Size
            ? Lang.F("planner.task_complete", "The mastery task \"{task}\" is already complete.", ("task", task.Text))
            : Lang.F("planner.task_done_by_queue", "The steps already in the queue complete the mastery task \"{task}\".", ("task", task.Text));
        return true;
    }

    public static List<Mastery.Task> TasksFor(Game game, Item item) =>
        (Makers(game).GetValueOrDefault(item) ?? new()).Where(m => !m.Hidden && !m.OnlyAsked)
            .Concat(UsersOf(game, item).Where(m => m.Action is FiremakingActionComponent))   // (burning it, 0.24.0)
            .SelectMany(m =>
            {
                Mastery.StepRefs refs = RefsOf(m);
                return Mastery.For(m.Entity.Id, refs).Where(t => Mastery.Rank(t, refs) is 1 or 2 && t.Counter != null && t.Size > 0);
            })
            .Distinct().OrderBy(t => t.Done ? 1 : 0).ToList();

    /// <summary>
    /// What uses an item up ("Use up", 0.24.0): every action with it among its materials, one per action (a recipe that
    /// gives several things is one way), not a chest; the one that needs the least else first, then the fastest.
    /// </summary>
    static List<Maker> UsersOf(Dictionary<Item, List<Maker>> makers, Item item) =>
        makers.Values.SelectMany(l => l).Where(m => !m.Hidden && !m.Opens && m.Costs.Any(c => c.Item == item))
            .GroupBy(m => m.Key).Select(g => g.OrderByDescending(m => m.Main).First())
            .OrderBy(m => m.Costs.Count).ThenBy(m => m.Seconds <= 0 ? double.MaxValue : m.Seconds).ToList();

    /// <summary>What uses an item up, for the planner's "used by" list (0.24.0).</summary>
    public static List<Maker> UsersOf(Game game, Item item) => UsersOf(Makers(game), item);

    /// <summary>What a maker offers for matching tasks: its target's, and the item it makes ("Gain 850 Mithril Arrows").</summary>
    internal static Mastery.StepRefs RefsOf(Maker m)
    {
        Mastery.StepRefs refs = Mastery.RefsFor(m.Action, m.Target);
        refs.Direct.Add(m.Product.Id);
        return refs;
    }

    /// <summary>
    /// Every way to get an item that a plan may use ("made with", 0.24.0): what makes it, hunts, chests. The one a plan
    /// takes by itself comes first.
    /// </summary>
    /// <param name="material">For a material: a fight or a chest is not the plan's own choice, so the first is the best other way.</param>
    public static List<Maker> WaysTo(Game game, Item item, bool material = false)
    {
        string? best = material ? null : Compute(game, item, 1, Array.Empty<Step>(), everything: true).Made;
        return (Makers(game).GetValueOrDefault(item) ?? new()).Where(m => !m.Hidden).OrderBy(m => m.Key == best ? 0 : 1).ToList();
    }

    /// <summary>
    /// The items a plan can be asked for: everything some action on the queue produces, also as a side product (the
    /// seeds a bird drops, since 0.24.0), and what comes out of a chest a skill brings back (survey finds). What only
    /// comes out of chests from elsewhere (monster drops) is left out: the plan could only say "bring the chest".
    /// </summary>
    public static List<Item> Makeable(Game game)
    {
        Dictionary<Item, List<Maker>> makers = Makers(game);
        bool Gathered(Item i) => makers.TryGetValue(i, out List<Maker>? list) && list.Any(x => !x.Hidden && !x.Opens);
        return makers.Where(m => m.Value.Any(x => !x.Hidden && (!x.Opens || x.Chest != null && Gathered(x.Chest)))).Select(m => m.Key)
            .OrderBy(i => i.DisplayName.GetPluralText(1), StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------------------------------------------------------------- the bank, now and after the queue

    static BankEntity? Bank(Game game) => game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? e) ? e as BankEntity : null;

    /// <summary>
    /// What the bank will hold once the steps already in the queue have run (<see cref="Queue.Foresee"/>, the same
    /// forecast as the list's "may run short of"): without it, two plans that need the same ore would both count it.
    /// An item no step touches is what the bank holds now.
    /// </summary>
    static Dictionary<Item, long> StockAfterQueue(Game game, Dictionary<Item, List<Maker>> makers, IEnumerable<Step> queued)
    {
        // (the bank only: what is worn or in a toolbelt is not used as an ingredient, whatever "count as in the bank" says)
        Queue.Forecast f = Queue.Foresee(game, queued, thisRound: false, warn: false, new Queue.Forecast { BankOnly = true });
        var stock = new Dictionary<Item, long>();
        foreach (Item item in makers.Keys.Concat(makers.Values.SelectMany(l => l).SelectMany(m => m.Costs).Select(c => c.Item)).Distinct())
            stock[item] = f.Stock.TryGetValue(item.Id, out double n) ? (long)Math.Floor(n) : Bank(game)?.Inventory.GetQuantity(item) ?? 0;
        return stock;
    }

    /// <summary>
    /// How many actions to plan for. When the yield is a matter of chance, a little more than the average, and for
    /// small numbers clearly more: one Rabbit Fur from traps that catch 40% of the time needs 2.5 tries on average,
    /// but 2 or 3 traps leave the plan short far too often (9 are planned: short about 1 time in 100). The step
    /// itself still ends at its goal, so what is left over is only spare material (a few traps more).
    /// </summary>
    static long Actions(long missing, Maker maker)
    {
        if (maker.Chance < 1)
        {
            // Tries that each succeed with a chance: so many successes are needed, each giving a few of the item.
            // (a hunt's catch gives its quantity times the animal's size, 0.5 to 1.3 at first: count a little under it)
            double p = maker.Chance;
            double perSuccess = Math.Max(1, Math.Floor(maker.PerAction / p * 0.8));
            double successes = Math.Ceiling(missing / perSuccess - 1e-9);
            double tries = successes / p + 3 * Math.Sqrt(successes * (1 - p)) / p;   // short only about 1 time in 100
            return (long)Math.Ceiling(Math.Max(tries, successes / p * LuckMargin) - 1e-9);
        }
        double average = missing / maker.PerAction;
        if (!maker.Certain) average = average * LuckMargin + 2 * Math.Sqrt(average);
        return (long)Math.Ceiling(average - 1e-9);
    }

    // ---------------------------------------------------------------- the plan

    /// <summary>
    /// The best way to make an item right now: one whose whole chain can be done (it and everything its ingredients
    /// are made with are unlocked), then one that is at least unlocked itself, then the rest; a main product before a
    /// side product; then the fastest. So Headless Bolts are made from Iron Bars when the faster recipe needs
    /// Ironsteel Bars the character cannot make yet. Actions the game does not show at the moment (quest targets) are
    /// never chosen: the player could not find them on the skill page, and they only exist for the quest.
    /// </summary>
    /// <param name="forItem">Choosing for the plan's own item: a chest or a fight may be the way when nothing else is (0.24.0).</param>
    static Maker? Choose(List<Maker>? candidates, Dictionary<Maker, string> problems, Func<Maker, bool> chainOpen, bool forItem = false)
    {
        var all = candidates?.Where(m => !m.Hidden).ToList();
        candidates = all?.Where(m => forItem || !m.OnlyAsked).ToList();
        // (0.24.0) a material that only comes out of something opened (Seaweed from Seaweed Clumps) is got that way
        // rather than brought by the player; a fight is still only taken when asked for
        if (candidates is { Count: 0 } && all != null) candidates = all.Where(m => m.Opens).ToList();
        if (candidates == null || candidates.Count == 0) return null;
        return candidates
            .OrderBy(m => Problem(m, problems) != "" ? 2 : chainOpen(m) ? 0 : 1)
            .ThenBy(m => m.Main ? 0 : 1)
            .ThenBy(m => m.OnlyAsked ? 1 : 0)   // a chest or a fight only when nothing else gets the item
            .ThenBy(m => m.Seconds <= 0 ? double.MaxValue : m.Seconds / m.PerAction)
            .First();
    }

    /// <summary>
    /// The skill levels the queue's steps not done yet will reach (by skill name), while a plan is worked out (0.24.0,
    /// asked by Drakorex on Discord): "Teak Logs to Firemaking 45" queued first lets a plan burn Maple Logs (Firemaking 45)
    /// after it. ponytail: thread-static, set by Compute for its own run, so the many helpers need no extra parameter.
    /// </summary>
    [ThreadStatic] static Dictionary<string, int>? s_queuedLevels;

    static Dictionary<string, int> QueuedLevels(IEnumerable<Step> queued)
    {
        var levels = new Dictionary<string, int>();
        foreach (Step s in queued.Where(s => s.Run != RunState.Done))
            foreach (IGoal g in new IGoal[] { s }.Concat(s.Others))
                if (g.Until == Until.Level && g.Subject != "" && (int)g.Amount > levels.GetValueOrDefault(g.Subject)) levels[g.Subject] = (int)g.Amount;
        return levels;
    }

    /// <summary>True when every requirement the way still lacks is a skill level the queue will reach before it.</summary>
    static bool UnlockedByQueue(Maker maker, Dictionary<string, int> levels)
    {
        if (levels.Count == 0 || maker.Action == null || Queue.CurrentGame is not { } game) return false;
        try
        {
            var missing = Targets.Needs(maker.Action, maker.Target).Where(n => n != null).SelectMany(n => n!.Conditions).Where(c => !c.IsMet).ToList();
            return missing.Count > 0 && missing.All(c => c is GamesByMalcs.Melvor2.Components.Experience.LevelCondition level
                && game.LeveledEntities.FirstOrDefault(s => ReferenceEquals(s.Experience, level.Component)) is { } skill
                && levels.GetValueOrDefault(skill.DisplayName.Text) >= level.Level);
        }
        catch (Exception) { return false; }
    }

    static string Problem(Maker maker, Dictionary<Maker, string> problems)
    {
        if (!problems.TryGetValue(maker, out string? problem))
        {
            if (maker.Opens)
                problem = maker.Chest?.Capabilities.TryGet<OpenableCapability>(out OpenableCapability? open) == true && open.Requirements != null && !open.Requirements.AreMet
                    ? Lang.F("planner.chest_cannot_open_yet", "{chest} cannot be opened yet", ("chest", maker.Target.Name)) : "";
            else Targets.Unlocked(maker.Action, maker.Target, out problem);
            if (problem != "" && s_queuedLevels is { } levels && UnlockedByQueue(maker, levels)) problem = "";
            problems[maker] = problem;
        }
        return problem;
    }

    /// <summary>
    /// Plans owning <paramref name="own"/> of <paramref name="item"/>, counting the bank and the steps in <paramref name="queued"/>.
    /// With <paramref name="more"/> the number means "this many on top of what I have (and what the queue will make)".
    /// With <paramref name="everything"/> the bank is not counted at all: every material gets its step, for the whole
    /// amount (a queue that starts over makes one round's worth each time, without leftovers piling up).
    /// With <paramref name="via"/> (0.24.0, "Make with") the item itself is made that way (that animal, that chest),
    /// whatever would be faster; its materials still take the best way.
    /// </summary>
    public static PlanResult Compute(Game game, Item item, long own, IEnumerable<Step>? queued = null, bool more = false, bool everything = false, string? via = null,
        Mastery.Task? task = null, bool byTimes = false, IReadOnlyDictionary<string, string>? ways = null, bool useUp = false, int toLevel = 0,
        IEnumerable<Step>? levelsFrom = null)
    {
        // (a plan inside a plan, Resized from a step, keeps the outer levels)
        Dictionary<string, int>? outer = s_queuedLevels;
        s_queuedLevels = QueuedLevels(levelsFrom ?? queued ?? Queue.Steps);
        try { return ComputeCore(game, item, own, queued, more, everything, via, task, byTimes, ways, useUp, toLevel); }
        finally { s_queuedLevels = outer; }
    }

    static PlanResult ComputeCore(Game game, Item item, long own, IEnumerable<Step>? queued, bool more, bool everything, string? via,
        Mastery.Task? task, bool byTimes, IReadOnlyDictionary<string, string>? ways, bool useUp, int toLevel)
    {
        if (useUp) { task = null; byTimes = false; more = false; toLevel = 0; }
        if (toLevel > 0) { task = null; byTimes = false; more = false; }
        var result = new PlanResult { Item = item, Own = own, Asked = own, More = more, Everything = everything, Via = via, Task = task, Ways = ways, UseUp = useUp };
        Dictionary<Item, List<Maker>> makers = Makers(game);
        Dictionary<Item, long> stock = everything ? new Dictionary<Item, long>() : StockAfterQueue(game, makers, queued ?? Queue.Steps);
        var problems = new Dictionary<Maker, string>();
        var chosen = new Dictionary<Item, Maker?>();
        var choosing = new HashSet<Item>();          // a recipe loop leads back here: that way is not taken
        var open = new Dictionary<Item, bool>();     // the item can be had without anything locked
        Maker? MakerOf(Item i)
        {
            if (chosen.TryGetValue(i, out Maker? m)) return m;
            if (!choosing.Add(i)) return null;
            // A chest comes from fights and dungeons only: for one, those may be chosen too (0.24.0).
            m = Choose(makers.GetValueOrDefault(i), problems, ChainOpen, forItem: i == item && !useUp || i.Capabilities.TryGet<OpenableCapability>(out _));
            choosing.Remove(i);
            return chosen[i] = m;
        }
        // An ingredient no skill on the queue makes has to be brought by the player: that does not lock a chain.
        bool ItemOpen(Item i)
        {
            if (open.TryGetValue(i, out bool known)) return known;
            if (choosing.Contains(i)) return false;   // a recipe loop is not a way to get it
            open[i] = false;                           // asked again while being worked out (an item made from itself): not a way
            Maker? m = MakerOf(i);
            return open[i] = m == null || ChainOpen(m);
        }
        bool ChainOpen(Maker m) => Problem(m, problems) == "" && m.Costs.All(c => ItemOpen(c.Item));
        // (with "Equipped and toolbelt items count as in the bank" the plan's own item counts what is worn too, as its goal does;
        // materials stay bank only: a worn item is not an ingredient)
        long Worn(Item i) => i == item && Queue.CountWorn ? Queue.Worn(game, i) : 0;
        long Stock(Item i) => everything ? 0 : (stock.TryGetValue(i, out long n) ? n : Bank(game)?.Inventory.GetQuantity(i) ?? 0) + Worn(i);

        result.StockBefore = everything ? (Bank(game)?.Inventory.GetQuantity(item) ?? 0) + Worn(item) : Stock(item);
        // Burning it (0.24.0, asked by Drakorex on Discord): a skill level or a mastery task that Firemaking gives by
        // burning the item (Teak Logs to Firemaking 45, "Burn 500 Teak Logs") is planned as using the item up, the
        // logs got first. Taken when "made with" picks the fire, or when the way the item is made gives no XP / does
        // not count for the task. ponytail: Firemaking only, the one skill whose point is using its material up.
        Maker? burn = null;
        if (!useUp && (task != null || toLevel > 0))
        {
            var fires = UsersOf(makers, item).Where(m => m.Action is FiremakingActionComponent).ToList();
            burn = via != null ? fires.FirstOrDefault(m => m.Key == via) : null;
            if (burn == null && via == null)
            {
                bool madeFits = task != null
                    ? makers.GetValueOrDefault(item)?.Any(m => !m.Hidden && !m.OnlyAsked && m.Entity.Id == task.Entity && Mastery.Rank(task, RefsOf(m)) is 1 or 2) == true
                    : MakerOf(item) is { Xp: > 0 };
                if (!madeFits) burn = fires.FirstOrDefault(m => task != null ? m.Entity.Id == task.Entity && Mastery.Rank(task, RefsOf(m)) is 1 or 2 : m.Xp > 0);
            }
            if (burn != null) { useUp = true; result.UseUp = true; more = false; result.More = false; }
        }
        if (task != null && burn == null)
        {
            // A mastery task (0.24.0) mostly counts the times its recipe is done, not the items: what doubling adds does
            // not bring it closer. So the item is made by a recipe the task counts, that many times more. A task that
            // counts the items ("Gain 850 Mithril Arrows") is that many items more, doubling included.
            more = false;
            result.More = false;
            if (TaskTimes(game, task, queued, result)) return result;
            // (an unlocked recipe the task counts before a locked one)
            Maker? counted = makers.GetValueOrDefault(item)?.Where(m => !m.Hidden && !m.OnlyAsked && Mastery.Rank(task, RefsOf(m)) is 1 or 2)
                .OrderBy(m => Problem(m, problems) == "" ? 0 : 1).FirstOrDefault();
            if (counted == null) { result.Problem = Lang.F("planner.task_not_recipe", "No recipe for {item} counts for \"{task}\".", ("item", item.DisplayName.GetPluralText(2)), ("task", task.Text)); return result; }
            chosen[item] = counted;
        }
        if (task == null && byTimes && more) { result.ByTimes = true; result.Times = own; }
        // The item's line is a number of times its recipe is done; a task that counts the items made (0.24.0) is
        // planned like "make this many more" instead, doubling and all.
        bool inTimes = burn == null && (task is { CountsItems: false } || result.ByTimes || toLevel > 0);
        if (more) result.Own = own = Stock(item) + own;
        if (task == null && !useUp && via != null && makers.GetValueOrDefault(item)?.FirstOrDefault(m => m.Key == via && !m.Hidden) is { } way) chosen[item] = way;
        // The ways the player picked for materials (0.24.0, by a click on a plan's step): whatever would be faster.
        foreach ((string id, string key) in ways ?? new Dictionary<string, string>())
            if (makers.Keys.FirstOrDefault(i => i.Id == id) is { } material && material != item
                && makers[material].FirstOrDefault(m => m.Key == key && !m.Hidden) is { } picked) chosen[material] = picked;
        if (useUp && ways != null && ways.TryGetValue(item.Id, out string? itemWay)
            && makers.GetValueOrDefault(item)?.FirstOrDefault(m => m.Key == itemWay && !m.Hidden) is { } gather) chosen[item] = gather;

        // "Use up" (0.24.0): the action that uses the item, and how many times it is done; the item is a material then.
        Maker? consumer = null;
        long uses = 0;
        if (useUp)
        {
            List<Maker> users = UsersOf(makers, item);
            consumer = burn ?? (via != null ? users.FirstOrDefault(m => m.Key == via) : null) ?? users.FirstOrDefault();
            if (consumer == null) { result.Problem = Lang.F("planner.nothing_uses", "Nothing the queue can drive uses up {item}.", ("item", item.DisplayName.GetPluralText(2))); return result; }
            string blocked = Problem(consumer, problems);
            if (blocked != "") { result.Problem = Lang.F("planner.you_cannot_use_yet", "You cannot use up {item} that way yet: {locked}.", ("item", item.DisplayName.GetPluralText(2)), ("locked", blocked)); return result; }
            int per = consumer.Costs.Where(c => c.Item == item).Sum(c => c.Quantity);
            if (burn != null)
            {
                // How many burns: what the level still needs in XP, or what the task still counts.
                if (toLevel > 0)
                {
                    if (!ToLevel(game, burn, toLevel, queued ?? Queue.Steps, result)) return result;
                }
                else
                {
                    if (TaskTimes(game, task!, queued, result)) return result;
                }
                uses = result.Times;
                result.Asked = result.Own = own = uses * Math.Max(1, per);
            }
            else uses = (long)Math.Ceiling(own / (double)Math.Max(1, per));
            result.Made = consumer.Key;
        }
        else
        {
            result.Made = MakerOf(item)?.Key;
            if (MakerOf(item) == null) { result.Problem = Lang.T("planner.none_skills_queue_can_drive", "None of the skills the queue can drive makes this item."); return result; }
        }
        // (only for the way it is made: a burn has worked its level out above, against Firemaking)
        if (burn == null && toLevel > 0 && !ToLevel(game, MakerOf(item)!, toLevel, queued ?? Queue.Steps, result)) return result;

        // Ingredients before what is made from them. Walking that list backwards visits an item only after
        // everything that needs it, so its total is complete before its own ingredients are worked out.
        var order = new List<Item>();
        var state = new Dictionary<Item, int>();   // 1 = being visited, 2 = done
        void Visit(Item i)
        {
            if (state.ContainsKey(i)) return;      // done, or a recipe loop: do not follow it round
            state[i] = 1;
            Maker? m = MakerOf(i);
            if (m != null) foreach ((Item cost, _) in m.Costs) Visit(cost);
            state[i] = 2;
            order.Add(i);
        }
        var need = new Dictionary<Item, long>();
        if (consumer != null)
            foreach ((Item cost, int quantity) in consumer.Costs) { Visit(cost); need[cost] = need.GetValueOrDefault(cost) + uses * quantity; }
        else { Visit(item); need[item] = own; }
        var lines = new Dictionary<Item, PlanLine>();
        var late = new Dictionary<Item, long>();   // needed by something after the item itself was already settled (recipe loops)
        for (int at = order.Count - 1; at >= 0; at--)
        {
            Item i = order[at];
            long wanted = need.GetValueOrDefault(i);
            if (wanted <= 0) continue;
            Maker? maker = MakerOf(i);
            var line = new PlanLine { Item = i, Maker = maker, Need = wanted, Have = Stock(i) };
            line.Missing = Math.Max(0, line.Need - line.Have);
            if (burn == null && (task != null || toLevel > 0) && i == item) line.Need = line.Missing = Math.Max(result.XpUnknown ? 1 : 0, result.Times);   // (never covered by the bank)
            lines[i] = line;
            if (line.Missing == 0 || maker == null) continue;
            // Every way to make it is still locked: no step the queue would only skip; the player has to bring it.
            string locked = Problem(maker, problems);
            if (locked != "")
            {
                if (i == item && !useUp)
                {
                    result.Problem = Lang.F("planner.you_cannot_make_yet", "You cannot make {itemName} yet: {locked}.", ("itemName", line.ItemName), ("locked", locked));
                    return result;
                }
                line.Problem = locked;
                line.Maker = null;
                continue;
            }

            // The task's item: exactly the times the task still counts (a little more only when a try can fail).
            // (a hunt's times are catches: the tries for them, Counts)
            line.Actions = inTimes && i == item
                ? (maker.Certain && maker.Chance >= 1 ? line.Missing : (long)Math.Ceiling(line.Missing / Math.Max(0.01, maker.Counts) * LuckMargin))
                : Actions(line.Missing, maker);
            // The time is for the tries it takes on average (0.24.0): the tries planned above are the number that runs
            // short only about 1 time in 100, which for a drop needed only a few times is several times the average
            // (13 Pack of Vials from the Herbalist: about 25 tries on average, 176 to be that sure). The step itself
            // ends on the bank, so only the forecast changes.
            double meanTries = inTimes && i == item ? Math.Ceiling(line.Missing / Math.Max(0.01, maker.Counts) - 1e-9) : Math.Ceiling(line.Missing / Math.Max(1e-9, maker.PerAction) - 1e-9);
            line.Seconds = maker.Seconds * Math.Min(line.Actions, meanTries);
            foreach ((Item cost, int quantity) in maker.Costs)
            {
                if (lines.ContainsKey(cost)) late[cost] = late.GetValueOrDefault(cost) + line.Actions * quantity;
                else need[cost] = need.GetValueOrDefault(cost) + line.Actions * quantity;
            }
            foreach ((string currency, long quantity) in maker.Money)
                result.Money[currency] = result.Money.GetValueOrDefault(currency) + line.Actions * quantity;
        }

        foreach (Item i in order)
        {
            if (!lines.TryGetValue(i, out PlanLine? line)) continue;
            if (line.Missing == 0) { if (i != item || useUp) result.Covered.Add(line); continue; }
            if (line.Maker == null) result.Supply.Add(line);
            else
            {
                result.Steps.Add(line);
                result.Seconds += line.Seconds;
                if (line.Maker.Seconds <= 0 && !line.Maker.Opens) result.UnknownTimes++;
            }
        }
        if (result.XpUnknown && result.Steps.FirstOrDefault(l => l.Item == item && !l.Bonus) is { } levelLine)
        {
            // (no count to time or to plan materials for: the step runs until the level)
            levelLine.Seconds = 0;
            result.Steps = new List<PlanLine> { levelLine };
            result.Supply.Clear();
            result.Covered.Clear();
            result.Seconds = 0;
            result.UnknownTimes = 1;
        }
        // Gathering needs nothing from the other steps, so it goes first: easier to read, and the order stays valid.
        result.Steps = result.Steps.Where(l => l.Maker!.Costs.Count == 0).Concat(result.Steps.Where(l => l.Maker!.Costs.Count > 0)).ToList();
        if (consumer != null)
        {
            result.Steps.Add(new PlanLine
            {
                Item = item, Maker = consumer, Need = own, Have = Stock(item), Missing = own, Actions = uses, Seconds = consumer.Seconds * uses, Consumes = true,
            });
            result.Seconds += consumer.Seconds * uses;
            if (consumer.Seconds <= 0) result.UnknownTimes++;
            foreach ((string currency, long quantity) in consumer.Money)
                result.Money[currency] = result.Money.GetValueOrDefault(currency) + uses * quantity;
        }
        AddOpening(result, makers, lines);
        // A recipe loop (catchers need Feathers, a plan for Feathers): what the bank holds beyond what the item's own
        // line already counted on covers it; only the rest has to be brought first.
        foreach ((Item i, long extra) in late)
        {
            long spare = Math.Max(0, Stock(i) - (lines.TryGetValue(i, out PlanLine? itsLine) ? itsLine.Need - itsLine.Missing : 0));
            var loop = new PlanLine { Item = i, Need = extra, Have = spare, Missing = Math.Max(0, extra - spare), Loop = true };
            if (loop.Missing == 0) result.Covered.Add(loop); else result.Supply.Add(loop);
        }

        if (result.Steps.Count == 0 && result.Problem == "")
            result.Problem = lines[item].Missing == 0
                ? Lang.F("planner.you_already_own_counting_what", "You already own {have:N0} {item} (counting what the queue will make). Choose \"Make\" on the left to make more.", ("have", lines[item].Have), ("item", lines[item].ItemName))
                : Lang.T("planner.nothing_plan_can_made_by", "Nothing in this plan can be made by a skill.");
        else Money.Fill(game, result);
        return result;
    }

    /// <summary>
    /// A plan to a skill level (0.24.0): how many times the item's recipe gives the XP from where the skill will be to
    /// <paramref name="level"/>. "Where it will be" is its XP now, or the highest level goal for that skill among the
    /// queue's steps not done yet, so "Rune Lanterns to 73, then Dawnsteel Lanterns to 99" plans the second from 73.
    /// False (with the reason in the result) when it cannot be told or there is nothing to do.
    /// </summary>
    /// <summary>The level and level cap of the skill that would make the item (its best way), or null (0.24.0: the
    /// planner's "Skill level" box starts one above it).</summary>
    public static (int Level, int Cap)? SkillLevelFor(Game game, Item item, string? way = null)
    {
        Maker? maker = way != null ? Makers(game).Values.SelectMany(l => l).FirstOrDefault(m => m.Key == way) : null;
        maker ??= Choose(Makers(game).GetValueOrDefault(item), new Dictionary<Maker, string>(), _ => true);
        if (maker == null) return null;
        var skill = game.LeveledEntities.FirstOrDefault(s => ReferenceEquals(s, maker.Entity))
            ?? game.LeveledEntities.FirstOrDefault(s => s.DisplayName.Text == maker.Entity.DisplayName.Text);
        return skill == null ? null : (skill.Experience.Level, skill.Experience.LevelCap);
    }

    static bool ToLevel(Game game, Maker maker, int level, IEnumerable<Step> queued, PlanResult result)
    {
        var skill = game.LeveledEntities.FirstOrDefault(s => ReferenceEquals(s, maker.Entity))
            ?? game.LeveledEntities.FirstOrDefault(s => s.DisplayName.Text == maker.Entity.DisplayName.Text);
        // (a way that uses no materials needs no XP forecast: its step simply runs until the level, Woodcutting to 89)
        // (and one whose XP cannot be read: one step until the level too, its materials left to the player)
        bool unknown = maker.Xp <= 0;
        if (skill == null)
        {
            result.Problem = Lang.F("planner.level_xp_unknown", "How much XP {way} gives cannot be told in advance. Add it as one step with \"until a skill reaches level\" instead.", ("way", maker.Name));
            return false;
        }
        var xp = skill.Experience;
        level = Math.Clamp(level, 1, xp.LevelCap);
        string name = skill.DisplayName.Text;
        int queuedLevel = queued.Where(s => s.Run != RunState.Done && s.Until == Until.Level && s.Subject == name).Select(s => (int)s.Amount).DefaultIfEmpty(0).Max();
        double from = Math.Max(xp.Xp, queuedLevel > 1 ? xp.Table.GetXpForLevel(Math.Min(queuedLevel, xp.LevelCap)) : 0);
        double to = xp.Table.GetXpForLevel(level);
        result.Level = level;
        result.Skill = name;
        result.XpUnknown = unknown;
        result.Times = unknown ? 0 : (long)Math.Ceiling((to - from) / maker.Xp * maker.Counts - 1e-9);   // (in the game's times: a hunt's catches)
        if (to > from + 1e-9 && (unknown || result.Times > 0)) return true;
        result.Times = 0;
        result.Problem = queuedLevel >= level
            ? Lang.F("planner.level_queued", "The queue already takes {skill} to level {level}.", ("skill", name), ("level", queuedLevel))
            : Lang.F("planner.level_reached", "{skill} is already level {level}.", ("skill", name), ("level", xp.Level));
        return false;
    }

    /// <summary>
    /// A material step's number worked out again from the bank as it is now (0.24.0; see <see cref="Step.Plan"/>): how
    /// many of its item the bank must hold for what the plan's item (or its mastery task) still lacks. 0 when the plan
    /// needs no more of it; null when it cannot be told (the item or the task is no longer in the game), so the step
    /// keeps its number. The steps in the queue are not forecast here: the bank is read as it is when its turn comes.
    /// The levels they will reach still count (a material whose way waits for a level another lane is training).
    /// </summary>
    public static int? Resized(Game game, Step step)
    {
        if (step.Plan is not { } plan || step.Until != Until.Item) return null;
        if (Queue.ItemOf(game, plan.Item) is not { } item) return null;
        Mastery.Task? task = plan.Task == null ? null : Mastery.Find(plan.Task);
        if (plan.Task != null && task == null) return null;
        if (task is { Done: true }) return 0;
        PlanResult result = Compute(game, item, (long)Math.Ceiling(plan.Own), Array.Empty<Step>(), more: plan.More == true, via: plan.Via, task: task, ways: plan.Ways, toLevel: plan.Level ?? 0,
            levelsFrom: Queue.Steps.Where(s => s != step));
        if (plan.Level is > 0 && result.Level == 0) return null;                // the XP cannot be told now: as it was
        if (plan.Level is > 0 && result.Times <= 0) return 0;                   // the skill is there already
        if (task == null && plan.Level is not > 0 && plan.More != true && result.StockBefore >= plan.Own) return 0;   // the bank already holds the plan's number
        if (result.Steps.Count == 0 && result.Problem != "") return null;   // it cannot be told now (nothing makes it): as it was
        PlanLine? line = result.Steps.FirstOrDefault(l => !l.Bonus && l.Item.Id == step.Subject);
        if (line == null && result.Supply.Any(l => l.Item.Id == step.Subject && l.Missing > 0)) return null;   // (still missing, but no way now: as it was)
        return line == null ? 0 : (int)Math.Min(int.MaxValue, line.Need);
    }

    /// <summary>
    /// After a step (a hunt, a tree, a rock, a fight or dungeon), an Open step for what it brings back that opens (survey finds, nests, geodes, boss chests) when it can hold something the plan needs
    /// (0.24.0): Greentail Birds drop Penril seeds, and so do their Small Survey Findings. The plan does not count on
    /// what comes out (it is luck), but opening them each round leaves less to hunt the next round. A chest the plan
    /// already opens by its own step gets no second one.
    /// </summary>
    static void AddOpening(PlanResult result, Dictionary<Item, List<Maker>> makers, Dictionary<Item, PlanLine> lines)
    {
        var opened = result.Steps.Where(l => l.Maker!.Opens).Select(l => l.Maker!.Chest).ToHashSet();
        var all = makers.Values.SelectMany(l => l).ToList();
        for (int at = 0; at < result.Steps.Count; at++)
        {
            // (since 0.24.0 after any step, not only a hunt: bird nests from trees, chests from Thieving and fights)
            Maker source = result.Steps[at].Maker!;
            if (source.Opens || source.Action == null) continue;
            var chests = all.Where(m => !m.Opens && m.Action == source.Action && m.Target.Id == source.Target.Id
                && m.Product.Capabilities.TryGet<OpenableCapability>(out _)).Select(m => m.Product).Distinct().ToList();
            foreach (Item chest in chests)
            {
                if (opened.Contains(chest) || lines.ContainsKey(chest)) continue;   // (a chest the plan itself needs stays shut)
                Maker? open = all.FirstOrDefault(m => m.Opens && m.Chest == chest && lines.ContainsKey(m.Product) && lines[m.Product].Missing > 0);
                if (open == null) continue;
                opened.Add(chest);
                result.Steps.Insert(++at, new PlanLine { Item = open.Product, Maker = open, Bonus = true });
            }
        }
    }

    /// <summary>
    /// Adds the plan's steps to the end of the queue, in the given lane. A plan's materials are "until I own N": the
    /// bank is topped up to what the plan needs. With "every material" (a queue that starts over) N is one round's need,
    /// so each round tops up only what the last one used. The item itself is then "make N more" when "Make" was chosen:
    /// an "until I own N" for it would be reached in the first round and leave every later round with nothing to do.
    /// With "Own in total" it stays "until I own N": the player asked for a cap (keep 1000 food in the bank), and a
    /// round only makes what was used since (ted1985 on Nexus, 26 Nov). With <paramref name="sell"/> a step that sells
    /// what was made comes last (keeping what the bank held before a "make N more"). Returns how many were added.
    /// With <paramref name="skipWhenEnough"/> ("Own in total" only, 0.20.0, asked on Nexus) every step but the sale gets
    /// "only if the bank holds fewer than N [the item]": a round in which the bank already holds enough takes none of
    /// the chain, so no ore is mined for daggers nobody needs.
    /// With <paramref name="follow"/> (0.24.0, "materials follow what is missing") every material step remembers the
    /// plan and works its number out again when its turn comes (see <see cref="Resized"/>); the item's own step keeps
    /// the number asked for. Not with "every material" and "Make" (a round of "make N more" has no end to work back
    /// from) nor "doubles don't count" (what the item still lacks is a count of times, not of items in the bank).
    /// With "every material" and "Own in total" each round's material steps then work out what that round still lacks.
    /// </summary>
    public static int AddToQueue(PlanResult plan, int lane = 1, bool sell = false, bool skipWhenEnough = false, bool follow = false)
    {
        List<Step> steps = StepsFor(plan, lane, sell, skipWhenEnough, follow);
        Queue.AddRange(steps);
        return steps.Count;
    }

    /// <summary>
    /// A plan in batches (0.24.0, asked by Drakorex on Discord): one batch ("make <paramref name="batch"/> more", every
    /// material topped up to what that batch needs) is kept as a saved queue of its own, and the queue gets one step
    /// that runs it again and again until the plan's goal is reached (the bank holds the number, the skill its level,
    /// the mastery task is complete). Long chains then never gather far ahead of what the last step uses, and a queue
    /// stopped early has finished items to show. The batch's last step also stops at the goal, so the last batch does
    /// not overshoot. Each batch counts the bank as it is, so what one leaves over is used by the next. A sale (not on
    /// the Sacrificial Anvil or Astral Offerings, which stay in the batch) comes after the whole run.
    /// Returns the saved queue's name, or null with the reason in <paramref name="why"/>.
    /// </summary>
    public static string? AddInBatches(Game game, PlanResult plan, int batch, int lane = 1, bool sell = false, bool skipWhenEnough = false, Action<List<Step>>? put = null)
    {
        // (a batch is never bigger than the whole plan: "make 10 in batches of 50" is one batch of 10)
        long whole = plan.Task != null || plan.Level > 0 ? plan.Times : plan.Unlock != null ? plan.Asked : plan.Own - plan.StockBefore;
        if (whole > 0) batch = (int)Math.Min(batch, whole);
        // (a burn to a level or for a task: a batch burns this many, its logs got first)
        // (the queue's steps only for the levels they reach: a batch ignores the bank anyway; Maple Logs at
        // Firemaking 45 after "Teak Logs to 45")
        PlanResult one = plan.UseUp
            ? Compute(game, plan.Item, batch, Queue.Steps, everything: true, via: plan.Made, ways: plan.Ways, useUp: true)
            : Compute(game, plan.Item, batch, Queue.Steps, more: true, everything: true, via: plan.Made ?? plan.Via, ways: plan.Ways);
        if (one.Steps.Count == 0) return null;
        List<Step> inner = StepsFor(one, 1, sell, false, follow: true);   // (each batch rechecks the chain: only what it still lacks)
        Step? sale = inner.LastOrDefault(s => s.IsSell);
        if (sale != null) inner.Remove(sale);
        Step? last = inner.LastOrDefault(s => s.Subject == plan.Item.Id && !s.IsInstant);
        if (last == null) return null;
        bool anvil = last.Mode is { Length: > 0 };
        // The goal of the whole run: the batches go round until it is reached.
        Goal goal = plan.Task != null ? new Goal { Until = Until.Mastery, Amount = 1, Subject = plan.Task.Id, SubjectName = plan.Task.Text }
            : plan.Level > 0 ? new Goal { Until = Until.Level, Amount = plan.Level, Subject = plan.Skill, SubjectName = plan.Skill }
            // (on the anvil the items never reach the bank: so many batches instead)
            // (an unlock counts what is gained, not what the bank holds: so many batches too)
            : anvil || plan.Unlock != null ? new Goal { Until = Until.Times, Amount = Math.Max(1, Math.Ceiling(Math.Max(1, plan.Own - plan.StockBefore) / (double)batch)) }
            : new Goal { Until = Until.Item, Amount = Math.Min(plan.Own, Queue.MaxStopAmount), Subject = plan.Item.Id, SubjectName = plan.Item.DisplayName.GetPluralText(2) };
        // (beside the food stop a fight or a pickpocket already has, not in its place)
        if (goal.Until != Until.Times)
        {
            if (last.Or == null) last.Or = goal.Copy();
            else (last.More ??= new List<Goal>()).Add(goal.Copy());
        }
        string name = Share.CleanName($"Plan: {plan.Item.DisplayName.GetPluralText(2)} (batches of {batch})");
        string first = name;
        for (int n = 2; Queue.GetPreset(name) != null; n++) name = Share.Numbered(first, n);
        if (!Queue.SavePlanQueue(name, inner)) return null;
        var steps = new List<Step>
        {
            new()
            {
                Entity = Step.CallEntity, TargetId = name, Name = $"Run saved queue: {name}", Lane = lane,
                Until = goal.Until, Amount = goal.Amount, Subject = goal.Subject, SubjectName = goal.SubjectName,
                If = skipWhenEnough && !plan.More && plan.Own >= 1 ? SkipCondition(plan) : null,
            },
        };
        if (sale != null) steps.Add(SellStep(plan.Item, plan.More || plan.Task != null || plan.Level > 0 ? plan.StockBefore : 0, lane));
        if (put != null) put(steps); else Queue.AddRange(steps);   // (the window puts them at the top with "Add at the top")
        return name;
    }

    /// <summary>
    /// A plan as a saved queue of its own (0.24.0, asked by Drakorex on Discord): a top-up to run before a fight. The
    /// whole plan is kept as a saved queue whose material steps recheck what is missing each time it runs, with an
    /// Equip step at the end when the item can be worn, eaten or put in a toolbelt. The queue gets one step that runs
    /// it once and comes back, only if the bank holds fewer than the plan's number ("Own in total"): with enough, none
    /// of it starts. Returns the saved queue's name, or null.
    /// </summary>
    public static string? AddAsQueue(Game game, PlanResult plan, int lane = 1, bool sell = false, Action<List<Step>>? put = null)
    {
        List<Step> inner = StepsFor(plan, 1, sell, false, follow: true);
        if (inner.Count == 0) return null;
        if (!sell && EquipStepFor(game, plan.Item) is { } equip) inner.Add(equip);
        string name = Share.CleanName(plan.More ? $"Plan: {plan.Asked:N0} more {plan.Item.DisplayName.GetPluralText(2)}" : $"Plan: {plan.Own:N0} {plan.Item.DisplayName.GetPluralText(2)}");
        string unique = name;
        for (int n = 2; Queue.GetPreset(unique) != null; n++) unique = Share.Numbered(name, n);
        if (!Queue.SavePlanQueue(unique, inner)) return null;
        var call = new List<Step>
        {
            new Step
            {
                Entity = Step.CallEntity, TargetId = unique, Name = $"Run saved queue: {unique}", Lane = lane, Until = Until.Stops,
                If = !plan.More && plan.Task == null && plan.Level == 0 && !plan.UseUp && plan.Own >= 1 ? SkipCondition(plan) : null,
            },
        };
        if (put != null) put(call); else Queue.AddRange(call);
        return unique;
    }

    /// <summary>
    /// The Equip step that puts an item to use, for "then equip it" after a recipe and for the end of a plan kept as a
    /// saved queue: bait into the bait box of the skill that fishes with it, food into Combat's food box (else the first
    /// skill that eats), a toolbelt item into the toolbelt that takes it, gear into its slot; all of it, as a stack where
    /// it stacks. Null for anything else.
    /// </summary>
    public static Step? EquipStepFor(Game game, Item item)
    {
        string name = $"Equip: {item.DisplayName.GetPluralText(1)}";
        if (item.Capabilities.TryGet<FishingBaitCapability>(out _)
            && Queue.BaitSkills(game).FirstOrDefault(s => Queue.BaitSlot(game, s.Id)?.BaitItems.Contains(item) == true) is { Id: not null } baitSkill)
            return new Step { Entity = Step.EquipEntity, TargetId = item.Id, Subject = Step.BaitSubject, Extra = baitSkill.Id, SubjectName = baitSkill.Name, Name = name };
        if (item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.CombatFood.FoodCapability>(out _))
        {
            var skills = Queue.FoodSkills(game);
            if (skills.Count == 0) return null;
            var (id, skillName) = skills.FirstOrDefault(s => s.Id == "MelvorBase:Combat") is { Id: not null } combat ? combat : skills[0];
            return new Step { Entity = Step.EquipEntity, TargetId = item.Id, Subject = Step.FoodSubject, Extra = id, SubjectName = skillName, Name = name };
        }
        if (item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.Toolbelt.ToolbeltCapability>(out var tool))
        {
            if (Queue.ToolbeltFor(game, item, "") is not { } belt) return null;
            return new Step
            {
                Entity = Step.EquipEntity, TargetId = item.Id, Subject = tool.CanEquipQuantity ? Step.ToolbeltStack : Step.ToolbeltOne,
                Extra = belt.Entity.Id, SubjectName = belt.Entity.DisplayName.Text, Name = name,
            };
        }
        if (item.Capabilities.TryGet<GamesByMalcs.Melvor2.Components.Equipment.EquipmentCapability>(out var gear))
            return new Step { Entity = Step.EquipEntity, TargetId = item.Id, Subject = gear.CanEquipQuantity ? "stack" : "", Name = name };
        return null;
    }

    /// <summary>The steps <see cref="AddToQueue"/> adds, without adding them (the window puts them at the end or the top).</summary>
    public static List<Step> StepsFor(PlanResult plan, int lane = 1, bool sell = false, bool skipWhenEnough = false, bool follow = false)
    {
        sell &= !plan.UseUp;   // (what is used up is not sold, nor offered on the anvil)
        // "Then sell them" for a recipe with the Sacrificial Anvil (Smithing) or Astral Offerings (Beastcrafting) unlocked
        // (0.24.0, asked by Drakorex on Discord): any reward mode the game offers for the recipe gives its own rewards in
        // place of the item, so it is used instead of a sale afterwards.
        // As the item never reaches the bank, that step counts the times it is made (or its mastery task), and the
        // materials cannot follow what the bank lacks.
        int lastAt = plan.Steps.FindLastIndex(l => !l.Bonus && l.Item == plan.Item && !l.Maker!.Opens);
        (string Id, string Name) anvil = sell && lastAt >= 0 ? Targets.Modes(plan.Steps[lastAt].Maker!.Action, plan.Steps[lastAt].Maker!.Target.Id).FirstOrDefault() : default;
        bool onAnvil = anvil.Id is { Length: > 0 };
        if (onAnvil) follow = false;
        // (with "full round of materials" only for "Own in total" or a task: they have an end to work back from, a
        // round of "Make" does not; Drakorex on Discord: the flax step should count the string the bank holds)
        // (relative for "Make" that goes round, a loop or a saved queue: each round works out what making that many
        // more needs from the bank of the moment, so a Seaweed Clump is only fished when there is not enough Seaweed
        // or Sushi Base; Drakorex)
        bool relative = plan.Everything && plan.More;
        PlanRef? sizing = follow && !plan.ByTimes && !plan.UseUp
            ? new PlanRef { Item = plan.Item.Id, Own = relative ? plan.Asked : plan.Own, More = relative ? true : null, Via = plan.Via, Task = plan.Task?.Id, Level = plan.Level > 0 ? plan.Level : null, Skill = plan.Level > 0 ? plan.Skill : null,
                Ways = plan.Ways is { Count: > 0 } w ? new Dictionary<string, string>(w) : null } : null;
        bool makeMore = plan.Everything && plan.More;
        Goal? shared = skipWhenEnough && !plan.More && plan.Own >= 1 ? SkipCondition(plan) : null;
        Step Opening(PlanLine line)
        {
            Step open = OpenStep(line.Maker!.Chest!, 0, lane);
            open.If = shared?.Copy();
            return open;
        }
        Mastery.Task? task = plan.Task;
        var steps = plan.Steps.Select(line => line.Maker!.Opens ? Opening(line) : line.Consumes ? new Step
        {
            // "Use up" (0.24.0): the action runs until it has used up that many of the item; burning to a level or for a
            // mastery task runs until the game says it is there.
            Entity = line.Maker!.Entity.Id, TargetId = line.Maker.Target.Id, Extra = line.Maker.Target.Extra, Name = line.Maker.Name,
            Until = plan.Level > 0 ? Until.Level : task != null ? Until.Mastery : Until.Spent,
            Amount = plan.Level > 0 ? plan.Level : task != null ? 1 : plan.Asked,
            Subject = plan.Level > 0 ? plan.Skill : task != null ? task.Id : plan.Item.Id,
            SubjectName = plan.Level > 0 ? plan.Skill : task != null ? task.Text : plan.Item.DisplayName.GetPluralText(2), Lane = lane, If = shared?.Copy(),
        } : task != null && line.Item == plan.Item && !line.Bonus && !plan.UseUp ? new Step
        {
            // The task's step ends when the game marks the task complete (0.24.0), however many doubling gave.
            Entity = line.Maker!.Entity.Id, TargetId = line.Maker.Target.Id, Extra = line.Maker.Target.Extra, Name = line.Maker.Name,
            Until = Until.Mastery, Amount = 1, Subject = task.Id, SubjectName = task.Text, Lane = lane, If = shared?.Copy(),
        } : plan.Level > 0 && line.Item == plan.Item && !line.Bonus && !plan.UseUp ? new Step
        {
            // A plan to a skill level (0.24.0): the step ends when the skill gets there, however many it takes.
            Entity = line.Maker!.Entity.Id, TargetId = line.Maker.Target.Id, Extra = line.Maker.Target.Extra, Name = line.Maker.Name,
            Until = Until.Level, Amount = plan.Level, Subject = plan.Skill, SubjectName = plan.Skill, Lane = lane, If = shared?.Copy(),
        } : plan.ByTimes && line.Item == plan.Item && !line.Bonus && !plan.UseUp ? new Step
        {
            // "Doubles don't count" (0.24.0): the recipe is done this many times, whatever doubling adds.
            Entity = line.Maker!.Entity.Id, TargetId = line.Maker.Target.Id, Extra = line.Maker.Target.Extra, Name = line.Maker.Name,
            Until = Until.Times, Amount = plan.Times, Subject = line.Item.Id, SubjectName = line.ItemName, Lane = lane, If = shared?.Copy(),
        } : new Step
        {
            Entity = line.Maker!.Entity.Id, TargetId = line.Maker.Target.Id, Extra = line.Maker.Target.Extra,
            Name = line.Maker.Name,
            Until = (makeMore || plan.Unlock != null) && line.Item == plan.Item ? Until.Made : Until.Item,
            Amount = (makeMore || plan.Unlock != null) && line.Item == plan.Item ? line.Missing : line.Need,
            Subject = line.Item.Id, SubjectName = line.ItemName, Lane = lane, If = shared?.Copy(),
            Plan = line.Item == plan.Item ? null : sizing?.Copy(),
        }).ToList();
        // A fight, a pickpocket or a course stops when the food runs out, whatever its goal (a task, a level, "use up"),
        // as a step added by hand does: with no food left (or none chosen) nothing is eaten, and the character can die.
        for (int i = 0; i < steps.Count; i++)
            if (!plan.Steps[i].Maker!.Opens && plan.Steps[i].Maker!.Action is CombatActionComponent or ThievingActionComponent or AgilityActionComponent && steps[i].Or == null)
                steps[i].Or = new Goal { Until = Until.FoodRunsOut };
        if (onAnvil)
        {
            Step made = steps[lastAt];
            made.Mode = anvil.Id;
            made.Name += $" ({anvil.Name})";
            if (made.Until is Until.Item or Until.Made) { made.Until = Until.Times; made.Amount = plan.ByTimes ? plan.Times : plan.Steps[lastAt].Actions; }
        }
        else if (sell && steps.Count > 0)
            steps.Add(SellStep(plan.Item, plan.More || plan.Task != null || plan.Level > 0 ? plan.StockBefore : 0, lane));
        return steps;
    }

    /// <summary>The "only if" a plan's steps share with "skip if enough in the bank": the bank holds fewer than the plan's total.</summary>
    public static Goal SkipCondition(PlanResult plan) => new()
    {
        Until = Until.ItemBelow, Amount = Math.Min(plan.Own, Queue.MaxStopAmount), Subject = plan.Item.Id, SubjectName = plan.Item.DisplayName.GetPluralText(2),
    };

    /// <summary>A step that opens all of a chest (or other openable item) but <paramref name="keep"/> (0.24.0).</summary>
    public static Step OpenStep(Item item, long keep, int lane = 1) => new()
    {
        Entity = Step.OpenEntity, TargetId = item.Id, Extra = "", Name = "Open: " + item.DisplayName.GetPluralText(2),
        Until = Until.Stops, Amount = keep, Subject = item.Id, SubjectName = item.DisplayName.GetPluralText(2), Lane = lane,
    };

    /// <summary>A step that sells all of an item but <paramref name="keep"/>.</summary>
    public static Step SellStep(Item item, long keep, int lane = 1) => new()
    {
        Entity = Step.SellEntity, TargetId = item.Id, Extra = "", Name = "Sell: " + item.DisplayName.GetPluralText(2),
        Until = Until.Stops, Amount = keep, Subject = item.Id, SubjectName = item.DisplayName.GetPluralText(2), Lane = lane,
    };

    public static string Time(double seconds)
    {
        if (seconds < 90) return Lang.F("planner.s", "{seconds:0} s", ("seconds", Math.Max(1, Math.Round(seconds))));
        if (seconds < 5400) return Lang.F("planner.min", "{minutes:0} min", ("minutes", Math.Round(seconds / 60)));
        double hours = Math.Floor(seconds / 3600), minutes = Math.Round((seconds - hours * 3600) / 60);
        if (minutes >= 60) { hours++; minutes = 0; }
        return hours >= 48 ? Lang.P("planner.days", Math.Round(seconds / 86400, 1), "{count:0.#} day", "{count:0.#} days") : minutes == 0 ? Lang.F("planner.h", "{hours:0} h", ("hours", hours)) : Lang.F("planner.h_min", "{hours:0} h {minutes:0} min", ("hours", hours), ("minutes", minutes));
    }
}
