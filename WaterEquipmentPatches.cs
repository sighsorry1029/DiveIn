// Contains player diving code derived from UnderTheSea (GPL-3.0) and modified for DiveIn on 2026-04-04.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ServerSyncModTemplate;

[HarmonyPatch]
internal static class WaterEquipmentPatches
{
    // Publish the text and parsed names together; only the selected list needs parsing.
    private static volatile Tuple<string, HashSet<string>>? _cachedEquipmentList;

    private static readonly CodeMatch[] SwimmingRestrictionPattern =
    {
        new(OpCodes.Ldarg_0),
        new(OpCodes.Call, AccessTools.Method(typeof(Character), nameof(Character.IsSwimming))),
        new(instruction => instruction.opcode == OpCodes.Brfalse || instruction.opcode == OpCodes.Brfalse_S),
        new(OpCodes.Ldarg_0),
        new(OpCodes.Call, AccessTools.Method(typeof(Character), nameof(Character.IsOnGround))),
        new(instruction => instruction.opcode == OpCodes.Brtrue || instruction.opcode == OpCodes.Brtrue_S)
    };

    private static bool IsWaterEquipmentBypassTarget(Humanoid? humanoid)
    {
        return humanoid is Player player && PlayerDiveUtils.IsValidLocalPlayer(player);
    }

    private static bool ShouldKeepWaterRestrictionForHumanoid(Humanoid humanoid)
    {
        return !IsWaterEquipmentBypassTarget(humanoid)
               || HasWaterRestrictedHandItem(humanoid);
    }

    private static bool ShouldKeepWaterRestrictionForEquipItem(Humanoid humanoid, ItemDrop.ItemData item)
    {
        return !IsWaterEquipmentBypassTarget(humanoid)
               || IsWaterRestrictedItem(item);
    }

    [HarmonyTranspiler]
    [HarmonyAfter(PathOfValheimanCompat.PluginGuid, ImpactfulSkillsCompat.PluginGuid)]
    [HarmonyPatch(typeof(Humanoid), "UpdateEquipment")]
    private static IEnumerable<CodeInstruction> HumanoidUpdateEquipmentTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        if (ImpactfulSkillsCompat.HasEquipment)
            instructions = ImpactfulSkillsCompat.Rewrite(instructions, ImpactfulSkillsCompat.Gate.Hide);
        if (PathOfValheimanCompat.Installed)
        {
            return PathOfValheimanCompat.RewriteEquipmentGate(instructions, equip: false);
        }
        if (ImpactfulSkillsCompat.HasEquipment) return instructions;

