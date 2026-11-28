using System;
using System.Collections.Generic;
using GamesByMalcs.Melvor2;
using GamesByMalcs.Melvor2.Entities;
using GamesByMalcs.Melvor2.Entities.Agility;

namespace ActionQueue;

/// <summary>
/// Agility's techniques (Climbing, Jumping, Evading...) as the goal "a skill reaches this level" (0.18.0, asked on
/// Nexus: "stop training when Climbing reaches technique level 20"). Each technique has its own level, up to its own
/// cap (40), and is trained by an Agility course path that has obstacles of that technique. A goal keeps
/// "technique:" and the technique's id as its subject; its level is read from the game by that id, which also works on
/// the game's own thread for offline progress. Only the words shown come from the game's names (main thread only).
/// </summary>
public static class Techniques
{
    public const string AgilityId = "MelvorBase:Agility";
    public const string Prefix = "technique:";

    /// <summary>True when a level goal's subject is a technique.</summary>
    public static bool Is(string? subject) => subject != null && subject.StartsWith(Prefix, StringComparison.Ordinal);

    static AgilityEntity? Agility(Game game) =>
        game.Entities.TryGetObjectById(AgilityId, out GameEntity? e) ? e as AgilityEntity : null;

    /// <summary>The technique this subject names, or null (not a technique, or not in this game).</summary>
    public static ActiveAgilityTechnique? Find(Game game, string? subject)
    {
        if (!Is(subject) || Agility(game) is not { } agility) return null;
        string id = subject!.Substring(Prefix.Length);
        foreach (var pair in agility.Techniques.ActiveTechniques)
            if (pair.Key.Id == id) return pair.Value;
        return null;
    }

    /// <summary>The technique's level now (0: not in this game).</summary>
    public static int Level(Game game, string subject) => Find(game, subject)?.Experience.Level ?? 0;

    /// <summary>The highest level the technique can reach (0: not in this game).</summary>
    public static int Cap(Game game, string subject) => Find(game, subject)?.Experience.LevelCap ?? 0;

    /// <summary>
    /// "Climbing technique": the technique's name in the game's language (main thread), or the name saved with the goal.
    /// </summary>
    public static string Shown(string subject, string savedName)
    {
        string name = savedName;
        if (Targets.OnMainThread && Queue.CurrentGame is { } game && Find(game, subject) is { } t) name = t.Technique.DisplayName.Text;
        if (name == "") name = subject.Substring(Prefix.Length);
        return Lang.F("technique.name", "{name} technique", ("name", name));
    }

    /// <summary>A level goal's subject in words: a skill's name as saved, a technique as "Climbing technique".</summary>
    public static string NameFor(string subject, string savedName) => Is(subject) ? Shown(subject, savedName) : savedName;

    /// <summary>Every technique of this game for the level lists: key, the words shown, the name saved with a goal.</summary>
    public static List<(string Key, string Label, string Name)> All(Game game)
    {
        var all = new List<(string, string, string)>();
        if (Agility(game) is not { } agility) return all;
        foreach (var pair in agility.Techniques.ActiveTechniques)
        {
            string name = pair.Key.DisplayName.Text;
            string label = Lang.F("technique.label", "Agility: {name} technique", ("name", name));
            if (!pair.Key.UnlockRequirements.AreMet) label += Lang.T("technique.locked", " (locked)");
            all.Add((Prefix + pair.Key.Id, label, name));
        }
        return all;
    }

    /// <summary>
    /// Whether the Agility path running now trains this technique: the course gives technique XP and one of the path's
    /// obstacles is of that technique (as the game decides it, ActiveAgilityCoursePath.GetTechniqueExperience). Null
    /// when no course is running. Nothing is allocated: the queue looks every tick.
    /// </summary>
    public static bool? RunningPathTrains(Game game, string subject)
    {
        if (!Is(subject) || Agility(game) is not { } agility || agility.Action.CurrentPath is not { } path) return null;
        if (!path.Course.Course.GivesTechniqueXP) return false;
        string id = subject.Substring(Prefix.Length);
        IReadOnlyList<ActiveAgilityObstacle> obstacles = path.Obstacles;
        for (int i = 0; i < obstacles.Count; i++)
            if (obstacles[i].Obstacle.Technique?.Id == id) return true;
        return false;
    }
}
