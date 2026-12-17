using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Helpers;
using GameOffsets2;
using Hexa.NET.ImGui;
using static ExileCore2.Shared.Nodes.HotkeyNodeV2;

namespace DecayForDummies;

public partial class DecayForDummies : BaseSettingsPlugin<DecayForDummiesSettings>
{
    private const string SkillName = UseRecord.SkillName;
    private const int ScanMs = 30;
    private const int SkillRefreshMs = 250;

    private const float GridPerMetre = 10;
    private const float BaseRadius = 2 * GridPerMetre; // of the explosion, without any increases
    private const int DefaultRange = 120;
    private const int MaxSearched = 25;

    // The game needs up to ~110 ms to start the skill. Pressing again before that would only queue a second use.
    private const int MinPressPause = 150;

    // The position in the skill bar and the number in the key bindings are one apart.
    private const int SlotToShortcut = 1;

    private long _nextScan;
    private Entity _monster; // the one that the skill would be used on
    private bool _underMouse;
    private Target _target;
    private bool _ready;

    private long _nextSkillRefresh;
    private List<ActorSkill> _skills = [];
    private float _radius = BaseRadius;
    private int _range = DefaultRange;

    private HotkeyNodeValue _heldKey;
    private long _pressedAt;
    private long _nextPress;

    public override bool Initialise()
    {
        Name = "Decay For Dummies";
        return true;
    }

    public override void AreaChange(AreaInstance area)
    {
        Forget();
        Learn();
    }

    public override void OnClose()
    {
        Forget();
        _log?.Flush();
        if (_learnData != null)
        {
            _store.Save(_learnData);
            _store.Flush();
        }
        base.OnClose(); // saves the settings
    }

    public override void OnPluginDestroyForHotReload() => Forget();

    public override void Tick()
    {
        var now = Environment.TickCount64;
        // First: a key that was pressed has to come up again, whatever happened to the game since.
        if (_heldKey != null && HeldLongEnough(now))
            ReleaseKey();

        // Every frame: a short key press would be over before the next scan.
        var pressed = PressedByUser();
        if (now < _nextScan && !pressed)
            return;
        _nextScan = now + ScanMs;

        _monster = null;
        _ready = false;
        var canAct = CanAct();
        if (canAct)
            RefreshSkill(now);

        var inUse = GameController.InGame && _skills.Any(x => x.IsUsing);
        if (inUse) // the delay starts when the skill is done
            _nextPress = Math.Max(_nextPress, now + Settings.Timing.Delay.Value);
        // Also with a panel open: the monsters go on dying.
        FollowUses(inUse, now);
        if (!canAct || _skills.Count == 0)
        {
            ReleaseKey();
            return;
        }

        _monster = FindMonster();
        var reading = _monster != null ? Read(_monster) : (Reading?)null;
        var whyNot = "no monster with Decay near the mouse";
        if (reading is { } r)
        {
            _target = ToTarget(r);
            whyNot = WhyNot(_monster, _target);
            _ready = whyNot == null;
        }
        // Holding on would use the skill for nothing. The shortest time still counts, the game could miss the key press otherwise.
        if (_heldKey != null && now - _pressedAt >= Settings.Timing.KeyHold.Value && (_monster == null || NotWorthIt(_monster, _target) != null))
            ReleaseKey();

        if (pressed)
        {
            RecordPress(false, reading, whyNot, inUse, now);
            _nextPress = Math.Max(_nextPress, now + PressPause);
        }

        if (_ready && Settings.AutoTrigger && !inUse && _heldKey == null && now >= _nextPress && PressKey(now))
            RecordPress(true, reading, null, inUse, now);
        else if (inUse && !_wasInUse && !_uses.Any(x => x.IsOpen(now, true)))
            RecordPress(false, reading, whyNot, true, now); // used without a key press that we saw
        _wasInUse = inUse;
    }

    /// <summary>Null = the automatic trigger would press, else the reason why not.</summary>
    private string WhyNot(Entity monster, Target target) =>
        NotWorthIt(monster, target) ??
        (!_skills.Any(x => x.CanBeUsed) ? "skill can't be used" :
            DistanceTo(monster) > _range ? "too far away" :
            StatOf(monster, GameStat.CannotBeDamaged) != 0 ? "can't be damaged" : null);

    private string NotWorthIt(Entity monster, Target target)
    {
        var trigger = Settings.Trigger;
        return target.WhyNot(trigger.DecayPerHpFor(monster.Rarity), trigger.AtFixedDecay ? trigger.FixedDecay.Value : null);
    }

