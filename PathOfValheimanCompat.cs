using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace ServerSyncModTemplate;

// PoV can delegate the local swimmer's equipment policy to DiveIn. Progression is never changed.
internal static class PathOfValheimanCompat
{
    internal const string PluginGuid = "treextr.pathofvalheiman";
    private const string MainHookId = "sighsorry.DiveIn";
    private const string HookId = MainHookId + ".PoV";
    private static readonly MethodInfo ActivationRewriter = AccessTools.DeclaredMethod(typeof(PathOfValheimanCompat), nameof(RewriteActivation));
    private static readonly MethodInfo[] GameplayHooks =
    {
        AccessTools.DeclaredMethod(typeof(WaterEquipmentPatches), "HumanoidUpdateEquipmentTranspiler"),
        AccessTools.DeclaredMethod(typeof(WaterEquipmentPatches), "HumanoidEquipItemTranspiler"),
        AccessTools.DeclaredMethod(typeof(UnderwaterCombatPatches), "PlayerAttackInputPrefix"),
        AccessTools.DeclaredMethod(typeof(UnderwaterCombatPatches), "CharacterUpdateSwimmingPostfix"),
        AccessTools.DeclaredMethod(typeof(UnderwaterCombatPatches), "AttackStartPrefix")
    };
    private static readonly MethodInfo AttackAnimationHook = AccessTools.DeclaredMethod(typeof(UnderwaterCombatPatches), "AttackStartPostfix");
    internal static bool Installed { get; private set; }
    private static Func<Character, bool>? _enabled;
    private static Func<bool, Character, bool>? _originalHide;
    private static Func<bool, Character, ItemDrop.ItemData, bool>? _originalEquip;
    private static (MethodInfo Target, MethodInfo Patch, HarmonyPatchType Kind)[] _contracts = Array.Empty<(MethodInfo, MethodInfo, HarmonyPatchType)>();
    private static readonly HashSet<MethodBase> ActivationWired = new();
    private static Harmony? _hooks;
    private static Patches[]? _checkedPatches;
    private static bool _hideWired, _equipWired, _failed;
    // PoV's DiveInBridge saves, clears and restores this field by name. Keep it separate from hook health.
    private static bool _ready;
    private static MethodInfo? _sideOf;
    private static readonly object[] SideArguments = { MainHookId + ".underwater-combat" };
    private static (string? Choice, bool Active)? _lastStatus;
    private static bool HooksWired => _hideWired && _equipWired && ActivationWired.Count == 3;
    internal static bool AwaitingTranspilers => Installed && !_failed && !HooksWired;

