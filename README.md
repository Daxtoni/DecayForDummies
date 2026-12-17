# Decay For Dummies (PoE2)

Uses **Dreamer's Wrath**, the active part of Herald of Chayula, as soon as the target has enough Decay. A plugin for ExileCore2.

1. Put Dreamer's Wrath on the skill bar. The key is read from the game's key bindings, or set in the plugin settings.
2. Play. The numbers on the target are its Decay, its remaining HP and its Decay per HP; green = ready.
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
  target again. So the Decay of all monsters within the explosion radius is added (`120+340` = own + overlap).
- **Ignite** and other damage over time, also as chaos damage: HP is what the monster will have left when the explosion
  lands, about 0.4 s after the key press (`1560-680` = now - burn). Monsters that burn to death before that are left alone.
- **Chaos resistance**: with 25% resistance, a monster needs 134 Decay instead of 100; with -20%, only 84.

**Also explode at a fixed Decay** adds an amount that triggers even if the Decay per HP isn't reached.

## Target and timing

- The target is the monster under the mouse. If it has no Decay, or there is none, it is the nearest one with Decay, up to
  2.5 metres from the mouse.
- The key stays down until the skill starts, 500 ms at most. It comes up earlier if the target dies or a panel opens.
- After each use, the plugin waits 200 ms before the next one.

## Learning

**Learn from the maps you play** (off by default) adjusts the Decay per HP of each rarity when you leave a map:

- **Too low**: more than 10% of the monsters would survive. The value goes up to what they needed, by 25% at most.
- **Maybe too high**: nearly all die. The value goes down by 10% at most, until some survive.
- A monster that dies within 3 s of the explosion, or would burn to death in that time, counts as killed.
- It uses the last 10 maps with at least 10 explosions each. A value needs 10 explosions close to it, and 5 new ones after
  each change.
- Explosions that prove nothing are left out: far more or far less Decay than the value, monsters that can't be hurt for a
  moment, and bosses that stop taking damage at a fixed share of their life (a phase change).

The same explosions always give the same values. The plugin settings show the reason for each value and the last changes. After
a big change to your build, press **Forget what was learned**. The data is in `config/DecayForDummies/learning.json`.

## Log

**Log every use to a file** (off by default) writes one line of JSON per use, automatic or manual, to
`config/DecayForDummies/uses`. All times are ms since the key press.

| Field | Content |
| --- | --- |
| `autoWouldPress`, `autoWhyNot`, `autoReadyMs` | would the automatic trigger have pressed, why not, and when it would have later |
| `trigger` | the numbers that were compared |
| `situation` | area, settings, player (gem level, buffs, damage stats) and monster (buffs, stats) |
| `result` | when the explosion came, the monster just before and after it, damage per Decay (for a kill only a minimum), time of death |
| `healthAfterMs` | HP left after 250 ms to 5 s |
| `samples` | the whole course, with the burn and your own action |
| `neighbours` | the same result for up to 20 monsters nearby |
| `heldMs` | how long the plugin held the key |
| `nextUseMs` | the next use; what happens after it can be the effect of that one |
