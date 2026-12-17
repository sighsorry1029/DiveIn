using HarmonyLib;
using UnityEngine;

namespace ServerSyncModTemplate;

internal static class UnderwaterVisualState
{
    private const float UnderwaterCameraMinWaterDistance = -5000f;
    private static float? _originalMinWaterDistance;
    private static GameCamera? _cameraWithOverride;
    private static float _appliedMinWaterDistance;
    private static bool _fogOverrideActive;
    private static Color _originalFogColor;
    private static float _originalFogDensity;
    private static Color _appliedFogColor;
    private static float _appliedFogDensity;

    internal static void ApplyCameraOverride(GameCamera gameCamera)
    {
        if (_cameraWithOverride != gameCamera)
        {
            ResetCamera();
            _originalMinWaterDistance = gameCamera.m_minWaterDistance;
            _cameraWithOverride = gameCamera;
        }
        else if (_originalMinWaterDistance.HasValue
                 && !gameCamera.m_minWaterDistance.Equals(_appliedMinWaterDistance))
        {
            _originalMinWaterDistance = gameCamera.m_minWaterDistance;
        }

        _appliedMinWaterDistance = UnderwaterCameraMinWaterDistance;
        gameCamera.m_minWaterDistance = _appliedMinWaterDistance;
    }

    internal static float ApplyFogOverride(float cameraDepth)
    {
        Color currentFogColor = RenderSettings.fogColor;
        float currentFogDensity = RenderSettings.fogDensity;
        if (!_fogOverrideActive)
        {
            _originalFogColor = currentFogColor;
            _originalFogDensity = currentFogDensity;
            _fogOverrideActive = true;
        }
        else
        {
            if (!currentFogColor.Equals(_appliedFogColor))
            {
                _originalFogColor = currentFogColor;
            }

            if (!currentFogDensity.Equals(_appliedFogDensity))
            {
                _originalFogDensity = currentFogDensity;
            }
        }

        // Preserve EnvMan's interpolated weather and dawn/dusk rather than selecting a day/night preset.
        float deep = 1f - Mathf.Exp(-cameraDepth * 0.065f);
        Color water = Color.Lerp(_originalFogColor, Color.white * _originalFogColor.grayscale, 0.8f);
        Color tint = Color.Lerp(new Color(0.89f, 1f, 0.96f), new Color(0.7f, 0.84f, 0.93f), deep);
        float brightnessMultiplier = 1f - Mathf.Clamp01(
            cameraDepth * ServerSyncModTemplatePlugin.GetUnderwaterDarknessFactor());
        _appliedFogColor = water * tint * brightnessMultiplier;
        _appliedFogColor.a = 1f;
        _appliedFogDensity = Mathf.Max(
            0f,
            _originalFogDensity + cameraDepth * ServerSyncModTemplatePlugin.GetUnderwaterVisibilityFalloff());
        RenderSettings.fogColor = _appliedFogColor;
        RenderSettings.fogDensity = _appliedFogDensity;
        return brightnessMultiplier;
    }

    internal static void Release()
    {
        ResetCamera();
        ResetFog();
        UnderwaterSurfaceRenderer.Release();
    }

    internal static void ResetAll()
    {
        ResetCamera();
        ResetFog();
        UnderwaterSurfaceRenderer.ResetAll();
    }

    internal static void ResetCamera()
    {
        if (_cameraWithOverride != null
            && _originalMinWaterDistance.HasValue
            && _cameraWithOverride.m_minWaterDistance.Equals(_appliedMinWaterDistance))
        {
            _cameraWithOverride.m_minWaterDistance = _originalMinWaterDistance.Value;
        }

        _originalMinWaterDistance = null;
        _cameraWithOverride = null;
    }

    internal static void ResetFog()
    {
        if (!_fogOverrideActive)
        {
            return;
        }

        if (RenderSettings.fogColor.Equals(_appliedFogColor))
        {
            RenderSettings.fogColor = _originalFogColor;
        }

        if (RenderSettings.fogDensity.Equals(_appliedFogDensity))
        {
            RenderSettings.fogDensity = _originalFogDensity;
        }

        _fogOverrideActive = false;
    }
}

[HarmonyPatch]
internal static class UnderwaterCameraPatches
{
    private const float UnderwaterCameraSurfaceClearance = 1f;

    private static bool ShouldUseUnderwaterVisuals(PlayerDiveController diver)
    {
        return diver.Player.InWater() && diver.ShouldTreatAsSwimming();
    }

    private static bool ShouldAllowUnderwaterCamera(PlayerDiveController diver)
    {
        return diver.IsUnderSurface() || diver.ShouldForceSwimming();
    }

