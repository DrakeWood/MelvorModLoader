using System;
using System.Collections.Generic;
using System.Linq;
using GamesByMalcs.Melvor2;

namespace ActionQueue;

/// <summary>0.22.0: what the steps of the queue are worth in gold (see <see cref="Money"/>).</summary>
public static partial class Queue
{
    /// <summary>
    /// What a step still adds to the bank's worth, in gold, from what is left of its goal: the value of what it makes less
    /// the value of what it uses up and the gold it costs, at the bank's sell prices now. Null when the amount of work left
    /// cannot be told (fights, levels, a second goal, a hunt...). A sale only changes items into gold: nothing to count.
    /// </summary>
    public static double? NetOf(Step step)
    {
        Game? game = s_game;
        if (game == null || step.IsInstant || step.Run == RunState.Done || step.HasOthers) return null;
        try
        {
            if (Left(game, step) is not { } rest || rest <= 0) return null;
            Maker? m = MakerFor(game, step);
            if (m == null || m.PerAction <= 0) return null;
            if (!Money.Read(game).Groups.TryGetValue(Money.Key(m.Entity.Id, m.Target.Id), out Money.Group? g)) return null;
            // (the same count as the time left and the forecast; the anvil's way of making gives none of the product, and a hunt's
            // catch is luck: no gold is told for those)
            if (!string.IsNullOrEmpty(step.Mode) || step.Entity == HuntingId) return null;
            // (a level or a task goal is not told: its rest is not in actions, and the forecast has its own way for the XP)
            double? actions = step.Until == Until.Minutes ? (m.Seconds > 0 ? rest / m.Seconds : null)
                : step.Until is Until.Item or Until.Made or Until.Times or Until.Spent ? ActionsFor(game, step, step, m, rest) : null;
            return actions is { } n ? n * g.Net : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>What the steps still to do add to the bank's worth, how many steps that counts, and how many could not be valued.</summary>
    public static (double Net, int Counted, int Unknown) NetOfQueue()
    {
        double net = 0;
        int counted = 0, unknown = 0;
        foreach (Step step in Steps)
        {
            if (step.IsInstant || step.Run == RunState.Done) continue;
            if (NetOf(step) is { } n) { net += n; counted++; }
            else unknown++;
        }
        return (net, counted, unknown);
    }
}
