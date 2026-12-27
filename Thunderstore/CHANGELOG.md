# Changelog

## 1.3.4

- When Path of Valheiman is installed, DiveIn now logs which swimming equipment rules apply when you enter a world or the rules change. The log also tells you whether you need *Combat in the Depths*.
- Fixed a case where DiveIn could override Path of Valheiman's equipment hiding rules after the integration failed.

To use DiveIn's blacklist or whitelist without the node, the host can select **Dive In** under **Settings → Compatibility → Dive In → Underwater combat** in Path of Valheiman.

## 1.3.3

- Fixed swimming and equipment compatibility with Path of Valheiman and ImpactfulSkills when StartupAccelerator delays their patches.
- Updated YamlDotNet to 18.1.2.

## 1.3.2

- Fixed the seabed showing through gaps in the water when swimming at the surface, especially when zoomed in during storms.
- Fixed thin seams between water tiles when tessellation is turned off.
- Reduced flicker between the above-water and underwater views as you start a dive.

Update the server and all clients together. No configuration changes are needed.

## 1.3.1

- Distant objects now fade into the water even in the shallows. Daylight fades more gradually on deep dives, and looking up toward the surface is brighter than looking down into the depths.
- Added finer wind-driven ripples and glints of sunlight to the view from below. With deferred rendering, soft shafts of light filter through calm, sunlit shallows. Rough seas stir up patches of tiny bubbles beneath the waves.
- Bubbles now rise occasionally even when you stay still underwater. Swimming disturbs nearby particles and can stir up sediment close to the seabed. Fast Swim leaves a short wake only while you move.

**Updating:** Update the server and all clients together. `Underwater Darkness` and `Underwater Murkiness` replace `Darkness Factor` and `Murkiness Factor` under `2 - Player Diving`. Both settings remain server-synced and now range from `0` to `1` (default `0.5`). Previous values are not carried over.

## 1.3.0

- Reworked the view from below the surface. Distant water now fades into the haze instead of ending in a visible square, and nearby waves follow Valheim's wind and swells.
- Fixed the camera briefly breaking through wave troughs while the swimmer was still underwater.
- Added moving sunlight patterns on the shallow seabed, drifting particles, and bubbles when you dive or move with Fast Swim. The sunlight patterns fade with depth and disappear at night and in wet weather.
- Underwater fog now follows changes in weather and time of day. `Darkness Factor` and `Murkiness Factor` use the camera's depth below the local water surface.

Update the server and all clients together. The new visuals are included in the DLL. No configuration changes are needed.

## 1.2.13

- Fixed a conflict with ImpactfulSkills that prevented DiveIn's water equipment list from applying. The blacklist or whitelist now controls equipping, keeping and drawing items and using ranged weapons in water. ImpactfulSkills still controls its own swimming speed and stamina bonuses.
- Updated the bundled ServerSync library to avoid leaving temporary work queues behind after repeated connections.

Update the server and all clients together. No configuration changes are needed.

## 1.2.12

- Marked WieldEquipmentWhileSwimming as incompatible because both plugins change how equipment works while swimming. If both are enabled, BepInEx skips DiveIn. Disable WieldEquipmentWhileSwimming to use DiveIn.
- Restored the three missing GIFs at their original URLs, bringing the README gallery back to five. Simplified the settings and compatibility guide and updated the package description.

## 1.2.11

- Updated the build and compatibility checks for Valheim 1.0.30.
- Moved DiveIn's key-hint refresh to run after `KeyHints.Update`. This avoids rerunning other mods' failing `UpdateHints` transpilers when DiveIn installs or removes its patches, preventing the cascading initialization failure seen with CaptainValheim 1.1.1. CaptainValheim's own error still requires its own update; no foreign patches are removed.
- Added regression checks for hint-update ordering and patch cleanup. Existing equipment, diving and Path of Valheiman rules are unchanged; the modern PoV integration was checked against 6.0.16 in the isolated test host.

## 1.2.10

- With supported versions of Path of Valheiman, you no longer need **Combat in the Depths** to equip, draw, or use permitted items while swimming. DiveIn's existing blacklist or whitelist applies before learning the node and after a refund. No new setting is required; DiveIn does not change the skill tree or refund points.
- If DiveIn cannot recognize PoV's water-combat patches, PoV keeps its own rules. Without PoV, swimming equipment behavior is unchanged.
- Reorganized the README around settings, with examples for water equipment, Fast Swim, stamina and eitr recovery, underwater projectiles, visibility, and creature patrol depths.

## 1.2.9

