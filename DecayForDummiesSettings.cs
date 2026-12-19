using System.Windows.Forms;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace DecayForDummies;

public class DecayForDummiesSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new(true);

    [Menu("Use Dreamer's Wrath automatically", "Off: only show the bar.")]
    public ToggleNode AutoTrigger { get; set; } = new(true);

    [Menu("Dreamer's Wrath key", "Leave empty to use the key from the game's own key bindings. The key in use is shown below.")]
    public HotkeyNodeV2 SkillKey { get; set; } = new(Keys.None);

    public TriggerSettings Trigger { get; set; } = new();
    public TimingSettings Timing { get; set; } = new();
    public LearnSettings Learning { get; set; } = new();
    public DisplaySettings Display { get; set; } = new();
}

[Submenu(CollapsedByDefault = false)]
public class TriggerSettings
{
    private const string RatioHelp = "Explode when the monster has this much Decay for each HP it has left (life + energy shield). " +
                                     "0.5 = 100 Decay on a monster with 200 HP left. Chaos resistance counts: with 25% it takes 134 Decay. 0 = never.";

    private const string BurnHelp = "How long the ignite may take to finish the monster. Higher = burning monsters explode earlier. A monster that burns to death " +
                                    "in this time isn't exploded. The explosion lands about 0.4 s after the key press. " +
                                    "Never counts longer than the ignite lasts. " +
                                    "Learning: a burning monster that dies this soon after the explosion counts as killed.";

    [Menu("Normal: explode at Decay per HP", RatioHelp)]
    public RangeNode<float> NormalDecayPerHp { get; set; } = new(0.2f, 0f, 3f);

    [Menu("Magic: explode at Decay per HP", RatioHelp)]
    public RangeNode<float> MagicDecayPerHp { get; set; } = new(0.2f, 0f, 3f);

    [Menu("Rare: explode at Decay per HP", RatioHelp)]
    public RangeNode<float> RareDecayPerHp { get; set; } = new(0.12f, 0f, 3f);

    [Menu("Unique: explode at Decay per HP", RatioHelp)]
    public RangeNode<float> UniqueDecayPerHp { get; set; } = new(0.1f, 0f, 3f);

    [Menu("Use the monster nearest to the mouse", "If the monster under the mouse has no Decay, or there is none: use the nearest one that has Decay. " +
                                                  "Off: only the monster directly under the mouse.")]
    public ToggleNode NearestToMouse { get; set; } = new(true);

    [Menu("Nearest: max distance from the mouse (metres)", "The game only picks monsters close to the mouse. In tests it rarely worked beyond about 2.5 metres.")]
    public RangeNode<float> MouseRadius { get; set; } = new(2.5f, 0.5f, 12f);

    [Menu("Ignore chaos resistance", "Only compare Decay with HP, as if every monster had 0% chaos resistance.")]
    public ToggleNode IgnoreResistance { get; set; } = new(false);

    [Menu("Count overlapping explosions", "The explosion also sets off the Decay of the monsters it hits, and those explosions hit the " +
                                          "first monster again. On: the Decay of all monsters close enough for that counts too.")]
    public ToggleNode CountOverlaps { get; set; } = new(true);

    [Menu("Count ignite", "Ignite (and other damage over time) keeps taking HP until the explosion lands. On: only the HP left then counts, so burning " +
                          "monsters need less Decay. A monster that burns to death before that isn't exploded: its Decay goes off when it dies.")]
    public ToggleNode CountBurn { get; set; } = new(true);

    [Menu("Normal: ignite seconds to look ahead", BurnHelp)]
    public RangeNode<float> NormalBurnSeconds { get; set; } = new(0.4f, 0f, 4f);

    [Menu("Magic: ignite seconds to look ahead", BurnHelp)]
    public RangeNode<float> MagicBurnSeconds { get; set; } = new(0.4f, 0f, 4f);

    [Menu("Rare: ignite seconds to look ahead", BurnHelp)]
    public RangeNode<float> RareBurnSeconds { get; set; } = new(3f, 0f, 4f);

