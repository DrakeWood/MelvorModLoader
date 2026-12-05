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
        /// <summary>Gold per hour with every material supplied (valued at its sell price): only the action's own time counts.</summary>
        public double Supplied;
        /// <summary>Gold per hour when nothing is supplied and you make every material first: its time is part of the hour. Null when a material cannot be made by a skill.</summary>
        public double? Scratch;
        /// <summary>Gold per hour for an hour of this action, using what the bank holds of each material and making the rest.</summary>
        public double Bank;
        public double BankSeconds;
        /// <summary>How the materials the bank does not cover are made.</summary>
        public string Via = "";
        /// <summary>Materials the bank does not cover and no skill makes (drops from monsters...): the action cannot be done on its own.</summary>
        public string Outside = "";
        /// <summary>What ranks: the rate with what the bank holds (the same as "from scratch" with an empty bank).</summary>
        public double Best => Bank;
        public double PerAction => Group.Net;
    }

    /// <summary>
    /// Every action the character can do now that has a known time and sells for gold, best first. Three rates:
    /// "Supplied": materials count at their sell price and only the action's own time. "Scratch": nothing is supplied, so
    /// the time to make every material (fastest unlocked way) is part of the hour: cooking a fish includes catching it.
    /// "Bank": an hour of the action, using what the bank holds of each material (valued at sell price) and making the rest.
    /// A material no skill makes and the bank does not cover puts the action last. The bank rate ranks.
    /// </summary>
    public static List<Row> Rank(Game game)
    {
        Book book = Read(game);
        var chain = new Chain(book);
        BankEntity? bank = game.Entities.TryGetObjectById("MelvorBase:Bank", out GameEntity? be) ? be as BankEntity : null;
        var rows = new List<Row>();
        foreach (Group g in book.Groups.Values)
        {
            Maker lead = g.Lead;
            if (lead.Hidden || g.Seconds <= 0 || g.Revenue <= 0) continue;
            if (!Targets.Unlocked(lead.Action, lead.Target, out string problem) || problem != "") continue;
            double actions = 3600 / g.Seconds;   // an hour of the action itself
            var row = new Row { Group = g, Product = (g.Main ?? lead).Product, Supplied = g.Net / g.Seconds * 3600 };
            double sSeconds = g.Seconds, sGold = g.GoldCost, sBought = 0; bool scratchOk = true;   // from scratch
            double bSeconds = g.Seconds, bGold = g.GoldCost;                                         // with the bank
            var via = new List<string>();
            var outside = new List<string>();
            foreach ((Item item, int quantity) in lead.Costs)
            {
                double q = quantity * (1 - lead.Preservation), price = book.Price(item);
                Unit? unit = chain.Of(item);
                double held = bank?.Inventory.GetQuantity(item) ?? 0;
                double covered = Math.Min(1, held / Math.Max(1e-9, q * actions));
                if (unit == null)
                {
                    scratchOk = false;
                    bGold += q * price;   // covered by the bank or not, the rest is counted as bought
                    if (covered < 1) outside.Add(item.DisplayName.GetPluralText(2));
                    continue;
                }
                sSeconds += q * unit.Seconds; sGold += q * unit.Gold;
                bSeconds += q * (1 - covered) * unit.Seconds;
                bGold += q * (1 - covered) * unit.Gold + q * covered * price;
                if (covered < 1) via.Add(unit.By.Name);
            }
            row.Outside = string.Join(", ", outside);
            row.Via = string.Join(", ", via);
            if (scratchOk) row.Scratch = (g.Revenue - sGold - sBought) / sSeconds * 3600;
            row.BankSeconds = bSeconds;
            row.Bank = (g.Revenue - bGold) / bSeconds * 3600;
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