        return InsertWaterEquipmentBypass(
            instructions,
            "Humanoid.UpdateEquipment",
            new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                Transpilers.EmitDelegate((Func<Humanoid, bool>)ShouldKeepWaterRestrictionForHumanoid)
            });
    }

    [HarmonyTranspiler]
    [HarmonyAfter(PathOfValheimanCompat.PluginGuid, ImpactfulSkillsCompat.PluginGuid)]
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    private static IEnumerable<CodeInstruction> HumanoidEquipItemTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        if (ImpactfulSkillsCompat.HasEquipment)
            instructions = ImpactfulSkillsCompat.Rewrite(instructions, ImpactfulSkillsCompat.Gate.Equip);
        if (PathOfValheimanCompat.Installed)
        {
            return PathOfValheimanCompat.RewriteEquipmentGate(instructions, equip: true);
        }
        if (ImpactfulSkillsCompat.HasEquipment) return instructions;

        return InsertWaterEquipmentBypass(
            instructions,
            "Humanoid.EquipItem",
            new[]
            {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldarg_1),
                Transpilers.EmitDelegate((Func<Humanoid, ItemDrop.ItemData, bool>)ShouldKeepWaterRestrictionForEquipItem)
            });
    }

    [HarmonyTranspiler]
    [HarmonyAfter(ImpactfulSkillsCompat.PluginGuid)]
    [HarmonyPatch(typeof(Player), "Update")]
    private static IEnumerable<CodeInstruction> PlayerUpdateTranspiler(IEnumerable<CodeInstruction> instructions) =>
        ImpactfulSkillsCompat.HasEquipment
            ? ImpactfulSkillsCompat.Rewrite(instructions, ImpactfulSkillsCompat.Gate.Redraw)
            : instructions;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Player), "Update")]
    private static void PlayerUpdatePrefix(Player __instance, out bool __state)
    {
        __state = ShouldForceShowHiddenHandItems(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(Player), "Update")]
    private static void PlayerUpdatePostfix(Player __instance, bool __state)
    {
        if (__state && CanForceShowHiddenHandItems(__instance))
        {
            GameAccess.ShowHandItems(__instance, false, true);
        }
    }

    private static bool ShouldForceShowHiddenHandItems(Player player)
    {
        return PlayerDiveUtils.IsValidLocalPlayer(player)
               && WasHideInputPressed(player)
               && CanForceShowHiddenHandItems(player);
    }

    private static bool CanForceShowHiddenHandItems(Player player)
    {
        return PlayerDiveUtils.TryGetUnderwaterLocalDiver(player, out _)
               && GameAccess.TakeInput(player)
               && !player.IsOnGround()
               && !player.InDodge()
               && player.RightItem == null
               && player.LeftItem == null
               && (GameAccess.HiddenRightItem(player) != null || GameAccess.HiddenLeftItem(player) != null)
               && !HasWaterRestrictedHiddenItem(player)
               && PathOfValheimanCompat.CanRestoreHiddenItems(player);
    }

    private static bool WasHideInputPressed(Player player)
    {
        bool joyHide = !Hud.InRadial() &&
                       ZInput.GetButtonUp("JoyHide") &&
                       ZInput.GetButtonLastPressedTimer("JoyHide") < 0.33f;

        if ((int)ZInput.InputLayout == 0 || !ZInput.IsGamepadActive())
        {
            return ZInput.GetButtonDown("Hide") ||
                   joyHide && !ZInput.GetButton("JoyAltKeys") && !player.InPlaceMode();
        }

        return joyHide && !ZInput.GetButton("JoyAltKeys") && !player.InPlaceMode();
    }

    internal static bool IsWaterRestrictedItem(ItemDrop.ItemData? item)
    {
        if (item == null)
        {
            return false;
        }

        var mode = ServerSyncModTemplatePlugin._waterEquipmentMode?.Value ?? ServerSyncModTemplatePlugin.WaterEquipmentMode.Blacklist;
        bool whitelist = mode == ServerSyncModTemplatePlugin.WaterEquipmentMode.Whitelist;
        if (!whitelist && mode != ServerSyncModTemplatePlugin.WaterEquipmentMode.Blacklist)
        {
            return true; // An unknown mode must not grant an equipment exception.
        }

        string raw = (whitelist
            ? ServerSyncModTemplatePlugin._waterEquipmentWhitelist
            : ServerSyncModTemplatePlugin._waterEquipmentBlacklist)?.Value ?? string.Empty;
        if (raw.Length == 0) return whitelist;
        HashSet<string> items = GetEquipmentList(raw);
        if (items.Count == 0) return whitelist;

        string? prefabName = GetEquipmentPrefabName(item);
        bool listed = prefabName != null && items.Contains(prefabName);
        return whitelist ? !listed : listed;
    }

    private static string? GetEquipmentPrefabName(ItemDrop.ItemData item) =>
        item.m_dropPrefab == null ? null : Utils.GetPrefabName(item.m_dropPrefab);

    internal static bool HasWaterRestrictedHiddenItem(Humanoid humanoid) =>
        IsWaterRestrictedItem(GameAccess.HiddenRightItem(humanoid)) || IsWaterRestrictedItem(GameAccess.HiddenLeftItem(humanoid));

    internal static bool HasWaterRestrictedHandItem(Humanoid humanoid)
    {
        return IsWaterRestrictedItem(humanoid.RightItem)
               || IsWaterRestrictedItem(humanoid.LeftItem)
               || HasWaterRestrictedHiddenItem(humanoid);
    }

    private static HashSet<string> GetEquipmentList(string raw)
    {
        var cached = _cachedEquipmentList;
        if (cached == null || !string.Equals(raw, cached.Item1, StringComparison.Ordinal))
        {
            var items = raw
                .Split(new[] { ',', ';', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(entry => entry.Trim())
                .Where(entry => entry.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _cachedEquipmentList = cached = Tuple.Create(raw, items);
        }
        return cached.Item2;
    }

    private static IEnumerable<CodeInstruction> InsertWaterEquipmentBypass(
        IEnumerable<CodeInstruction> instructions,
        string methodName,
        IReadOnlyList<CodeInstruction> guardInstructions)
    {
        List<CodeInstruction> code = new(instructions);
        if (!TryFindSwimmingRestrictionInsertionPoint(code, methodName, out CodeMatcher codeMatcher, out Label branchTarget))
        {
            return code;
        }

        List<CodeInstruction> insertedInstructions = new(guardInstructions)
        {
            new(OpCodes.Brfalse, branchTarget)
        };

        ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogDebug($"Applied water equipment bypass transpiler to {methodName}.");
        return codeMatcher
            .InsertAndAdvance(insertedInstructions)
            .InstructionEnumeration();
    }

    private static bool TryFindSwimmingRestrictionInsertionPoint(
        List<CodeInstruction> code,
        string methodName,
        out CodeMatcher codeMatcher,
        out Label branchTarget)
    {
        branchTarget = default;
        codeMatcher = new CodeMatcher(code);
        codeMatcher.MatchStartForward(SwimmingRestrictionPattern);
        if (!codeMatcher.IsValid)
        {
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Failed to locate swimming item restriction in {methodName}. Water equipment bypass for this method is disabled; vanilla swimming restrictions remain.");
            return false;
        }

        object swimmingBranchTarget = codeMatcher.InstructionAt(2).operand;
        object groundBranchTarget = codeMatcher.InstructionAt(5).operand;
        if (swimmingBranchTarget is not Label swimmingTarget
            || groundBranchTarget is not Label groundTarget)
        {
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Swimming item restriction branch target in {methodName} could not be resolved. Water equipment bypass for this method is disabled; vanilla swimming restrictions remain.");
            return false;
        }

        int swimmingTargetIndex = code.FindIndex(instruction => instruction.labels.Contains(swimmingTarget));
        int groundTargetIndex = code.FindIndex(instruction => instruction.labels.Contains(groundTarget));
        if (swimmingTargetIndex < 0 || groundTargetIndex < 0)
        {
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Swimming item restriction branch target in {methodName} could not be resolved. Water equipment bypass for this method is disabled; vanilla swimming restrictions remain.");
            return false;
        }

        if (swimmingTargetIndex != groundTargetIndex)
        {
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Swimming item restriction in {methodName} does not use the expected common branch target. Water equipment bypass for this method is disabled; vanilla swimming restrictions remain.");
            return false;
        }

        branchTarget = swimmingTarget;
        codeMatcher.Advance(SwimmingRestrictionPattern.Length);
        if (!codeMatcher.IsValid)
        {
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Failed to advance water equipment transpiler cursor in {methodName}. Water equipment bypass for this method is disabled; vanilla swimming restrictions remain.");
            return false;
        }

        return true;
    }
}
