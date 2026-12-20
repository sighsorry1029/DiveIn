using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Code = Mono.Cecil.Cil.Code;

// Read original assemblies only; never publicize, load a world or change game files.
// Run once per client/server in separate processes, so reflection cannot reuse another game's types.
if (args.Length is not (3 or 4))
    throw new ArgumentException("Usage: <merged DiveIn.dll> <original Managed directory> <BepInEx core directory> [PathOfValheiman.dll]");
string modPath = Path.GetFullPath(args[0]);
string managed = Path.GetFullPath(args[1]);
string core = Path.GetFullPath(args[2]);
string[] directories = args.Length == 4
    ? [managed, core, Path.GetDirectoryName(modPath)!, Path.GetDirectoryName(Path.GetFullPath(args[3]))!]
    : [managed, core, Path.GetDirectoryName(modPath)!];
AppDomain.CurrentDomain.AssemblyResolve += (_, request) =>
{
    var name = new AssemblyName(request.Name);
    foreach (string directory in directories)
    {
        string path = Path.Combine(directory, name.Name + ".dll");
        if (File.Exists(path)) return Assembly.LoadFrom(path);
    }
    return null;
};

var resolver = new DefaultAssemblyResolver();
foreach (string directory in directories) resolver.AddSearchDirectory(directory);
using var module = ModuleDefinition.ReadModule(modPath, new ReaderParameters { AssemblyResolver = resolver });
string[] retiredGameLibraries = ["System.Memory", "System.IO.Hashing", "System.Runtime.CompilerServices.Unsafe"];
if (module.AssemblyReferences.Any(reference => retiredGameLibraries.Contains(reference.Name)))
    throw new Exception("Final mod still requires a library removed from Valheim 1.0.30 Managed.");
Console.WriteLine("PASS: final merged DLL does not reference the three libraries removed from 1.0.30 Managed.");
var gameAssemblies = new HashSet<string> { "assembly_valheim", "assembly_utils", "assembly_guiutils" };
int referenceCount = 0;
foreach (var type in module.GetTypes())
foreach (var method in type.Methods.Where(m => m.HasBody))
foreach (var instruction in method.Body.Instructions)
{
    if (instruction.Operand is not MemberReference member ||
        !gameAssemblies.Contains(member.DeclaringType?.Scope.Name ?? "")) continue;
    switch (member)
    {
        case FieldReference field:
            var fieldDefinition = field.Resolve() ?? throw new Exception("Unresolved field: " + field.FullName);
            if (!fieldDefinition.IsPublic) throw new Exception("Direct non-public field access: " + field.FullName);
            if (fieldDefinition.IsLiteral) throw new Exception("Literal accessed as field: " + field.FullName);
            break;
        case MethodReference call:
            var definition = call.Resolve() ?? throw new Exception("Unresolved method: " + call.FullName);
            if (!definition.IsPublic) throw new Exception("Direct non-public method access: " + call.FullName);
            break;
        default: continue;
    }
    referenceCount++;
}
Console.WriteLine($"PASS: {referenceCount} game member operands resolve against original DLLs, with no direct non-public/literal access.");

Assembly mod = Assembly.LoadFrom(modPath);
Type access = mod.GetType("ServerSyncModTemplate.GameAccess", true)!;
RuntimeHelpers.RunClassConstructor(access.TypeHandle);
var accessors = access.GetFields(BindingFlags.Static | BindingFlags.NonPublic);
foreach (var field in accessors)
    if (field.GetValue(null) is not Delegate) throw new Exception("Accessor not initialized: " + field.Name);
Console.WriteLine($"PASS: {accessors.Length} cached Harmony accessors initialized against original DLLs (.NET 9 / HarmonyX 2.16 test host, not Unity).");

