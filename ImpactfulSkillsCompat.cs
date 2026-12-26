using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace ServerSyncModTemplate;

// Only the equipment hooks belong to this contract. Leave movement and stamina patches alone.
internal static class ImpactfulSkillsCompat
{
    internal const string PluginGuid = "MidnightsFX.ImpactfulSkills";
    private const string HookId = "sighsorry.DiveIn.ImpactfulSkills";
    internal enum Gate { Hide, Equip, Redraw }
    private static Func<bool, Humanoid, bool>? _hide, _redraw;
    private static Func<bool, Humanoid, ItemDrop.ItemData, bool>? _equip;
    private static MethodInfo? _ranged;
    private static Harmony? _hooks;
    private static readonly HashSet<Gate> Wired = new();
    private static bool _ready, _failed;
    internal static bool HasEquipment => _hide != null || _failed;
    internal static bool Available => !HasEquipment || _ready;
    private static bool GatesWired => Wired.Count == 3;
    internal static bool AwaitingTranspilers => HasEquipment && !_failed && !GatesWired;

    internal static void Initialize()
    {
        Reset();
        try
        {
            // Older skill-only installations do not register these patches.
            var targets = new[]
            {
                AccessTools.DeclaredMethod(typeof(Humanoid), "UpdateEquipment"),
                AccessTools.DeclaredMethod(typeof(Humanoid), nameof(Humanoid.EquipItem)),
                AccessTools.DeclaredMethod(typeof(Player), "Update"),
                AccessTools.DeclaredMethod(typeof(Humanoid), "StartAttack")
            };
            var groups = targets.Select((target, i) =>
            {
                Patches? patches = Harmony.GetPatchInfo(target);
                return (i == 3 ? patches?.Prefixes : patches?.Transpilers)?
                    .Where(p => p.owner == PluginGuid && p.PatchMethod.DeclaringType?.Name == "SwimmingEquipment")
                    .Select(p => p.PatchMethod).ToArray() ?? Array.Empty<MethodInfo>();
            }).ToArray();
            if (groups.All(g => g.Length == 0)) return;
            if (groups.Any(g => g.Length != 1) || groups.Select(g => g[0].DeclaringType).Distinct().Count() != 1)
                throw new InvalidOperationException("missing or duplicate swimming equipment hook");
            Bind(groups[0][0].DeclaringType!);
            if (groups[3][0] != _ranged) throw new InvalidOperationException("unexpected ranged attack hook");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private static void Bind(Type equipment)
    {
        MethodInfo Require(string name, params Type[] parameters)
        {
            MethodInfo? method = equipment.GetMethod(name, BindingFlags.Static | BindingFlags.DeclaredOnly |
                BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);
            if (method == null || method.ReturnType != typeof(bool) || method.ContainsGenericParameters
                || !method.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
                throw new MissingMethodException(equipment.FullName, name);
            return method;
        }
        Type actor = typeof(Humanoid), item = typeof(ItemDrop.ItemData);
        MethodInfo hold = Require("CanHoldInWater", actor, item, item);
        MethodInfo hide = Require("SwimmingHidesHandItems", typeof(bool), actor);
        MethodInfo equip = Require("SwimmingBlocksEquip", typeof(bool), actor, item);
        MethodInfo redraw = Require("SwimmingKeepsHandItemsHidden", typeof(bool), actor);
        MethodInfo ranged = Require("BlockRangedAttacks", actor, typeof(bool), typeof(bool).MakeByRefType());
        MethodInfo unlock = Require("RangedUnlocked", actor);
        foreach (var gate in new[] { hide, equip, redraw })
            if (PatchProcessor.GetOriginalInstructions(gate).Count(i => i.Calls(hold)) != 1)
                throw new InvalidOperationException("changed item check in " + gate.Name);
        var attack = PatchProcessor.GetOriginalInstructions(ranged);
        MethodInfo swim = AccessTools.Method(typeof(Character), nameof(Character.IsSwimming));
        MethodInfo ground = AccessTools.Method(typeof(Character), nameof(Character.IsOnGround));
        if (attack.Count(i => i.Calls(unlock)) != 1 || !attack.Any(i => i.Calls(swim)) || !attack.Any(i => i.Calls(ground)))
            throw new InvalidOperationException("changed swimming attack guard");
        _hide = AccessTools.MethodDelegate<Func<bool, Humanoid, bool>>(hide);
        _equip = AccessTools.MethodDelegate<Func<bool, Humanoid, ItemDrop.ItemData, bool>>(equip);
        _redraw = AccessTools.MethodDelegate<Func<bool, Humanoid, bool>>(redraw);
        _ranged = ranged;
    }

    internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, Gate gate)
    {
        if (_failed) return instructions;
        List<CodeInstruction> code = instructions.ToList();
        MethodInfo original = gate == Gate.Hide ? _hide!.Method : gate == Gate.Equip ? _equip!.Method : _redraw!.Method;
        int index = code.FindIndex(i => i.Calls(original));
        int actor = index - (gate == Gate.Equip ? 2 : 1);
        int source = actor - 1;
        // Both mods insert immediately after IsSwimming; either one can be the inner gate.
        if (source >= 0 && gate != Gate.Redraw && PathOfValheimanCompat.IsOriginalGate(code[source], gate == Gate.Equip))
            source -= gate == Gate.Equip ? 3 : 2;
        if (source < 1 || !code[source - 1].IsLdarg(0)
            || !code[source].Calls(AccessTools.Method(typeof(Character), nameof(Character.IsSwimming)))
            || code[index].opcode != OpCodes.Call || !code[actor].IsLdarg(0)
            || gate == Gate.Equip && !code[index - 1].IsLdarg(1)
            || code.FindLastIndex(i => i.Calls(original)) != index)
        {
            Fail("expected one swimming gate for " + gate);
            return code;
        }
        // Same stack signature; preserve labels, exception blocks and any adjacent PoV check.
        code[index] = new CodeInstruction(code[index])
        { operand = AccessTools.DeclaredMethod(typeof(ImpactfulSkillsCompat), gate.ToString()) };
        Wired.Add(gate);
        return code;
    }

    internal static void CompleteInitialization()
    {
        if (!HasEquipment || _failed) return;
        try
        {
            if (!GatesWired) throw new InvalidOperationException("incomplete swimming equipment gates");
            _hooks = new Harmony(HookId);
            _hooks.Patch(_ranged, prefix: new HarmonyMethod(typeof(ImpactfulSkillsCompat), nameof(RangedPrefix)));
            _ready = true;
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    internal static bool IsTakingOver(Humanoid actor) => _ready && actor is Player player
        && PlayerDiveUtils.IsValidLocalPlayer(player)
        && (!PathOfValheimanCompat.Installed || PathOfValheimanCompat.IsTakingOver(player));

    private static bool Hide(bool swimming, Humanoid actor) => IsTakingOver(actor)
        ? swimming && WaterEquipmentPatches.HasWaterRestrictedHandItem(actor)
        : _hide?.Invoke(swimming, actor) ?? swimming;

    private static bool Equip(bool swimming, Humanoid actor, ItemDrop.ItemData item) => IsTakingOver(actor)
        ? swimming && WaterEquipmentPatches.IsWaterRestrictedItem(item)
        : _equip?.Invoke(swimming, actor, item) ?? swimming;

    // Keep vanilla's swimming guard: DiveIn redraws only after checking both hidden items.
    private static bool Redraw(bool swimming, Humanoid actor) => IsTakingOver(actor)
        ? swimming : _redraw?.Invoke(swimming, actor) ?? swimming;

    // This prefix targets the skill mod's veto, never Humanoid.StartAttack itself.
    private static bool RangedPrefix(Humanoid __0, ref bool __result)
    {
        if (!IsTakingOver(__0) || !__0.IsSwimming() || __0.IsOnGround()
            || WaterEquipmentPatches.HasWaterRestrictedHandItem(__0)
            || WaterEquipmentPatches.IsWaterRestrictedItem(__0.GetCurrentWeapon())) return true;
        __result = true;
        return false;
    }

    private static void Fail(string reason)
    {
        _ready = false;
        if (!_failed)
            ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                $"ImpactfulSkills water equipment integration unavailable: {reason}. Keeping its original checks.");
        _failed = true;
    }

    internal static void Reset()
    {
        _ready = _failed = false;
        _hooks?.UnpatchSelf();
        _hooks = null;
        Wired.Clear();
        _hide = _redraw = null;
        _equip = null;
        _ranged = null;
    }
}
