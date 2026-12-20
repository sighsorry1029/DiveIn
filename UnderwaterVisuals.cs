using System;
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
    private static int _sunFogId;
    private static Color _originalSunFog;
    internal static Color SunFog { get; private set; }
    private static int _opticalFrame = -1;
    private static float _opticalDepth;

    internal static void ApplyCameraOverride(GameCamera gameCamera)
    {
        if (_cameraWithOverride != gameCamera)
        {
            ResetCamera();
            ResetFog();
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

    // At the slider midpoints the light above the 15% floor halves every 55 m.
    // Water limits sight even just below the surface; its density approaches a
    // ceiling instead of growing without bound in deep, modded oceans.
    internal static (float Brightness, float Density) EvaluateOptics(float depth, float darkness, float murkiness)
    {
        float light = (float)Math.Pow(0.5, depth * (2f * darkness) / 55f);
        float density = 0.045f + 0.145f * depth / (depth + 80f);
        return (0.15f + 0.85f * light, density * (2f * murkiness));
    }

    // Relative to the existing, smoothed water colour. Upward scatter is
    // strongest at mid-depth and vanishes as daylight approaches the floor.
    internal static (float Up, float Down) DirectionalLight(float brightness, float murkiness, float daylight)
    {
        float lost = 1f - brightness;
        float contrast = lost * Math.Min(1f, 2f * murkiness) * (0.25f + 0.75f * daylight);
        return (contrast * 1.12f * (brightness - 0.15f), contrast * (0.46f - 0.24f * lost));
    }

    internal static float ApplyFogOverride(float cameraDepth)
    {
        Color currentFogColor = RenderSettings.fogColor;
        float currentFogDensity = RenderSettings.fogDensity;
        if (!_fogOverrideActive)
        {
            _sunFogId = Shader.PropertyToID("_SunFogColor");
            _originalSunFog = Shader.GetGlobalColor(_sunFogId);
            _originalFogColor = currentFogColor;
            _originalFogDensity = currentFogDensity;
            _fogOverrideActive = true;
        }
        else
        {
            Color currentSunFog = Shader.GetGlobalColor(_sunFogId);
            if (!currentSunFog.Equals(SunFog))
                _originalSunFog = currentSunFog;

            if (!currentFogColor.Equals(_appliedFogColor))
            {
                _originalFogColor = currentFogColor;
            }

            if (!currentFogDensity.Equals(_appliedFogDensity))
            {
                _originalFogDensity = currentFogDensity;
            }
        }

        // Average out wave crests for light and fog only. Keep camera clearance,
        // surface geometry and caustic projection tied to the actual waterline.
        int frame = Time.frameCount;
        if (_opticalFrame < 0 || Mathf.Abs(cameraDepth - _opticalDepth) > 12f)
            _opticalDepth = cameraDepth;
        else if (_opticalFrame != frame)
            _opticalDepth = Mathf.Lerp(_opticalDepth, cameraDepth, 1f - Mathf.Exp(-Time.deltaTime * 1.8f));
        _opticalFrame = frame;

        var (brightness, density) = EvaluateOptics(_opticalDepth,
            ServerSyncModTemplatePlugin._underwaterDarkness.Value,
            ServerSyncModTemplatePlugin._underwaterMurkiness.Value);
        // Preserve EnvMan's interpolated weather and dawn/dusk rather than selecting a day/night preset.
        Color water = Color.Lerp(_originalFogColor, Color.white * _originalFogColor.grayscale, 0.8f);
        Color tint = Color.Lerp(new Color(0.89f, 1f, 0.96f), new Color(0.60f, 0.82f, 1f), 1f - brightness);
        // EnvMan supplies display-space colours, while the falloff describes
        // light energy. Scaling the colours directly crushes deep-water shadows.
        float exposure = Mathf.LinearToGammaSpace(brightness);
        _appliedFogColor = water * tint * exposure;
        _appliedFogColor.a = 1f;
        // Valheim fogs terrain toward a separate sun colour. The same haze must
        // reach the surface shader or a bright stripe survives below the horizon.
        SunFog = Color.Lerp(_appliedFogColor, _originalSunFog * exposure,
            0.15f + 0.72f * Mathf.Exp(-_opticalDepth / 28f));
        Shader.SetGlobalColor(_sunFogId, SunFog);
        _appliedFogDensity = Mathf.Max(0f, _originalFogDensity + density);
        RenderSettings.fogColor = _appliedFogColor;
        RenderSettings.fogDensity = _appliedFogDensity;
        return brightness;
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

        if (Shader.GetGlobalColor(_sunFogId).Equals(SunFog))
            Shader.SetGlobalColor(_sunFogId, _originalSunFog);

        _fogOverrideActive = false;
        _opticalFrame = -1;
        _opticalDepth = 0f;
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
