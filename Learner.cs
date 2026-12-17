using System;
using System.Collections.Generic;
using System.Linq;

namespace DecayForDummies;

/// <summary>What one explosion taught: the readings as the game showed them, so that a changed setting also counts for old ones.</summary>
/// <param name="Start">When the key was pressed.</param>
/// <param name="Before">Just before the explosion.</param>
/// <param name="After">When all overlapping explosions are over, null = the monster was gone.</param>
/// <param name="Killed">The explosion itself killed it.</param>
/// <param name="DiedAfterMs">Time from the explosion to its death, null = not seen, or the skill was used again before.</param>
/// <param name="MaxLife">0 = not known.</param>
public record Lesson(DateTimeOffset At, string Rarity, bool Auto, Reading Start, Reading Before, Reading? After, bool Killed, int? DiedAfterMs = null,
    int MaxLife = 0)
{
    private const float PhaseStep = 0.05f, PhaseTolerance = 0.001f;

    /// <summary>
    /// A boss that changes its phase takes no more damage at a fixed share of its life, like 50% or 10%. Then more Decay would not have
    /// helped, so this says nothing.
    /// </summary>
    public bool StoppedByPhase
    {
        get
        {
            if (Rarity != "Unique" || MaxLife <= 0 || Killed || After is not { Life: > 0 } after)
                return false;
            var steps = after.Life / (float)MaxLife / PhaseStep;
            var nearest = MathF.Round(steps);
            return nearest >= 1 && Before.Life > after.Life && MathF.Abs(steps - nearest) * PhaseStep <= PhaseTolerance;
        }
    }

    /// <summary>Share of the HP that the explosion and its ignite took, 1 = dead. If it really died in that time, the estimate doesn't matter.</summary>
    public float Damage(float igniteSeconds)
    {
        if (Killed || DiedAfterMs <= igniteSeconds * 1000 || After is not { } after)
            return 1;
        var ignite = after.BurnPerSecond * Math.Min(igniteSeconds, after.IgniteSeconds ?? 0);
        return Math.Min(1, (Before.Health - after.Health + ignite) / Before.Health);
    }
}

/// <summary>One area instance. Going back into it adds to the same map.</summary>
public class LearnMap
{
    public uint Hash { get; set; }
    public string Name { get; set; }
    public int Level { get; set; }
    public DateTimeOffset Started { get; set; }
    public List<Lesson> Lessons { get; set; } = [];

    /// <summary>How many of the lessons were there when the values were last checked.</summary>
    public int Learned { get; set; }
}

public record LearnChange(DateTimeOffset At, string Map, string Rarity, float From, float To, string Reason);

public class LearnData
{
    public int Version { get; set; } = 1;
    public List<LearnMap> Maps { get; set; } = []; // oldest first
    public List<LearnChange> Changes { get; set; } = []; // oldest first
}

/// <param name="Value">The Decay per HP to use from now on.</param>
public record Verdict(string Rarity, float Current, float Value, string Reason)
{
    public bool Changed => Value != Current;
}

/// <summary>
/// Checks the Decay per HP of one rarity against what happened. Nothing here is random: the same uses give the same value.
/// </summary>
/// <remarks>
/// A survivor tells what it would have needed: at 0.2 Decay per HP and half of its HP gone, that is 0.4. A kill only tells that the
/// value was enough, not how much less would have been. So survivors move the value up right away, and without survivors it goes down
/// in small steps until there are some.
/// </remarks>
public static class Learner
{
    /// <summary>As the game calls them, White = normal.</summary>
    public static readonly string[] Rarities = ["White", "Magic", "Rare", "Unique"];

    /// <summary>Fewer explosions than this prove nothing.</summary>
    public const int MinUses = 10;

    private const int MinNewUses = MinUses / 2;

    // An explosion far above the value kills at any value, so it says nothing about this one.
    private const float CloseFactor = 1.5f;

    // A survivor of an explosion far below the value took so little damage that what it needed can't be worked out from it.
    private const float TooLittleFactor = 1 / 3f;

    // It hardly took any damage (a boss that can't be hurt for a moment). More Decay would not have helped.
    private const float OutlierFactor = 3;

    private const float MaxRaise = 1.25f, MaxLower = 0.9f;
    private const float Lowest = 0.02f, Highest = 3;

    /// <summary>The last maps in which there was enough fighting.</summary>
    public static List<LearnMap> Fights(LearnData data, int maps, int minUses) =>
        data.Maps.Where(x => x.Lessons.Count >= minUses).TakeLast(maps).ToList();

    /// <param name="ratioOf">Decay per HP of a reading with the current settings.</param>
    /// <param name="goal">Share of the explosions that should kill, 0-1.</param>
    /// <param name="since">When the value was last changed: it needs a few newer uses before the next change.</param>
    public static Verdict Check(string rarity, float current, IEnumerable<Lesson> lessons, Func<Reading, float> ratioOf, float goal, float igniteSeconds,
        DateTimeOffset? since)
    {
        Verdict Keep(string reason) => new(rarity, current, current, reason);
        if (current <= 0)
            return Keep("off");

        var uses = lessons.Where(x => x.Rarity == rarity && !x.StoppedByPhase)
            .Select(x => (x.At, Ratio: ratioOf(x.Start), Damage: x.Damage(igniteSeconds))).Where(x => x.Ratio > 0 && x.Damage > 0)
            .Select(x => (x.At, x.Ratio, Needed: x.Damage >= 1 ? 0 : x.Ratio / x.Damage))
            .Where(x => x.Needed == 0 || x.Ratio >= current * TooLittleFactor).ToList();
        var needed = uses.Where(x => x.Needed > 0).Select(x => x.Needed).Order().ToList();
        var outlier = needed.Count > 0 ? needed[(needed.Count - 1) / 2] * OutlierFactor : 0;
        var close = uses.Where(x => x.Ratio <= current * CloseFactor && x.Needed <= outlier).ToList();
        if (close.Count < MinUses)
            return Keep($"not enough data ({close.Count} of {MinUses} explosions near this value)");
        if (close.Count(x => since == null || x.At > since) < MinNewUses)
            return Keep("waiting for more explosions since the last change");

        // Those that needed no more than this value would have died at it.
        int Survivors(float value) => close.Count(x => x.Needed > value);
        var allowed = (1 - goal) * close.Count;
        var now = $"{Survivors(current)} of {close.Count} would survive";

        if (Survivors(current) > allowed + 0.001f)
        {
            var enough = needed.First(x => x > current && Survivors(x) <= allowed + 0.001f);
            return new Verdict(rarity, current, Limit(Math.Min(enough, current * MaxRaise)), $"too low: {now}");
        }

        // Only go down with some room left, or the value would jump up and down.
        var lower = needed.Where(x => x > current * MaxLower && x < current).Prepend(current * MaxLower)
            .Where(x => Survivors(x) <= allowed / 2).Select(x => (float?)x).FirstOrDefault();
        return lower is { } value && Limit(value) < current - 0.0005f
            ? new Verdict(rarity, current, Limit(value), $"maybe too high: {now}")
            : Keep($"fits: {now}");
    }

    private static float Limit(float value) =>
        Math.Clamp((float)(Math.Ceiling(value * 1000 - 0.001) / 1000), Lowest, Highest);
}
