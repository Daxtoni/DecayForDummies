using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements;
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
    private const string EclipseName = "eclipse"; // the skill and its buff

    // What the game writes on a skill without enough glory. Too little mana has its own text, and ActorSkill.CanBeUsed ignores glory.
    private const string NoGloryText = "can't be used";

    private const int ScanMs = 30;
    private const int BigScanMs = 100;
    private const int SkillRefreshMs = 250;

    private const float GridPerMetre = 10;
    private const float BaseRadius = 2 * GridPerMetre; // of the explosion, without any increases
    private const int DefaultRange = 120;
    private const int MaxSearched = 25;

    private const int BarPieces = 12;

    // The game needs up to ~110 ms to start the skill. Pressing again before that would only queue a second use.
    private const int MinPressPause = 150;

    // The position in the skill bar and the number in the key bindings are one apart.
    private const int SlotToShortcut = 1;

    private long _nextScan;
    private Entity _monster; // the one that the skill would be used on
    private bool _underMouse;
    private float _progress; // of _monster to its explosion
    private bool _canHit;

    // Rares and uniques always have a bar, wherever the mouse is.
    private long _nextBigScan;
    private List<(Entity Monster, float Progress, bool CanHit)> _bigBars = [];

    private readonly Dictionary<uint, int> _decays = []; // by monster, for one scan

    private long _nextSkillRefresh;
    private List<ActorSkill> _skills = [];
    private float _radius = BaseRadius;
    private int _range = DefaultRange;

    private SkillElement _eclipseSlot; // in the skill bar
    private bool _farmGlory; // Eclipse needs glory, so explode early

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

        _decays.Clear();
        _monster = null;
        _progress = 0;
        _canHit = false;
        var canAct = CanAct();
        if (canAct)
            RefreshSkill(now);
        _farmGlory = canAct && Settings.Trigger.EarlyForEclipse && EclipseNeedsGlory();

        var inUse = GameController.InGame && _skills.Any(x => x.IsUsing);
        if (inUse) // the delay starts when the skill is done
            _nextPress = Math.Max(_nextPress, now + Settings.Timing.Delay.Value);
        // Also with a panel open: the monsters go on dying.
        FollowUses(inUse, now);
        if (!canAct || _skills.Count == 0)
        {
            _bigBars = [];
            ReleaseKey();
            return;
        }

        _monster = FindMonster();
        var reading = _monster != null ? Read(_monster) : (Reading?)null;
        var whyNot = "no monster with Decay near the mouse";
        var target = default(Target);
        if (reading is { } r)
        {
            target = ToTarget(r, _monster.Rarity);
            whyNot = WhyNot(_monster, target);
            _canHit = CantHit(_monster) == null;
            _progress = ProgressOf(_monster, target);
        }
        if (Settings.Display.Show && now >= _nextBigScan)
        {
            _nextBigScan = now + BigScanMs;
            _bigBars = Monsters().Where(x => IsBig(x) && !x.IsHidden && x.GetComponent<Targetable>() is { isTargetable: true })
                .Select(x => (x, ProgressOf(x, ToTarget(Read(x), x.Rarity)), CantHit(x) == null)).ToList();
        }
        // Holding on would use the skill for nothing. The shortest time still counts, the game could miss the key press otherwise.
        if (_heldKey != null && now - _pressedAt >= Settings.Timing.KeyHold.Value && (_monster == null || NotWorthIt(_monster, target) != null))
            ReleaseKey();

        if (pressed)
        {
            RecordPress(false, reading, whyNot, inUse, now);
            _nextPress = Math.Max(_nextPress, now + PressPause);
        }

        if (whyNot == null && Settings.AutoTrigger && !inUse && _heldKey == null && now >= _nextPress && PressKey(now))
            RecordPress(true, reading, null, inUse, now);
        else if (inUse && !_wasInUse && !_uses.Any(x => x.IsOpen(now, true)))
            RecordPress(false, reading, whyNot, true, now); // used without a key press that we saw
        _wasInUse = inUse;
    }

    /// <summary>Null = the automatic trigger would press, else the reason why not.</summary>
    private string WhyNot(Entity monster, Target target) =>
        NotWorthIt(monster, target) ?? (!_skills.Any(x => x.CanBeUsed) ? "skill can't be used" : CantHit(monster));

    private string NotWorthIt(Entity monster, Target target) => GivesGlory(monster, target) ? null : NotEnough(monster, target);

    /// <summary>The same without the Eclipse farm.</summary>
    private string NotEnough(Entity monster, Target target) => target.WhyNot(Settings.Trigger.DecayPerHpFor(monster.Rarity), MinDecay);

    private float ProgressOf(Entity monster, Target target) =>
        GivesGlory(monster, target) ? 1 : target.Progress(Settings.Trigger.DecayPerHpFor(monster.Rarity), MinDecay);

    /// <summary>The explosion engulfs the monster in darkness. That gives darkness, and darkness gives glory for Eclipse.</summary>
    private bool GivesGlory(Entity monster, Target target) =>
        _farmGlory && target is { Decay: > 0, Health: > 0 } && Settings.Trigger.DecayPerHpFor(monster.Rarity) > 0 &&
        StatOf(monster, GameStat.EngulfedInDarkness) == 0 && StatOf(monster, GameStat.CannotBeEngulfedInDarkness) == 0;

    /// <summary>Rare or unique, and not turned off.</summary>
    private bool IsBig(Entity monster) =>
        monster.Rarity is MonsterRarity.Rare or MonsterRarity.Unique && Settings.Trigger.DecayPerHpFor(monster.Rarity) > 0;

    private string CantHit(Entity monster) =>
        DistanceTo(monster) > _range ? "too far away" :
        StatOf(monster, GameStat.CannotBeDamaged) != 0 ? "can't be damaged" : null;

    private int? MinDecay => Settings.Trigger.AtFixedDecay ? Settings.Trigger.FixedDecay.Value : null;

    public override void Render()
    {
        if (!Settings.Display.Show)
            return;

        if (_bigBars.Count > 0)
        {
            var mouse = MousePosition();
            foreach (var x in _bigBars.Where(x => x.Monster.Id != _monster?.Id))
                DrawBar(x.Monster, x.Progress, x.CanHit && IsCloseToMouse(x.Monster, mouse));
        }
        if (_monster != null && (_canHit && _progress > 0 || IsBig(_monster)))
            DrawBar(_monster, _progress, _canHit);
    }

    /// <param name="reachable">Else it is dimmed: it would not be exploded now, whatever its Decay.</param>
    private void DrawBar(Entity monster, float progress, bool reachable)
    {
        if (monster is not { IsValid: true, IsAlive: true } || monster.GetComponent<Render>() is not { } render)
            return;

        var camera = GameController.IngameState.Camera;
        var scale = camera.Height / 1080f;
        var bar = Bar.Place(monster.Pos, Math.Max(render.Bounds.X, render.Bounds.Y), camera.WorldToScreen, scale);
        var topLeft = new Vector2(bar.X, bar.Y);
        var border = new Vector2(scale);
        Graphics.DrawBox(topLeft - border, topLeft + new Vector2(bar.Width, bar.Height) + border, Color.FromArgb(reachable ? 190 : 100, 0, 0, 0));

        // In pieces, because it can only blend two colors at once.
        for (var i = 0; i < BarPieces && i < progress * BarPieces; i++)
        {
            var (from, to) = (i / (float)BarPieces, Math.Min(progress, (i + 1) / (float)BarPieces));
            var (left, right) = (Bar.ColorAt(from, !reachable), Bar.ColorAt(to, !reachable));
            Graphics.DrawRectFilledMultiColor(topLeft + new Vector2(bar.Width * from, 0), topLeft + new Vector2(bar.Width * to, bar.Height),
                left, right, left, right);
        }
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
        if (Settings.Trigger.EarlyForEclipse)
            ImGui.TextUnformatted(_eclipseSlot == null ? "Eclipse farm: Eclipse is not on the skill bar (or you are in town)" :
                _farmGlory ? "Eclipse farm: needs glory, triggers early" : "Eclipse farm: waiting, Eclipse is ready or active");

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

        _eclipseSlot = Settings.Trigger.EarlyForEclipse
            ? GameController.IngameState.IngameUi.SkillBar?.Skills?.FirstOrDefault(x => x.Skill?.InternalName == EclipseName)
            : null;

        // One entry per weapon set.
        _skills = GameController.Player.GetComponent<Actor>()?.ActorSkills?.Where(x => x.InternalName == SkillName).ToList() ?? [];
        if (_skills.FirstOrDefault(x => x.CanBeUsed) is not { } skill)
            return;

        var stats = skill.Stats;
        _radius = BaseRadius * (1 + stats.GetValueOrDefault(GameStat.TotalSkillAreaOfEffectRadiusPctIncludingFinal) / 100f);
        _range = stats.GetValueOrDefault(GameStat.AttackMaximumActionDistance) is > 0 and var range ? range : DefaultRange;
    }

    private bool EclipseNeedsGlory() =>
        _eclipseSlot is { Skill.CanBeUsed: true } slot && slot.Tooltip?.Text?.Contains(NoGloryText) == true &&
        GameController.Player.GetComponent<Buffs>()?.HasBuff(EclipseName) == false;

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
        // Reading the Decay is slow (25 us), so nearest first, and stop at the first one that has some.
        var nearest = Monsters().Select(x => (Monster: x, Distance: Vector2.Distance(x.GridPos, mouse)))
            .Where(x => x.Distance <= MouseRadius).OrderBy(x => x.Distance).Take(MaxSearched).FirstOrDefault(x => DecayOf(x.Monster) > 0).Monster;
        if (nearest == null)
            return hovered;
        _underMouse = false;
        return nearest;
    }

    private float MouseRadius => Settings.Trigger.MouseRadius.Value * GridPerMetre;

    private bool IsCloseToMouse(Entity monster, Vector2 mouse) =>
        Settings.Trigger.NearestToMouse && Vector2.Distance(monster.GridPos, mouse) <= MouseRadius;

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

    private Target ToTarget(Reading reading, MonsterRarity rarity)
    {
        var trigger = Settings.Trigger;
        return new Target(reading.Decay, trigger.CountOverlaps ? reading.Overlap : 0, reading.Health,
            trigger.IgnoreResistance ? 0 : reading.Resistance, trigger.CountBurn ? reading.BurnIn(trigger.BurnSecondsFor(rarity)) : 0);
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

    private int DecayOf(Entity monster)
    {
        if (!_decays.TryGetValue(monster.Id, out var decay))
            _decays[monster.Id] = decay = StatOf(monster, GameStat.CurrentDecay);
        return decay;
    }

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
        _progress = 0;
        _bigBars = [];
        _skills = [];
        _eclipseSlot = null;
        _farmGlory = false;
        _nextSkillRefresh = 0;
    }
}