    internal static void Initialize()
    {
        Reset();
        if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin)) return;
        Installed = true;
        try
        {
            Bind(plugin.Instance.GetType().Assembly.GetType("PassiveTree.WaterCombat", throwOnError: true)!);
            InstallHooks();
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private static MethodInfo RequireMethod(Type type, string name, Type returns, params Type[] parameters)
    {
        MethodInfo? method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, parameters, null);
        if (method == null || !method.IsStatic || method.ReturnType != returns || method.ContainsGenericParameters
            || !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
            throw new MissingMethodException(type.FullName, name);
        return method;
    }

    private static void Bind(Type waterCombat)
    {
        MethodInfo enabled = RequireMethod(waterCombat, "Enabled", typeof(bool), typeof(Character));
        MethodInfo hide = RequireMethod(waterCombat, "ShouldHideForSwimming", typeof(bool), typeof(bool), typeof(Character));
        MethodInfo equip = RequireMethod(waterCombat, "ShouldBlockWaterEquip", typeof(bool), typeof(bool), typeof(Character), typeof(ItemDrop.ItemData));
        MethodInfo keep = RequireMethod(waterCombat, "KeepsHandInWater", typeof(bool), typeof(ItemDrop.ItemData));
        if (!PatchProcessor.GetOriginalInstructions(hide).Any(i => i.Calls(keep)))
            throw new InvalidOperationException("PoV hiding gate no longer uses the expected modern hand policy");

        MethodInfo Patch(string nested, string name, Type returns, params Type[] args) => RequireMethod(
            waterCombat.GetNestedType(nested, BindingFlags.NonPublic) ?? throw new MissingMemberException(waterCombat.FullName, nested), name, returns, args);
        MethodInfo Target(Type type, string name) => AccessTools.DeclaredMethod(type, name)
            ?? throw new MissingMethodException(type.FullName, name);
        var contracts = new[]
        {
            (Target(typeof(Humanoid), "UpdateEquipment"), Patch("KeepMeleeHands", "Transpiler", typeof(IEnumerable<CodeInstruction>), typeof(IEnumerable<CodeInstruction>)), HarmonyPatchType.Transpiler),
            (Target(typeof(Humanoid), "EquipItem"), Patch("EquipMeleeInWater", "Transpiler", typeof(IEnumerable<CodeInstruction>), typeof(IEnumerable<CodeInstruction>)), HarmonyPatchType.Transpiler),
            (Target(typeof(Player), "PlayerAttackInput"), Patch("RestoreHiddenMeleeOnAttack", "Prefix", typeof(void), typeof(Player)), HarmonyPatchType.Prefix),
            (Target(typeof(Character), "UpdateSwimming"), Patch("MeleeAnimationInWater", "Postfix", typeof(void), typeof(Character)), HarmonyPatchType.Postfix),
            (Target(typeof(Attack), "Start"), Patch("OnlyMeleeAttack", "Prefix", typeof(bool), typeof(Attack), typeof(Humanoid), typeof(ItemDrop.ItemData), typeof(bool).MakeByRefType()), HarmonyPatchType.Prefix)
        };
        // Reject new/partial water-combat patch sets; unrelated PoV features are outside this boundary.
        Type[] declared = waterCombat.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .Where(t => t.IsDefined(typeof(HarmonyPatch), false)).ToArray();
        if (declared.Length != contracts.Length || declared.Any(t => !contracts.Any(c => c.Item2.DeclaringType == t)))
            throw new InvalidOperationException("PoV water-combat patch set changed");
        foreach (var contract in contracts.Skip(2))
            ValidateActivation(PatchProcessor.GetOriginalInstructions(contract.Item2), enabled, contract.Item2.ReturnType == typeof(bool) ? 1 : 0);
        _enabled = AccessTools.MethodDelegate<Func<Character, bool>>(enabled);
        _originalHide = AccessTools.MethodDelegate<Func<bool, Character, bool>>(hide);
        _originalEquip = AccessTools.MethodDelegate<Func<bool, Character, ItemDrop.ItemData, bool>>(equip);
        _contracts = contracts;

        // Optional, read-only diagnostics. Older PoV builds have WaterCombat but no compatibility menu.
        try
        {
            MethodInfo? side = waterCombat.Assembly.GetType("Valheiman.Api.Compat")?.GetMethod("SideOf",
                BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, null, new[] { typeof(string) }, null);
            _sideOf = side != null && !side.ContainsGenericParameters && side.ReturnType.IsEnum
                && side.ReturnType.FullName == "Valheiman.Api.CompatSide" ? side : null;
        }
        catch (Exception) { _sideOf = null; }
    }

    private static void ValidateActivation(List<CodeInstruction> code, MethodInfo enabled, int actorArgument)
    {
        // Only replace an initial Enabled(actor) guard whose false branch returns without side effects.
        // A disabled attack prefix must return true (continue the game's Attack.Start).
        var meaningful = code.Where(i => i.opcode != OpCodes.Nop).ToList();
        if (meaningful.Count < 4 || !meaningful[0].IsLdarg(actorArgument) || !meaningful[1].Calls(enabled)
            || meaningful.Count(i => i.Calls(enabled)) != 1
            || meaningful[2].opcode != OpCodes.Brfalse && meaningful[2].opcode != OpCodes.Brfalse_S
            || meaningful[2].operand is not Label exit)
            throw new InvalidOperationException("PoV water hook no longer has its initial live-node guard");
        int index = meaningful.FindIndex(i => i.labels.Contains(exit));
        if (index < 0 || (actorArgument == 1
                ? index + 1 >= meaningful.Count || !meaningful[index].LoadsConstant(1) || meaningful[index + 1].opcode != OpCodes.Ret
                : meaningful[index].opcode != OpCodes.Ret))
            throw new InvalidOperationException("PoV water hook no longer exits without side effects when disabled");
    }

    private static void InstallHooks()
    {
        ValidatePatchSet(checkDiveIn: false);
        _hooks = new Harmony(HookId);
        foreach (var contract in _contracts.Skip(2))
            _hooks.Patch(contract.Patch, transpiler: new HarmonyMethod(typeof(PathOfValheimanCompat), nameof(RewriteActivation)));
    }

    // Called after DiveIn.PatchAll: never take over with only one rewritten equipment gate.
    internal static void CompleteInitialization()
    {
        if (!Installed || _failed) return;
        try
        {
            ValidatePatchSet(checkDiveIn: true);
            _ready = true;
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogInfo(
                "Path of Valheiman water-combat hooks verified. The active rules are checked after joining a world.");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private static void ValidatePatchSet(bool checkDiveIn)
    {
        if (checkDiveIn && !ImpactfulSkillsCompat.Available)
            throw new InvalidOperationException("incomplete ImpactfulSkills equipment integration");
        if (_contracts.Length != 5) throw new InvalidOperationException("Incomplete PoV contract");
        var snapshot = checkDiveIn ? new Patches[8] : null;
        for (int index = 0; index < _contracts.Length; index++)
        {
            var contract = _contracts[index];
            Patches? patches = Harmony.GetPatchInfo(contract.Target);
            if (snapshot != null) snapshot[index] = patches!;
            IEnumerable<Patch> group = contract.Kind == HarmonyPatchType.Transpiler ? patches?.Transpilers ?? Enumerable.Empty<Patch>()
                : contract.Kind == HarmonyPatchType.Postfix ? patches?.Postfixes ?? Enumerable.Empty<Patch>() : patches?.Prefixes ?? Enumerable.Empty<Patch>();
            if (group.Count(p => p.owner == PluginGuid && p.PatchMethod == contract.Patch) != 1)
                throw new InvalidOperationException("Missing/duplicate PoV water patch: " + contract.Patch.DeclaringType?.Name);
            if (checkDiveIn && group.Count(p => p.owner == MainHookId && p.PatchMethod == GameplayHooks[index]) != 1)
                throw new InvalidOperationException("Missing/duplicate DiveIn water hook: " + GameplayHooks[index].Name);
            if (checkDiveIn && index == 4 && patches?.Postfixes.Count(p => p.owner == MainHookId && p.PatchMethod == AttackAnimationHook) != 1)
                throw new InvalidOperationException("Missing DiveIn attack animation hook");
            var all = (patches?.Prefixes ?? Enumerable.Empty<Patch>()).Concat(patches?.Postfixes ?? Enumerable.Empty<Patch>())
                .Concat(patches?.Transpilers ?? Enumerable.Empty<Patch>()).Concat(patches?.Finalizers ?? Enumerable.Empty<Patch>());
            if (all.Any(p => p.PatchMethod.DeclaringType?.DeclaringType == _enabled!.Method.DeclaringType
                && (p.owner != PluginGuid || p.PatchMethod != contract.Patch || !group.Contains(p))))
                throw new InvalidOperationException("Unexpected PoV water patch registration: " + contract.Target.Name);
        }
        if (!checkDiveIn) return;
        if (!HooksWired)
            throw new InvalidOperationException("Incomplete DiveIn water takeover");
        for (int index = 2; index < _contracts.Length; index++)
        {
            var contract = _contracts[index];
            Patches? hooks = Harmony.GetPatchInfo(contract.Patch);
            if (hooks == null || hooks.Transpilers.Count != 1 || hooks.Prefixes.Count != 0
                || hooks.Postfixes.Count != 0 || hooks.Finalizers.Count != 0
                || hooks.Transpilers[0].owner != HookId || hooks.Transpilers[0].PatchMethod != ActivationRewriter)
                throw new InvalidOperationException("DiveIn activation hook was removed");
            snapshot![index + 3] = hooks;
        }
        // Expensive IL checks only on startup or a changed Harmony registration/order. A later
        // transpiler can remove our call even while our own registration remains in the patch table.
        if (_checkedPatches != null && snapshot!.Zip(_checkedPatches, SamePatches).All(same => same)) return;
        for (int index = 0; index < 2; index++)
        {
            List<CodeInstruction> current = PatchProcessor.GetCurrentInstructions(_contracts[index].Target);
            MethodInfo gate = AccessTools.DeclaredMethod(typeof(PathOfValheimanCompat), index == 0 ? nameof(ShouldHideForSwimming) : nameof(ShouldBlockWaterEquip));
            MethodInfo original = index == 0 ? _originalHide!.Method : _originalEquip!.Method;
            if (current.Count(i => i.Calls(gate)) != 1 || current.Any(i => i.Calls(original)))
                throw new InvalidOperationException("Final equipment IL no longer contains DiveIn's unique gate");
        }
        MethodInfo activation = AccessTools.DeclaredMethod(typeof(PathOfValheimanCompat), nameof(ShouldRunPovWaterCombat));
        for (int index = 2; index < _contracts.Length; index++)
            ValidateActivation(PatchProcessor.GetCurrentInstructions(_contracts[index].Patch), activation, index == 4 ? 1 : 0);
        if (_failed) throw new InvalidOperationException("Water takeover failed during Harmony rebuild");
        _checkedPatches = snapshot;
    }

    private static bool SamePatches(Patches a, Patches b)
    {
        bool SameGroup(IList<Patch> left, IList<Patch> right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
            {
                Patch x = left[i], y = right[i];
                if (x.PatchMethod != y.PatchMethod || x.owner != y.owner || x.priority != y.priority || x.index != y.index
                    || !x.before.SequenceEqual(y.before) || !x.after.SequenceEqual(y.after)) return false;
            }
            return true;
        }
        return SameGroup(a.Prefixes, b.Prefixes) && SameGroup(a.Postfixes, b.Postfixes)
            && SameGroup(a.Transpilers, b.Transpilers) && SameGroup(a.Finalizers, b.Finalizers);
    }

    // Metadata checks at action boundaries, plus a slow lifecycle poll. No per-frame IL scanning.
    private static bool ValidateForAction()
    {
        if (!_ready || _failed) return false;
        try { ValidatePatchSet(checkDiveIn: true); return true; }
        catch (Exception ex) { Fail(ex.Message); return false; }
    }

    internal static void Maintain()
    {
        if (_ready) ValidateForAction();
        if (_failed && _hooks != null)
        {
            // Safe Update boundary, not inside a transpiler or the executing hook.
            _hooks.UnpatchSelf();
            _hooks = null;
            ActivationWired.Clear();
        }
    }

    // PoV applies its initial choice in Game.Start without raising Changed. Sample on the existing
    // maintenance tick, even while PoV holds _ready false. The public API never grants a takeover.
    internal static string? WaterCombatStatusChange(bool inWorld)
    {
        if (!inWorld || !Installed || _failed || !HooksWired)
        {
            _lastStatus = null;
            return null;
        }

        string? choice = null;
        if (_sideOf != null)
        {
            try
            {
                choice = _sideOf.Invoke(null, SideArguments)?.ToString() switch
                {
                    "PoV" => "PoV (0)",
                    "Both" => "Both (1)",
                    "Mod" => "Dive In (2)",
                    _ => null
                };
            }
            catch (Exception) { _sideOf = null; } // Do not break valid hooks or retry a broken API every second.
        }

        if (_lastStatus == (choice, _ready)) return null;
        _lastStatus = (choice, _ready);
        string rules = _ready
            ? "DiveIn's equipment list applies without Combat in the Depths."
            : "PoV requires Combat in the Depths. DiveIn's list cannot unlock equipment.";
        string hint = !_ready && choice == "PoV (0)" ? " The host can select Dive In (2) in PoV's Compatibility settings." : "";
        return $"Path of Valheiman: Underwater combat setting: {choice ?? "unknown"}. {rules}{hint}";
    }

    internal static void Reset()
    {
        _ready = false;
        _hooks?.UnpatchSelf();
        _hooks = null;
        Installed = false;
        _enabled = null;
        _originalHide = null;
        _originalEquip = null;
        _sideOf = null;
        _lastStatus = null;
        _contracts = Array.Empty<(MethodInfo, MethodInfo, HarmonyPatchType)>();
        _checkedPatches = null;
        ActivationWired.Clear();
        _hideWired = _equipWired = _failed = false;
    }

    private static void Fail(string reason)
    {
        _ready = false;
        if (!_failed)
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"Path of Valheiman integration unavailable: {reason}. DiveIn water-combat takeover is disabled; PoV's own policies remain active. Other features and other mod patches are unchanged.");
        _failed = true;
    }

    private static IEnumerable<CodeInstruction> RewriteActivation(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        List<CodeInstruction> code = instructions.ToList();
        try
        {
            ValidateActivation(code, _enabled!.Method, __originalMethod == _contracts[4].Patch ? 1 : 0);
            int index = code.FindIndex(i => i.Calls(_enabled.Method));
            code[index] = new CodeInstruction(code[index])
            { operand = AccessTools.DeclaredMethod(typeof(PathOfValheimanCompat), nameof(ShouldRunPovWaterCombat)) };
            ActivationWired.Add(__originalMethod);
        }
        catch (Exception ex) { ActivationWired.Remove(__originalMethod); Fail(ex.Message); }
        return code;
    }

    internal static bool IsOriginalGate(CodeInstruction instruction, bool equip) =>
        (equip ? _originalEquip?.Method : _originalHide?.Method) is { } method && instruction.Calls(method);

    internal static IEnumerable<CodeInstruction> RewriteEquipmentGate(IEnumerable<CodeInstruction> instructions, bool equip)
    {
        List<CodeInstruction> code = instructions.ToList();
        MethodInfo? original = equip ? _originalEquip?.Method : _originalHide?.Method;
        if (_failed || original == null) return code;
        var calls = code.Where(i => i.Calls(original)).ToArray();
        if (calls.Length != 1)
        {
            Fail("Expected one modern PoV equipment gate in " + (equip ? "EquipItem" : "UpdateEquipment"));
            return code;
        }
        code[code.IndexOf(calls[0])] = new CodeInstruction(calls[0])
        { operand = AccessTools.DeclaredMethod(typeof(PathOfValheimanCompat), equip ? nameof(ShouldBlockWaterEquip) : nameof(ShouldHideForSwimming)) };
        if (equip) _equipWired = true; else _hideWired = true;
        return code;
    }

    private static bool IsLocal(Character actor) => actor is Player player && PlayerDiveUtils.IsValidLocalPlayer(player);
    internal static bool IsTakingOver(Player player) => _ready && !_failed && IsLocal(player);
    private static bool ShouldRunPovWaterCombat(Character actor)
    {
        if (_ready && !_failed && IsLocal(actor) && actor.IsSwimming() && !actor.IsOnGround()) return false;
        // Outside the takeover, keep PoV's own activation decision rather than granting its node.
        if (_enabled == null) return false;
        try { return _enabled(actor); }
        catch (Exception ex) { Fail(ex.Message); return false; }
    }

    private static bool ShouldBlockWaterEquip(bool swimming, Character actor, ItemDrop.ItemData item)
    {
        bool restricted = IsLocal(actor) && actor.IsSwimming() && WaterEquipmentPatches.IsWaterRestrictedItem(item);
        if (_ready && IsLocal(actor) && ValidateForAction()) return restricted;
        try { return (_originalEquip?.Invoke(swimming, actor, item) ?? swimming) || restricted; }
        catch (Exception ex) { Fail(ex.Message); return swimming || restricted; }
    }

    private static bool ShouldHideForSwimming(bool swimming, Character actor)
    {
        bool restricted = IsLocal(actor) && actor.IsSwimming() && WaterEquipmentPatches.HasWaterRestrictedHandItem((Humanoid)actor);
        if (_ready && !_failed && IsLocal(actor)) return restricted;
        try { return (_originalHide?.Invoke(swimming, actor) ?? swimming) || restricted; }
        catch (Exception ex) { Fail(ex.Message); return swimming || restricted; }
    }

    internal static bool CanRestoreHiddenItems(Player player)
    {
        if (!ImpactfulSkillsCompat.Available) return false;
        if (!Installed) return true;
        return IsTakingOver(player) && (GameAccess.HiddenRightItem(player) != null || GameAccess.HiddenLeftItem(player) != null)
            && !WaterEquipmentPatches.HasWaterRestrictedHandItem(player)
            && ValidateForAction();
    }

    internal static bool CanUseAttackInput(Player player, bool secondary)
    {
        if (!Installed || player.IsOnGround()) return true;
        if (!IsTakingOver(player) || WaterEquipmentPatches.HasWaterRestrictedHandItem(player)) return false;
        ItemDrop.ItemData? weapon = player.GetCurrentWeapon();
        if (player.RightItem == null && player.LeftItem == null)
            weapon = GameAccess.HiddenRightItem(player) ?? GameAccess.HiddenLeftItem(player) ?? weapon;
        return weapon != null && !WaterEquipmentPatches.IsWaterRestrictedItem(weapon)
            && (secondary ? weapon.m_shared?.m_secondaryAttack : weapon.m_shared?.m_attack) != null;
    }

    internal static bool CanUseBlockInput(Player player)
    {
        if (!Installed || player.IsOnGround()) return true;
        if (!IsTakingOver(player) || WaterEquipmentPatches.HasWaterRestrictedHandItem(player)) return false;
        ItemDrop.ItemData? blocker = player.LeftItem ?? player.GetCurrentWeapon();
        if (player.RightItem == null && player.LeftItem == null)
        {
            if (!CanRestoreHiddenItems(player)) return false;
            blocker = GameAccess.HiddenLeftItem(player) ?? GameAccess.HiddenRightItem(player) ?? blocker;
        }
        return blocker?.m_shared?.m_blockable == true && !WaterEquipmentPatches.IsWaterRestrictedItem(blocker);
    }

    internal static bool ShouldBlockAttack(Player player, ItemDrop.ItemData weapon) =>
        (Installed ? IsTakingOver(player) : ImpactfulSkillsCompat.IsTakingOver(player))
        && player.IsSwimming() && !player.IsOnGround() && (!Installed || ValidateForAction())
        && (WaterEquipmentPatches.IsWaterRestrictedItem(weapon) || WaterEquipmentPatches.HasWaterRestrictedHandItem(player));
}