int patches = 0;
var targets = new Dictionary<string, MethodBase>();
foreach (var type in mod.GetTypes().Where(t => t.Namespace is "ServerSyncModTemplate" or "ServerSync"))
foreach (var patch in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
{
    if (patch.Name is not ("Prefix" or "Postfix" or "Transpiler" or "Finalizer")
        && !patch.IsDefined(typeof(HarmonyPrefix)) && !patch.IsDefined(typeof(HarmonyPostfix))
        && !patch.IsDefined(typeof(HarmonyTranspiler)) && !patch.IsDefined(typeof(HarmonyFinalizer))) continue;
    var attributes = type.GetCustomAttributes<HarmonyPatch>().Concat(patch.GetCustomAttributes<HarmonyPatch>()).ToArray();
    var declaringType = attributes.Select(a => a.info.declaringType).LastOrDefault(t => t != null);
    string? methodName = attributes.Select(a => a.info.methodName).LastOrDefault(n => n != null);
    if (declaringType == null || methodName == null) continue;
    var parameters = attributes.Select(a => a.info.argumentTypes).LastOrDefault(p => p != null);
    MethodInfo original = AccessTools.DeclaredMethod(declaringType, methodName, parameters)
                          ?? throw new Exception($"Missing patch target: {declaringType.FullName}.{methodName}");
    foreach (var parameter in patch.GetParameters())
    {
        if (patch.IsDefined(typeof(HarmonyTranspiler))) continue;
        if (parameter.Name == "__instance")
        {
            if (!parameter.ParameterType.IsAssignableFrom(declaringType)) throw new Exception("Invalid __instance: " + patch);
            continue;
        }
        if (parameter.Name == "__result")
        {
            Type resultType = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
            if (resultType != original.ReturnType) throw new Exception("Invalid __result: " + patch);
            continue;
        }
        if (parameter.Name!.StartsWith("___"))
        {
            var injectedField = AccessTools.Field(declaringType, parameter.Name.Substring(3))
                                ?? throw new Exception("Missing injected field: " + parameter.Name);
            Type valueType = parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType;
            if (valueType != injectedField.FieldType) throw new Exception("Invalid injected field type: " + parameter.Name);
            continue;
        }
        if (parameter.Name.StartsWith("__")) continue;
        var gameParameter = original.GetParameters().SingleOrDefault(p => p.Name == parameter.Name)
                            ?? throw new Exception($"Missing injected parameter {parameter.Name} on {original}");
        Type PatchType(Type t) => t.IsByRef ? t.GetElementType()! : t;
        if (PatchType(parameter.ParameterType) != PatchType(gameParameter.ParameterType))
            throw new Exception("Injected parameter type mismatch: " + parameter.Name);
    }
    targets[declaringType.Name + "." + methodName] = original;
    patches++;
}
Console.WriteLine($"PASS: {patches} patch methods target {targets.Count} original methods; named parameter injection matches.");

Type equipment = mod.GetType("ServerSyncModTemplate.WaterEquipmentPatches", true)!;
MethodInfo matcher = equipment.GetMethod("TryFindSwimmingRestrictionInsertionPoint", BindingFlags.NonPublic | BindingFlags.Static)!;
foreach (string name in new[] { "Humanoid.UpdateEquipment", "Humanoid.EquipItem" })
{
    List<CodeInstruction> instructions = PatchProcessor.GetOriginalInstructions(targets[name]);
    object?[] arguments = [instructions, name, null, null];
    if (!(bool)matcher.Invoke(null, arguments)!) throw new Exception("Swimming restriction pattern mismatch: " + name);
    var cursor = (CodeMatcher)arguments[2]!;
    if (cursor.Pos < 6) throw new Exception("Bad insertion position");
    Console.WriteLine($"PASS: {name} swimming/ground branches share a target; insertion index {cursor.Pos}.");
}
CheckSwimHud(mod);
KeyHintsCallerChecks.Run(mod, module, targets);
WaterEquipmentChecks.Run(mod, equipment);
CheckWaterSurfaceScope(module);
CheckUnderwaterOptics(mod);
PathOfValheimanChecks.Run(mod, module, args.Length == 4 ? Path.GetFullPath(args[3]) : null);
Console.WriteLine("Compatibility checks passed. Gameplay, Unity callbacks, rendering and multiplayer remain in-game checks.");

static void CheckUnderwaterOptics(Assembly mod)
{
    var camera = mod.GetType("ServerSyncModTemplate.UnderwaterCameraPatches", true);
    var submerged = AccessTools.Method(camera, "ShouldRenderUnderwater").CreateDelegate<Func<float, bool, bool, bool>>();
    if (submerged(0, true, true) || submerged(-0.01f, false, true) ||
        submerged(0.03f, false, false) || !submerged(0.03f, false, true) ||
        !submerged(0.01f, true, false) || !submerged(0.06f, false, false))
        throw new Exception("Unexpected waterline entry, retention or exit");
    Console.WriteLine("PASS: waterline entry band only with dry eyes; immediate underwater coverage and exit.");
    var state = mod.GetType("ServerSyncModTemplate.UnderwaterVisualState", true);
    var optics = AccessTools.Method(state, "EvaluateOptics")
        .CreateDelegate<Func<float, float, float, (float Brightness, float Density)>>();
    var column = AccessTools.Method(state, "DirectionalLight")
        .CreateDelegate<Func<float, float, float, (float Up, float Down)>>();
    var last = optics(0, 0.5f, 0.5f);
    if (last.Brightness != 1 || last.Density is < 0.04f or > 0.05f)
        throw new Exception("Shallow water visibility outside the design range");
    for (int depth = 1; depth <= 150; depth++)
    {
        var normal = optics(depth, 0.5f, 0.5f);
        if (!(normal.Brightness < last.Brightness && normal.Density > last.Density) ||
            optics(depth, 0, 0.5f) != (1f, normal.Density) || optics(depth, 0.5f, 0) != (normal.Brightness, 0f))
            throw new Exception($"Non-progressive or coupled underwater settings at {depth} m");
        last = normal;
        var previous = optics(depth, 0, 0);
        for (int step = 1; step <= 100; step++)
        {
            var current = optics(depth, step / 100f, step / 100f);
            if (!(current.Brightness >= 0.15f && current.Brightness < previous.Brightness &&
                  current.Density > previous.Density && current.Density < 0.38f))
                throw new Exception($"Saturated underwater slider at {depth} m, {step}%");
            previous = current;
        }
    }
    if (last.Brightness is < 0.26f or > 0.30f || last.Density is < 0.13f or > 0.15f)
        throw new Exception("Deep ocean outside the design range");
    float dayUp = 0, dayDown = 0;
    for (int depth = 0; depth <= 150; depth++)
    {
        float light = optics(depth, 0.5f, 0.5f).Brightness;
        var day = column(light, 0.5f, 1f);
        var night = column(light, 0.5f, 0f);
        if (column(light, 0, 1) != (0, 0) || column(1, 0.5f, 1) != (0, 0) ||
            day.Up is < 0 or > 0.21f || day.Down < dayDown || day.Down > 0.21f ||
            (depth < 55 && day.Up < dayUp) || (depth > 55 && day.Up > dayUp) ||
            night.Up != day.Up * 0.25f || night.Down != day.Down * 0.25f)
            throw new Exception($"Unexpected directional contrast at {depth} m");
        (dayUp, dayDown) = day;
    }
    Console.WriteLine("PASS: vertical contrast follows optical depth, peaks near 55 m overhead, weaker at night, neutral at zero settings.");
    Console.WriteLine("PASS: underwater visibility, independent controls and slider response through 150 m.");
}

// Check retirement and retained call wiring only; this does not execute Unity material operations.
static void CheckWaterSurfaceScope(ModuleDefinition module)
{
    if (module.GetType("ServerSyncModTemplate.WaterColorSeamPatch") != null)
        throw new Exception("Retired water color seam patch is still present.");
    var instructions = module.GetTypes().Where(t => t.FullName.StartsWith("ServerSyncModTemplate.", StringComparison.Ordinal))
        .SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).ToArray();
    if (instructions.Any(i => i.OpCode.Code == Code.Ldstr && Equals(i.Operand, "_MainTex_ST")))
        throw new Exception("DiveIn still references the retired water UV uniform.");

    var bundle = module.Resources.OfType<EmbeddedResource>().Single(r => r.Name == "DiveIn.Underwater").GetResourceData();
    if (!bundle.AsSpan().StartsWith("UnityFS"u8) ||
        !bundle.SequenceEqual(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "divein_underwater"))))
        throw new Exception("Embedded underwater bundle missing or different from the built asset.");

    void RequireCalls(string type, string method, params string[] expected)
    {
        var entry = module.GetType("ServerSyncModTemplate." + type).Methods.Single(m => m.Name == method);
        var calls = entry.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
            .Select(c => c.DeclaringType.Name + "." + c.Name).ToArray();
        foreach (string call in expected)
            if (!calls.Contains(call)) throw new Exception($"{type}.{method} no longer calls {call}");
    }
    RequireCalls("UnderwaterCameraPatches", "GameCameraUpdateCameraPostfix",
        "UnderwaterCameraPatches.GuardSurfaceCamera", "UnderwaterCameraPatches.ShouldRenderUnderwater",
        "UnderwaterCameraPatches.ClampSubmergedCameraBelowSurface", "UnderwaterVisualState.ApplyFogOverride", "UnderwaterSurfaceRenderer.Apply");
    RequireCalls("UnderwaterCameraPatches", "GuardSurfaceCamera",
        "UnderwaterSurfaceRenderer.TryGetDisplayWave", "UnderwaterCameraPatches.MinimumClearance",
        "Physics.CheckSphere", "Physics.SphereCast");
    RequireCalls("UnderwaterCameraPatches", "MinimumClearance", "Camera.ViewportToWorldPoint",
        "WaterVolume.CalcWave", "UnderwaterCameraPatches.GridWave");
    RequireCalls("UnderwaterCameraPatches", "GridWave", "WaterVolume.CalcWave");
    RequireCalls("UnderwaterVisualState", "SetSurfaceZone", "Renderer.set_localBounds", "Renderer.ResetLocalBounds",
        "UnderwaterVisualState.TryAlignGrid", "MeshFilter.set_sharedMesh");
    RequireCalls("UnderwaterVisualState", "TryAlignGrid", "Object.Instantiate", "Mesh.set_vertices");
    if (module.GetType("ServerSyncModTemplate.UnderwaterVisualState").Methods.Where(m => m.HasBody)
        .SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference { Name: "set_localScale" }))
        throw new Exception("Changing the water tile scale also changes its colliders");
    RequireCalls("UnderwaterCameraPatches", "ClampSubmergedCameraBelowSurface", "UnderwaterCameraPatches.SampleDepth");
    RequireCalls("UnderwaterCameraPatches", "SampleDepth", "Floating.GetWaterLevel");
    RequireCalls("UnderwaterCameraPatches", "GameCameraOnDestroyPrefix", "UnderwaterVisualState.Release");
    RequireCalls("UnderwaterSurfaceRenderer", "Apply", "Camera.AddCommandBuffer", "LegacyWaterSurface.Apply");
    RequireCalls("UnderwaterSurfaceRenderer", "TryGetDisplayWave",
        "WaterVolume.Depth", "WaterVolume.CalcWave", "WorldGenerator.DeepNorthWaveFade",
        "Renderer.get_sharedMaterial", "Material.GetFloat");
    RequireCalls("UnderwaterSurfaceRenderer", "UpdateLighting",
        "UnderwaterSurfaceRenderer.TryGetDisplayWave", "EnvMan.GetWindDir", "EnvMan.IsDaylight",
        "Camera.get_actualRenderingPath", "UnderwaterSurfaceRenderer.UpdateParticles",
        "UnderwaterVisualState.DirectionalLight", "UnderwaterSurfaceRenderer.UpdateAeration");
    RequireCalls("UnderwaterSurfaceRenderer", "UpdateAeration", "WaterVolume.CalcWave", "Material.SetVectorArray");
    RequireCalls("UnderwaterSurfaceRenderer", "UpdateParticles", "PlayerDiveController.IsHeadUnderwater",
        "PlayerDiveController.HasSwimInput", "PlayerDiveController.IsFastSwimEnabled",
        "PlayerDiveController.IsMovementSuppressedForCombat", "Character.GetVelocity",
        "Character.GetHeadPoint", "Material.SetVectorArray", "UnderwaterSurfaceRenderer.TryGetSeabed");
    RequireCalls("UnderwaterSurfaceRenderer", "TryGetSeabed", "Physics.Raycast",
        "Heightmap.GetGroundMaterial", "Heightmap.GetPaintMask");
    RequireCalls("UnderwaterSurfaceRenderer", "Load",
        "AssetBundle.LoadFromMemory", "CommandBuffer.DrawProcedural", "CommandBuffer.DrawMesh");
    var draws = module.GetType("ServerSyncModTemplate.UnderwaterSurfaceRenderer")
        .Methods.Single(m => m.Name == "Load").Body.Instructions
        .Select(i => i.Operand).OfType<MethodReference>()
        .Where(m => m.DeclaringType.Name == "CommandBuffer" && m.Name.StartsWith("Draw", StringComparison.Ordinal))
        .Select(m => m.Name);
    if (!draws.SequenceEqual(new[] { "DrawProcedural", "DrawMesh", "DrawProcedural" }))
        throw new Exception("Expected absorption, surface and a shared shaft/particle draw in that order.");
    RequireCalls("UnderwaterSurfaceRenderer", "Detach", "Camera.RemoveCommandBuffer");
    RequireCalls("UnderwaterSurfaceRenderer", "ResetAll", "UnderwaterSurfaceRenderer.Detach",
        "UnderwaterSurfaceRenderer.ClearParticles", "LegacyWaterSurface.ResetAll");
    RequireCalls("UnderwaterSurfaceRenderer", "Release", "CommandBuffer.Release", "AssetBundle.Unload");
    Console.WriteLine($"PASS: embedded underwater bundle ({bundle.Length} bytes), three ordered draws, camera, caustics, bubbles, wake, seabed, fallback and cleanup calls.");
}

