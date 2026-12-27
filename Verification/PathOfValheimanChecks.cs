using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;

// Managed policy and Harmony-composition checks only; original game DLLs remain untouched.
// Synthetic engine state and safe game bodies avoid Unity/world/inventory execution.
internal static partial class PathOfValheimanChecks
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const string PovId = "treextr.pathofvalheiman", ModId = "sighsorry.DiveIn", HookId = ModId + ".PoV";
    private static readonly ManualLogSource TestLog = new("DiveIn.CompatibilityChecks");
    private static object? _local, _restricted, _weapon;
    private static bool _node, _ground, _throwNode, _povBlocks = true, _hideResult;
    private static int _reads, _redraws;
    private static Type _compat = null!, _equipment = null!, _combat = null!, _player = null!, _character = null!;
    private static MethodInfo Method(Type t, string n) => t.GetMethod(n, Static) ?? throw new Exception("Missing method " + t.FullName + "." + n);
    private static FieldInfo Field(Type t, string n) => t.GetField(n, Static) ?? throw new Exception("Missing field " + n);
    private static object? Call(string n, params object?[] args) => Method(_compat, n).Invoke(null, args);
    private static bool Bool(string n, params object?[] args) => (bool)Call(n, args)!;
    private static void Set(string n, object? value) => Field(_compat, n).SetValue(null, value);
    private static void Stub(string n, string method) => Set(n, Method(typeof(PathOfValheimanChecks), method).CreateDelegate(Field(_compat, n).FieldType));
    private static void Installed(bool b) => _compat.GetProperty("Installed", Static)!.SetValue(null, b);
    private static void Assert(bool test, string message) { if (!test) throw new Exception(message); }
    private static void Hands(object? right, object? left)
    {
        AccessTools.Field(_player, "m_hiddenRightItem").SetValue(_local, right);
        AccessTools.Field(_player, "m_hiddenLeftItem").SetValue(_local, left);
    }
    private static void Swimming(bool b) => AccessTools.Field(_character, "m_swimTimer").SetValue(_local, b ? 0f : 1f);
    private static HarmonyMethod HM(string n) => new(Method(typeof(PathOfValheimanChecks), n));
    private static IEnumerable<CodeInstruction> EmptyBody() => [new(OpCodes.Ret)];
    private static IEnumerable<CodeInstruction> IsolateLogger(IEnumerable<CodeInstruction> code)
    {
        foreach (var instruction in code)
        {
            if (instruction.opcode == OpCodes.Ldsfld && instruction.operand is FieldInfo f && f.Name == "ServerSyncModTemplateLogger")
                instruction.operand = Field(typeof(PathOfValheimanChecks), nameof(TestLog));
            yield return instruction;
        }
    }

    internal static void Run(Assembly mod, ModuleDefinition module, string? povPath)
    {
        _compat = mod.GetType("ServerSyncModTemplate.PathOfValheimanCompat", true)!;
        _equipment = mod.GetType("ServerSyncModTemplate.WaterEquipmentPatches", true)!;
        _combat = mod.GetType("ServerSyncModTemplate.UnderwaterCombatPatches", true)!;
        _player = AccessTools.TypeByName("Player")!;
        _character = AccessTools.TypeByName("Character")!;
        _local = RuntimeHelpers.GetUninitializedObject(_player);
        var isolate = new Harmony("DiveIn.Verification.PoV");
        var pov = new Harmony(PovId);
        var own = new Harmony(ModId);
        var other = new Harmony("DiveIn.Verification.Other");
        try
        {
            Assert(!module.AssemblyReferences.Any(r => r.Name == "PathOfValheiman"), "PoV became a hard assembly dependency");
            Type plugin = mod.GetType("ServerSyncModTemplate.ServerSyncModTemplatePlugin", true)!;
            Assert(plugin.GetCustomAttributesData().Any(a => a.AttributeType.FullName == "BepInEx.BepInDependency"
                && Equals(a.ConstructorArguments[0].Value, PovId) && Convert.ToInt32(a.ConstructorArguments[1].Value) == 2), "Missing soft dependency");
            foreach (string n in new[] { "HumanoidUpdateEquipmentTranspiler", "HumanoidEquipItemTranspiler" })
                Assert(Method(_equipment, n).GetCustomAttributes<HarmonyAfter>().Any(a => a.info.after.Contains(PovId)), "Missing equipment patch ordering");
            isolate.Patch(Method(_compat, "Fail"), transpiler: HM(nameof(IsolateLogger)));
            isolate.Patch(Method(_compat, "CompleteInitialization"), transpiler: HM(nameof(IsolateLogger)));
            isolate.Patch(Method(_equipment, "InsertWaterEquipmentBypass"), transpiler: HM(nameof(IsolateLogger)));
            isolate.Patch(AccessTools.Method(AccessTools.TypeByName("ZSyncAnimation"), "GetHash"), prefix: HM(nameof(HashPrefix)));
            isolate.Patch(Method(mod.GetType("ServerSyncModTemplate.PlayerDiveUtils", true)!, "IsValidLocalPlayer"), prefix: HM(nameof(LocalPrefix)));
            isolate.Patch(Method(_equipment, "IsWaterRestrictedItem"), prefix: HM(nameof(RestrictedPrefix)));
            isolate.Patch(AccessTools.Method(_character, "IsOnGround"), prefix: HM(nameof(GroundPrefix)));
            isolate.Patch(AccessTools.Method(AccessTools.TypeByName("Humanoid"), "GetCurrentWeapon"), prefix: HM(nameof(WeaponPrefix)));
            Call("Reset");
            Assert(Bool("CanRestoreHiddenItems", (object?)null) && Bool("CanUseAttackInput", null, false) && Bool("CanUseBlockInput", (object?)null), "PoV absence changed");
            Assert(Call("WaterCombatStatusChange", true) == null, "Reported a PoV selection without PoV");
            foreach (string name in new[] { "UpdateEquipment", "EquipItem" })
            {
                var original = PatchProcessor.GetOriginalInstructions(AccessTools.DeclaredMethod(AccessTools.TypeByName("Humanoid"), name));
                var changed = ((IEnumerable<CodeInstruction>)Method(_equipment, "Humanoid" + name + "Transpiler").Invoke(null, [original])!).ToList();
                Assert(changed.Count > original.Count && changed.Any(i => i.Calls(AccessTools.Method(_character, "IsSwimming"))), "PoV absence lost the ordinary DiveIn swimming bypass");
            }
            Assert(!_compat.GetFields(Static).Any(f => f.Name is "_isMeleeWeapon" or "_allowsAttack" or "_keepsHandInWater" or "_shouldHideWithSwimming"), "Legacy policy delegates remain");
            CheckPolicies(isolate);
            CheckContracts();
            CheckDelayedFailure(plugin);
            CheckImpactfulSkills(mod, module, isolate, povPath);
            if (povPath == null)
            {
                Console.WriteLine("SKIP: supplied modern PoV integration (provide fourth DLL argument).");
                return;
            }
            Type water = Assembly.LoadFrom(povPath).GetType("PassiveTree.WaterCombat", true)!;
            Call("Reset");
            Installed(true);
            Call("Bind", water); // Original supplied DLL; no publicizing, IL writes or version allowlist.
            CheckActualComposition(water, isolate, pov, own, other);
        }
        finally
        {
            Call("Reset");
            own.UnpatchSelf();
            pov.UnpatchSelf();
            other.UnpatchSelf();
            isolate.UnpatchSelf();
        }
    }

    private static bool Node(object? actor) { _reads++; if (_throwNode) throw new InvalidOperationException("node failure"); return ReferenceEquals(actor, _local) && _node; }
    private static bool OriginalHide(bool swimming, object? actor) => swimming && _povBlocks;
    private static bool OriginalEquip(bool swimming, object? actor, object? item) => swimming && _povBlocks;
    private static bool ValidActionPrefix(ref bool __result) { __result = true; return false; }
    private static bool HashPrefix(ref int __result) { __result = 0; return false; }
    private static bool LocalPrefix(object __0, ref bool __result) { __result = ReferenceEquals(__0, _local); return false; }
    private static bool RestrictedPrefix(object? __0, ref bool __result) { __result = __0 != null && ReferenceEquals(__0, _restricted); return false; }
    private static bool GroundPrefix(ref bool __result) { __result = _ground; return false; }
    private static bool WeaponPrefix(ref object? __result) { __result = _weapon; return false; }
    private static bool NodePrefix(object __0, ref bool __result) { __result = Node(__0); return false; }
    private static bool FalsePrefix(ref bool __result) { __result = false; return false; }
    private static bool TruePrefix(ref bool __result) { __result = true; return false; }
    private static void RecordHide(bool hide) => _hideResult = hide;
    private static void RecordRedraw() => _redraws++;

    private static object Item(string type, string attack = "Horizontal")
    {
        Type itemType = AccessTools.TypeByName("ItemDrop+ItemData")!;
        object item = RuntimeHelpers.GetUninitializedObject(itemType);
        FieldInfo sharedField = AccessTools.Field(itemType, "m_shared");
        object shared = RuntimeHelpers.GetUninitializedObject(sharedField.FieldType);
        sharedField.SetValue(item, shared);
        FieldInfo kind = AccessTools.Field(shared.GetType(), "m_itemType");
        kind.SetValue(shared, Enum.Parse(kind.FieldType, type));
        AccessTools.Field(shared.GetType(), "m_blockable").SetValue(shared, true);
        foreach (string n in new[] { "m_attack", "m_secondaryAttack" })
        {
            FieldInfo field = AccessTools.Field(shared.GetType(), n);
            object instance = RuntimeHelpers.GetUninitializedObject(field.FieldType);
            FieldInfo attackType = AccessTools.Field(instance.GetType(), "m_attackType");
            attackType.SetValue(instance, Enum.Parse(attackType.FieldType, attack));
            AccessTools.Field(instance.GetType(), "m_consumeItem").SetValue(instance, attack == "TriggerProjectile");
            field.SetValue(shared, instance);
        }
        return item;
    }

    private static void CheckPolicies(Harmony isolate)
    {
        isolate.Patch(Method(_compat, "ValidateForAction"), prefix: HM(nameof(ValidActionPrefix)));
        Installed(true);
        Set("_ready", true);
        Stub("_enabled", nameof(Node));
        Stub("_originalHide", nameof(OriginalHide));
        Stub("_originalEquip", nameof(OriginalEquip));
        object remote = RuntimeHelpers.GetUninitializedObject(_player);
        object shield = Item("Shield"), tool = Item("Tool"), bow = Item("Bow", "Projectile"), thrown = Item("OneHandedWeapon", "TriggerProjectile");
        _ground = false; _node = true; _throwNode = false; _reads = 0; _povBlocks = true;
        Swimming(true);
        foreach (bool swimming in new[] { false, true })
        foreach (bool unlocked in new[] { false, true })
        foreach (bool physical in new[] { false, true })
        foreach (bool restricted in new[] { false, true })
        {
            _node = unlocked; Swimming(physical); _restricted = restricted ? tool : null;
            Hands(tool, null);
            bool expected = physical && restricted;
            Assert(Bool("ShouldBlockWaterEquip", swimming, _local, tool) == expected, "List-only equipment truth table changed");
            Assert(Bool("ShouldHideForSwimming", swimming, _local) == expected, "List-only hiding truth table changed");
        }
        Assert(_reads == 0, "Local equipment gates consulted the PoV node");
        Swimming(true); _restricted = null; _node = true;
        Assert(Bool("ShouldBlockWaterEquip", true, remote, tool), "Remote equipment policy overridden");
        Assert(!Bool("ShouldRunPovWaterCombat", _local), "PoV effect is still active during takeover");
        Swimming(false);
        Assert(Bool("ShouldRunPovWaterCombat", _local), "Land policy changed");
        Swimming(true); _ground = true;
        Assert(Bool("ShouldRunPovWaterCombat", _local), "Grounded PoV behavior changed");
        _ground = false;
        int outsideReads = _reads;
        foreach (bool learned in new[] { false, true, false }) // Acquire/refund during gameplay.
        foreach (object item in new[] { shield, tool, bow, thrown })
        {
            _node = learned;
            Assert(!Bool("ShouldRunPovWaterCombat", _local), "PoV water hooks active during takeover");
            foreach (bool right in new[] { false, true })
            {
                Hands(right ? item : null, right ? null : item); _weapon = item;
                Assert(Bool("CanRestoreHiddenItems", _local) && Bool("CanUseBlockInput", _local), "Allowed item/shield cannot redraw/block");
                Assert(Bool("CanUseAttackInput", _local, false) && Bool("CanUseAttackInput", _local, true), "PoV melee/projectile policy leaked into DiveIn");
                Assert(!Bool("ShouldBlockAttack", _local, item), "Permitted attack blocked");
                _restricted = item;
                Assert(!Bool("CanRestoreHiddenItems", _local) && !Bool("CanUseBlockInput", _local)
                    && !Bool("CanUseAttackInput", _local, false) && !Bool("CanUseAttackInput", _local, true)
                    && Bool("ShouldBlockAttack", _local, item), "Equipment filter bypassed");
                _restricted = null;
            }
        }
        Hands(tool, shield); _restricted = shield;
        Assert(!Bool("CanRestoreHiddenItems", _local), "Forbidden mixed hidden pair restored");
        Assert(ReferenceEquals(AccessTools.Field(_player, "m_hiddenRightItem").GetValue(_local), tool)
            && ReferenceEquals(AccessTools.Field(_player, "m_hiddenLeftItem").GetValue(_local), shield), "Permission check mutated hidden references");
        Hands(null, null); _restricted = null;
        Assert(!Bool("CanRestoreHiddenItems", _local), "Empty pair qualifies for redraw");
        Assert(_reads == outsideReads, "Active DiveIn combat, redraw or PoV suppression queried the node");
        Set("_ready", false);
        Assert(Bool("ShouldBlockWaterEquip", true, _local, tool) && Bool("ShouldHideForSwimming", true, _local), "Failure fallback no longer uses PoV equipment policy");
        foreach (bool n in new[] { false, true, false })
        {
            _node = n; Assert(Bool("ShouldRunPovWaterCombat", _local) == n, "Failure fallback ignores live PoV activation");
        }
        _povBlocks = false;
        Assert(!Bool("ShouldBlockWaterEquip", true, _local, tool) && !Bool("ShouldHideForSwimming", true, _local), "PoV's allowed fallback ignored");
        Set("_ready", true); _throwNode = true; Swimming(false);
        Assert(!Bool("ShouldRunPovWaterCombat", _local) && (bool)Field(_compat, "_failed").GetValue(null)!, "Throwing PoV activation outside takeover did not fail closed");
        _throwNode = false; _povBlocks = true;
        // PoV can restore a saved _ready after a later contract failure.
        Set("_ready", true); Swimming(true);
        Assert(!Bool("IsTakingOver", _local) && Bool("ShouldHideForSwimming", true, _local),
            "A stale PoV bridge restore reactivated the failed hiding gate");
        Call("Reset");
        isolate.Unpatch(Method(_compat, "ValidateForAction"), Method(typeof(PathOfValheimanChecks), nameof(ValidActionPrefix)));
        Console.WriteLine("PASS: list-only swimming equipment, attacks and redraw (no node reads across acquisition/refund); lone shields/tools/bows/throwing, local/ground scope, upstream false, PoV fallback and hidden-reference preservation (mocked engine context).");
    }

    private static void CheckContracts()
    {
        // Unrelated assembly identity changes are deliberately not part of the contract.
        foreach (int version in new[] { 1, 99 })
        {
            Call("Reset"); Installed(true);
            Call("Bind", Fixture(version));
        }
        foreach (string change in new[] { "legacy", "missing", "guard", "sideeffect", "extra" })
        {
            Call("Reset"); Installed(true);
            try { Call("Bind", Fixture(1, change)); throw new Exception("Accepted changed contract: " + change); }
            catch (TargetInvocationException ex) when (ex.InnerException is MissingMethodException or InvalidOperationException) { }
            Assert(_compat.GetFields(Static).Where(f => typeof(Delegate).IsAssignableFrom(f.FieldType)).All(f => f.GetValue(null) == null), "Partial contract published delegates");
        }
        Call("Reset");
        Console.WriteLine("PASS: modern contract accepts unrelated version/MVID identity; rejects legacy signatures, missing policies, changed activation/exit and extra water patches atomically.");
    }

    private const string DelayOwner = "org.bepinex.patchers.startupaccelerator.delayed_patcher";

    private static Action BeginWaterChecks(Type plugin, string? owner = DelayOwner)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var host = RuntimeHelpers.GetUninitializedObject(plugin);
        var wrapper = AccessTools.DeclaredMethod(typeof(Harmony).Assembly.GetType("HarmonyLib.PatchFunctions"), "UpdateWrapper");
        var marker = owner == null ? null : new Harmony(owner);
        try
        {
            marker?.Patch(wrapper, prefix: new HarmonyMethod(Method(
                typeof(StartupAccelerator.StartupAccelerator.InterceptChainloader), "SkipUpdates")));
            plugin.GetMethod("CheckWaterPatches", instance)!.Invoke(host, null);
        }
        finally { marker?.UnpatchSelf(); }
        return () => plugin.GetMethod("Start", instance)!.Invoke(host, null);
    }

    private static void CheckDelayedFailure(Type plugin)
    {
        foreach (string? owner in new[] { null, "DiveIn.Verification.Unrelated", DelayOwner })
        {
            Call("Reset");
            Installed(true);
            var start = BeginWaterChecks(plugin, owner);
            Assert((bool)Field(_compat, "_failed").GetValue(null)! == (owner != DelayOwner), "Incorrect decision on missing PoV hooks");
            start();
            Assert((bool)Field(_compat, "_failed").GetValue(null)! && !(bool)Field(_compat, "_ready").GetValue(null)!,
                "Incomplete PoV hooks were accepted after Start");
        }
        Call("Reset");
        Console.WriteLine("PASS: incomplete PoV hooks fail immediately or once at Start with the simulated StartupAccelerator prefix.");
    }

    private static Type Fixture(int version, string change = "")
    {
        var name = new AssemblyName("PoVFixture" + System.Guid.NewGuid().ToString("N")) { Version = new Version(version, 0, 0, 0) };
        var assembly = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("fixture");
        var type = module.DefineType("PassiveTree.WaterCombat", System.Reflection.TypeAttributes.Public);
        MethodBuilder Define(string name, Type returns, params Type[] args) => type.DefineMethod(name,
            System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static, returns, args);
        Type item = AccessTools.TypeByName("ItemDrop+ItemData")!, attack = AccessTools.TypeByName("Attack")!, humanoid = AccessTools.TypeByName("Humanoid")!;
        var enabled = Define("Enabled", typeof(bool), _character);
        enabled.GetILGenerator().Emit(OpCodes.Ldc_I4_0); enabled.GetILGenerator().Emit(OpCodes.Ret);
        var keep = Define(change == "missing" ? "RemovedPolicy" : "KeepsHandInWater", typeof(bool), item);
        keep.GetILGenerator().Emit(OpCodes.Ldc_I4_1); keep.GetILGenerator().Emit(OpCodes.Ret);
        var hide = Define("ShouldHideForSwimming", typeof(bool), change == "legacy" ? [_character] : [typeof(bool), _character]);
        hide.GetILGenerator().Emit(OpCodes.Ldnull); hide.GetILGenerator().Emit(OpCodes.Call, keep); hide.GetILGenerator().Emit(OpCodes.Ret);
        var equip = Define("ShouldBlockWaterEquip", typeof(bool), typeof(bool), _character, item);
        equip.GetILGenerator().Emit(OpCodes.Ldarg_0); equip.GetILGenerator().Emit(OpCodes.Ret);
        var patchAttribute = new CustomAttributeBuilder(typeof(HarmonyPatch).GetConstructor(Type.EmptyTypes)!, []);
        foreach (string n in new[] { "KeepMeleeHands", "EquipMeleeInWater", "RestoreHiddenMeleeOnAttack", "MeleeAnimationInWater", "OnlyMeleeAttack" }.Concat(change == "extra" ? ["AnotherWaterPatch"] : []))
        {
            var nested = type.DefineNestedType(n, System.Reflection.TypeAttributes.NestedPrivate);
            nested.SetCustomAttribute(patchAttribute);
            bool transpiler = n is "KeepMeleeHands" or "EquipMeleeInWater";
            bool attackHook = n == "OnlyMeleeAttack";
            Type returns = transpiler ? typeof(IEnumerable<CodeInstruction>) : attackHook ? typeof(bool) : typeof(void);
            Type[] args = transpiler ? [typeof(IEnumerable<CodeInstruction>)] : attackHook ? [attack, humanoid, item, typeof(bool).MakeByRefType()]
                : n == "RestoreHiddenMeleeOnAttack" ? [_player] : [_character];
            var method = nested.DefineMethod(transpiler ? "Transpiler" : n == "MeleeAnimationInWater" ? "Postfix" : "Prefix",
                System.Reflection.MethodAttributes.Private | System.Reflection.MethodAttributes.Static, returns, args);
            var il = method.GetILGenerator();
            if (transpiler) { il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ret); }
            else
            {
                var exit = il.DefineLabel();
                if (change == "guard") il.Emit(OpCodes.Ldc_I4_1);
                else { il.Emit(attackHook ? OpCodes.Ldarg_1 : OpCodes.Ldarg_0); il.Emit(OpCodes.Call, enabled); }
                il.Emit(OpCodes.Brfalse, exit);
                il.Emit(OpCodes.Nop); il.MarkLabel(exit);
                if (change == "sideeffect") { il.Emit(OpCodes.Ldstr, "unexpected effect"); il.Emit(OpCodes.Pop); }
                if (attackHook) il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
            }
            nested.CreateType();
        }
        return type.CreateType()!;
    }

    private static IEnumerable<CodeInstruction> DropTakeoverGate(IEnumerable<CodeInstruction> code)
    {
        foreach (var instruction in code)
        {
            if (instruction.Calls(Method(_compat, "ShouldBlockWaterEquip")))
                yield return new CodeInstruction(instruction) { operand = ((Delegate)Field(_compat, "_originalEquip").GetValue(null)!).Method };
            else yield return instruction;
        }
    }
    private static IEnumerable<CodeInstruction> RedrawBody() => [new(OpCodes.Call, Method(typeof(PathOfValheimanChecks), nameof(RecordRedraw))), new(OpCodes.Ret)];

    private static string BrokenSide(string id) => throw new InvalidOperationException("PoV API failure");

    private static void CheckWaterCombatStatus(Assembly pov, Harmony isolate, object tool)
    {
        string? Status(bool inWorld = true) => (string?)Call("WaterCombatStatusChange", inWorld);
        Assert(Status(false) == null, "Menu reported active water combat");
        Type? api = pov.GetType("Valheiman.Api.Compat");
        if (api == null)
        {
            Assert(Status()?.Contains("DiveIn's equipment list") == true && Status() == null,
                "A missing optional PoV menu should not disable or repeatedly log the takeover");
            Console.WriteLine("PASS: PoV without a compatibility menu reports active rules once.");
            return;
        }

        // Use the supplied feature, public SideOf and bridge. Substitute only plugin discovery
        // and a memory-only host setting, without starting Unity or touching a profile.
        Type modes = pov.GetType("PassiveTree.Compat.CompatModes", true)!;
        Type bridge = pov.GetType("PassiveTree.Compat.DiveInBridge", true)!;
        object feature = Method(modes, "Find").Invoke(null, [ModId + ".underwater-combat"])!;
        var setting = feature.GetType().GetProperty("Setting")!;
        var hold = (Action<bool>)feature.GetType().GetField("Hold")!.GetValue(feature)!;
        var cfg = new ConfigFile(Path.Combine(Path.GetTempPath(), $"DiveIn-PoV-{Guid.NewGuid():N}.cfg"), false) { SaveOnConfigSet = false };
        var entry = cfg.Bind("13. Compatibility", "Dive In - Underwater combat", 0, "");
        var installed = Method(modes, "Installed");
        isolate.Patch(installed, prefix: HM(nameof(TruePrefix)));
        try
        {
            Field(bridge, "ready").SetValue(null, Field(_compat, "_ready"));
            setting.SetValue(feature, entry);
            foreach (var (mode, label) in new[] { (0, "PoV (0)"), (2, "Dive In (2)"), (1, "Both (1)"), (0, "PoV (0)"), (1, "Both (1)") })
            {
                entry.Value = mode;
                hold(mode == 0);
                string? message = Status();
                Assert(message != null && message.Contains(label) &&
                    message.Contains(mode == 0 ? "PoV requires" : "DiveIn's equipment list"), "Wrong water combat state: " + message);
                Assert(Bool("IsTakingOver", _local) == (mode != 0) && Status() == null, "Status changed gameplay or repeated");
                Assert(Bool("ShouldBlockWaterEquip", true, _local, tool) == (mode == 0), "Wrong tool policy without the node");
            }
            Assert(Status(false) == null && Status()?.Contains("Both (1)") == true, "No report after rejoining");
            hold(true);
            Assert(Status()?.Contains("PoV requires") == true, "Reported the menu choice instead of the effective rules");
            hold(false);
            Assert(Status()?.Contains("DiveIn's equipment list") == true, "Missed a restored takeover");
            Set("_sideOf", Method(typeof(PathOfValheimanChecks), nameof(BrokenSide)));
            Assert(Status()?.Contains("unknown") == true && Status() == null && Bool("IsTakingOver", _local)
                && Field(_compat, "_sideOf").GetValue(null) == null, "A broken diagnostics API affected gameplay or kept retrying");
        }
        finally
        {
            hold(false);
            setting.SetValue(feature, null);
            Field(bridge, "ready").SetValue(null, null);
            isolate.Unpatch(installed, Method(typeof(PathOfValheimanChecks), nameof(TruePrefix)));
        }
        Console.WriteLine("PASS: PoV SideOf + DiveInBridge (isolated): 0/2/1, actual rules, deduplication and rejoin.");
    }

    private static void CheckActualComposition(Type water, Harmony isolate, Harmony pov, Harmony own, Harmony other)
    {
        var contractArray = (Array)Field(_compat, "_contracts").GetValue(null)!;
        var contracts = contractArray.Cast<object>().Select(c =>
            ((MethodInfo)c.GetType().GetField("Item1")!.GetValue(c)!, (MethodInfo)c.GetType().GetField("Item2")!.GetValue(c)!, (HarmonyPatchType)c.GetType().GetField("Item3")!.GetValue(c)!)).ToArray();
        for (int i = 0; i < 2; i++)
        {
            var original = PatchProcessor.GetOriginalInstructions(contracts[i].Item1);
            var povCode = ((IEnumerable<CodeInstruction>)contracts[i].Item2.Invoke(null, [original])!).ToList();
            MethodInfo gate = ((Delegate)Field(_compat, i == 0 ? "_originalHide" : "_originalEquip").GetValue(null)!).Method;
            int index = povCode.FindIndex(x => x.Calls(gate));
            Assert(index >= 0 && povCode.Count(x => x.Calls(gate)) == 1, "Actual PoV equipment gate is not unique");
            var generator = new DynamicMethod("EquipmentMetadata", typeof(void), Type.EmptyTypes).GetILGenerator();
            povCode[index].labels.Add(generator.DefineLabel());
            povCode[index].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
            var result = ((IEnumerable<CodeInstruction>)Call("RewriteEquipmentGate", povCode, i == 1)!).ToList();
            Assert(result.Count == povCode.Count, "Equipment rewrite changed instruction count");
            for (int j = 0; j < result.Count; j++)
                Assert(result[j].opcode == povCode[j].opcode && (j == index || Equals(result[j].operand, povCode[j].operand))
                    && result[j].labels.SequenceEqual(povCode[j].labels) && result[j].blocks.SequenceEqual(povCode[j].blocks), "Equipment metadata/other operand changed");
        }
        // The .NET host cannot JIT full Unity game methods (ECall). Use managed subclasses with the
        // same signatures for executable Harmony composition; keep original IL checks above separate.
        MethodInfo[] targets = Surrogates(contracts.Select(c => c.Item1).ToArray());
        for (int i = 0; i < contracts.Length; i++)
        {
            contracts[i].Item1 = targets[i];
            contractArray.SetValue(contracts[i], i);
        }
        _local = RuntimeHelpers.GetUninitializedObject(targets[0].DeclaringType!);
        foreach (var (target, patch, kind) in contracts)
        {
            var h = new HarmonyMethod(patch);
            pov.Patch(target, prefix: kind == HarmonyPatchType.Prefix ? h : null,
                postfix: kind == HarmonyPatchType.Postfix ? h : null, transpiler: kind == HarmonyPatchType.Transpiler ? h : null);
        }
        Type plugin = _compat.Assembly.GetType("ServerSyncModTemplate.ServerSyncModTemplatePlugin", true)!;
        var start = BeginWaterChecks(plugin);
        Call("InstallHooks");
        isolate.Patch(Method(_combat, "AttackStartPostfix"), transpiler: HM(nameof(EmptyBody)));
        isolate.Patch(Method(_combat, "CharacterUpdateSwimmingPostfix"), transpiler: HM(nameof(EmptyBody)));
        string[] names = ["HumanoidUpdateEquipmentTranspiler", "HumanoidEquipItemTranspiler", "PlayerAttackInputPrefix", "CharacterUpdateSwimmingPostfix", "AttackStartPrefix"];
        for (int i = 0; i < contracts.Length; i++)
        {
            var method = new HarmonyMethod(Method(i < 2 ? _equipment : _combat, names[i]));
            if (i < 2) method.after = [PovId];
            var (target, _, kind) = contracts[i];
            own.Patch(target, prefix: kind == HarmonyPatchType.Prefix ? method : null,
                postfix: kind == HarmonyPatchType.Postfix ? method : null, transpiler: kind == HarmonyPatchType.Transpiler ? method : null);
        }
        own.Patch(contracts[4].Item1, postfix: new HarmonyMethod(Method(_combat, "AttackStartPostfix")));
        Assert(!(bool)Field(_compat, "_ready").GetValue(null)!, "PoV became active while waiting for Start");
        start();
        Assert((bool)Field(_compat, "_ready").GetValue(null)!, "Supplied PoV modern contract did not activate");
        // Only the live node read is mocked. PoV's three actual runtime hook bodies remain under our transpiler.
        isolate.Patch(Method(water, "Enabled"), prefix: HM(nameof(NodePrefix)));
        _ground = false; _throwNode = false; _restricted = null; _reads = 0;
        Swimming(true); Hands(null, null);
        object tool = Item("Tool"), bow = Item("Bow", "Projectile");
        _node = false;
        CheckWaterCombatStatus(water.Assembly, isolate, tool);
        _reads = 0;
        object attack = RuntimeHelpers.GetUninitializedObject(targets[4].DeclaringType!);
        object?[] attackArgs = [ _local, null, null, null, null, bow, null, 0f, 0f ];
        foreach (bool learned in new[] { false, true, false })
        {
            _node = learned; _weapon = tool; Hands(tool, null);
            foreach (bool blocked in new[] { false, true })
            {
                _restricted = blocked ? tool : null;
                Assert((bool)contracts[1].Item1.Invoke(_local, [tool, false])! == !blocked, "Composed EquipItem ignored DiveIn's list for tool");
                contracts[0].Item1.Invoke(_local, [0.02f]);
                Assert(_hideResult == blocked, "Composed UpdateEquipment ignored DiveIn's list for hidden tool");
            }
            _weapon = bow; Hands(null, null); _restricted = null;
            Assert((bool)contracts[4].Item1.Invoke(attack, attackArgs)!, "PoV attack prefix still blocks permitted ranged attacks");
            _restricted = bow;
            Assert(!(bool)contracts[4].Item1.Invoke(attack, attackArgs)!, "DiveIn attack prefix allowed a restricted bow");
            _restricted = null;
        }
        other.Patch(contracts[4].Item1, prefix: HM(nameof(FalsePrefix)));
        Assert(!(bool)contracts[4].Item1.Invoke(attack, attackArgs)!, "DiveIn bypassed another mod's attack denial");
        other.UnpatchSelf();
        Assert(Bool("ValidateForAction"), "Unrelated patch/rebuild broke the contract");

        // PoV automatic redraw is suppressed; DiveIn redraw uses the all-item pair guard.
        isolate.Patch(AccessTools.Method(_player, "TakeInput"), prefix: HM(nameof(TruePrefix)));
        foreach (string n in new[] { "IsDead", "InAttack", "InDodge", "IsStaggering" })
            isolate.Patch(AccessTools.DeclaredMethod(AccessTools.Method(_player, n).DeclaringType, n), prefix: HM(nameof(FalsePrefix)));
        isolate.Patch(AccessTools.Method(AccessTools.TypeByName("Humanoid"), "ShowHandItems"), transpiler: HM(nameof(RedrawBody)));
        AccessTools.Field(_character, "m_attack").SetValue(_local, true);
        _redraws = 0; Hands(tool, null);
        contracts[2].Item1.Invoke(_local, [0.02f]);
        Assert(_redraws == 1, "Attack redraw did not use DiveIn for a tool");
        _restricted = tool;
        contracts[2].Item1.Invoke(_local, [0.02f]);
        Assert(_redraws == 1, "Restricted hidden item redrawn");
        _restricted = null; Hands(null, null);
        Assert(_reads == 0, "Composed local water actions consulted PoV's activation");
        // Removing a required PoV patch must stop takeover before the next equipment action.
        pov.Unpatch(contracts[3].Item1, contracts[3].Item2);
        Assert(!Bool("ValidateForAction") && !(bool)Field(_compat, "_ready").GetValue(null)!, "Partial active patch set not rejected");
        Assert(!Bool("ShouldRunPovWaterCombat", _local), "Failed takeover enabled PoV without its node");
        _node = true;
        Assert(Bool("ShouldRunPovWaterCombat", _local), "Failed takeover did not restore PoV's activation");
        Call("Maintain");
        foreach (var c in contracts.Skip(2))
            Assert(Harmony.GetPatchInfo(c.Item2)?.Transpilers.Any(p => p.owner == HookId) != true, "Owned compatibility hook left behind on failure");
        Assert(Harmony.GetPatchInfo(contracts[4].Item1)!.Prefixes.Any(p => p.owner == PovId), "Failure removed PoV's attack patch");
        Assert(!(bool)contracts[1].Item1.Invoke(_local, [tool, false])!, "Failed takeover did not restore PoV tool restriction");

        // Fresh initialization with repaired registrations; then a later mod removes the effective
        // DiveIn gate without removing its registration. Cached wiring flags must not conceal this.
        Call("Reset"); Installed(true); Call("Bind", water);
        Set("_contracts", contractArray);
        pov.Patch(contracts[3].Item1, postfix: new HarmonyMethod(contracts[3].Item2));
        Call("InstallHooks");
        for (int i = 0; i < 2; i++)
        {
            MethodInfo patch = Method(_equipment, names[i]);
            own.Unpatch(contracts[i].Item1, patch);
            own.Patch(contracts[i].Item1, transpiler: new HarmonyMethod(patch) { after = [PovId] });
        }
        BeginWaterChecks(plugin);
        Assert(Bool("ValidateForAction"), "Fully wired PoV patches should be checked immediately even with StartupAccelerator present");
        var drop = HM(nameof(DropTakeoverGate)); drop.after = [ModId]; drop.priority = Priority.Last;
        other.Patch(contracts[1].Item1, transpiler: drop);
        Assert(!Bool("ValidateForAction"), "Downstream removal of the effective gate went unnoticed");
        Call("Maintain");
        Assert(Harmony.GetPatchInfo(contracts[1].Item1)!.Transpilers.Any(p => p.owner == other.Id), "Cleanup removed another mod's transpiler");
        Console.WriteLine("PASS: actual modern PoV/DiveIn wrappers on managed surrogates: tools/ranged and lists independent of node, redraw, other-mod veto, rebuild, partial-patch/final-IL rejection, original node fallback, owned-hook cleanup and reinitialization (no Unity execution).");
    }

    private static MethodInfo[] Surrogates(MethodInfo[] originals)
    {
        var a = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("WaterGameFixture" + System.Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        var m = a.DefineDynamicModule("targets");
        TypeBuilder player = m.DefineType("PlayerFixture", System.Reflection.TypeAttributes.Public, _player);
        TypeBuilder attack = m.DefineType("AttackFixture", System.Reflection.TypeAttributes.Public, AccessTools.TypeByName("Attack"));
        for (int i = 0; i < originals.Length; i++)
        {
            var original = originals[i];
            TypeBuilder type = i == 4 ? attack : player;
            var args = original.GetParameters();
            var method = type.DefineMethod(original.Name, System.Reflection.MethodAttributes.Public, original.ReturnType, args.Select(p => p.ParameterType).ToArray());
            for (int j = 0; j < args.Length; j++) method.DefineParameter(j + 1, args[j].Attributes, args[j].Name);
            var il = method.GetILGenerator();
            if (i < 2)
            {
                il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Call, AccessTools.Method(_character, "IsSwimming"));
                if (i == 1) { il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ceq); }
                else il.Emit(OpCodes.Call, Method(typeof(PathOfValheimanChecks), nameof(RecordHide)));
            }
            else if (i == 4) il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
        }
        Type p = player.CreateType()!, t = attack.CreateType()!;
        return originals.Select((o, i) => (i == 4 ? t : p).GetMethod(o.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!).ToArray();
    }
}

// Only the prefix identity is simulated. The verifier controls when each real transpiler runs.
namespace StartupAccelerator
{
    internal static class StartupAccelerator
    {
        internal static class InterceptChainloader
        {
            internal static void SkipUpdates() { }
        }
    }
}
