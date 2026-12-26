using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Mono.Cecil;

// Reuse the isolated player, item and config predicates for both optional water integrations.
internal static partial class PathOfValheimanChecks
{
    private static void CheckImpactfulSkills(Assembly mod, ModuleDefinition module, Harmony isolate, string? povPath)
    {
        const string owner = "MidnightsFX.ImpactfulSkills";
        Assert(!module.AssemblyReferences.Any(r => r.Name == "ImpactfulSkills"), "ImpactfulSkills became a hard dependency");
        Type plugin = mod.GetType("ServerSyncModTemplate.ServerSyncModTemplatePlugin", true)!;
        Assert(plugin.GetCustomAttributesData().Any(a => a.AttributeType.FullName == "BepInEx.BepInDependency"
            && Equals(a.ConstructorArguments[0].Value, owner) && Convert.ToInt32(a.ConstructorArguments[1].Value) == 2),
            "Missing ImpactfulSkills soft dependency");
        string? path = Environment.GetEnvironmentVariable("DIVEIN_IMPACTFULSKILLS_DLL");
        if (string.IsNullOrWhiteSpace(path))
        {
            Console.WriteLine("SKIP: set DIVEIN_IMPACTFULSKILLS_DLL to check the original ImpactfulSkills transpilers.");
            return;
        }

        Type skills = Assembly.LoadFrom(Path.GetFullPath(path)).GetType("ImpactfulSkills.patches.Swimming+SwimmingEquipment", true)!;
        Type compat = mod.GetType("ServerSyncModTemplate.ImpactfulSkillsCompat", true)!;
        Type humanoid = AccessTools.TypeByName("Humanoid")!;
        object? Invoke(string name, params object?[] args) => Method(compat, name).Invoke(null, args);
        bool Failed() => (bool)Field(compat, "_failed").GetValue(null)!;
        static List<CodeInstruction> Apply(MethodInfo method, List<CodeInstruction> code) =>
            ((IEnumerable<CodeInstruction>)method.Invoke(null, [code])!).ToList();
        var gates = new[]
        {
            (humanoid, "UpdateEquipment", "KeepHandItems", "SwimmingHidesHandItems", "Hide", "KeepMeleeHands", "ShouldHideForSwimming"),
            (humanoid, "EquipItem", "AllowEquip", "SwimmingBlocksEquip", "Equip", "EquipMeleeInWater", "ShouldBlockWaterEquip"),
            (_player, "Update", "AllowShowHandItems", "SwimmingKeepsHandItemsHidden", "Redraw", "", "")
        };
        isolate.Patch(Method(compat, "Fail"), transpiler: HM(nameof(IsolateLogger)));
        isolate.Patch(Method(compat, "CompleteInitialization"), transpiler: HM(nameof(IsolateLogger)));
        try
        {
            Invoke("Reset");
            Invoke("Bind", skills);
            var start = BeginWaterChecks(plugin);
            foreach (var (target, name, patch, original, replacement, povPatch, povGate) in gates)
            {
                var dive = Method(_equipment, target.Name + name + "Transpiler");
                Assert(dive.GetCustomAttributes<HarmonyAfter>().Any(a => a.info.after.Contains(owner)), "Missing ordering: " + name);
                var raw = PatchProcessor.GetOriginalInstructions(AccessTools.DeclaredMethod(target, name));
                var input = Apply(Method(skills, patch), raw);
                var output = Apply(dive, input);
                int index = input.FindIndex(i => i.Calls(Method(skills, original)));
                Assert(index >= 0 && output.Count == input.Count && output[index].Calls(Method(compat, replacement)) && !Failed(),
                    "Missed ImpactfulSkills gate: " + name);
                for (int j = 0; j < input.Count; j++)
                    Assert(output[j].opcode == input[j].opcode && (j == index || Equals(output[j].operand, input[j].operand))
                        && output[j].labels.SequenceEqual(input[j].labels) && output[j].blocks.SequenceEqual(input[j].blocks),
                        "Damaged surrounding IL: " + name);
                if (povPath == null || povPatch == "") continue;
                Type water = Assembly.LoadFrom(povPath).GetType("PassiveTree.WaterCombat", true)!;
                Installed(true);
                Call("Bind", water);
                var pov = Method(water.GetNestedType(povPatch, BindingFlags.NonPublic)!, "Transpiler");
                foreach (var both in new[] { Apply(pov, input), Apply(Method(skills, patch), Apply(pov, raw)) })
                {
                    var combined = Apply(dive, both);
                    Assert(combined.Count(i => i.Calls(Method(compat, replacement))) == 1
                        && combined.Count(i => i.Calls(Method(_compat, povGate))) == 1 && !Failed(),
                        "PoV/ImpactfulSkills order broke " + name);
                }
                Call("Reset");
            }

            Assert(!(bool)Field(compat, "_ready").GetValue(null)!, "ImpactfulSkills became active while waiting for Start");
            start();
            start();
            Assert(Harmony.GetPatchInfo(Method(skills, "BlockRangedAttacks"))?.Prefixes.Count(
                p => p.owner == ModId + ".ImpactfulSkills") == 1, "Repeated Start duplicated a ranged attack hook");
            Assert((bool)Field(compat, "_ready").GetValue(null)!, "Complete equipment contract did not activate");
            // The remote Unity helper reads non-public Humanoid fields, which the CLR host forbids.
            // Stub its answer rather than changing access to the original game assembly.
            isolate.Patch(Method(skills, "SwimmingKeepsHandItemsHidden"), prefix: HM(nameof(FalsePrefix)));
            isolate.Patch(Method(skills, "CanHoldInWater"), prefix: HM(nameof(TruePrefix)));
            object remote = RuntimeHelpers.GetUninitializedObject(_player);
            object tool = Item("Tool"), bow = Item("Bow", "Projectile"), shield = Item("Shield");
            Swimming(true); _ground = false; _weapon = bow;
            foreach (bool blocked in new[] { false, true })
            {
                _restricted = blocked ? tool : null;
                Hands(tool, shield);
                Assert((bool)Invoke("Equip", true, _local, tool)! == blocked && !(bool)Invoke("Equip", true, _local, shield)!,
                    "Item policy lost or leaked to another item");
                Assert((bool)Invoke("Hide", true, _local)! == blocked && !(bool)Invoke("Hide", false, _local)!,
                    "Mixed hidden hands or land policy changed");
                Assert((bool)Invoke("Redraw", true, _local)! && !(bool)Invoke("Redraw", true, remote)!,
                    "Redraw did not preserve DiveIn's guarded restore or original remote policy");
                Assert(ReferenceEquals(AccessTools.Field(_player, "m_hiddenRightItem").GetValue(_local), tool)
                    && ReferenceEquals(AccessTools.Field(_player, "m_hiddenLeftItem").GetValue(_local), shield),
                    "Redraw decision mutated the hidden pair");
            }
            Assert(!(bool)Invoke("Equip", true, remote, tool)!, "Remote equipment used local filter");
            Hands(null, null);
            _restricted = null;
            // Skipping the skill veto must not force Humanoid.StartAttack's ref result or bypass another mod's veto.
            MethodInfo ranged = Method(skills, "BlockRangedAttacks");
            foreach (bool secondary in new[] { false, true })
            {
                object?[] attack = [_local, secondary, false];
                Assert((bool)ranged.Invoke(null, attack)! && !(bool)attack[2]!, "Allowed bow vetoed or attack result forced");
            }
            _restricted = bow;
            Assert((bool)Invoke("RangedPrefix", _local, false)!, "Restricted bow bypassed the original veto");
            Assert(Bool("ShouldBlockAttack", _local, bow), "Held restricted bow could attack before the next equipment update");
            _restricted = null;
            _ground = true;
            Assert((bool)Invoke("RangedPrefix", _local, false)!, "Grounded attack changed");
            _ground = false;
            Assert((bool)Invoke("RangedPrefix", remote, false)!, "Remote attack changed");
            Swimming(false);
            Assert((bool)Invoke("RangedPrefix", _local, false)!, "Land attack changed");
            Swimming(true);

            foreach (int count in new[] { 0, 1, 2 })
            {
                Invoke("Reset");
                Assert(Harmony.GetPatchInfo(ranged)?.Prefixes.Any(p => p.owner == ModId + ".ImpactfulSkills") != true,
                    "DiveIn ranged veto hook retained after cleanup");
                Invoke("Bind", skills);
                var code = PatchProcessor.GetOriginalInstructions(AccessTools.DeclaredMethod(humanoid, "EquipItem"));
                for (int n = 0; n < count; n++) code = Apply(Method(skills, "AllowEquip"), code);
                if (count == 1)
                {
                    // Same signature and same skill helper, but the source no longer means swimming.
                    code.Single(i => i.Calls(AccessTools.Method(_character, "IsSwimming"))).operand =
                        AccessTools.Method(_character, "IsOnGround");
                }
                var result = Apply(Method(_equipment, "HumanoidEquipItemTranspiler"), code);
                Assert(Failed() && !result.Any(i => i.Calls(Method(compat, "Equip")))
                    && !Bool("CanRestoreHiddenItems", _local)
                    && (bool)Invoke("RangedPrefix", _local, false)!, "Incomplete or ambiguous equipment gate accepted");
            }
            Console.WriteLine("PASS: actual ImpactfulSkills equipment and redraw IL, mocked local/remote filters and attack scope, missing/duplicate rejection."
                + (povPath == null ? "" : " Both PoV/ImpactfulSkills transpiler orders passed."));
        }
        finally
        {
            Invoke("Reset");
            Call("Reset");
            Hands(null, null);
            _restricted = _weapon = null;
            _ground = false;
        }
    }
}