    private static bool TryGetVisualWaterLevel(PlayerDiveController diver, out float waterLevel)
    {
        if (ShouldUseUnderwaterVisuals(diver)
            && ShouldAllowUnderwaterCamera(diver))
        {
            waterLevel = diver.Player.GetLiquidLevel();
            return true;
        }

        return diver.TryGetSubmergedTeleportWaterLevel(out waterLevel);
    }

    private static float SampleDepth(Vector3 position, float fallbackLevel, out WaterVolume? volume)
    {
        // Pick the highest surface afresh where two zones overlap. The volume can
        // briefly be absent while restoring a submerged dungeon transition.
        volume = null;
        float level = Floating.GetWaterLevel(position, ref volume);
        return (level > -10000f ? level : fallbackLevel) - position.y;
    }

    private static float ClampSubmergedCameraBelowSurface(
        GameCamera gameCamera, Camera camera, Player player, float waterLevel, out WaterVolume? volume)
    {
        Transform cameraTransform = camera.transform;
        Vector3 position = cameraTransform.position;
        float depth = SampleDepth(position, waterLevel, out volume);
        if (depth >= UnderwaterCameraSurfaceClearance || player.m_eye == null) return depth;

        // A wave trough can expose the camera even if it is below the swimmer's
        // waterline. Stay on the already collision-tested eye-to-camera segment.
        Vector3 eye = player.m_eye.position;
        float eyeDepth = SampleDepth(eye, waterLevel, out WaterVolume? eyeVolume);
        float clearance = Mathf.Min(UnderwaterCameraSurfaceClearance, eyeDepth * 0.5f);
        if (eyeDepth <= 0f || depth >= clearance) return depth;

        // Linear interpolation solves a flat surface in one step. Check the new
        // point on steep waves, limiting the extra samples to the near-surface case.
        for (int i = 0; i < 3; i++)
        {
            position = Vector3.Lerp(eye, position, (eyeDepth - clearance) / (eyeDepth - depth));
            depth = SampleDepth(position, waterLevel, out volume);
            if (depth >= clearance * 0.75f) break;
        }
        if (depth <= 0f)
        {
            position = eye;
            depth = eyeDepth;
            volume = eyeVolume;
        }
        cameraTransform.position = position;
        camera.nearClipPlane = Mathf.Min(camera.nearClipPlane, gameCamera.m_nearClipPlaneMin);
        GameAccess.WaterClipping(gameCamera) = true;
        return depth;
    }

    private static PlayerDiveController? GetVisualDiver(
        GameCamera? gameCamera,
        PlayerDiveController? diver,
        out float waterLevel)
    {
        waterLevel = -10000f;
        if (gameCamera == null || GameAccess.Camera(gameCamera) == null)
        {
            return null;
        }

        if (diver == null || diver.Player == null || diver.Player.IsDead()
            || !TryGetVisualWaterLevel(diver, out waterLevel))
        {
            return null;
        }

        return diver;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
    private static void GameCameraUpdateCameraPrefix(GameCamera __instance)
    {
        PlayerDiveController? diver = GameAccess.Camera(__instance) != null
            ? PlayerDiveUtils.EnsureLocalDiver()
            : null;
        diver?.UpdateWaterTeleportTransition();
        if (GetVisualDiver(__instance, diver, out _) == null)
        {
            UnderwaterVisualState.ResetAll();
            return;
        }

        UnderwaterVisualState.ApplyCameraOverride(__instance);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
    private static void GameCameraUpdateCameraPostfix(GameCamera __instance)
    {
        Camera? camera = GameAccess.Camera(__instance);
        PlayerDiveController? diver = camera != null
            ? PlayerDiveUtils.EnsureLocalDiver()
            : null;
        diver = GetVisualDiver(__instance, diver, out float waterLevel);
        if (diver == null || camera == null)
        {
            UnderwaterVisualState.ResetAll();
            return;
        }

        float depth = ClampSubmergedCameraBelowSurface(
            __instance, camera, diver.Player, waterLevel, out WaterVolume? volume);
        if (depth <= 0f)
        {
            UnderwaterVisualState.ResetFog();
            UnderwaterSurfaceRenderer.ResetAll();
            return;
        }

        UnderwaterVisualState.ApplyCameraOverride(__instance);
        float brightness = UnderwaterVisualState.ApplyFogOverride(depth);
        UnderwaterSurfaceRenderer.Apply(camera, volume, depth, brightness);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GameCamera), "OnDestroy")]
    private static void GameCameraOnDestroyPrefix(GameCamera __instance)
    {
        if (GameCamera.instance == __instance) UnderwaterVisualState.Release();
    }
}
