using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace ServerSyncModTemplate;

public partial class ServerSyncModTemplatePlugin
{
    public enum FastSwimInputMode
    {
        Press,
        Toggle
    }

    public enum SwimHudMode
    {
        Full,
        FastSwimOnly,
        Off
    }

    public enum WaterEquipmentMode
    {
        Blacklist,
        Whitelist
    }

    internal const float DefaultUnderwaterDarknessFactor = 0.5f;
    internal const float DefaultUnderwaterVisibilityFalloff = 0.25f;

    internal static ConfigEntry<WaterEquipmentMode> _waterEquipmentMode = null!;
    internal static ConfigEntry<string> _waterEquipmentBlacklist = null!;
    internal static ConfigEntry<string> _waterEquipmentWhitelist = null!;
    internal static ConfigEntry<float> _surfaceStaminaRegenRateMultiplier = null!;
    internal static ConfigEntry<float> _midwaterStaminaRegenRateMultiplier = null!;
    internal static ConfigEntry<float> _surfaceEitrRegenRateMultiplier = null!;
    internal static ConfigEntry<float> _midwaterEitrRegenRateMultiplier = null!;
    internal static ConfigEntry<float> _midwaterIdleStaminaDrainPerDepth = null!;
    internal static ConfigEntry<float> _swimStaminaDrainMultiplierPerDepth = null!;
    internal static ConfigEntry<Toggle> _multiplicativeSwimStaminaModifiers = null!;
    internal static ConfigEntry<float> _swimStaminaDrainBaseMultiplier = null!;
    internal static ConfigEntry<float> _playerSwimSkillSpeedMultiplier = null!;
    internal static ConfigEntry<float> _fastSwimSpeedMultiplier = null!;
    internal static ConfigEntry<float> _fastSwimStaminaDrainMultiplier = null!;
    internal static ConfigEntry<float> _encumberedSwimSpeedMultiplier = null!;
    internal static ConfigEntry<FastSwimInputMode> _fastSwimInputMode = null!;
    internal static ConfigEntry<SwimHudMode> _swimHudMode = null!;
    internal static ConfigEntry<float> _playerProjectileUnderwaterTtlMultiplier = null!;
    internal static ConfigEntry<float> _playerProjectileUnderwaterSpeedMultiplier = null!;
    internal static ConfigEntry<float> _playerProjectileUnderwaterDamageMultiplier = null!;
    internal static ConfigEntry<KeyboardShortcut> _playerDiveAscendShortcut = null!;
    internal static ConfigEntry<KeyboardShortcut> _playerDiveDescendShortcut = null!;
    internal static ConfigEntry<float> _underwaterDarknessFactor = null!;
    internal static ConfigEntry<float> _underwaterVisibilityFalloff = null!;
    private static (KeyboardShortcut Shortcut, string Text)? _ascendKeyHint;
    private static (KeyboardShortcut Shortcut, string Text)? _descendKeyHint;

    private sealed class ConfigurationManagerAttributes
    {
        public int? Order;
    }

    private sealed class AcceptableShortcuts : AcceptableValueBase
    {
        internal AcceptableShortcuts()
            : base(typeof(KeyboardShortcut))
        {
        }

        public override object Clamp(object value) => value;
        public override bool IsValid(object value) => true;

        public override string ToDescriptionString() => $"# Acceptable values: {string.Join(", ", UnityInput.Current.SupportedKeyCodes)}";
    }

