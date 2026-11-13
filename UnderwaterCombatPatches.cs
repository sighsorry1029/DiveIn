// Contains player diving code derived from UnderTheSea (GPL-3.0) and modified for DiveIn on 2026-04-04.
using HarmonyLib;
using UnityEngine;

namespace ServerSyncModTemplate;

[HarmonyPatch]
internal static class UnderwaterCombatPatches
{
    private static readonly int BlockingAnimationHash = ZSyncAnimation.GetHash("blocking");
    private static readonly int InWaterAnimationHash = ZSyncAnimation.GetHash("inWater");

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Player), "PlayerAttackInput")]
    private static void PlayerAttackInputPrefix(Player __instance, bool ___m_attack, bool ___m_attackHold,
        bool ___m_secondaryAttack, bool ___m_secondaryAttackHold)
    {
        // Replace PoV's melee-only redraw with the same all-or-nothing pair safety used by Hide/Block.
        if (!PathOfValheimanCompat.IsTakingOver(__instance) || !__instance.IsSwimming() || __instance.IsOnGround()
            || !(___m_attack || ___m_attackHold || ___m_secondaryAttack || ___m_secondaryAttackHold)
            || !GameAccess.TakeInput(__instance) || __instance.IsDead() || __instance.InAttack()
            || __instance.InDodge() || __instance.IsStaggering() || __instance.RightItem != null || __instance.LeftItem != null
            || !PathOfValheimanCompat.CanRestoreHiddenItems(__instance)) return;
        GameAccess.ShowHandItems(__instance, false, true);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    private static bool AttackStartPrefix(Humanoid character, ItemDrop.ItemData weapon, ref bool __result)
    {
        if (character is not Player player || !PathOfValheimanCompat.ShouldBlockAttack(player, weapon)) return true;
        __result = false;
        return false;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    private static void AttackStartPostfix(Humanoid character, bool __result)
    {
        if (__result && character is Player player && PathOfValheimanCompat.IsTakingOver(player)
            && player.IsSwimming() && !player.IsOnGround())
            player.GetZAnim().SetBool(InWaterAnimationHash, false);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    private static void PlayerSetControlsPrefix(
        Player __instance,
        ref Vector3 movedir,
        ref bool attack,
        ref bool attackHold,
        ref bool secondaryAttack,
        ref bool secondaryAttackHold,
        ref bool crouch,
        ref bool block,
        ref bool blockHold)
    {
        if (!PlayerDiveUtils.TryGetUnderwaterLocalDiver(__instance, out PlayerDiveController diver))
        {
            return;
        }

        crouch = false;

        bool hadCombatInput = (attack || attackHold) && PathOfValheimanCompat.CanUseAttackInput(__instance, secondary: false)
                              || (secondaryAttack || secondaryAttackHold) && PathOfValheimanCompat.CanUseAttackInput(__instance, secondary: true)
                              || (block || blockHold) && PathOfValheimanCompat.CanUseBlockInput(__instance);
        if (hadCombatInput)
        {
            movedir = Vector3.zero;
            diver.SuppressMovementForCombat();
        }

        if (block && CanForceShowHiddenBlocker(__instance))
        {
            GameAccess.ShowHandItems(__instance, false, true);
        }
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(Character), "UpdateSwimming")]
    private static void CharacterUpdateSwimmingPostfix(Character __instance)
    {
        if (__instance is not Player player) return;
        // PoV no longer drives melee-only animation while DiveIn owns water combat.
        if (PathOfValheimanCompat.IsTakingOver(player) && player.IsSwimming() && !player.IsOnGround()
            && player.InAttack() && (PathOfValheimanCompat.CanUseAttackInput(player, false)
                                    || PathOfValheimanCompat.CanUseAttackInput(player, true)))
            player.GetZAnim().SetBool(InWaterAnimationHash, false);
        if (!ShouldShowUnderwaterGuardAnimation(player))
        {
            return;
        }

        player.GetZAnim().SetBool(BlockingAnimationHash, true);
        player.GetZAnim().SetBool(InWaterAnimationHash, false);
    }

    private static bool CanForceShowHiddenBlocker(Player player)
    {
        return PlayerDiveUtils.TryGetUnderwaterLocalDiver(player, out _)
               && !player.IsOnGround()
               && !player.InDodge()
               && !HasEquippedBlocker(player)
               && HasHiddenBlocker(player)
               && !WaterEquipmentPatches.HasWaterRestrictedHiddenItem(player)
               && PathOfValheimanCompat.CanRestoreHiddenItems(player);
    }

    private static bool ShouldShowUnderwaterGuardAnimation(Player player)
    {
        return PlayerDiveUtils.TryGetUnderwaterLocalDiver(player, out _)
               && player.IsBlocking()
               && PathOfValheimanCompat.CanUseBlockInput(player);
    }

    private static bool HasHiddenBlocker(Player player)
    {
        return IsBlockableItem(GameAccess.HiddenLeftItem(player)) ||
               IsBlockableItem(GameAccess.HiddenRightItem(player));
    }

    private static bool HasEquippedBlocker(Player player)
    {
        return IsBlockableItem(player.LeftItem) ||
               IsBlockableItem(player.RightItem);
    }

    private static bool IsBlockableItem(ItemDrop.ItemData? item)
    {
        return item?.m_shared != null && item.m_shared.m_blockable;
    }
}
