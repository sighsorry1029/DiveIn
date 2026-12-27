using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using ServerSync;

namespace ServerSyncModTemplate;

[BepInPlugin(ModGUID, ModName, ModVersion)]
[BepInDependency(PathOfValheimanCompat.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInDependency(ImpactfulSkillsCompat.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
[BepInIncompatibility("Searica.Valheim.UnderTheSea")]
[BepInIncompatibility("blacks7ar.VikingsDoSwim")]
[BepInIncompatibility("blacks7ar.WieldEquipmentWhileSwimming")]
public partial class ServerSyncModTemplatePlugin : BaseUnityPlugin
{
    internal const string ModName = "DiveIn";
    internal const string ModVersion = "1.3.4";
    internal const string Author = "sighsorry";
    private const string ModGUID = $"{Author}.{ModName}";

    private static readonly string ConfigFileName = $"{ModGUID}.cfg";
    private static readonly string ConfigFileFullPath = Paths.ConfigPath + Path.DirectorySeparatorChar + ConfigFileName;
    private readonly Harmony _harmony = new(ModGUID);
    public static readonly ManualLogSource ServerSyncModTemplateLogger = BepInEx.Logging.Logger.CreateLogSource(ModName);
    private static readonly ConfigSync ConfigSync = new(ModGUID)
    {
        DisplayName = ModName,
        CurrentVersion = ModVersion,
        MinimumRequiredVersion = ModVersion,
        ModRequired = true
    };

    private FileSystemWatcher _watcher = null!;
    private readonly object _reloadLock = new();
    private string? _lastConfigFileText;
    private bool _isShuttingDown;
    private bool _waterChecksPending;
    private float _nextPovContractCheck;

    public enum Toggle
    {
        On = 1,
        Off = 0
    }

    public void Awake()
    {
        _isShuttingDown = false;
        bool saveOnSet = Config.SaveOnConfigSet;
        Config.SaveOnConfigSet = false;
        try
        {
            _serverConfigLocked = config("1 - General", "Lock Configuration", Toggle.On, "If on, the configuration is locked and can be changed by server admins only.");
            _ = ConfigSync.AddLockingConfigEntry(_serverConfigLocked);

            InitializePlayerDiveConfig();
            InitializeMonsterDiveYaml();

            PathOfValheimanCompat.Initialize();
            ImpactfulSkillsCompat.Initialize();
            _harmony.PatchAll(Assembly.GetExecutingAssembly());
            CheckWaterPatches();
            DiveLocalization.Register();
            SetupConfigWatcher();
            SetupMonsterDiveYamlWatcher();

            Config.Save();
            _lastConfigFileText = ReadFileTextIfExists(ConfigFileFullPath);
        }
        catch
        {
            Cleanup(saveConfig: false);
            throw;
        }
        finally
        {
            Config.SaveOnConfigSet = saveOnSet;
        }
    }

    private void CheckWaterPatches()
    {
        // StartupAccelerator can publish Harmony registrations before running the transpilers.
        // Leave both integrations inactive until their normal checks succeed.
        _waterChecksPending = (ImpactfulSkillsCompat.AwaitingTranspilers || PathOfValheimanCompat.AwaitingTranspilers)
            && StartupAcceleratorDelaysPatches();
        if (!_waterChecksPending) CompleteWaterChecks();
    }

    private static bool StartupAcceleratorDelaysPatches()
    {
        try
        {
            MethodInfo? update = typeof(Harmony).Assembly.GetType("HarmonyLib.PatchFunctions")?
                .GetMethod("UpdateWrapper", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
            return update != null && Harmony.GetPatchInfo(update)?.Prefixes.Any(p =>
                p.owner == "org.bepinex.patchers.startupaccelerator.delayed_patcher" &&
                p.PatchMethod.DeclaringType?.FullName == "StartupAccelerator.StartupAccelerator+InterceptChainloader" &&
                p.PatchMethod.Name == "SkipUpdates") == true;
        }
        catch (Exception ex)
        {
            ServerSyncModTemplateLogger.LogWarning("Cannot identify delayed Harmony patching. Checking water hooks immediately. " + ex.Message);
            return false;
        }
    }

    private static void CompleteWaterChecks()
    {
        ImpactfulSkillsCompat.CompleteInitialization();
        PathOfValheimanCompat.CompleteInitialization();
        PathOfValheimanCompat.Maintain();
    }

    private void Start()
    {
        if (!_waterChecksPending) return;
        _waterChecksPending = false;
        CompleteWaterChecks();
    }

    private void OnDestroy()
    {
        Cleanup(saveConfig: true);
    }

    private void Update()
    {
        if (_isShuttingDown || !PathOfValheimanCompat.Installed || UnityEngine.Time.unscaledTime < _nextPovContractCheck) return;
        _nextPovContractCheck = UnityEngine.Time.unscaledTime + 1f;
        TryCleanup(PathOfValheimanCompat.Maintain, "Path of Valheiman contract/cleanup");
        if (PathOfValheimanCompat.WaterCombatStatusChange(Game.instance != null && Player.m_localPlayer != null) is { } status)
            ServerSyncModTemplateLogger.LogInfo(status);
    }

    private void Cleanup(bool saveConfig)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        _waterChecksPending = false;
        TryCleanup(PathOfValheimanCompat.Reset, "Path of Valheiman integration");
        TryCleanup(_harmony.UnpatchSelf, "Harmony patches");
        TryCleanup(ImpactfulSkillsCompat.Reset, "ImpactfulSkills integration");
        TryCleanup(
            () =>
            {
                PlayerDiveController? localDiver = PlayerDiveController.LocalInstance;
                if (localDiver == null)
                {
                    return;
                }

                localDiver.DisableUnderwaterMovement();
                UnityEngine.Object.Destroy(localDiver);
            },
            "player dive state");
        TryCleanup(PlayerDiveKeyHints.DestroyHints, "player key hints");
        TryCleanup(FastSwimHud.Clear, "fast swim HUD");
        TryCleanup(UnderwaterVisualState.Release, "underwater visuals");
        TryCleanup(
            () =>
            {
                int restoredMonsterCount = RestoreAllTrackedMonsterDiveFlags();
                if (restoredMonsterCount > 0)
                {
                    ServerSyncModTemplateLogger.LogInfo($"Restored original dive flags for {restoredMonsterCount} monster instances.");
                }
            },
            "monster dive flags");
        TryCleanup(ClearSteeringMemory, "monster steering memory");
        TryCleanup(DisposeMonsterDiveYamlWatcher, "monster YAML watcher");
        TryCleanup(DisposeConfigWatcher, "configuration watcher");
        if (saveConfig)
        {
            TryCleanup(() => SaveWithRespectToConfigSet(), "configuration save");
        }
    }

    private static void TryCleanup(Action cleanup, string description)
    {
        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            ServerSyncModTemplateLogger.LogError($"Failed to clean up {description}: {ex.Message}");
        }
    }

    private void SetupConfigWatcher()
    {
        _watcher = new FileSystemWatcher(Paths.ConfigPath, ConfigFileName);
        _watcher.Changed += ReadConfigValues;
        _watcher.Created += ReadConfigValues;
        _watcher.Renamed += ReadConfigValues;
        _watcher.SynchronizingObject = ThreadingHelper.SynchronizingObject;
        _watcher.EnableRaisingEvents = true;
    }

    private void DisposeConfigWatcher()
    {
        if (_watcher == null)
        {
            return;
        }

        _watcher.Changed -= ReadConfigValues;
        _watcher.Created -= ReadConfigValues;
        _watcher.Renamed -= ReadConfigValues;
        _watcher.Dispose();
        _watcher = null!;
    }

    private void ReadConfigValues(object sender, FileSystemEventArgs e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        lock (_reloadLock)
        {
            if (!File.Exists(ConfigFileFullPath))
            {
                ServerSyncModTemplateLogger.LogWarning("Config file does not exist. Skipping reload.");
                return;
            }

            try
            {
                string configFileText = File.ReadAllText(ConfigFileFullPath);
                if (string.Equals(_lastConfigFileText, configFileText, StringComparison.Ordinal))
                {
                    return;
                }

                SaveWithRespectToConfigSet(reload: true);
                _lastConfigFileText = ReadFileTextIfExists(ConfigFileFullPath);
                UnderwaterVisualState.ResetAll();
                ServerSyncModTemplateLogger.LogInfo("Configuration reload complete.");
            }
            catch (Exception ex)
            {
                ServerSyncModTemplateLogger.LogError($"Error reloading configuration: {ex.Message}");
            }
        }
    }

    private static string? ReadFileTextIfExists(string path)
    {
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private void SaveWithRespectToConfigSet(bool reload = false)
    {
        bool originalSaveOnSet = Config.SaveOnConfigSet;
        Config.SaveOnConfigSet = false;
        try
        {
            if (reload)
            {
                Config.Reload();
            }

            Config.Save();
        }
        finally
        {
            Config.SaveOnConfigSet = originalSaveOnSet;
        }
    }

    private static ConfigEntry<Toggle> _serverConfigLocked = null!;

    private ConfigEntry<T> config<T>(string group, string name, T value, ConfigDescription description, bool synchronizedSetting = true)
    {
        ConfigDescription extendedDescription = new(
            description.Description + (synchronizedSetting ? " [Synced with Server]" : " [Not Synced with Server]"),
            description.AcceptableValues,
            description.Tags);

        ConfigEntry<T> configEntry = Config.Bind(group, name, value, extendedDescription);
        SyncedConfigEntry<T> syncedConfigEntry = ConfigSync.AddConfigEntry(configEntry);
        syncedConfigEntry.SynchronizedConfig = synchronizedSetting;
        return configEntry;
    }

    private ConfigEntry<T> config<T>(string group, string name, T value, string description, bool synchronizedSetting = true)
    {
        return config(group, name, value, new ConfigDescription(description), synchronizedSetting);
    }
}
