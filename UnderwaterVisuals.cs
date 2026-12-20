using System;
using System.Collections.Generic;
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
    internal static bool FogActive => _fogOverrideActive;
    private static Color _originalFogColor;
    private static float _originalFogDensity;
    private static Color _appliedFogColor;
    private static float _appliedFogDensity;
    private static int _sunFogId;
    private static Color _originalSunFog;
    internal static Color SunFog { get; private set; }
    private static int _opticalFrame = -1;
    private static float _opticalDepth;
    private static Mesh? _originalGrid, _alignedGrid;
    private static readonly List<(MeshRenderer Surface, Bounds Applied, MeshFilter? Aligned)> WaveBounds = new(9);
    private static WaterVolume? _surfaceZone;
    private static int _volumeCount;
    private static bool _coarse;
    internal static bool UseWaterGrid { get; private set; }

    // The visual transform also carries water colliders. Align only the
    // rendered vertices, reusing one private grid across nearby tiles.
    private static bool TryAlignGrid(MeshFilter filter, Mesh mesh)
    {
        const float fit = 32f / 32.1f;
        if (filter.transform.localScale != new Vector3(32.1f, 1f, 32.1f) ||
            filter.transform.localRotation != Quaternion.identity || !mesh.isReadable) return false;
        if (_alignedGrid == null)
        {
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i].x *= fit;
                vertices[i].z *= fit;
            }
            _originalGrid = mesh;
            _alignedGrid = UnityEngine.Object.Instantiate(mesh);
            _alignedGrid.vertices = vertices;
            // Preserve the extra vertical culling extent; the render triangles
            // themselves are flat until the vertex shader displaces them.
            Bounds bounds = mesh.bounds;
            bounds.size = Vector3.Scale(bounds.size, new Vector3(fit, 1f, fit));
            _alignedGrid.bounds = bounds;
        }
        if (_originalGrid != mesh) return false;
        filter.sharedMesh = _alignedGrid;
        return true;
    }

    // Vanilla's water mesh bounds start at mean sea level. Looking down from
    // a trough can cull a whole tile before the vertex shader lowers its waves.
    // Only adjust the local visual tiles, not shared meshes or water colliders.
    internal static void SetSurfaceZone(WaterVolume? zone)
    {
        bool coarse = zone != null && (!SystemInfo.supportsTessellationShaders || !Shader.IsKeywordEnabled("TESSELATION_ON"));
        if (zone != null && zone == _surfaceZone && coarse == _coarse && _volumeCount == WaterVolume.Instances.Count) return;
        foreach (var (surface, applied, aligned) in WaveBounds)
        {
            if (surface != null && surface.localBounds.Equals(applied)) surface.ResetLocalBounds();
            if (aligned != null && aligned.sharedMesh == _alignedGrid) aligned.sharedMesh = _originalGrid;
        }
        WaveBounds.Clear();
        _surfaceZone = zone;
        _coarse = coarse;
        UseWaterGrid = false;
        if (zone == null || zone.m_waterSurface == null) return;

        // Include neighbours so the camera can see across a zone seam.
        _volumeCount = WaterVolume.Instances.Count;
        Bounds nearby = zone.m_waterSurface.bounds;
        nearby.Expand(2f);
        foreach (WaterVolume water in WaterVolume.Instances)
        {
            if (water == null || !water.m_useGlobalWind || water.m_heightmap == null) continue;
            MeshRenderer surface = water.m_waterSurface;
            if (surface == null || !nearby.Intersects(surface.bounds)) continue;
            Bounds bounds = surface.localBounds;
            if (!surface.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;
            Mesh mesh = filter.sharedMesh;
            // 32 by 32 surface vertices and a dummy vertex for the culling box.
            bool grid = coarse && mesh.vertexCount == 1025 && mesh.subMeshCount == 1 &&
                mesh.GetIndexCount(0) == 31 * 31 * 6 && Mathf.Approximately(surface.bounds.size.x, surface.bounds.size.z);
            if (water == zone) UseWaterGrid = grid;
            if (!bounds.Equals(mesh.bounds)) continue; // respect custom bounds

            // At full wind the ten negative wave terms sum to at most 4.66 m.
            Vector3 trough = water.transform.position + Vector3.up * (water.m_surfaceOffset - 5f);
            if (surface.bounds.min.y <= trough.y) continue;
            bool align = grid && TryAlignGrid(filter, mesh);
            if (align) bounds = filter.sharedMesh.bounds;
            bounds.Encapsulate(surface.transform.InverseTransformPoint(trough));
            surface.localBounds = bounds;
            WaveBounds.Add((surface, bounds, align ? filter : null));
        }
    }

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
        SetSurfaceZone(null);
        if (_alignedGrid != null) UnityEngine.Object.Destroy(_alignedGrid);
        _alignedGrid = _originalGrid = null;
        ResetCamera();
        ResetFog();
        UnderwaterSurfaceRenderer.Release();
    }

    internal static void ResetAll()
    {
        SetSurfaceZone(null);
        ResetUnderwater();
    }

    internal static void ResetUnderwater()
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

    private static bool TryGetVisualWaterLevel(PlayerDiveController diver, out float waterLevel)
    {
        if (diver.ShouldTreatAsSwimming() && (diver.IsUnderSurface() || diver.ShouldForceSwimming()))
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
        GameCamera gameCamera, Camera camera, Player player, float waterLevel, out WaterVolume? volume,
        out bool eyesUnderwater)
    {
        eyesUnderwater = false;
        Transform cameraTransform = camera.transform;
        Vector3 position = cameraTransform.position;
        float depth = SampleDepth(position, waterLevel, out volume);
        if (depth >= UnderwaterCameraSurfaceClearance || player.m_eye == null) return depth;

        // A wave trough can expose the camera even if it is below the swimmer's
        // waterline. Stay on the already collision-tested eye-to-camera segment.
        Vector3 eye = player.m_eye.position;
        float eyeDepth = SampleDepth(eye, waterLevel, out WaterVolume? eyeVolume);
        eyesUnderwater = eyeDepth > 0f;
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

    // With tessellation off the GPU displaces the grid vertices, not the
    // point between them. Each cell is split from low XZ to high XZ.
    private static float GridWave(WaterVolume water, Vector3 point, Vector4 waves, Bounds tile)
    {
        const int cells = 31;
        float step = tile.size.x / cells;
        float u = (point.x - tile.min.x) / step;
        float v = (point.z - tile.min.z) / step;
        float x = u - Mathf.Floor(u);
        float z = v - Mathf.Floor(v);
        Vector3 a = point - new Vector3(x * step, 0f, z * step);
        Vector3 b = a + (x > z ? Vector3.right : Vector3.forward) * step;
        Vector3 c = a + new Vector3(step, 0f, step);
        return water.CalcWave(a, waves.z, waves.x, 1f, waves.w) * (1f - Mathf.Max(x, z))
             + water.CalcWave(b, waves.z, waves.x, 1f, waves.w) * Mathf.Abs(x - z)
             + water.CalcWave(c, waves.z, waves.x, 1f, waves.w) * Mathf.Min(x, z);
    }

    // A high point can cross the bottom edge between the corners, especially
    // on ultrawide screens. Reuse the local wind/depth factors across the lens.
    private static float MinimumClearance(Camera camera, float near, WaterVolume volume, float level,
        Vector4 waves, Bounds grid)
    {
        float gap = camera.transform.position.y - (level + waves.y);
        for (int i = 0; i < 5; ++i)
        {
            Vector3 viewport = i == 4 ? new Vector3(0.5f, 0f, near) : new Vector3(i & 1, i >> 1, near);
            Vector3 point = camera.ViewportToWorldPoint(viewport);
            float height = waves.z <= 0f ? 0f : grid.size.x > 0f
                ? GridWave(volume, point, waves, grid)
                : volume.CalcWave(point, waves.z, waves.x, 1f, waves.w);
            gap = Mathf.Min(gap, point.y - (level + height));
        }
        return gap;
    }

    private static void GuardSurfaceCamera(GameCamera game, Camera camera, WaterVolume? volume)
    {
        UnderwaterVisualState.SetSurfaceZone(volume);
        if (volume == null || volume.m_waterSurface == null || !volume.m_waterSurface.enabled) return;
        Vector3 position = camera.transform.position;
        // Past the world's edge GetWaterSurface drops the ocean by 100 m.
        if (volume.m_forceDepth < 0f && Utils.LengthXZ(position) > 10500f) return;

        float level = volume.transform.position.y + volume.m_surfaceOffset;
        UnderwaterSurfaceRenderer.TryGetDisplayWave(volume, position, out Vector4 waves);
        // Only vanilla's untessellated surface uses the coarse diagonal grid.
        // A different mesh or water without global wind keeps the point sample.
        Bounds grid = default;
        if (waves.z > 0f && UnderwaterVisualState.UseWaterGrid)
        {
            grid = volume.m_waterSurface.bounds;
            waves.y = GridWave(volume, position, waves, grid);
        }
        float near = camera.nearClipPlane;
        const float margin = 0.12f; // allow for interpolation between mesh vertices
        float lift = margin - MinimumClearance(camera, near, volume, level, waves, grid);
        if (lift <= 0f) return;
        if (game.m_nearClipPlaneMin < near)
        {
            camera.nearClipPlane = game.m_nearClipPlaneMin;
            lift = margin - MinimumClearance(camera, camera.nearClipPlane, volume, level, waves, grid);
            if (lift <= 0f) return;
        }

        // Vanilla tested the original view ray, not the extra upward movement.
        // SphereCast alone misses a ceiling already touching the camera.
        if (Physics.CheckSphere(position, game.m_raycastWidth, game.m_blockCameraMask, QueryTriggerInteraction.Ignore))
            return;
        if (Physics.SphereCast(position, game.m_raycastWidth, Vector3.up, out RaycastHit hit,
                lift, game.m_blockCameraMask, QueryTriggerInteraction.Ignore))
            lift = hit.distance;
        camera.transform.position = position + Vector3.up * lift;
    }

    // Only use an entry band while straddling the waterline. A submerged
    // swimmer must never lose the underwater view to a passing trough.
    internal static bool ShouldRenderUnderwater(float depth, bool eyesUnderwater, bool wasUnderwater) =>
        depth > 0f && (eyesUnderwater || wasUnderwater || depth >= 0.06f);

    private static bool CanControlCamera(PlayerDiveController diver)
    {
        Player player = diver.Player;
        return player != null && !player.IsDead() && !GameCamera.InFreeFly() && !player.InIntro()
               && !(player.IsAttached() && player.GetAttachCameraPoint() != null);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
    private static void GameCameraUpdateCameraPrefix(GameCamera __instance)
    {
        PlayerDiveController? diver = GameAccess.Camera(__instance) != null
            ? PlayerDiveUtils.EnsureLocalDiver()
            : null;
        diver?.UpdateWaterTeleportTransition();
        if (diver == null || !CanControlCamera(diver) || !TryGetVisualWaterLevel(diver, out _))
        {
            UnderwaterVisualState.ResetCamera();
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
        if (diver == null || camera == null || !CanControlCamera(diver))
        {
            UnderwaterVisualState.ResetAll();
            return;
        }

        if (!TryGetVisualWaterLevel(diver, out float waterLevel))
        {
            if (diver.ShouldTreatAsSwimming() && !diver.Player.IsTeleporting())
            {
                UnderwaterVisualState.ResetUnderwater();
                WaterVolume? water = null;
                Floating.GetWaterLevel(camera.transform.position, ref water);
                GuardSurfaceCamera(__instance, camera, water);
            }
            else UnderwaterVisualState.ResetAll();
            return;
        }

        float depth = ClampSubmergedCameraBelowSurface(
            __instance, camera, diver.Player, waterLevel, out WaterVolume? volume, out bool eyesUnderwater);
        if (!ShouldRenderUnderwater(depth, eyesUnderwater, UnderwaterVisualState.FogActive))
        {
            UnderwaterVisualState.ResetFog();
            UnderwaterSurfaceRenderer.ResetAll();
            GuardSurfaceCamera(__instance, camera, volume);
            return;
        }

        UnderwaterVisualState.SetSurfaceZone(null);
        UnderwaterVisualState.ApplyCameraOverride(__instance);
        if (depth < UnderwaterCameraSurfaceClearance)
            camera.nearClipPlane = Mathf.Min(camera.nearClipPlane, __instance.m_nearClipPlaneMin);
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
