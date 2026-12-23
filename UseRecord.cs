using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DecayForDummies;

/// <summary>Follows one monster after Dreamer's Wrath was used. All times are ms since the key press.</summary>
public class Follow
{
    /// <summary>Overlapping explosions come at once or about 240 ms after the first one (measured).</summary>
    public const int SettleMs = 400;

    public Reading Last { get; private set; }
    public int? ExplodedMs { get; private set; }

    /// <summary>The last reading before its Decay exploded.</summary>
    public Reading? BeforeExplosion { get; private set; }

    /// <summary>A moment later. The explosion can ignite, so this also shows the new burn.</summary>
    public Reading? AfterExplosion { get; private set; }

    /// <summary>0 = the explosion killed it, null = not known (yet).</summary>
    public int? HealthAfterExplosion => AfterExplosion?.Health;

    public int? DiedMs { get; private set; }

    /// <summary>The game stopped sending it before it was seen dead.</summary>
    public int? GoneMs { get; private set; }

    /// <summary>It vanished together with its Decay: nearly always a kill that left no corpse.</summary>
    public bool VanishedInExplosion => GoneMs != null && GoneMs == ExplodedMs;

    public bool Ended => DiedMs != null || GoneMs != null;

    public Follow(Reading start) => Last = start;

    /// <param name="skillInUse">Only then a loss of Decay is an explosion.</param>
    public void Add(int ms, Reading now, bool skillInUse)
    {
        if (Ended)
            return;

        var dead = now.Valid && now.Health <= 0;
        if (ExplodedMs == null && skillInUse && Last.Decay > 0 && (!now.Valid || dead || now.Decay < Last.Decay / 2.0))
        {
            ExplodedMs = ms;
            BeforeExplosion = Last;
        }

        if (!now.Valid)
        {
            GoneMs = ms;
            return;
        }

        if (ExplodedMs is { } exploded && AfterExplosion == null && (dead || ms - exploded >= SettleMs))
            AfterExplosion = now;
        if (dead)
            DiedMs = ms;
        Last = now;
    }

    public object ToLog()
    {
        // Health taken by the explosions alone: without what burned off until the second reading.
        double? damage = null, perDecay = null;
        if (BeforeExplosion is { } before && HealthAfterExplosion is { } after)
        {
            damage = before.Health - after - (after > 0 ? Math.Max(before.BurnPerSecond, AfterExplosion.Value.BurnPerSecond) * SettleMs / 1000 : 0);
            var decay = (before.Decay + before.Overlap) * Math.Max(0, 100 - before.Resistance) / 100.0;
            perDecay = decay > 0 ? Math.Round(damage.Value / decay, 2) : null;
        }

        return new
        {
            explodedMs = ExplodedMs,
            beforeExplosion = BeforeExplosion,
            afterExplosion = AfterExplosion,
            healthAfterExplosion = HealthAfterExplosion,
            killedByExplosion = HealthAfterExplosion == null ? (bool?)null : HealthAfterExplosion == 0,
            damage = damage is { } d ? Math.Round(d) : (double?)null,
            // For a kill this is only a minimum: the explosion may have done more than the monster had left.
            damagePerDecay = perDecay,
            diedMs = DiedMs,
            goneMs = GoneMs,
            vanishedInExplosion = VanishedInExplosion,
            healthAtEnd = GoneMs != null ? null : (int?)Last.Health,
        };
    }
}

/// <summary>One use of Dreamer's Wrath: the situation when the key was pressed, and what happened to the monsters.</summary>
public class UseRecord(long start, bool auto, Target? target, string whyNot, Reading? reading)
{
    /// <summary>Dreamer's Wrath, as the game calls it.</summary>
    public const string SkillName = "herald_of_chayula_active";

    public const int MaxMs = 5000;
    private const int NotUsedMs = 1000;
    private const int MinMs = 1500;
    private const int FastMs = 1500;
    private const int SlowSampleMs = 100;

    private static readonly int[] HealthTimes = [250, 500, 750, 1000, 1500, 2000, 3000, 4000, 5000];

    private static readonly JsonSerializerOptions Json = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly List<object[]> _samples = [];
    private int _nextSample;
    private int? _lastInUseMs;

    public DateTimeOffset Time { get; } = DateTimeOffset.Now;
    public string Rarity { get; init; }
    public int MaxLife { get; init; }

    /// <summary>Some items and passives turn ignites off. Kept up to date until the explosion, because the skill can swap the weapon set.</summary>
    public bool CanIgnite { get; set; }

    /// <summary>Only used this early to farm glory for Eclipse, it was not meant to kill.</summary>
    public bool ForEclipse { get; init; }

    public Follow Monster { get; } = reading is { } r ? new Follow(r) : null;
    public Dictionary<uint, (Follow Follow, object Start)> Neighbours { get; } = [];

    /// <summary>Everything else about the moment of the key press, written as it is.</summary>
    public Dictionary<string, object> Situation { get; } = [];

    /// <summary>Key presses until the game started the skill.</summary>
    public int Presses { get; set; } = 1;

    /// <summary>The game put the skill in its queue.</summary>
    public int? UsedMs { get; private set; }

    /// <summary>The skill really started.</summary>
    public int? TriggeredMs { get; private set; }

    /// <summary>How long this plugin held the key.</summary>
    public int? HeldMs { get; set; }

    /// <summary>When the automatic trigger would have pressed, if that was not at the start.</summary>
    public int? ReadyMs { get; private set; } = whyNot == null && target != null ? 0 : null;

    /// <summary>When the skill went off again. What happens later can be the effect of that use.</summary>
    public int? NextUseMs { get; set; }

    public int Ms(long now) => (int)(now - start);

