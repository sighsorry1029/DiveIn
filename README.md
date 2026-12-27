# DiveIn

Dive to use a hammer on the seabed or fight while swimming. Serpents and other configured creatures can follow you below the surface.

![A serpent chasing a swimmer](https://i.ibb.co/xKPFy4bv/serpentchase.gif)

*A serpent gives chase.*

![A serpent following the player underwater](https://i.ibb.co/pHZrL1W/serpentchase2.gif)

*Diving beneath it doesn't end the fight.*

![An idle creature swimming underwater](https://i.ibb.co/tpjzD9NN/Idle.gif)

*Between encounters, creatures patrol underwater.*

![An underwater creature patrolling at depth](https://i.ibb.co/hxdbQ6dg/idle2.gif)

*Each group stays within its patrol depth range.*

![An underwater fish chase](https://i.ibb.co/YBx60Bsw/fishchase.gif)

*The creature config includes examples for RtDOcean.*

## Settings

For multiplayer, install DiveIn on the host or dedicated server and on each player's client. Settings are in `BepInEx/config/sighsorry.DiveIn.cfg`. Controls and HUD preferences are personal; the server sets the gameplay rules.

- **Controls and HUD:** Left Ctrl dives and Space rises (Crouch and Jump on a gamepad). Run toggles Fast Swim; choose `Press` in `Fast Swim Input Mode` to hold Run instead. Set `Swim HUD Mode` to `Full` for controls and status, `FastSwimOnly` for status alone, or `Off`.
- **Equipment:** In `Water Equipment Mode`, the default `Blacklist` keeps listed items restricted while swimming; an empty list excludes nothing. Switch to `Whitelist` and enter `Hammer, Hoe` in `Water Equipment Whitelist` to allow just those tools. An empty whitelist grants no exceptions.
- **Speed and stamina:** Fast Swim doubles speed and moving stamina cost by default. Tune them separately, or set `Fast Swim Speed Multiplier` to `1` to disable it. Depth can increase stamina drain even while you're still.
- **Recovery:** By default, stamina regenerates at half speed on the surface and not at all underwater. Raise `Midwater Stamina Regen Rate` to recover during a dive. Eitr has separate surface and underwater rates.
- **Combat:** Underwater shots start with half their normal speed, lifetime, and damage. Each multiplier can be changed independently.
- **Visibility:** The server sets `Underwater Darkness` (how quickly light fades with depth) and `Underwater Murkiness` (how far you can see, even in shallow water). Both range from `0` to `1` and default to `0.5`. Set either to `0` to turn off that effect without removing weather fog.

**Creature diving** is configured separately in `BepInEx/config/DiveIn.yaml` on the host or server. Assign creatures to groups to set their patrol depths and how they pursue a target. Groups can also retreat from shallow water or stay at their spawn depth instead of floating up when they first appear.

## Compatibility

**Path of Valheiman:** To use DiveIn's equipment list without *Combat in the Depths*, have the host choose **Dive In** under **Settings → Compatibility → Dive In → Underwater combat**. In `treextr.pathofvalheiman.cfg`, this is `Dive In - Underwater combat = 2` under `[13. Compatibility]`.

The default **PoV** (`0`) requires the node. **Both** (`1`) also lets DiveIn handle swimming equipment, but only **Dive In** marks the handoff on the node's tooltip. If the integration fails, PoV keeps its rules. Diving, Fast Swim and underwater visuals work independently.

DiveIn cannot be loaded alongside **UnderTheSea**, **VikingsDoSwim**, or **WieldEquipmentWhileSwimming**. Disable those plugins in your profile to use DiveIn.

## Credits

Player diving is adapted from [UnderTheSea](https://github.com/searica/UnderTheSea).

[GitHub repository](https://github.com/sighsorry1029/DiveIn)
