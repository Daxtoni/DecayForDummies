using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using Hexa.NET.ImGui;

namespace DecayForDummies;

// Records each use of Dreamer's Wrath and follows the monsters afterwards.
public partial class DecayForDummies
{
    private const int MaxShown = 12;
    private const int MaxNeighbours = 20;

    // Stats of the player that can change the damage of the explosion or the ignite.
    private static readonly string[] PlayerStatNames = ["Chaos", "Ignite", "Burning", "Herald", "CriticalStrike", "FireDamage", "DamagePct"];

    private readonly List<UseRecord> _uses = [];  // still followed
    private readonly List<UseRecord> _shown = []; // newest first
    private readonly Dictionary<UseRecord, (Entity Monster, List<Entity> Neighbours, AreaInstance Map)> _entities = [];
    private UseLog _log;
    private bool _keyWasDown;
    private bool _wasInUse;

    /// <summary>True in the frame in which the user presses the key. The presses of this plugin don't count.</summary>
    private bool PressedByUser()
    {
        var down = SkillKey() is { } key && Input.GetKeyState(key.Key & Keys.KeyCode);
        var pressed = down && !_keyWasDown && _heldKey == null;
        _keyWasDown = down;
        return pressed;
    }

    private void RecordPress(bool auto, Reading? reading, string whyNot, bool inUse, long now)
    {
        // The target can change while the trigger tries again.
        if (_uses.LastOrDefault(x => x.IsOpen(now, inUse)) is { } open && (!auto || _entities[open].Monster?.Id == _monster?.Id))
        {
            open.Presses++;
            return;
        }

        var target = reading is { } r ? ToTarget(r, _monster.Rarity) : (Target?)null;
        var use = new UseRecord(now, auto, target, whyNot, reading)
        {
            ForEclipse = auto && target is { } t && NotEnough(_monster, t) != null,
            Rarity = _monster?.Rarity.ToString(),
            MaxLife = _monster?.GetComponent<Life>()?.MaxHP ?? 0,
            CanIgnite = CanIgnite(),
        };
        var neighbours = new List<Entity>();
        if (Settings.Display.LogExplosions)
        {
            DescribeSituation(use);
            var center = (_monster ?? GameController.Player).GridPos;
            var mouse = MousePosition();
            // The chain goes on from monster to monster, so look further than one explosion.
            neighbours = Monsters().Where(x => x.Id != _monster?.Id).Select(x => (Monster: x, Distance: Vector2.Distance(x.GridPos, center)))
                .Where(x => x.Distance <= _radius * 3).OrderBy(x => x.Distance).Take(MaxNeighbours).Select(x => x.Monster).ToList();
            foreach (var x in neighbours)
            {
                var start = Read(x);
                use.Neighbours[x.Id] = (new Follow(start), new
                {
                    rarity = x.Rarity.ToString(), distance = Round(Vector2.Distance(x.GridPos, center)), mouseDistance = Round(Vector2.Distance(x.GridPos, mouse)), maxLife = x.GetComponent<Life>()?.MaxHP, reading = start,
                });
            }
        }

        _entities[use] = (_monster, neighbours, GameController.Area.CurrentArea);
        _uses.Add(use);
        _shown.Insert(0, use);
        if (_shown.Count > MaxShown)
            _shown.RemoveAt(MaxShown);
        var action = Action();
        use.Add(now, reading, inUse, inUse && action != SkillName, whyNot == null, action);
        use.EndSample(now, inUse);
    }

    /// <summary>The skill started. That belongs to the last key press that is still waiting for it.</summary>
    private void MarkTriggered(long now)
    {
        var use = _uses.LastOrDefault(x => x.TriggeredMs == null);
        use?.Trigger(now);
        foreach (var earlier in _uses.Where(x => x != use && x.TriggeredMs != null))
            earlier.NextUseMs ??= earlier.Ms(now);
    }

    /// <param name="queued">The skill waits for the action before it to end.</param>
    private void FollowUses(bool inUse, bool queued, long now)
    {
        foreach (var use in _uses.ToList())
        {
            if (!use.Exploded)
                use.CanIgnite = CanIgnite();

            // A monster that is gone can't be read any more, an empty reading says so.
            if (use.WantsSample(now))
            {
                var (monster, neighbours, _) = _entities[use];
                var reading = monster != null && use.Monster is { Ended: false } ? ReadFollowed(monster) : (Reading?)null;
                use.Add(now, reading, inUse, queued, reading is { Valid: true } r && WhyNot(monster, ToTarget(r, monster.Rarity)) == null, Action());
                foreach (var x in neighbours.Where(x => !use.Neighbours[x.Id].Follow.Ended))
                    use.AddNeighbour(now, x.Id, ReadFollowed(x), inUse);
                use.EndSample(now, inUse);
            }

            if (use.EndReason(now) is { } end)
                End(use, end);
        }
    }