// Exercise the production row policy and config migration without constructing Unity objects.
static void CheckSwimHud(Assembly mod)
{
    Type plugin = mod.GetType("ServerSyncModTemplate.ServerSyncModTemplatePlugin", true)!;
    Type modeType = plugin.GetNestedType("SwimHudMode")!;
    Type hud = mod.GetType("ServerSyncModTemplate.FastSwimHud", true)!;
    MethodInfo getRows = hud.GetMethod("GetRows", BindingFlags.NonPublic | BindingFlags.Static)!;
    foreach (string mode in new[] { "Full", "FastSwimOnly", "Off" })
    foreach (bool canFastSwim in new[] { false, true })
    {
        var rows = ((bool Controls, bool Status))getRows.Invoke(null, [Enum.Parse(modeType, mode), canFastSwim])!;
        if (rows.Controls != (mode == "Full") || rows.Status != (mode != "Off" && canFastSwim))
            throw new Exception($"HUD row policy mismatch: {mode}, canFastSwim={canFastSwim}");
    }
    Console.WriteLine("PASS: all 6 HUD mode/availability combinations (Full retains controls when Fast Swim is unavailable).");

    MethodInfo migrate = plugin.GetMethod("TakePersistedSwimHudMode", BindingFlags.NonPublic | BindingFlags.Static)!;
    MethodInfo bind = typeof(ConfigFile).GetMethods().Single(m => m.Name == "Bind" && m.IsGenericMethod
        && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ConfigDefinition))
        .MakeGenericMethod(modeType);
    var definition = new ConfigDefinition("2 - Player Diving", "Swim HUD Mode");
    object full = Enum.Parse(modeType, "Full");
    (string Body, string? Serialized, string Expected)[] cases =
    [
        ("", null, "Full"),
        ("Show Fast Swim HUD = On", "Full", "Full"),
        ("Show Fast Swim HUD = Off", "Off", "Off"),
        ("Show Fast Swim HUD = 0", "Off", "Off"),
        ("Show Fast Swim HUD = invalid", null, "Full"),
        ("Show Fast Swim HUD = Off\nSwim HUD Mode = Full", "Full", "Full"),
        ("Show Fast Swim HUD = On\nSwim HUD Mode = Off", "Off", "Off"),
        ("Show Fast Swim HUD = Off\nSwim HUD Mode = FastSwimOnly", "FastSwimOnly", "FastSwimOnly"),
        ("Show Fast Swim HUD = Off\nSwim HUD Mode = ", "", "Full"),
        ("Show Fast Swim HUD = Off\nSwim HUD Mode = invalid", "invalid", "Full")
    ];
    string tempDirectory = Path.Combine(Path.GetTempPath(), "DiveIn-HudChecks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempDirectory);
    try
    {
        foreach (var test in cases)
        foreach (bool saveOnSet in new[] { false, true })
        {
            string configPath = Path.Combine(tempDirectory, "test.cfg");
            try
            {
                string original = "[2 - Player Diving]\n" + test.Body + "\nUnrelated = keep\n";
                File.WriteAllText(configPath, original);
                var config = new ConfigFile(configPath, false) { SaveOnConfigSet = saveOnSet };
                string? serialized = (string?)migrate.Invoke(null, [config]);
                if (serialized != test.Serialized || config.SaveOnConfigSet != saveOnSet
                    || config.Count != 0 || File.ReadAllText(configPath) != original)
                    throw new Exception("HUD migration altered live file, lost flag restoration or read wrong value: " + test.Body);

                var entry = (ConfigEntryBase)bind.Invoke(config, [definition, full, null])!;
                if (serialized != null) entry.SetSerializedValue(serialized);
                if (entry.BoxedValue.ToString() != test.Expected || entry.DefaultValue.ToString() != "Full")
                    throw new Exception("HUD enum value/default mismatch: " + test.Body);
                config.Save();
                string saved = File.ReadAllText(configPath);
                if (saved.Contains("Show Fast Swim HUD") || !saved.Contains("Unrelated = keep"))
                    throw new Exception("HUD migration retained the retired key or lost unrelated settings.");
                var reloaded = new ConfigFile(configPath, false);
                if ((string?)migrate.Invoke(null, [reloaded]) != test.Expected)
                    throw new Exception("HUD migration was not stable after save/reload.");
            }
            finally
            {
                File.Delete(configPath);
            }
        }
    }
    finally
    {
        Directory.Delete(tempDirectory);
    }
    Console.WriteLine("PASS: 20 persisted HUD config cases: migration, new-key precedence, default, retired-key removal, unrelated values, no premature save and reload.");
}