- Reworked modern Path of Valheiman integration: its live `Combat in the Depths` node now unlocks DiveIn's water equipment and combat rules. After unlocking, DiveIn's selected blacklist or whitelist controls permitted items, including tools, lone shields and ranged equipment, instead of PoV's melee-only water restrictions. Refunding the node removes the exception immediately; other game and mod requirements still apply.
- Relaxed hidden-hand restoration so allowed tools and lone shields no longer require a melee partner. Manual, block-triggered and attack-triggered restoration still check the complete hidden pair, preserving restricted items and their hidden references.
- Removed legacy PoV compatibility. Modern integration checks the required methods, activation guards and complete active patch set rather than allowing specific version numbers. An unsupported or changed contract disables the takeover, restores PoV fallback behavior and cleans up only DiveIn's override hooks.
- Expanded regression coverage for node unlock/refund, equipment lists, tools and ranged attacks, safe restoration, patch changes and failure cleanup. Without PoV, normal DiveIn behavior is unchanged; diving, Fast Swim, HUD, resource settings and projectile penalties remain independent of the node.

## 1.2.8

- Added a server-synced `Water Equipment Mode` and a separate `Water Equipment Whitelist`. Blacklist remains the default and keeps existing blacklist entries. Switching modes preserves both lists and applies only the selected one.
- In Whitelist mode, only listed item prefabs qualify for DiveIn's swimming equipment exception. Leave the whitelist empty to grant no exceptions. Listing an item does not bypass Path of Valheiman's node or weapon requirements.
- Fixed the block input trying to redraw a hidden pair when the shield was allowed but the item in the other hand was restricted. Both manual and block-triggered redraw now check both hands before attempting to equip either item.

## 1.2.7

- Updated for Valheim 1.0.21 and raised the packaged BepInExPack dependency to 5.4.2360.
- Removed the obsolete water-color seam workaround now that Valheim's water shader no longer uses the UV transform it corrected. Underwater surface rendering, depth adjustments, and restoration safeguards are unchanged.
- Updated compatibility checks to verify the retired workaround stays absent while underwater surface apply/reset paths remain connected. Gameplay settings and Path of Valheiman integration are unchanged.

## 1.2.6

- Fixed Path of Valheiman water-combat integration failing when its swimming equipment checks receive an upstream swimming result.
- Support both original and chained PoV checks by inspecting method signatures and actual patched calls, without pinning compatibility to specific PoV versions. Unknown or ambiguous call shapes still disable DiveIn's integration assists with a warning.
- Preserve upstream swimming decisions, DiveIn's item blacklist, live node unlock/refund behavior, and hidden-hand restoration safeguards. Added regression checks for both call shapes, mixed overloads, and failure handling.

## 1.2.5

- Added optional Path of Valheiman compatibility: water equipment and combat now follow its live Combat in the Depths node and melee/shield rules, while retaining DiveIn's item blacklist. Node refunds and character changes are reflected without restarting.
- Fixed the swimming equipment patch warnings caused by Path of Valheiman replacing the vanilla swimming checks. DiveIn now composes with PoV's existing checks without bypassing its unlock or weapon restrictions.
- Guarded hidden-hand restoration so forbidden or blacklisted equipment is not forced back into use or stripped of its hidden-item reference. Prevented repeated shield-only restoration when PoV would immediately hide it again.
- Limited DiveIn's combat movement suppression and guard-animation assistance to PoV-permitted actions. Diving, Fast Swim, HUD, resource tuning and projectile penalties are unchanged; without PoV, existing DiveIn behavior is preserved.

## 1.2.4

- Added a compact swimming HUD with ascent/descent controls on the first row and a simple Fast Swim On/Off status below, styled to match the stamina bar's number text and updated for keyboard/gamepad bindings.
- Added the client-only Swim HUD Mode setting: Full (default), FastSwimOnly, or Off. Existing Show Fast Swim HUD settings migrate automatically, and matching vanilla key hints are hidden only while their replacement HUD row is visible.
- Fixed vanilla water color interpolation across zone borders by initializing the water shader's UV transform. No extra shoreline tint is applied, and water depth, waves, buoyancy, and swimming physics are unchanged.
- Updated the packaged BepInExPack dependency to 5.4.2351.

## 1.2.3

