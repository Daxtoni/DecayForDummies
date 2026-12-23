# Decay For Dummies (PoE2)

Uses **Dreamer's Wrath**, the active part of Herald of Chayula, as soon as the target has enough Decay. A plugin for ExileCore2.

1. Put Dreamer's Wrath on the skill bar. The key is read from the game's key bindings, or set in the plugin settings.
2. Play. The bar under the target fills up with its Decay per HP, from purple to green. When it is full, the target explodes.
   Rares and uniques always have a bar, dimmed while they can't be exploded because the mouse or you are too far away. On other
   monsters, no bar = no target.
3. If monsters survive, raise the Decay per HP of their rarity. If they die too easily, lower it. Or turn on **Learn from the
   maps you play** and let the plugin do it.

Nothing is pressed in town, with a panel or the chat open, or when the monster is out of range.

## When it triggers

The trigger is **Decay per HP**: the monster's Decay divided by its remaining life + energy shield. At 0.5, a monster with
200 HP left explodes at 100 Decay. Every rarity has its own value; 0 = never.

| Rarity | Default |
| --- | --- |
| Normal, Magic | 0.2 |
| Rare | 0.12 |
| Unique | 0.1 |

The right value depends on your gem level, supports and gear. With a strong ignite it can be much lower, because the ignite
finishes the monster.

These count too, and each can be turned off:

- **Overlapping explosions**: the explosion also sets off the Decay of the monsters it hits, and those explosions hit the
  target again. So the Decay of all monsters within the explosion radius is added.
- **Ignite** and other damage over time, also as chaos damage: HP is what the monster will have left when the explosion
  lands, about 0.4 s after the key press. Monsters that burn to death before that are left alone. Every rarity has its own
  **ignite seconds to look ahead** (default 0.4 for normal and magic, 3 for rare and unique): a higher value explodes burning
  monsters earlier and gives the ignite more time to finish them. It never counts longer than the ignite lasts.
- **Chaos resistance**: with 25% resistance, a monster needs 134 Decay instead of 100; with -20%, only 84.

**Also explode at a fixed Decay** adds an amount that triggers even if the Decay per HP isn't reached. Good for huge bosses that
no single explosion can kill.

**Trigger early for Eclipse farm** (off by default) fills up the glory for Eclipse faster. While Eclipse is on the skill bar, not
active and short of glory, every monster with Decay explodes at once, whatever its Decay per HP, unless it is already Engulfed in
Darkness. As soon as Eclipse is ready, the normal values count again. Rarities set to 0 stay off, and the learning ignores these early
explosions. It reads the "Skill can't be used" text of the skill bar, so the game has to be in English.

## Target and timing

- The target is the monster under the mouse. If it has no Decay, or there is none, it is the nearest one with Decay, up to
  2.5 metres from the mouse.
- The skill can't start in the middle of most other skills. The game puts it in a queue and starts it when the one before lets it. So
  the key stays down until Dreamer's Wrath really starts. If another skill pushes it out of the queue, it is pressed again at once.
- Whirling Blades only lets it in at the very start and at the end. In between, the plugin waits and keeps checking the target, and
  presses 220 ms before the end.
- The key comes up earlier if the target dies or a panel opens.
- The 200 ms until the next use start when Dreamer's Wrath goes off, not with the key press.
- The explosion lands about 300 ms after the skill starts. Until then (500 ms at most), the same monster and the ones right next to it
  are not targeted again.

## Learning

**Learn from the maps you play** (off by default) adjusts the Decay per HP of each rarity. When you leave a map:

- **Too low**: more than 10% of the monsters would survive. The value goes up to what they needed, by 25% at most.
- **Too high**: at least 5 monsters died to the ignite, and their damage shows that less would do. The value goes down to what
  they needed, by half at most.
- **Too late**: nearly all die, and more than half of them at once, although your character can ignite. Then the ignite had nothing
  left to do, and an earlier explosion would have been enough. The value goes down by 25% at most.
- **Maybe too high**: nearly all die, but it isn't known how much less would do. The value goes down by 10% at most.
- A burning monster that dies soon after the explosion, or would burn to death, counts as killed. How soon is the rarity's **ignite
  seconds to look ahead**.
- If your build changes between ignite and no ignite (some items and passives turn it off), the explosions from before that no
  longer count.
- It uses the last 10 maps with at least 10 explosions each. A value needs 10 explosions close to it, and 5 new ones after
  each change.
- Explosions that prove nothing are left out: far more or far less Decay than the value, monsters that can't be hurt for a
  moment, and bosses that stop taking damage at a fixed share of their life (a phase change).

**After each explosion you trigger yourself**, the result is compared with what the value expects. If it is far off, the value is
reset at once, and older explosions of that rarity no longer count:

- One monster that needed less than half of the value (with two in a row, a bit more than half) is enough to go down.
- To go up, two in a row have to survive and need at least 1.5 times the value. One can fail for other reasons, for example
  because it didn't ignite.

The same explosions always give the same values. The plugin settings show the reason for each value and the last changes. After
a big change to your build, press **Forget what was learned**. The data is in `config/DecayForDummies/learning.json`.

## Log

**Log every use to a file** (off by default) writes one line of JSON per use, automatic or manual, to
`config/DecayForDummies/uses`. All times are ms since the key press.

| Field | Content |
| --- | --- |
| `autoWouldPress`, `autoWhyNot`, `autoReadyMs` | would the automatic trigger have pressed, why not, and when it would have later |
| `forEclipse` | only triggered this early for the Eclipse farm |
| `trigger` | the numbers that were compared |
| `situation` | area, settings, player (gem level, buffs, damage stats) and monster (buffs, stats) |
| `result` | when the explosion came, the monster just before and after it, damage per Decay (for a kill only a minimum), time of death |
| `healthAfterMs` | HP left after 250 ms to 5 s |
| `samples` | the whole course, with the burn and your own action |
| `neighbours` | the same result for up to 20 monsters nearby |
| `usedMs`, `triggeredMs` | when the game queued the skill, and when it really started |
| `presses` | key presses until it started |
| `heldMs` | how long the plugin held the key |
| `nextUseMs` | when the skill went off again; what happens after it can be the effect of that one |