    public bool Exploded => Monster?.ExplodedMs != null;

    /// <summary>Can a key press at this time still belong to this use?</summary>
    public bool IsOpen(long now, bool skillInUse) =>
        TriggeredMs == null && (skillInUse || Ms(now) <= NotUsedMs);

    public void Trigger(long now)
    {
        TriggeredMs ??= Ms(now);
        UsedMs ??= TriggeredMs;
    }

    /// <summary>It went off, but the explosion has not landed yet.</summary>
    public bool IsExploding(long now, int maxMs) => Monster is { Ended: false } && !Exploded && Ms(now) - TriggeredMs <= maxMs;

    public bool WantsSample(long now) => Ms(now) >= _nextSample;

    /// <param name="ready">Would the automatic trigger press now?</param>
    /// <param name="action">What the player is doing.</param>
    public void Add(long now, Reading? monster, bool skillInUse, bool queued, bool ready, string action)
    {
        var ms = Ms(now);
        _nextSample = ms < FastMs ? 0 : ms + SlowSampleMs;
        if (queued)
            UsedMs ??= ms;
        if (ready && !Exploded)
            ReadyMs ??= ms;
        if (Monster != null && !Monster.Ended && monster is { } m)
        {
            Monster.Add(ms, m, InUse(now, skillInUse));
            if (m.Valid)
                _samples.Add([ms, m.Life, m.EnergyShield, m.Decay, m.Overlap, Math.Round(m.BurnPerSecond), m.IgniteSeconds is { } s ? Math.Round(s, 2) : null, action]);
        }
    }

    /// <summary>Call for all neighbours after <see cref="Add"/>, then <see cref="EndSample"/>.</summary>
    public void AddNeighbour(long now, uint id, Reading reading, bool skillInUse) =>
        Neighbours[id].Follow.Add(Ms(now), reading, InUse(now, skillInUse));

    public void EndSample(long now, bool skillInUse)
    {
        if (skillInUse)
            _lastInUseMs = Ms(now);
    }

    // The use ends with the first explosion, the ones that follow still belong to it.
    private bool InUse(long now, bool skillInUse) => TriggeredMs != null && (skillInUse || Ms(now) - _lastInUseMs <= Follow.SettleMs);

    /// <summary>Null = keep following.</summary>
    public string EndReason(long now)
    {
        var ms = Ms(now);
        if (UsedMs == null && ms > NotUsedMs)
            return "the game did not use the skill";
        if (ms >= MaxMs)
            return "time";
        if (ms < MinMs)
            return null;
        return Monster == null ? "no monster" : Monster.DiedMs != null ? "died" : Monster.GoneMs != null ? "gone" : null;
    }

    /// <summary>Null = nothing to learn from: no explosion, or not known what it did.</summary>
    public Lesson ToLesson()
    {
        if (ForEclipse || reading is not { } first || Monster is not { ExplodedMs: { } exploded, BeforeExplosion: { Health: > 0 } before } m)
            return null;
        var killed = m.HealthAfterExplosion == 0 || m.VanishedInExplosion;
        if (!killed && m.AfterExplosion == null)
            return null;
        // Went off again before the explosion: it belongs to that use, and must not count twice.
        if (NextUseMs < exploded)
            return null;
        var diedAfter = NextUseMs < m.DiedMs ? null : m.DiedMs - exploded; // else the next explosion may have killed it
        return new Lesson(Time, Rarity, auto, first, before, m.AfterExplosion, killed, diedAfter, MaxLife, CanIgnite);
    }

    public override string ToString()
    {
        var text = ForEclipse ? "auto for Eclipse" : auto ? "auto" : "manual";
        if (target is not { } t || Monster is not { } m)
            return $"{text}: no monster with Decay near the mouse";

        text += $": {t}";
        if (!auto)
            text += whyNot == null ? ", auto would too" : $", auto would not: {whyNot}";
        text += " -> ";
        if (m.HealthAfterExplosion == 0 || m.VanishedInExplosion)
            return text + "killed";
        if (m.HealthAfterExplosion is { } left)
            text += $"{left} HP left, ";
        return text + (m.DiedMs is { } died ? $"dead after {died / 1000.0:0.0} s" : m.GoneMs != null ? "gone" : UsedMs == null ? "not used" : "alive");
    }

    public string ToJson(string end) => JsonSerializer.Serialize(new
    {
        v = 3,
        time = Time,
        source = auto ? "auto" : "manual",
        autoWouldPress = target != null && whyNot == null,
        autoWhyNot = target == null ? "no monster with Decay near the mouse" : whyNot,
        autoReadyMs = ReadyMs,
        forEclipse = ForEclipse,
        presses = Presses,
        usedMs = UsedMs,
        triggeredMs = TriggeredMs,
        heldMs = HeldMs,
        nextUseMs = NextUseMs,
        trigger = target,
        situation = Situation,
        result = Monster?.ToLog(),
        healthAfterMs = HealthTimes.Select(ms => (ms, health: HealthAt(ms))).Where(x => x.health != null).ToDictionary(x => x.ms, x => x.health.Value),
        neighbours = Neighbours.Select(x => new { id = x.Key, start = x.Value.Start, result = x.Value.Follow.ToLog() }),
        sampleColumns = "ms, life, energy shield, decay, overlap, burn per second, ignite seconds left, player action",
        samples = _samples,
        end,
    }, Json);

    private int? HealthAt(int ms)
    {
        if (Monster?.DiedMs <= ms)
            return 0;
        // Samples are at most ~130 ms apart.
        var sample = _samples.FirstOrDefault(x => (int)x[0] >= ms);
        return sample != null && (int)sample[0] - ms <= 200 ? (int)sample[1] + (int)sample[2] : null;
    }
}
