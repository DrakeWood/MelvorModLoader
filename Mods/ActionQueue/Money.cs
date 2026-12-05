using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Data.Currencies;
using GamesByMalcs.Melvor2.Data.Items;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Bank;

namespace ActionQueue;

/// <summary>
/// 0.22.0: what actions, plans and queues are worth in gold. Everything is valued at the bank's sell price as the game
/// reports it now (so the character's selling bonuses count), and times are the recipe's own at the current speed.
/// A step's "net" is the value of what it makes, less the value of what it uses up and the gold it costs; added up
/// over a queue the materials cancel out, which leaves what the queue adds to the bank's worth. Reads only.
/// </summary>
public static class Money
{
    public const string Gold = "MelvorBase:GoldPieces";

    /// <summary>One action of a skill (a rock, a fishing spot, a recipe) with everything it gives and costs, per action.</summary>
    public sealed class Group
    {
        public Maker Lead = null!;
        public List<Maker> Products = new();
        public double Revenue, Inputs, GoldCost, Seconds;
        /// <summary>Value made less the value of what is used up and the gold paid: materials counted at their sell price (as if bought).</summary>
        public double Net => Revenue - Inputs - GoldCost;
        public string Name => Lead.Name;
        public Maker? Main => Products.FirstOrDefault(p => p.Main) ?? Lead;
    }

    /// <summary>The ways to make things, with their values; kept for a few seconds because the planner asks often.</summary>
    public sealed class Book
    {
        public Dictionary<string, Group> Groups = new();
        public Dictionary<Item, List<Maker>> Makers = new();
        public Func<Item, double> Price = _ => 0;
        public string GoldName = "gold";
        public Game Game = null!;
    }

    static Book? s_book;
    static ulong s_bookAt;
    static Game? s_bookGame;

    public static string Key(string entity, string target) => entity + "|" + target;

    public static Book Read(Game game)
    {
        ulong now = Godot.Time.GetTicksMsec();
        if (s_book != null && ReferenceEquals(s_bookGame, game) && now - s_bookAt < 15_000) return s_book;
        var book = new Book { Game = game, Makers = Planner.Makers(game) };
        BankEntity? bank = game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? e) ? e as BankEntity : null;
        var cache = new Dictionary<Item, double>();
        book.Price = item =>
        {
            if (cache.TryGetValue(item, out double known)) return known;
            double price = 0;
            try
            {
                if (item.SellsFor is { } sells && sells.Currency.Id == Gold)
                {
                    price = sells.Quantity;
                    if (bank != null)
                    {
                        var stats = bank.ItemSales.GetItemStats(item);
                        try { price = stats.PricePerItem.Value; }
                        finally { stats.Destroy(); }
                    }
                }
            }
            catch (Exception) { }
            return cache[item] = price;
        };
        try { book.GoldName = game.Data.GetDataRegistryOutput<Currency>().GetAllObjects().FirstOrDefault(c => c.Id == Gold)?.DisplayName.Text ?? "gold"; }
        catch (Exception) { }