    private void InitializePlayerDiveConfig()
    {
        _waterEquipmentMode = config(
            "2 - Player Diving",
            "Water Equipment Mode",
            WaterEquipmentMode.Blacklist,
            new ConfigDescription(
                "Select which list controls swimming equipment exceptions. Blacklist: all except listed items. Whitelist: only listed items. Switching modes preserves both lists. With supported Path of Valheiman, this list replaces its water equipment restrictions; Combat in the Depths is not required. Other equipment requirements still apply.",
                null,
                new ConfigurationManagerAttributes { Order = 101 }));
        _waterEquipmentBlacklist = config(
            "2 - Player Diving",
            "Water Equipment Blacklist",
            "",
            new ConfigDescription(
                "Blacklist mode only. Comma-separated item prefab names that keep their swimming restriction. Empty: no items restricted by this list. A restricted hand item can stow both hands; armor and accessories do not hide unrelated hand equipment. Example: BowFineWood,ShieldBronzeBuckler.",
                null,
                new ConfigurationManagerAttributes { Order = 100 }));
        _waterEquipmentWhitelist = config(
            "2 - Player Diving",
            "Water Equipment Whitelist",
            "",
            new ConfigDescription(
                "Whitelist mode only. Comma-separated item prefab names eligible for DiveIn's swimming equipment exception. Empty: no equipment exceptions. Example: Hammer,Hoe.",
                null,
                new ConfigurationManagerAttributes { Order = 99 }));
        _surfaceStaminaRegenRateMultiplier = config(
            "3 - Regen Rate",
            "Surface Stamina Regen Rate",
            0.5f,
            new ConfigDescription(
                "Multiplier applied to vanilla stamina regeneration while swimming on the surface with your head above water. 0 matches vanilla swimming behavior, 1 matches normal non-swimming stamina regeneration timing and rate.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 110 }));
        _midwaterStaminaRegenRateMultiplier = config(
            "3 - Regen Rate",
            "Midwater Stamina Regen Rate",
            0f,
            new ConfigDescription(
                "Multiplier applied to vanilla stamina regeneration while your head is underwater. 0 makes stamina recover only after surfacing.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 109 }));
        _surfaceEitrRegenRateMultiplier = config(
            "3 - Regen Rate",
            "Surface Eitr Regen Rate",
            0.7f,
            new ConfigDescription(
                "Multiplier applied to vanilla eitr regeneration while swimming on the surface with your head above water. 0 disables eitr regeneration while surface swimming, 1 keeps vanilla eitr regeneration.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 108 }));
        _midwaterEitrRegenRateMultiplier = config(
            "3 - Regen Rate",
            "Midwater Eitr Regen Rate",
            0.3f,
            new ConfigDescription(
                "Multiplier applied to vanilla eitr regeneration while your head is underwater. 0 makes eitr recover only after surfacing.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 107 }));
        _midwaterIdleStaminaDrainPerDepth = config(
            "4 - Stamina Drain",
            "Midwater Idle Stamina Drain Per Depth",
            0.02f,
            new ConfigDescription(
                "Idle stamina drained per second per 1m of current liquid depth while your head is underwater. 0 disables idle underwater stamina drain. Example: 0.1 drains 3 stamina per second at 30m depth.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 109 }));
        _swimStaminaDrainMultiplierPerDepth = config(
            "4 - Stamina Drain",
            "Swim Stamina Drain Multiplier Per Depth",
            2.5f,
            new ConfigDescription(
                "Additional moving swim stamina drain percent per 1m of current liquid depth. 1 means 30% extra at 30m; 2.5 means 75% extra at 30m. Applied multiplicatively with base and Fast Swim stamina drain.",
                new AcceptableValueRange<float>(0f, 5f),
                new ConfigurationManagerAttributes { Order = 108 }));
        _multiplicativeSwimStaminaModifiers = config(
            "4 - Stamina Drain",
            "Multiplicative Swim Stamina Modifiers",
            Toggle.On,
            new ConfigDescription(
                "If on, status-effect swim stamina use modifiers stack multiplicatively during actual swim stamina consumption. Off is vanilla. Example: -50% and -60% leaves 20% cost instead of 0%. Tooltips keep vanilla display behavior.",
                null,
                new ConfigurationManagerAttributes { Order = 110 }));
        _swimStaminaDrainBaseMultiplier = config(
            "4 - Stamina Drain",
            "Swim Stamina Drain Base Multiplier",
            1f,
            new ConfigDescription(
                "Multiplier applied to vanilla moving swim stamina drain before depth and Fast Swim multipliers. 1 keeps vanilla cost, 0.5 halves it, 2 doubles it.",
                new AcceptableValueRange<float>(0.1f, 2f),
                new ConfigurationManagerAttributes { Order = 107 }));
        _fastSwimSpeedMultiplier = config(
            "5 - Swim Speed",
            "Fast Swim Speed Multiplier",
            2f,
            new ConfigDescription(
                "Swim speed multiplier while Fast Swim is enabled with the vanilla run key. 1 disables Fast Swim and hides its status and key hint; Full HUD mode still shows ascent and descent controls. Swim skill separately increases base swim speed.",
                new AcceptableValueRange<float>(1f, 3f),
                new ConfigurationManagerAttributes { Order = 109 }));
        _fastSwimStaminaDrainMultiplier = config(
            "5 - Swim Speed",
            "Fast Swim Stamina Drain Multiplier",
            2f,
            new ConfigDescription(
                "Moving swim stamina drain multiplier while Fast Swim is enabled. Applied multiplicatively with base and depth stamina drain.",
                new AcceptableValueRange<float>(1f, 5f),
                new ConfigurationManagerAttributes { Order = 108 }));
        _playerSwimSkillSpeedMultiplier = config(
            "5 - Swim Speed",
            "Swim Skill Speed Multiplier",
            1.5f,
            new ConfigDescription(
                "Base swim speed multiplier at Swim skill 100. 1.5 means +50%.",
                new AcceptableValueRange<float>(1f, 3f),
                new ConfigurationManagerAttributes { Order = 110 }));
        _encumberedSwimSpeedMultiplier = config(
            "5 - Swim Speed",
            "Encumbered Swim Speed Multiplier",
            0.5f,
            new ConfigDescription(
                "Swim speed multiplier while encumbered. Fast Swim is unavailable while encumbered. 1 keeps normal swim speed; 0.5 halves it.",
                new AcceptableValueRange<float>(0.1f, 1f),
                new ConfigurationManagerAttributes { Order = 107 }));
        _playerProjectileUnderwaterTtlMultiplier = config(
            "6 - Underwater Projectiles",
            "Player Projectile Underwater TTL Multiplier",
            0.5f,
            new ConfigDescription(
                "Lifetime multiplier applied to the initial player-owned projectile when fired underwater. Spawned child projectiles keep their own lifetime without another DiveIn multiplier. 1 keeps vanilla lifetime; lower values shorten underwater range.",
                new AcceptableValueRange<float>(0.05f, 1f),
                new ConfigurationManagerAttributes { Order = 110 }));
        _playerProjectileUnderwaterSpeedMultiplier = config(
            "6 - Underwater Projectiles",
            "Player Projectile Underwater Speed Multiplier",
            0.5f,
            new ConfigDescription(
                "Velocity multiplier applied to the initial player-owned projectile when fired underwater. Spawned child projectiles keep the velocity from the parent spawn logic without another DiveIn multiplier. 1 keeps vanilla speed; lower values slow underwater projectiles.",
                new AcceptableValueRange<float>(0.05f, 1f),
                new ConfigurationManagerAttributes { Order = 109 }));
        _playerProjectileUnderwaterDamageMultiplier = config(
            "6 - Underwater Projectiles",
            "Player Projectile Underwater Damage Multiplier",
            0.5f,
            new ConfigDescription(
                "Damage multiplier applied to the initial player-owned projectile when fired underwater. Inherited hit data keeps this multiplier; spawned child projectiles do not apply it again. 1 keeps vanilla damage; 0 removes the initial projectile's damage underwater.",
                new AcceptableValueRange<float>(0f, 1f),
                new ConfigurationManagerAttributes { Order = 108 }));
        _playerDiveAscendShortcut = config(
            "2 - Player Diving",
            "Dive Ascend Key",
            new KeyboardShortcut(KeyCode.Space),
            new ConfigDescription(
                "Client-side key used to ascend while swimming underwater.",
                new AcceptableShortcuts(),
                new ConfigurationManagerAttributes { Order = 110 }),
            synchronizedSetting: false);
        _playerDiveDescendShortcut = config(
            "2 - Player Diving",
            "Dive Descend Key",
            new KeyboardShortcut(KeyCode.LeftControl),
            new ConfigDescription(
                "Client-side key used to descend while swimming.",
                new AcceptableShortcuts(),
                new ConfigurationManagerAttributes { Order = 109 }),
            synchronizedSetting: false);
        _fastSwimInputMode = config(
            "2 - Player Diving",
            "Fast Swim Input Mode",
            FastSwimInputMode.Toggle,
            new ConfigDescription(
                "Client-side input behavior for Fast Swim. Press keeps Fast Swim active only while the vanilla run key is held. Toggle switches Fast Swim on or off whenever the vanilla run key is pressed.",
                null,
                new ConfigurationManagerAttributes { Order = 108 }),
            synchronizedSetting: false);
        string? savedSwimHudMode = TakePersistedSwimHudMode(Config);
        _swimHudMode = config(
            "2 - Player Diving",
            "Swim HUD Mode",
            SwimHudMode.Full,
            new ConfigDescription(
                "Client-side swimming HUD near the stamina bar, independent of the game's Key Hints setting. Full shows ascent/descent controls and Fast Swim On/Off; FastSwimOnly shows only the status. Off hides this HUD and restores the regular dive key hints if Key Hints are enabled. Unavailable Fast Swim status is hidden while Full mode keeps the dive controls. Swimming behavior is unchanged.",
                null,
                new ConfigurationManagerAttributes { Order = 107 }),
            synchronizedSetting: false);
        if (savedSwimHudMode != null)
        {
            _swimHudMode.SetSerializedValue(savedSwimHudMode);
        }

        _underwaterDarknessFactor = config(
            "2 - Player Diving",
            "Darkness Factor",
            DefaultUnderwaterDarknessFactor,
            new ConfigDescription(
                "Underwater darkness per meter below the surface at the camera. 1 means 1% per meter, so 30m gives 30%.",
                new AcceptableValueRange<float>(0f, 3f),
                new ConfigurationManagerAttributes { Order = 92 }),
            synchronizedSetting: true);
        _underwaterVisibilityFalloff = config(
            "2 - Player Diving",
            "Murkiness Factor",
            DefaultUnderwaterVisibilityFalloff,
            new ConfigDescription(
                "Extra fog density per meter below the surface at the camera. 1 adds 0.01 per meter, so 30m adds 0.30.",
                new AcceptableValueRange<float>(0f, 3f),
                new ConfigurationManagerAttributes { Order = 91 }),
            synchronizedSetting: true);
    }

    internal static string? TakePersistedSwimHudMode(ConfigFile configFile)
    {
        ConfigDefinition modeDefinition = new("2 - Player Diving", "Swim HUD Mode");
        ConfigDefinition oldDefinition = new("2 - Player Diving", "Show Fast Swim HUD");
        bool saveOnSet = configFile.SaveOnConfigSet;
        configFile.SaveOnConfigSet = false;
        try
        {
            // Public Bind consumes an unbound saved entry; Remove then retires the old key.
            // A null default distinguishes an absent new key from a present but invalid value.
            string? savedMode = configFile.Bind<string?>(modeDefinition, null).Value;
            string? oldToggle = configFile.Bind<string?>(oldDefinition, null).Value;
            configFile.Remove(modeDefinition);
            configFile.Remove(oldDefinition);
            if (savedMode != null)
            {
                return savedMode;
            }

            return Enum.TryParse(oldToggle, true, out Toggle oldValue)
                ? oldValue switch
                {
                    Toggle.On => nameof(SwimHudMode.Full),
                    Toggle.Off => nameof(SwimHudMode.Off),
                    _ => null
                }
                : null;
        }
        finally
        {
            configFile.SaveOnConfigSet = saveOnSet;
        }
    }

    internal static float GetUnderwaterDarknessFactor()
    {
        return Mathf.Max(0f, _underwaterDarknessFactor.Value) * 0.01f;
    }

    internal static float GetUnderwaterVisibilityFalloff()
    {
        return Mathf.Max(0f, _underwaterVisibilityFalloff.Value) * 0.01f;
    }

    internal static bool IsSwimRunEnabled()
    {
        return _fastSwimSpeedMultiplier != null && _fastSwimSpeedMultiplier.Value > 1.001f;
    }

    internal static bool UseFastSwimToggleInput()
    {
        return _fastSwimInputMode?.Value != FastSwimInputMode.Press;
    }

    internal static bool UseMultiplicativeSwimStaminaModifiers()
    {
        return _multiplicativeSwimStaminaModifiers?.Value == Toggle.On;
    }

    internal static bool HasPlayerProjectileUnderwaterPenalty()
    {
        return GetPlayerProjectileUnderwaterTtlMultiplier() < 0.999f
               || GetPlayerProjectileUnderwaterSpeedMultiplier() < 0.999f
               || GetPlayerProjectileUnderwaterDamageMultiplier() < 0.999f;
    }

    internal static float GetPlayerProjectileUnderwaterTtlMultiplier()
    {
        return Mathf.Clamp(_playerProjectileUnderwaterTtlMultiplier?.Value ?? 1f, 0.05f, 1f);
    }

    internal static float GetPlayerProjectileUnderwaterSpeedMultiplier()
    {
        return Mathf.Clamp(_playerProjectileUnderwaterSpeedMultiplier?.Value ?? 1f, 0.05f, 1f);
    }

    internal static float GetPlayerProjectileUnderwaterDamageMultiplier()
    {
        return Mathf.Clamp01(_playerProjectileUnderwaterDamageMultiplier?.Value ?? 1f);
    }

    internal static bool IsDiveAscendInputHeld()
    {
        return (_playerDiveAscendShortcut?.Value.IsKeyHeld() ?? false) || ZInput.GetButton("JoyJump");
    }

    internal static bool IsDiveDescendInputHeld()
    {
        return (_playerDiveDescendShortcut?.Value.IsKeyHeld() ?? false) || ZInput.GetButton("JoyCrouch");
    }

    internal static string GetDiveAscendKeyHint()
    {
        if (ShouldShowGamepadKeyHints())
        {
            return GetBoundKeyHint("JoyJump", "A");
        }

        return FormatShortcutForKeyHint(
            _playerDiveAscendShortcut?.Value ?? new KeyboardShortcut(KeyCode.Space),
            ref _ascendKeyHint);
    }

    internal static string GetDiveDescendKeyHint()
    {
        if (ShouldShowGamepadKeyHints())
        {
            return GetBoundKeyHint("JoyCrouch", "B");
        }

        return FormatShortcutForKeyHint(
            _playerDiveDescendShortcut?.Value ?? new KeyboardShortcut(KeyCode.LeftControl),
            ref _descendKeyHint);
    }

    internal static string GetDiveRunKeyHint()
    {
        string keyHint = ShouldShowGamepadKeyHints()
            ? GetBoundKeyHint("JoyRun", "LT")
            : GetBoundKeyHint("Run", "Left Shift");
        return keyHint;
    }

    private static bool ShouldShowGamepadKeyHints()
    {
        return ZInput.IsGamepadActive();
    }

    private static string GetBoundKeyHint(string bindingName, string fallback)
    {
        string keyHint = ZInput.instance?.GetBoundKeyString(bindingName, true) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(keyHint))
        {
            return fallback;
        }

        return Localization.instance != null ? Localization.instance.Localize(keyHint) : keyHint;
    }

    private static string FormatShortcutForKeyHint(
        KeyboardShortcut shortcut,
        ref (KeyboardShortcut Shortcut, string Text)? cache)
    {
        if (cache.HasValue && shortcut.Equals(cache.Value.Shortcut))
        {
            return cache.Value.Text;
        }

        if (shortcut.MainKey == KeyCode.None)
        {
            cache = (shortcut, "None");
            return "None";
        }

        List<string> keys = shortcut.Modifiers
            .Where(key => key != KeyCode.None)
            .Select(FormatKeyCodeForHint)
            .ToList();
        keys.Add(FormatKeyCodeForHint(shortcut.MainKey));
        string text = string.Join(" + ", keys);
        cache = (shortcut, text);
        return text;
    }

    private static string FormatKeyCodeForHint(KeyCode key)
    {
        return key switch
        {
            KeyCode.LeftControl => "Left Ctrl",
            KeyCode.RightControl => "Right Ctrl",
            KeyCode.LeftShift => "Left Shift",
            KeyCode.RightShift => "Right Shift",
            KeyCode.LeftAlt => "Left Alt",
            KeyCode.RightAlt => "Right Alt",
            KeyCode.Mouse0 => "Mouse-1",
            KeyCode.Mouse1 => "Mouse-2",
            KeyCode.Mouse2 => "Mouse-3",
            KeyCode.Mouse3 => "Mouse-4",
            KeyCode.Mouse4 => "Mouse-5",
            KeyCode.Mouse5 => "Mouse-6",
            KeyCode.Mouse6 => "Mouse-7",
            _ => key.ToString()
        };
    }

}

public static class KeyboardExtensions
{
    extension(KeyboardShortcut shortcut)
    {
        public bool IsKeyHeld()
        {
            return shortcut.MainKey != KeyCode.None && Input.GetKey(shortcut.MainKey) && shortcut.Modifiers.All(Input.GetKey);
        }
    }
}