    public override void Render()
    {
        if (!Settings.Display.Show || _monster is not { IsValid: true } || _target.Decay <= 0)
            return;

        // On the monster itself if it isn't the one under the mouse, to show which one is meant.
        var position = _underMouse ? Input.MousePosition + new Vector2(24, 24) : GameController.IngameState.Camera.WorldToScreen(_monster.Pos);
        Graphics.DrawTextWithBackground(_target.ToString(), position,
            _ready ? Color.LimeGreen : Color.White, Color.FromArgb(180, 0, 0, 0));
    }

    public override void DrawSettings()
    {
        base.DrawSettings();

        ImGui.SeparatorText("Status");
        var skillFound = GameController.InGame && _skills.Count > 0;
        ImGui.TextUnformatted(skillFound ? "Dreamer's Wrath: found" : "Dreamer's Wrath: not found on this character (or in town)");
        ImGui.TextUnformatted(SkillKey() is { } key
            ? $"Key: {key}"
            : "Key: not known. Put Dreamer's Wrath on the skill bar, or set the key above.");

        DrawLearning();
        DrawUses();
    }

    #region Reading the game

    private bool CanAct()
    {
        if (!GameController.InGame || !GameController.Window.IsForeground() || GameController.Game.IsEscapeState)
            return false;
        if (GameController.Area.CurrentArea is not { IsTown: false, IsHideout: false })
            return false;
        if (GameController.Player?.GetComponent<Life>() is not { CurHP: > 0 })
            return false;

        var state = GameController.IngameState;
        var ui = state.IngameUi;
        return state.FocusedInputElement == null && !ui.ChatTitlePanel.IsVisible &&
               !ui.OpenLeftPanel.IsVisible && !ui.OpenRightPanel.IsVisible &&
               !ui.LargePanels.Any(x => x.IsVisible) && !ui.FullscreenPanels.Any(x => x.IsVisible);
    }

    private void RefreshSkill(long now)
    {
        if (now < _nextSkillRefresh)
            return;
        _nextSkillRefresh = now + SkillRefreshMs;

        // One entry per weapon set.
        _skills = GameController.Player.GetComponent<Actor>()?.ActorSkills?.Where(x => x.InternalName == SkillName).ToList() ?? [];
        if (_skills.FirstOrDefault(x => x.CanBeUsed) is not { } skill)
            return;

        var stats = skill.Stats;
        _radius = BaseRadius * (1 + stats.GetValueOrDefault(GameStat.TotalSkillAreaOfEffectRadiusPctIncludingFinal) / 100f);
        _range = stats.GetValueOrDefault(GameStat.AttackMaximumActionDistance) is > 0 and var range ? range : DefaultRange;
    }

    private IEnumerable<Entity> Monsters() =>
        GameController.EntityListWrapper.ValidEntitiesByType.TryGetValue(EntityType.Monster, out var monsters)
            ? monsters.Where(x => x is { IsValid: true, IsAlive: true, IsHostile: true })
            : [];

    /// <summary>
    /// The monster under the mouse. If it has no Decay, the game uses the skill on one nearby that does, so then: the nearest to the
    /// mouse with Decay.
    /// </summary>
    private Entity FindMonster()
    {
        var hovered = Monsters().FirstOrDefault(x => x.GetComponent<Targetable>() is { isTargeted: true });
        _underMouse = hovered != null;
        if (!Settings.Trigger.NearestToMouse || hovered != null && DecayOf(hovered) > 0)
            return hovered;

        var mouse = MousePosition();
        var radius = Settings.Trigger.MouseRadius.Value * GridPerMetre;
        // Reading the Decay is slow (25 us), so nearest first, and stop at the first one that has some.
        var nearest = Monsters().Select(x => (Monster: x, Distance: Vector2.Distance(x.GridPos, mouse)))
            .Where(x => x.Distance <= radius).OrderBy(x => x.Distance).Take(MaxSearched).FirstOrDefault(x => DecayOf(x.Monster) > 0).Monster;
        if (nearest == null)
            return hovered;
        _underMouse = false;
        return nearest;
    }

    private Vector2 MousePosition() => GameController.IngameState.ServerData.WorldMousePosition.WorldToGrid();

    private Reading Read(Entity monster)
    {
        var life = monster.GetComponent<Life>();
        if (!monster.IsValid || life == null)
            return default;

        var decay = DecayOf(monster);
        var (burn, seconds) = BurnOf(monster);
        return new Reading(true, life.CurHP, life.CurES, decay, decay > 0 && life.CurHP > 0 ? OverlapOf(monster) : 0,
            StatOf(monster, GameStat.ChaosDamageResistancePct), burn, seconds);
    }

    private Target ToTarget(Reading reading)
    {
        var trigger = Settings.Trigger;
        return new Target(reading.Decay, trigger.CountOverlaps ? reading.Overlap : 0, reading.Health,
            trigger.IgnoreResistance ? 0 : reading.Resistance, trigger.CountBurn ? reading.BurnIn(trigger.BurnSeconds) : 0);
    }