        foreach (Maker m in book.Makers.Values.SelectMany(l => l).OrderBy(m => m.Main ? 0 : 1))
        {
            string key = Key(m.Entity.Id, m.Target.Id);
            if (!book.Groups.TryGetValue(key, out Group? g))
            {
                g = new Group { Lead = m, Seconds = m.Seconds };
                foreach ((Item item, int quantity) in m.Costs) g.Inputs += quantity * (1 - m.Preservation) * book.Price(item);
                foreach ((string currency, long quantity) in m.Money) if (currency == book.GoldName) g.GoldCost += quantity;
                book.Groups[key] = g;
            }
            g.Products.Add(m);
            g.Revenue += m.PerAction * book.Price(m.Product);
        }
        s_book = book; s_bookAt = now; s_bookGame = game;
        return book;
    }

    /// <summary>Forget the saved prices (a test changed something).</summary>
    public static void Reset() => s_book = null;

    public static string Gp(double value) => (value >= 0 ? "+" : "-") + Lang.N(Math.Abs(value));

    // ---------------------------------------------------------------- making the inputs yourself

    /// <summary>What it takes to make one of an item from nothing: seconds and gold, along the fastest way that can be done now.</summary>
    public sealed record Unit(double Seconds, double Gold, Maker By);

    sealed class Chain
    {
        readonly Book _book;
        readonly Dictionary<Item, Unit?> _memo = new();
        readonly HashSet<Item> _busy = new();
        public Chain(Book book) { _book = book; }

        public Unit? Of(Item item)
        {
            if (_memo.TryGetValue(item, out Unit? known)) return known;
            if (!_busy.Add(item)) return null;   // a recipe loop is no way to get it
            Unit? best = null;
            foreach (Maker m in _book.Makers.GetValueOrDefault(item) ?? new List<Maker>())
            {
                if (m.Hidden || m.Seconds <= 0 || m.PerAction <= 0) continue;
                if (!Targets.Unlocked(m.Action, m.Target, out string problem) || problem != "") continue;
                double seconds = m.Seconds, gold = Gold(m);
                bool ok = true;
                foreach ((Item cost, int quantity) in m.Costs)
                {
                    Unit? inner = Of(cost);
                    if (inner == null) { ok = false; break; }
                    double q = quantity * (1 - m.Preservation);
                    seconds += q * inner.Seconds;
                    gold += q * inner.Gold;
                }
                if (!ok) continue;
                var unit = new Unit(seconds / m.PerAction, gold / m.PerAction, m);
                if (best == null || unit.Seconds < best.Seconds) best = unit;
            }
            _busy.Remove(item);
            return _memo[item] = best;
        }

        double Gold(Maker m) => m.Money.Where(c => c.Currency == _book.GoldName).Sum(c => (double)c.Quantity);
    }

    // ---------------------------------------------------------------- the ranking

    public sealed class Row
    {
        public Group Group = null!;
        public Item Product = null!;
        /// <summary>Gold per hour with the materials bought (valued at their sell price); only that action's own time.</summary>
        public double Buy;
        /// <summary>Gold per hour when every material is made by you first: its time is part of the hour. Null with no materials.</summary>
        public double? Make;
        public double MakeSeconds;
        public string Via = "";
        /// <summary>Materials no gathering or crafting skill makes (drops from monsters...): the action cannot be done on its own.</summary>
        public string Outside = "";
        /// <summary>The rate that ranks: with every material made by you (gathering has none, so its own rate). "Buy" assumes the materials simply exist, so it never ranks.</summary>
        public double Best => Make ?? Buy;
        public bool BestIsMake => Make != null;
        public double PerAction => Group.Net;
    }

    /// <summary>
    /// Every action the character can do now that has a known time and sells for gold, best gold per hour first.
    /// "Buy" counts each material at its sell price and only the action's own time. "Make" counts the gold the product
    /// brings, less gold the chain costs, over the time of the action and of making every material by the fastest unlocked
    /// way (cooking a fish includes catching it). A material nothing makes is counted as bought. The "Make" rate ranks (gathering has no materials: its own rate).
    /// </summary>
    public static List<Row> Rank(Game game)
    {
        Book book = Read(game);
        var chain = new Chain(book);
        var rows = new List<Row>();
        foreach (Group g in book.Groups.Values)
        {
            Maker lead = g.Lead;
            if (lead.Hidden || g.Seconds <= 0 || g.Revenue <= 0) continue;
            if (!Targets.Unlocked(lead.Action, lead.Target, out string problem) || problem != "") continue;
            var row = new Row { Group = g, Product = (g.Main ?? lead).Product, Buy = g.Net / g.Seconds * 3600 };
            if (lead.Costs.Count == 0) row.Make = row.Buy;
            else
            {
                double seconds = g.Seconds, gold = g.GoldCost, bought = 0;
                var via = new List<string>();
                var outside = new List<string>();
                foreach ((Item item, int quantity) in lead.Costs)
                {
                    double q = quantity * (1 - lead.Preservation);
                    Unit? unit = chain.Of(item);
                    if (unit == null) { bought += q * book.Price(item); outside.Add(item.DisplayName.GetPluralText(2)); continue; }
                    seconds += q * unit.Seconds;
                    gold += q * unit.Gold;
                    via.Add(unit.By.Name);
                }
                row.Outside = string.Join(", ", outside);
                if (via.Count > 0 && outside.Count == 0)
                {
                    row.MakeSeconds = seconds;
                    row.Make = (g.Revenue - gold - bought) / seconds * 3600;
                    row.Via = string.Join(", ", via);
                }
            }
            rows.Add(row);
        }
        return rows.OrderBy(r => r.Outside != "" ? 1 : 0).ThenByDescending(r => r.Best).ToList();
    }

    // ---------------------------------------------------------------- plans and queues

    /// <summary>Worth added by a plan: each step's actions times its net. Steps and the plan's own total.</summary>
    public static void Fill(Game game, PlanResult plan)
    {
        try
        {
            Book book = Read(game);
            double total = 0;
            foreach (PlanLine line in plan.Steps)
            {
                if (line.Maker == null || !book.Groups.TryGetValue(Key(line.Maker.Entity.Id, line.Maker.Target.Id), out Group? g)) continue;
                line.Net = line.Actions * g.Net;
                total += line.Net;
            }
            plan.Net = total;
            plan.NetKnown = true;
        }
        catch (Exception e) { Queue.Log("Money: a plan could not be valued: " + e.Message); }
    }
}