- Added compatibility with Valheim 1.0.7 by rebuilding against the original game assemblies and replacing publicized-only member access with cached, explicit Harmony accessors.
- Fixed DiveIn initialization failing after `ZRoutedRpc.Everybody` became a constant by updating the embedded ServerSync compatibility build while preserving configuration locking, synchronization, and version policy.
- Preserved Valheim 1.0 crown-fear movement priority for configured diving creatures, and hid DiveIn key hints while the new achievements panel is open.
- Updated the packaged BepInExPack dependency to 5.4.2350. Configuration keys, `DiveIn.yaml`, and public behavior contracts remain unchanged.

## 1.2.2

- Repackaged version 1.2.1 as 1.2.2 with synchronized plugin and manifest versions. No gameplay, configuration, or API changes.

## 1.2.1

- Fixed additional moving swim stamina drain applying the global stamina-use multiplier twice when it differs from 1, while preserving vanilla stamina-use hooks and regeneration delay.
- Applied underwater projectile penalties only to the initial launch. Child projectiles created through `Projectile.SpawnOnHit` keep the parent spawn logic's values without another DiveIn multiplier, preventing repeated damage and speed reductions down the chain.
- Fixed drawing hidden hand equipment while input is blocked by chat, inventory, menus, or teleporting, and skipped item-name lookups when the water equipment blacklist is empty.
- Reduced repeated key-hint formatting and underwater surface-material array allocations, and removed duplicate water-state checks within the camera postfix while preserving transition and restoration guards.
- Avoided unnecessary monster prefab lookups outside water and stopped unrelated player configuration reloads from resetting monster steering memory.
- Fixed English key-hint fallback for Valheim's unregistered localization-key format.

## 1.2.0

- Fixed underwater dungeon teleports briefly moving the camera above the water surface during entry and leaving it there after returning to a submerged exit.
- Preserved underwater transition state with live WaterVolume checks while Valheim temporarily clears its cached liquid depth, then restored swimming at the destination's actual depth instead of forcing the player toward the surface.
- Rebased underwater-to-underwater teleports on the destination depth and cleared transition state at dry destinations so stale swim depth and visual overrides do not carry across portals.

## 1.1.9

- Fixed swimming equipment bypass being disabled by a false branch-target validation failure, which caused repeated startup warnings and left vanilla swimming restrictions active.
- Changed the synchronized Water Equipment Blacklist to preserve restrictions per listed item: listed armor and accessories no longer stow unrelated hand equipment, while listed hand items retain vanilla hand-item hiding.
- Improved shallow-water flee behavior so configured creatures keep retreating until they clear the exit-depth buffer without skipping vanilla sleep, riding, event, or despawn processing.
- Restored vanilla serpent stopping distance and swoop movement while using bounded local steering lookahead for smoother underwater pursuit.
- Hardened `DiveIn.yaml` reloads and validation: rapid saves are no longer dropped, duplicate content is ignored, non-finite values keep the last valid configuration, and supported depth limits are normalized with warnings.
- Improved swimming exception recovery and key-hint stability by reliably restoring temporary movement state, cleaning failed hint clones, and rebuilding layouts only when their content or visibility changes.
- Improved underwater camera, fog, and surface-material restoration so DiveIn does not overwrite newer environment or mod changes when leaving the water.
- Improved reload and shutdown cleanup, including restoration of configured creatures' original swim depth and removal of stale per-creature tracking state.
- Added a synchronized version-update command and fail-fast Release packaging checks; normal builds no longer deploy to the game unless explicitly requested.

## 1.1.8

- Fixed Space-only ascent stopping just below the surface unless a movement key was also held.
- Players now smoothly level their swimming posture when surfacing, without requiring forward movement input.

## 1.1.7

- Fixed visible water-zone seams and stale surface material state when viewing waves from underwater.
- Improved configured monster avoidance steering stability near obstructed routes.
- Added the per-group `avoidance_steering` field to `DiveIn.yaml`; existing files default to `true`, while `false` keeps depth behavior and makes the group swim directly toward its target.
- Moved `SA_WhiteShark` into the generated `mods_surface_nosteering` sample group to avoid its underwater left-right jitter.
- Improved WeaponHolsterOverhaul compatibility by restoring hidden blocking equipment only once on the initial block input and only when no blocker is already equipped.

## 1.1.6

- Improved shallow-dive camera behavior by keeping the camera below the water surface while the player's head is submerged, reducing abrupt transitions to raw unstyled water and seabed visuals near the surface.

## 1.1.5

- Encumbered players can no longer use Fast Swim; its toggle state is cleared and its key hint is hidden until they are no longer encumbered.
- Added a synced Encumbered Swim Speed Multiplier setting (default `0.5`, range `0.1`-`1.0`) for tuning normal swim speed while encumbered.

## 1.1.4