    [Menu("Unique: ignite seconds to look ahead", BurnHelp)]
    public RangeNode<float> UniqueBurnSeconds { get; set; } = new(3f, 0f, 4f);

    [Menu("Trigger early for Eclipse farm", "Fills up the glory for Eclipse faster. While Eclipse is on the skill bar, not active and short of glory: explode every " +
                                            "monster with Decay at once, unless it is already Engulfed in Darkness. Rarities set to 0 stay off. Needs the game in English.")]
    public ToggleNode EarlyForEclipse { get; set; } = new(false);

    [Menu("Also explode at a fixed Decay", "Explode when the Decay reaches the amount below, even if the Decay per HP isn't reached.")]
    public ToggleNode AtFixedDecay { get; set; } = new(false);

    [Menu("Fixed Decay")]
    public RangeNode<int> FixedDecay { get; set; } = new(500, 1, 50000);

    public float DecayPerHpFor(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => MagicDecayPerHp,
        MonsterRarity.Rare => RareDecayPerHp,
        MonsterRarity.Unique => UniqueDecayPerHp,
        _ => NormalDecayPerHp,
    };

    public float BurnSecondsFor(MonsterRarity rarity) => rarity switch
    {
        MonsterRarity.Magic => MagicBurnSeconds,
        MonsterRarity.Rare => RareBurnSeconds,
        MonsterRarity.Unique => UniqueBurnSeconds,
        _ => NormalBurnSeconds,
    };
}

[Submenu(CollapsedByDefault = false)]
public class TimingSettings
{
    [Menu("Key hold (ms)", "The shortest time the key stays down.")]
    public RangeNode<int> KeyHold { get; set; } = new(40, 10, 200);

    [Menu("Hold the key until the skill starts", "A short key press often gets lost while you attack or dodge. On: the key stays down until " +
                                                 "Dreamer's Wrath really starts. Off: only a short key press.")]
    public ToggleNode HoldUntilStart { get; set; } = new(true);

    [Menu("Hold at most (ms)", "Let go after this time, even if the skill did not start.")]
    public RangeNode<int> MaxHold { get; set; } = new(500, 100, 1000);

    [Menu("Delay between uses (ms)", "Wait this long after the skill is done before it is triggered again. " +
                                     "Overlapping explosions can still hit about 240 ms after the first one.")]
    public RangeNode<int> Delay { get; set; } = new(200, 0, 3000);
}

[Submenu(CollapsedByDefault = false)]
public class LearnSettings
{
    [Menu("Learn from the maps you play", "Remembers what each explosion did. When you leave a map, the Decay per HP of each rarity goes up if too many " +
                                          "monsters survived, and down in small steps if nearly all died.")]
    public ToggleNode Enable { get; set; } = new(false);

    [Menu("Change the values", "Off: only show below what would be changed.")]
    public ToggleNode ChangeValues { get; set; } = new(true);

    [Menu("Learn from the last maps", "Older maps no longer count, so it follows your level and gear.")]
    public RangeNode<int> Maps { get; set; } = new(10, 1, 50);

    [Menu("Explosions for a map to count", "Maps with fewer explosions are ignored.")]
    public RangeNode<int> MinExplosions { get; set; } = new(10, 1, 100);

    [Menu("Monsters that should die (%)", "Higher = explodes later, but more surely kills.")]
    public RangeNode<int> KillGoal { get; set; } = new(90, 50, 99);
}

[Submenu(CollapsedByDefault = true)]
public class DisplaySettings
{
    [Menu("Show the bar", "A bar under the monster that would be exploded. It fills up with its Decay per HP, from purple to green. Full = it explodes. " +
                          "Rares and uniques always have one, dimmed while the mouse is too far away.")]
    public ToggleNode Show { get; set; } = new(true);

    [Menu("Log every use to a file", "One line per use of Dreamer's Wrath, automatic or manual: the situation, whether the automatic trigger would " +
                                     "have pressed, and what happened to the monsters in the 5 seconds after.")]
    public ToggleNode LogExplosions { get; set; } = new(false);
}
