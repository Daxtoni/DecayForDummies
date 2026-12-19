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
/// <param name="CanIgnite">Could the character ignite at all? Null = not known (older data).</param>
public record Lesson(DateTimeOffset At, string Rarity, bool Auto, Reading Start, Reading Before, Reading? After, bool Killed, int? DiedAfterMs = null,
    int MaxLife = 0, bool? CanIgnite = null)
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
    public float Damage(float igniteSeconds) => Died(igniteSeconds) ? 1 : Math.Min(1, Power(igniteSeconds) ?? 1);

    /// <summary>
    /// The explosion or its ignite killed it. Never looks further ahead than the ignite lasts: without one, something else killed it.
    /// </summary>
    public bool Died(float igniteSeconds) =>
        Killed || After is { BurnPerSecond: > 0 } after &&
        DiedAfterMs <= Math.Min(igniteSeconds * 1000, Follow.SettleMs + (after.IgniteSeconds ?? igniteSeconds) * 1000);

    /// <summary>Like <see cref="Damage"/>, but 2 = enough for twice the HP. Null = not known, the explosion killed it at once.</summary>
    public float? Power(float igniteSeconds)
    {
        if (Killed || After is not { } after)
            return null;
        var ignite = after.BurnPerSecond * Math.Min(igniteSeconds, after.IgniteSeconds ?? 0);
        return (Before.Health - after.Health + ignite) / Before.Health;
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

/// <param name="ForgetBefore">Set by a reset: older explosions of this rarity no longer count, they came from a weaker or stronger build.</param>
public record LearnChange(DateTimeOffset At, string Map, string Rarity, float From, float To, string Reason, DateTimeOffset? ForgetBefore = null);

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
/// in small steps until there are some. It goes down faster if enough monsters died to the ignite: then the damage shows what they needed.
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

    // Most died at once, so the ignite had nothing left to do. It can't be known how much earlier would have been enough, but the next
    // maps show it: their survivors move the value up again.
    private const float MaxLowerTooLate = 0.75f;

    private const float MaxLowerMeasured = 0.5f;
    private const int MinMeasured = 5;
    private const float Lowest = 0.005f, Highest = 3;

    // After a manual explosion: only a result this far off resets the value.
    private const float FarOff = 1.5f;
    private const float MaxResetUp = 2;

    // One explosion alone can be a lucky one, so then stay further away from what it needed.
    private const float MarginForOne = 1.5f, MarginForTwo = 1.2f;

    // With less of the HP gone, the hits of the player matter more than the explosion.
    private const float MinPower = 0.25f;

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
            .Select(x => (x.At, Ratio: ratioOf(x.Start), Damage: x.Damage(igniteSeconds), Power: x.Power(igniteSeconds), TooLate: x.Killed && x.CanIgnite == true))
            .Where(x => x.Ratio > 0 && x.Damage > 0)
            .Select(x => (x.At, x.Ratio, x.TooLate, Needed: x.Damage >= 1 ? 0 : x.Ratio / x.Damage,
                Measured: x.Power > 0 ? Math.Min(x.Ratio / x.Power.Value, x.Damage >= 1 ? x.Ratio : float.MaxValue) : (float?)null))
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

        // What the ignite finished shows how much was needed. Those that died at once needed even less.
        var measured = close.Select(x => x.Measured).OfType<float>().Order().ToList();
        if (measured.Count >= MinMeasured && measured[(int)Math.Ceiling(goal * measured.Count - 0.001f) - 1] is var most && most < current * MaxLower)
            return new Verdict(rarity, current, Limit(Math.Max(most, current * MaxLowerMeasured)), $"too high: {measured.Count} measured, most needed {most:0.000}");

        // With an ignite, a monster that dies at once could have been exploded earlier.
        var atOnce = close.Count(x => x.TooLate);
        var tooLate = igniteSeconds > 0 && atOnce * 2 > close.Count;
        var lowest = current * (tooLate ? MaxLowerTooLate : MaxLower);

        // Only go down with some room left, or the value would jump up and down.
        var lower = needed.Where(x => x > lowest && x < current).Prepend(lowest)
            .Where(x => Survivors(x) <= allowed / 2).Select(x => (float?)x).FirstOrDefault();
        return lower is { } value && Limit(value) < current - 0.0005f
            ? new Verdict(rarity, current, Limit(value), tooLate ? $"too late: {atOnce} of {close.Count} died at once, nothing left for the ignite" : $"maybe too high: {now}")
            : Keep($"fits: {now}");
    }

    /// <summary>
    /// Call after a manual explosion: was the result so far off the expected one that the value can't be right? Then start over from what
    /// the monster really needed.
    /// </summary>
    /// <param name="lessons">Oldest first, the last one is the new explosion.</param>
    /// <param name="forgetBefore">Where the new data starts, if the value changed.</param>
    public static Verdict AfterManual(string rarity, float current, IEnumerable<Lesson> lessons, Func<Reading, float> ratioOf, float igniteSeconds,
        out DateTimeOffset? forgetBefore)
    {
        forgetBefore = null;
        Verdict Keep(string reason) => new(rarity, current, current, reason);
        if (current <= 0)
            return Keep("off");

        var last = lessons.Where(x => x.Rarity == rarity && !x.Auto).TakeLast(2).Select(x => (x.At, Result: Measure(x))).Reverse().ToList();
        if (last.Count == 0 || last[0].Result is not { } newest)
            return Keep("the last manual explosion proves nothing");
        var before = last.Count > 1 ? last[1].Result : null;

        // Too high: it died, or would have, with far less Decay than the value asks for.
        var needed = before is { } b ? Math.Max(newest.Needed, b.Needed) * MarginForTwo : newest.Needed * MarginForOne;
        if (newest.Died && needed * FarOff <= current)
        {
            forgetBefore = last[^1].At;
            return new Verdict(rarity, current, Limit(needed), $"reset, far too high: a manual explosion needed only {newest.Needed:0.000}");
        }

        // Too low: two in a row, because one can fail for other reasons, for example if it did not ignite.
        if (!newest.Died && before is { Died: false } old && Math.Min(newest.Needed, old.Needed) is var least && least >= current * FarOff)
        {
            forgetBefore = last[^1].At;
            return new Verdict(rarity, current, Limit(Math.Min(least, current * MaxResetUp)), $"reset, far too low: two manual explosions needed {least:0.000} or more");
        }
        return Keep($"fits the last manual explosion, it needed {(newest.Exact ? "" : "at most ")}{newest.Needed:0.000}");

        // Null = says nothing about the value.
        (float Needed, bool Died, bool Exact)? Measure(Lesson x)
        {
            // Just before the explosion: in a manual use, much more Decay can still be added after the key press.
            var ratio = ratioOf(x.Before);
            if (x.StoppedByPhase || ratio <= 0)
                return null;
            if (x.Power(igniteSeconds) is { } power && (power >= MinPower || x.Died(igniteSeconds)))
            {
                var died = power >= 1 || x.Died(igniteSeconds);
                // Far below the value, what a survivor needed can't be worked out.
                return !died && ratio < current * TooLittleFactor ? null : (power >= 1 ? ratio / power : died ? ratio : ratio / power, died, power >= 1 || !died);
            }
            // Killed at once: it needed no more than this, which only helps below the value.
            return x.Died(igniteSeconds) && ratio < current ? (ratio, true, false) : null;
        }
    }

    private static float Limit(float value) =>
        Math.Clamp((float)(Math.Ceiling(value * 1000 - 0.001) / 1000), Lowest, Highest);
}
