using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    // Measured: the game queues the skill 35-110 ms after the key press, and starts it when the animation before allows it.
    private const int QueueMs = 150;

    // Another skill can push it out of the queue. The key has to be up for a moment before it is pressed again.
    private const int RepressMs = 20;
    private const int MaxHoldMs = 2000;

    // Whirling Blades can only be interrupted at its very start, after that the skill has to wait for its end. Pressed in the last
    // ~120 ms, the next skill of the user is often faster.
    private const float InterruptibleProgress = 0.03f;
    private const int PressBeforeEndMs = 220;

    // Measured: half of the explosions come within 300 ms after the start of the skill, 3 of 4 within 470 ms.
    private const int ExplosionMs = 500;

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
    private long _queueBy; // if the game didn't queue it by then, the key press got lost
    private bool _wasQueued; // since the key press
    private long _nextPress;
    private int? _totalUses;
    private bool _ready; // in the last scan: would the automatic trigger press?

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
        var now = Now;
        // Every frame, and first: a key that was pressed has to come up again, whatever happened to the game since.
        if (HasTriggered())
            OnTriggered(now);
        if (_heldKey != null && HeldLongEnough(now))
        {
            ReleaseKey();
            if (Settings.Timing.HoldUntilStart) // it did not start: try again
                _nextPress = now + RepressMs;
        }

        // Every frame: a short key press would be over before the next scan.
        var pressed = PressedByUser();
        var waiting = _ready && _heldKey == null && now >= _nextPress; // for the right moment, so don't miss it
        if (now < _nextScan && !pressed && !waiting)
            return;
        _nextScan = now + ScanMs;

        _decays.Clear();
        _monster = null;
        _progress = 0;
        _canHit = false;
        _ready = false;
        var canAct = CanAct();
        if (canAct)
            RefreshSkill(now);
        _farmGlory = canAct && Settings.Trigger.EarlyForEclipse && EclipseNeedsGlory();

        var inUse = GameController.InGame && _skills.Any(x => x.IsUsing);
        var queued = inUse && Action() != SkillName;
        // Also with a panel open: the monsters go on dying.
        FollowUses(inUse, queued, now);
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
            _ready = whyNot == null && Settings.AutoTrigger;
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
            _nextPress = Math.Max(_nextPress, now + QueueMs);
        }

        if (_ready && !queued && _heldKey == null && now >= _nextPress && !ShouldWait() && PressKey(now))
            RecordPress(true, reading, null, inUse, now);
        else if (inUse && !_wasInUse && !_uses.Any(x => x.IsOpen(now, true)))
            RecordPress(false, reading, whyNot, true, now); // used without a key press that we saw
        _wasInUse = inUse;
    }

    /// <summary>Null = the automatic trigger would press, else the reason why not.</summary>
    private string WhyNot(Entity monster, Target target) =>
        NotWorthIt(monster, target) ?? (!_skills.Any(x => x.CanBeUsed) ? "skill can't be used" : CantHit(monster)) ??
        (IsExploding(monster) ? "already about to explode" : null);

    /// <summary>The skill just went off on it or right next to it, but its Decay is still there until the explosion lands.</summary>
    private bool IsExploding(Entity monster) =>
        _uses.Any(x => x.IsExploding(Now, ExplosionMs) && _entities[x].Monster is { IsValid: true } target &&
                       Vector2.Distance(target.GridPos, monster.GridPos) <= _radius);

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
        var skills = GameController.Player.GetComponent<Actor>()?.ActorSkills?.Where(x => x.InternalName == SkillName).ToList() ?? [];
        if (skills.Count != _skills.Count)
            _totalUses = null;
        _skills = skills;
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

    /// <summary>In ms. Environment.TickCount64 only moves in steps of ~16 ms.</summary>
    private static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    /// <summary>The game counts a use in the frame in which the skill starts, not when it is queued.</summary>
    private bool HasTriggered()
    {
        if (!GameController.InGame || _skills.Count == 0)
            return false;
        var before = _totalUses;
        _totalUses = _skills.Sum(x => x.TotalUses);
        return _totalUses > before;
    }

    private void OnTriggered(long now)
    {
        _nextPress = now + Settings.Timing.Delay.Value;
        MarkTriggered(now);
        if (_heldKey != null && Settings.Timing.HoldUntilStart)
            ReleaseKey();
    }

    /// <summary>
    /// True while the skill could not start anyway. The key press would only pick a target that may be dead by then.
    /// </summary>
    private bool ShouldWait() =>
        GameController.Player.GetComponent<Actor>() is { Animation: AnimationE.WhirlingBlades, AnimationController: { } animation } &&
        animation.RawAnimationProgress > InterruptibleProgress && animation.AnimationCompletesIn.TotalMilliseconds > PressBeforeEndMs;

    private bool PressKey(long now)
    {
        _nextPress = now + QueueMs;
        if (SkillKey() is not { } key)
            return false;

        _heldKey = key;
        _pressedAt = now;
        _queueBy = now + QueueMs;
        _wasQueued = false;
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
        if (!timing.HoldUntilStart || held >= MaxHoldMs || !GameController.InGame)
            return true;

        // It starts in OnTriggered. Until then, only hold on while the game has it in the queue.
        if (Action() == SkillName) // the use before is still going on, and hides the queue
        {
            _queueBy = now + QueueMs;
            return false;
        }
        if (_skills.Any(x => x.IsUsing))
        {
            _wasQueued = true;
            return false;
        }
        return _wasQueued || now >= _queueBy;
    }

    private void ReleaseKey()
    {
        if (_heldKey is not { } key)
            return;

        _heldKey = null;
        if (_uses.LastOrDefault() is { } use)
            use.HeldMs = (int)(Now - _pressedAt);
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
        _totalUses = null;
        _ready = false;
        _eclipseSlot = null;
        _farmGlory = false;
        _nextSkillRefresh = 0;
    }
}