    private bool CanIgnite() => StatOf(GameController.Player, GameStat.VirtualNeverIgnite) == 0;

    private Reading ReadFollowed(Entity monster)
    {
        var reading = Read(monster);
        // Some corpses keep their life.
        return reading.Valid && !monster.IsAlive ? reading with { Life = 0, EnergyShield = 0 } : reading;
    }

    private void End(UseRecord use, string reason)
    {
        _uses.Remove(use);
        _entities.Remove(use, out var entities);
        Collect(use, entities.Map);
        if (!Settings.Display.LogExplosions)
            return;

        _log ??= new UseLog(Path.Combine(ConfigDirectory, "uses"));
        _log.Write(use.ToJson(reason));
    }

    private void EndUses(string reason)
    {
        foreach (var use in _uses.ToList())
            End(use, reason);
    }

    private void DescribeSituation(UseRecord use)
    {
        var player = GameController.Player;
        var trigger = Settings.Trigger;
        var skill = _skills.FirstOrDefault(x => x.CanBeUsed) ?? _skills.FirstOrDefault();
        var area = GameController.Area.CurrentArea;
        use.Situation["area"] = new { name = area?.Name, level = area?.RealLevel };
        use.Situation["settings"] = new
        {
            auto = Settings.AutoTrigger.Value,
            decayPerHp = _monster != null ? trigger.DecayPerHpFor(_monster.Rarity) : (float?)null,
            fixedDecay = trigger.AtFixedDecay ? trigger.FixedDecay.Value : (int?)null,
            countOverlaps = trigger.CountOverlaps.Value,
            countBurn = trigger.CountBurn.Value,
            burnSeconds = _monster != null ? trigger.BurnSecondsFor(_monster.Rarity) : (float?)null,
            ignoreResistance = trigger.IgnoreResistance.Value,
            holdUntilStart = Settings.Timing.HoldUntilStart.Value,
        };
        use.Situation["player"] = new
        {
            level = player.GetComponent<Player>()?.Level,
            gemLevel = skill?.Stats?.GetValueOrDefault(GameStat.ActiveSkillGemLevel),
            explosionRadius = Round(_radius),
            canIgnite = use.CanIgnite,
            buffs = BuffsOf(player),
            stats = StatsOf(player, name => PlayerStatNames.Any(name.Contains)),
        };
        if (_monster is not { } monster)
            return;

        var life = monster.GetComponent<Life>();
        use.Situation["monster"] = new
        {
            id = monster.Id,
            name = monster.RenderName,
            path = monster.Path,
            rarity = monster.Rarity.ToString(),
            distance = Round(DistanceTo(monster)),
            underMouse = _underMouse,
            mouseDistance = Round(Vector2.Distance(monster.GridPos, MousePosition())),
            maxLife = life?.MaxHP,
            maxEnergyShield = life?.MaxES,
            reading = Read(monster),
            buffs = BuffsOf(monster),
            stats = StatsOf(monster, _ => true),
        };
    }

    private static object BuffsOf(Entity entity) => entity.GetComponent<Buffs>()?.BuffsList?.Where(x => x != null)
        .Select(x => new { name = x.Name, charges = x.BuffCharges, stacks = x.BuffStacks, left = Round(x.Timer), max = Round(x.MaxTime) }).ToList();

    private static Dictionary<string, int> StatsOf(Entity entity, Func<string, bool> wanted) =>
        entity.Stats?.Where(x => x.Value != 0).Select(x => (Name: x.Key.ToString(), x.Value)).Where(x => wanted(x.Name))
            .GroupBy(x => x.Name).ToDictionary(x => x.Key, x => x.First().Value);

    private string Action() => GameController.Player?.GetComponent<Actor>()?.CurrentAction?.Skill?.InternalName;

    private static double Round(float value) => Math.Round(value, 2);

    private void DrawUses()
    {
        ImGui.SeparatorText("Last uses");
        ImGui.TextWrapped("If monsters survive, raise the Decay per HP. If all of them die, try a lower one.");
        foreach (var use in _shown)
            ImGui.TextUnformatted(use.ToString());

        if (!Settings.Display.LogExplosions)
            return;
        ImGui.TextWrapped($"Log files: {Path.Combine(ConfigDirectory, "uses")}");
        if (_log?.Error is { } error)
            ImGui.TextWrapped($"Can't write the log: {error}");
    }
}
