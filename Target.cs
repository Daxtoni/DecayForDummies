using System;

namespace DecayForDummies;

/// <summary>A monster as the game shows it, before any setting is applied.</summary>
/// <param name="Valid">False = the game no longer sends this monster: out of range, or its corpse is gone.</param>
/// <param name="Decay">Its own Decay.</param>
/// <param name="Overlap">Decay of the monsters close enough that their explosions hit this one too.</param>
/// <param name="Resistance">Chaos resistance in percent, can be negative.</param>
/// <param name="BurnPerSecond">Ignite and all other damage over time.</param>
/// <param name="IgniteSeconds">How long the ignite still lasts, null = not ignited or not known.</param>
public readonly record struct Reading(
    bool Valid, int Life, int EnergyShield, int Decay, int Overlap, int Resistance, float BurnPerSecond, float? IgniteSeconds)
{
    public int Health => Math.Max(0, Life) + Math.Max(0, EnergyShield);

    /// <summary>Health lost to damage over time in the next seconds.</summary>
    public int BurnIn(float seconds) => (int)(BurnPerSecond * Math.Min(seconds, IgniteSeconds ?? seconds));
}

/// <summary>What the trigger compares, with the settings applied.</summary>
/// <param name="Health">Remaining life + energy shield.</param>
/// <param name="Burn">Health it loses to ignite and other damage over time until the explosion.</param>
public readonly record struct Target(int Decay, int Overlap, int Health, int Resistance, int Burn)
{
    /// <summary>What the explosion has to take off.</summary>
    public int HealthLeft => Math.Max(0, Health - Burn);

    public bool DiesByItself => Health > 0 && HealthLeft == 0;

    public int TotalDecay => Decay + Overlap;

    /// <summary>Decay per HP. Only the Decay that gets through the chaos resistance counts.</summary>
    public float Ratio => HealthLeft > 0 ? (float)(TotalDecay * Math.Max(0, 100.0 - Resistance) / 100 / HealthLeft) : 0;

    /// <summary>120+340 / 1560-680 (0.52 per HP, 25% res)</summary>
    public override string ToString() =>
        (Overlap > 0 ? $"{Decay}+{Overlap}" : $"{Decay}") + " / " +
        (Burn > 0 ? $"{Health}-{Burn}" : $"{Health}") +
        (DiesByItself ? " (dies by itself" : $" ({Ratio:0.00} per HP") +
        (Resistance == 0 ? ")" : $", {Resistance}% res)");

    /// <summary>How close it is to exploding, 1 = now. 0 = it will not be exploded. Same parameters as <see cref="WhyNot"/>.</summary>
    public float Progress(float decayPerHp, int? minDecay) =>
        decayPerHp <= 0 || Decay <= 0 || Health <= 0 || DiesByItself
            ? 0
            : Math.Clamp(Math.Max(Ratio / decayPerHp, minDecay is { } min ? TotalDecay / (float)min : 0), 0, 1);

    /// <summary>Null = explode it, else the reason not to.</summary>
    /// <param name="decayPerHp">0 = never.</param>
    /// <param name="minDecay">Also explode with this much Decay, whatever the ratio.</param>
    public string WhyNot(float decayPerHp, int? minDecay) =>
        decayPerHp <= 0 ? "off for this rarity" :
        Decay <= 0 ? "no Decay" :
        Health <= 0 ? "dead" :
        DiesByItself ? "dies by itself" :
        Ratio >= decayPerHp || TotalDecay >= minDecay ? null : "not enough Decay";
}