// The caller seam leaves unrelated UpdateHints transpilers outside DiveIn install/cleanup.
// Only the contract check reads game IL; the detour experiment uses managed surrogate bodies.
internal static class KeyHintsCallerChecks
{
    private static bool _poison;
    private static int _transpilerRuns, _hintCalls, _postfixCalls;

    internal static void Run(Assembly mod, ModuleDefinition module, IReadOnlyDictionary<string, MethodBase> targets)
    {
        Type hints = mod.GetType("ServerSyncModTemplate.PlayerDiveKeyHints", true)!;
        MethodInfo postfix = AccessTools.DeclaredMethod(hints, "KeyHintsUpdatePostfix")
            ?? throw new Exception("Missing KeyHints caller postfix.");
        var target = postfix.GetCustomAttributes<HarmonyPatch>().SingleOrDefault();
        if (!postfix.IsDefined(typeof(HarmonyPostfix)) || target?.info.declaringType?.Name != "KeyHints"
            || target.info.methodName != "Update" || targets.ContainsKey("KeyHints.UpdateHints")
            || !targets.TryGetValue("KeyHints.Update", out MethodBase? update))
            throw new Exception("DiveIn must patch KeyHints.Update without rebuilding UpdateHints.");
        List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(update);
        var meaningful = code.Where(i => i.opcode != System.Reflection.Emit.OpCodes.Nop).ToList();
        MethodInfo updateHints = AccessTools.DeclaredMethod(update.DeclaringType, "UpdateHints")
            ?? throw new Exception("Missing original KeyHints.UpdateHints.");
        if (code.Count(i => i.Calls(updateHints)) != 1 || meaningful.Count < 2
            || !meaningful[0].IsLdarg(0) || !meaningful[1].Calls(updateHints))
            throw new Exception("KeyHints.Update no longer begins with one UpdateHints call.");
        var compiledPostfix = module.GetType(hints.FullName).Methods.Single(m => m.Name == postfix.Name);
        if (compiledPostfix.Body.Instructions.Count(i => i.Operand is MethodReference m
                && m.DeclaringType.FullName == hints.FullName && m.Name == "UpdateDiveHints") != 1)
            throw new Exception("Caller postfix no longer updates DiveIn hints exactly once.");

        var foreign = new Harmony("DiveIn.Verification.HintPoison");
        var own = new Harmony("DiveIn.Verification.HintCaller");
        var probe = new Harmony("DiveIn.Verification.HintRebuildProbe");
        MethodInfo leaf = AccessTools.DeclaredMethod(typeof(KeyHintsCallerChecks), nameof(HintsBody));
        MethodInfo caller = AccessTools.DeclaredMethod(typeof(KeyHintsCallerChecks), nameof(UpdateBody));
        _poison = false;
        _transpilerRuns = _hintCalls = _postfixCalls = 0;
        try
        {
            foreign.Patch(leaf, transpiler: new HarmonyMethod(typeof(KeyHintsCallerChecks), nameof(PoisonTranspiler)));
            int initialRuns = _transpilerRuns;
            if (initialRuns == 0) throw new Exception("Poison fixture was not installed.");
            _poison = true;
            own.Patch(caller, postfix: new HarmonyMethod(typeof(KeyHintsCallerChecks), nameof(CallerPostfix)));
            caller.Invoke(null, null);
            if (_transpilerRuns != initialRuns || _hintCalls != 1 || _postfixCalls != 1)
                throw new Exception("Caller patch rebuilt hints or lost post-update ordering.");
            own.UnpatchSelf();
            caller.Invoke(null, null);
            if (_transpilerRuns != initialRuns || _hintCalls != 2 || _postfixCalls != 1)
                throw new Exception("Caller cleanup rebuilt hints or retained its postfix.");
            if (Harmony.GetPatchInfo(leaf)?.Transpilers.Count(p => p.owner == foreign.Id) != 1)
                throw new Exception("Caller cleanup removed the unrelated hint patch.");

            // Positive failure control: touching the leaf really does rerun the poison.
            bool threw = false;
            try { probe.Patch(leaf, prefix: new HarmonyMethod(typeof(KeyHintsCallerChecks), nameof(NoOpPrefix))); }
            catch (Exception ex) when (ex.ToString().Contains("intentional hint transpiler failure", StringComparison.Ordinal))
            { threw = true; }
            if (!threw || _transpilerRuns <= initialRuns)
                throw new Exception("Poison fixture did not reject a direct hint rebuild.");
        }
        finally
        {
            _poison = false;
            probe.UnpatchSelf();
            own.UnpatchSelf();
            foreign.UnpatchSelf();
        }
        Console.WriteLine("PASS: KeyHints.Update caller ordering and DiveIn-only install/cleanup leave a poisoned UpdateHints transpiler untouched (managed surrogates; no Unity execution).");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UpdateBody() => HintsBody();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void HintsBody() => _hintCalls++;
    private static void CallerPostfix()
    {
        if (_hintCalls != _postfixCalls + 1) throw new Exception("Postfix ran before hints.");
        _postfixCalls++;
    }
    private static void NoOpPrefix() { }
    private static IEnumerable<CodeInstruction> PoisonTranspiler(IEnumerable<CodeInstruction> code)
    {
        _transpilerRuns++;
        if (_poison) throw new InvalidOperationException("intentional hint transpiler failure");
        return code;
    }
}

// Supply real BepInEx entries without initializing the plugin/ServerSync in a non-Unity process.
internal static class WaterEquipmentChecks
{
    private static readonly Dictionary<string, ConfigEntryBase> Entries = new();
    private static readonly Dictionary<object, string> Prefabs = new(ReferenceEqualityComparer.Instance);
    private static int _nameReads;