- Fixed occasional flat square water-surface visuals left behind after diving.
- Improved the view from underwater so the surface keeps wave and water shader details when looking up.

## 1.1.3

- Fast Swim can now use `Toggle` mode, which keeps the existing press-to-toggle behavior, or `Press` mode, which keeps Fast Swim active only while the vanilla run key is held.

## 1.1.2

- Added per-group `DiveIn.yaml` monster tuning fields: `active_min_depth`, `shallow_water_flee_depth`, and `preserve_spawn_depth`.
- Existing `DiveIn.yaml` files remain compatible; missing new fields use defaults of `active_min_depth: 0.25`, `shallow_water_flee_depth: 0`, and `preserve_spawn_depth: false`.
- Newly generated `DiveIn.yaml` files include the new fields for each group, so customized YAML users can copy only the fields they want to tune.
- Changed the default underwater projectile lifetime, speed, and damage multipliers to `0.5` for player-owned projectiles fired underwater.

## 1.1.1

- Added synced underwater projectile multipliers for player-owned projectiles fired underwater, allowing servers to reduce projectile lifetime, speed, and damage in underwater combat.
- Fixed DiveIn swimming key hints so Fast Swim, Descend, and Ascend labels/keys are refreshed correctly instead of inheriting stale vanilla combat hint text.

## 1.1.0

- Added Swim Stamina Drain Base Multiplier so servers can tune vanilla moving swim stamina cost before depth and Fast Swim multipliers.
- Added Multiplicative Swim Stamina Modifiers so swim stamina status effects such as MeadSwimmer and Eikthyr stack multiplicatively during actual swim stamina consumption.
- Moving swim stamina drain now scales from the player's actual vanilla swim drain, including Swim skill, equipment, and status effects.
- Reorganized swim-related config sections into Regen Rate, Stamina Drain, and Swim Speed.
- Optimized swim resource adjustment, underwater visual state handling, swimming key hints, and configured monster dive lifecycle code for simpler and safer behavior.

## 1.0.9

- Added Surface Eitr Regen Rate and Midwater Eitr Regen Rate config options to scale total eitr regeneration while swimming.

## 1.0.8

- Added Midwater Idle Stamina Drain Per Depth so idle underwater stamina drain scales with current liquid depth.
- Minor optimizations and config cleanup.

## 1.0.7

- Split water stamina regeneration into separate Surface and Midwater rates so stamina can recover only after surfacing by default.
- Added depth-scaled idle underwater stamina drain to simulate holding breath.
- Added Fast Swim Stamina Drain Multiplier so Fast Swim stamina cost can be configured separately from Fast Swim speed.
- Renamed stamina and Fast Swim config options for clearer per-depth behavior.
- Grouped stamina and speed config options into Swim Stamina and Swim Speed sections.
- Underwater visual styling is now always enabled; Darkness and Murkiness moved to Player Diving with softer synced defaults.

## 1.0.6

- Improved configured creature underwater AI near the ocean floor.
- Unified underwater route and steering checks into a single move plan cache.
- Removed Dive AI Quality config; underwater AI now uses high-quality behavior by default.
- Improved player ascent when stuck against the ocean floor.
- Added configurable ascend/descend dive keys and localized swimming key hints, including gamepad-aware key hints and live Fast Swim On/Off hints.
- Fixed vanilla hide/show weapon input so hidden weapons can be drawn again while underwater.
- Reworked underwater combat so attack, secondary attack, and guard inputs stop swim movement and take priority.
- Preserved the player's vanilla surface swim depth instead of replacing it with a DiveIn hardcoded value.
- Reworked underwater water-surface rendering to preserve above-surface visuals while reducing sky-through-water and waterline clipping issues.
- Reworked run-swimming so the run key toggles Fast Swim at Swim skill 0, consumes extra stamina, and lets Swim skill speed be configured as a multiplier.
- Setting Swim Run Speed Multiplier to 1 disables Fast Swim and hides its key hint.
- Simplified depth stamina drain config to one per-meter multiplier and applied depth/run stamina drain multiplicatively.

## 1.0.5

- Added underwater visual config options.

## 1.0.4

- Changed the `DiveIn.yaml` schema. Delete the existing `DiveIn.yaml` and restart the game to regenerate it.
- Added more creatures from other mods to the default `DiveIn.yaml`.

## 1.0.2

- Made swim speed increase according to Swim skill level.
- Final swim speed = base swim speed x [1 + (config value - 1) x (Swim skill level / 100)^1.5].

## 1.0.1

- Replaced the incorrect DLL from the initial package.

## 1.0.0

- Initial release.