    /// <summary>
    /// The explosion sets off the Decay of every monster it hits, once each, and those explosions have the same radius.
    /// So exactly the monsters within one radius hit this one again.
    /// </summary>
    private int OverlapOf(Entity monster)
    {
        // Reading a monster's stats is slow (25 us), so check the distance first.
        var position = monster.GridPos;
        return Monsters().Where(x => x.Id != monster.Id && Vector2.Distance(x.GridPos, position) <= _radius).Sum(DecayOf);
    }

    /// <summary>
    /// Damage over time per second, and how long the ignite lasts. The game adds up ignite, bleeding and the rest itself, but keeps
    /// chaos damage apart, which is also what an ignite deals with some items.
    /// </summary>
    private static (float PerSecond, float? Seconds) BurnOf(Entity monster)
    {
        var perMinute = (float)StatOf(monster, GameStat.TotalDamageTakenPerMinuteToEnergyShieldExcessToLife) +
                        StatOf(monster, GameStat.TotalDamageTakenPerMinuteToEnergyShieldExtraHardExcessToLife);
        if (perMinute <= 0)
            return (0, null);
        return (perMinute / 60, monster.GetComponent<Buffs>() is { } buffs && buffs.TryGetBuff("ignited", out var ignite) && ignite.Timer > 0
            ? ignite.Timer
            : null);
    }

    /// <summary>The game leaves out most stats that are 0.</summary>
    private static int StatOf(Entity monster, GameStat stat) => monster.Stats?.GetValueOrDefault(stat) ?? 0;

    private static int DecayOf(Entity monster) => StatOf(monster, GameStat.CurrentDecay);

    private float DistanceTo(Entity monster) => Vector2.Distance(GameController.Player.GridPos, monster.GridPos);

    #endregion

    #region Key

    /// <summary>The key from the settings, else the one that the game has for the slot with Dreamer's Wrath.</summary>
    private HotkeyNodeValue SkillKey()
    {
        if (Settings.SkillKey.Value is { } own && own.Key != Keys.None)
            return own;
        if (!GameController.InGame || _skills.FirstOrDefault(x => x.IsOnSkillBar && x.SkillSlotIndex >= 0) is not { } skill)
            return null;

        var usage = ShortcutUsage.Skill1 + skill.SkillSlotIndex + SlotToShortcut;
        if (usage > ShortcutUsage.Skill13 ||
            GameController.IngameState.ShortcutSettings.GetShortcut(usage) is not { } shortcut || shortcut.MainKey == 0)
            return null;

        var modifier = shortcut.Modifier switch
        {
            ShortcutModifier.Shift => Keys.Shift,
            ShortcutModifier.Ctrl => Keys.Control,
            ShortcutModifier.Alt => Keys.Alt,
            _ => Keys.None,
        };
        return new HotkeyNodeValue((Keys)(int)shortcut.MainKey | modifier);
    }

    private int PressPause => Math.Max(MinPressPause, Math.Max(Settings.Timing.Delay.Value, Settings.Timing.KeyHold.Value));

    private bool PressKey(long now)
    {
        _nextPress = now + PressPause;
        if (SkillKey() is not { } key)
            return false;

        _heldKey = key;
        _pressedAt = now;
        switch (key.Key)
        {
            case Keys.LButton: Input.LeftDown(); break;
            case Keys.RButton: Input.RightDown(); break;
            default: InputHelper.SendInputDown(key); break;
        }
        return true;
    }

    private bool HeldLongEnough(long now)
    {
        var timing = Settings.Timing;
        var held = now - _pressedAt;
        if (held < timing.KeyHold.Value)
            return false;
        // ActorSkill.IsUsing is no use here: it is already set while the attack before is still going on.
        return !timing.HoldUntilStart || held >= timing.MaxHold.Value || !GameController.InGame || Action() == SkillName;
    }

    private void ReleaseKey()
    {
        if (_heldKey is not { } key)
            return;

        _heldKey = null;
        var now = Environment.TickCount64;
        _nextPress = Math.Max(_nextPress, now + PressPause);
        if (_uses.LastOrDefault() is { } use)
            use.HeldMs = (int)(now - _pressedAt);
        switch (key.Key)
        {
            case Keys.LButton: Input.LeftUp(); break;
            case Keys.RButton: Input.RightUp(); break;
            default: InputHelper.SendInputUp(key); break;
        }
    }

    #endregion

    private void Forget()
    {
        ReleaseKey();
        EndUses("left the area");
        _monster = null;
        _ready = false;
        _skills = [];
        _nextSkillRefresh = 0;
    }
}