    internal static void Run(Assembly mod, Type equipment)
    {
        const string section = "2 - Player Diving";
        const string oldList = "BowFineWood,SwordIron";
        string path = Path.Combine(Path.GetTempPath(), $"DiveIn-EquipmentChecks-{Guid.NewGuid():N}.cfg");
        var isolation = new Harmony("DiveIn.Verification.EquipmentLists");
        try
        {
            File.WriteAllText(path, $"[{section}]\nWater Equipment Blacklist = {oldList}\n");
            var cfg = new ConfigFile(path, false) { SaveOnConfigSet = false };
            var modeType = mod.GetType("ServerSyncModTemplate.ServerSyncModTemplatePlugin+WaterEquipmentMode", true)!;
            var bind = typeof(ConfigFile).GetMethods().Single(m => m.Name == "Bind" && m.IsGenericMethod
                && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(ConfigDefinition));
            var mode = (ConfigEntryBase)bind.MakeGenericMethod(modeType).Invoke(cfg,
                [new ConfigDefinition(section, "Water Equipment Mode"), Enum.Parse(modeType, "Blacklist"), null])!;
            var blacklist = cfg.Bind(section, "Water Equipment Blacklist", "");
            var whitelist = cfg.Bind(section, "Water Equipment Whitelist", "");
            Entries["_waterEquipmentMode"] = mode;
            Entries["_waterEquipmentBlacklist"] = blacklist;
            Entries["_waterEquipmentWhitelist"] = whitelist;

            var restrict = AccessTools.DeclaredMethod(equipment, "IsWaterRestrictedItem");
            isolation.Patch(AccessTools.DeclaredMethod(equipment, "GetEquipmentPrefabName"),
                prefix: new HarmonyMethod(typeof(WaterEquipmentChecks), nameof(ReadPrefab)));
            isolation.Patch(restrict, transpiler: new HarmonyMethod(typeof(WaterEquipmentChecks), nameof(IsolateConfigReads)));
            Type itemType = restrict.GetParameters()[0].ParameterType;
            object bow = RuntimeHelpers.GetUninitializedObject(itemType);
            object hoe = RuntimeHelpers.GetUninitializedObject(itemType);
            object unknown = RuntimeHelpers.GetUninitializedObject(itemType);
            Prefabs.Add(bow, "BowFineWood");
            Prefabs.Add(hoe, "Hoe");
            int cases = 0;
            void Check(object? item, bool restricted)
            {
                if (!Equals(restrict.Invoke(null, [item]), restricted))
                    throw new Exception($"Water equipment case {cases + 1} failed: {mode.BoxedValue}, " +
                        $"{(item == null ? "<empty slot>" : Prefabs.GetValueOrDefault(item, "<unknown prefab>"))}, expected restricted={restricted}.");
                cases++;
            }

            Check(bow, true); Check(hoe, false); Check(unknown, false); Check(null, false);
            whitelist.Value = " hOe ; Hammer,\tBowFineWood\r\nHoe ";
            Check(hoe, false);                       // Editing inactive whitelist has no effect.
            mode.SetSerializedValue("Whitelist");
            Check(hoe, false); Check(bow, false);    // Case-insensitive, overlap allowed in this mode.
            Check(unknown, true); Check(null, false);
            whitelist.Value = "";
            _nameReads = 0;
            Check(bow, true); Check(unknown, true); Check(null, false);
            if (_nameReads != 0) throw new Exception("Empty whitelist should not need a Unity prefab lookup.");
            whitelist.Value = oldList;               // Identical raw text, opposite policy on switch.
            Check(bow, false); Check(hoe, true);
            mode.SetSerializedValue("Blacklist");
            Check(bow, true); Check(hoe, false);
            blacklist.Value = "";
            _nameReads = 0;
            Check(bow, false); Check(unknown, false); Check(null, false);
            if (_nameReads != 0) throw new Exception("Empty blacklist should not need a Unity prefab lookup.");
            blacklist.Value = oldList;
            whitelist.Value = "Hoe";
            mode.SetSerializedValue("Whitelist");
            cfg.Save();
            mode.SetSerializedValue("Blacklist"); blacklist.Value = ""; whitelist.Value = "";
            cfg.Reload();
            if (!Equals(mode.BoxedValue.ToString(), "Whitelist") || blacklist.Value != oldList || whitelist.Value != "Hoe")
                throw new Exception("Selected equipment mode or independent lists lost on save/reload.");
            Check(bow, true); Check(hoe, false);
            Console.WriteLine($"PASS: {cases} water equipment policy cases using a legacy BepInEx config, live mode/list changes, null/unknown items, empty-list fast paths, and save/reload (Unity prefab lookup isolated).");
        }
        finally
        {
            isolation.UnpatchSelf();
            Entries.Clear();
            Prefabs.Clear();
            File.Delete(path);
        }
    }

    private static IEnumerable<CodeInstruction> IsolateConfigReads(IEnumerable<CodeInstruction> code)
    {
        foreach (var instruction in code)
        {
            if (instruction.opcode == System.Reflection.Emit.OpCodes.Ldsfld
                && instruction.operand is FieldInfo field && Entries.ContainsKey(field.Name))
            {
                instruction.opcode = System.Reflection.Emit.OpCodes.Ldstr;
                instruction.operand = field.Name;
                yield return instruction;
                yield return CodeInstruction.Call(typeof(WaterEquipmentChecks), nameof(ReadEntry));
                yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Castclass, field.FieldType);
            }
            else yield return instruction;
        }
    }

    private static ConfigEntryBase ReadEntry(string field) => Entries[field];
    private static bool ReadPrefab(object __0, ref string? __result)
    {
        _nameReads++;
        __result = Prefabs.GetValueOrDefault(__0);
        return false;
    }
}
