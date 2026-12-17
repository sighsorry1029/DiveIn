using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace ServerSyncModTemplate;

internal static class UnderwaterSurfaceRenderer
{
    private const CameraEvent DrawEvent = CameraEvent.BeforeForwardAlpha;
    private static readonly int WaterMask = LayerMask.GetMask("Water");
    private static readonly int SurfaceId = Shader.PropertyToID("_Surface");
    private static readonly int WavesId = Shader.PropertyToID("_Waves");
    private static readonly int WaterTimeId = Shader.PropertyToID("_WaterTime");
    private static readonly int DriftId = Shader.PropertyToID("_Drift");
    private static readonly int HazeId = Shader.PropertyToID("_Haze");
    private static readonly int SunHazeId = Shader.PropertyToID("_SunHaze");
    private static readonly int SunId = Shader.PropertyToID("_Sun");
    private static readonly int LightId = Shader.PropertyToID("_Light");
    private static readonly int AbsorptionId = Shader.PropertyToID("_Absorption");
    private static readonly int AmbientFxId = Shader.PropertyToID("_AmbientFx");
    private static readonly int BubblesId = Shader.PropertyToID("_Bubbles");
    // Each entry stores a world-space origin and emission time. Three short
    // bursts can overlap; older ones have already faded when their slot is reused.
    private static readonly Vector4[] Bubbles = new Vector4[3];
    private static int _nextBurst;
    private static float _nextBubbleTime;
    private static bool _submerged;
    private static AssetBundle? _bundle;
    private static Material? _material;
    private static Mesh? _mesh;
    private static CommandBuffer? _draw;
    private static Camera? _attached;
    private static bool _restoreWater;
    private static bool _unavailable;
    private static Vector2 _drift;
    private static int _lastDriftFrame = -1;

    internal static void Apply(Camera camera, WaterVolume? volume, float depth, float brightness)
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
        if (!_unavailable)
        {
            try
            {
                if (_draw == null) Load();
                UpdateLighting(camera, volume, depth, brightness);
                if (_attached != camera)
                {
                    Detach();
                    camera.AddCommandBuffer(DrawEvent, _draw);
                    _attached = camera;
                }
                // The tops of distant vanilla waves can face the camera in shallow water.
                // Hide only the visible Water layer, not WaterVolume or other cameras.
                if ((camera.cullingMask & WaterMask) != 0)
                {
                    camera.cullingMask &= ~WaterMask;
                    _restoreWater = true;
                }
                return;
            }
            catch (Exception ex)
            {
                _unavailable = true;
                Release();
                ServerSyncModTemplatePlugin.ServerSyncModTemplateLogger.LogWarning(
                    $"Underwater shader unavailable ({SystemInfo.graphicsDeviceType}): {ex.Message}. Using the original surface.");
            }
        }
        LegacyWaterSurface.Apply();
    }

    private static void Load()
    {
        using Stream data = typeof(UnderwaterSurfaceRenderer).Assembly.GetManifestResourceStream("DiveIn.Underwater")
            ?? throw new InvalidDataException("Missing DiveIn.Underwater resource");
        using var reader = new BinaryReader(data);
        _bundle = AssetBundle.LoadFromMemory(reader.ReadBytes(checked((int)data.Length)));
        if (_bundle == null) throw new InvalidDataException("Cannot load underwater bundle");
        _material = _bundle.LoadAsset<Material>("Assets/DiveIn/Underwater.mat");
        // Keep both assets reachable across the game's unused-asset collections between dives.
        _mesh = _bundle.LoadAsset<Mesh>("Assets/DiveIn/Disc.asset");
        if (_mesh == null || _material == null || _material.shader == null ||
            !_material.shader.isSupported || _material.passCount != 3 || _material.GetTexture("_Slopes") == null ||
            _material.GetTexture("_Caustics") == null || _material.GetTexture("_Particles") == null)
            throw new InvalidDataException("Unsupported shader or missing underwater assets");

        _draw = new CommandBuffer { name = "DiveIn underwater surface" };
        _draw.DrawProcedural(Matrix4x4.identity, _material, 1, MeshTopology.Triangles, 3);
        _draw.DrawMesh(_mesh, Matrix4x4.identity, _material, 0, 0);
        // 384 drifting motes and three groups of 7 bubbles in a single billboard draw.
        _draw.DrawProcedural(Matrix4x4.identity, _material, 2, MeshTopology.Triangles, (384 + Bubbles.Length * 7) * 6);
    }

    private static void UpdateLighting(Camera camera, WaterVolume? volume, float depth, float brightness)
    {
        EnvMan env = EnvMan.instance;
        Light? sun = env != null ? env.m_dirLight : null;
        bool lit = sun != null && sun.isActiveAndEnabled;
        Vector3 towardSun = lit ? -sun!.transform.forward : Vector3.up;
        float sunPower = lit ? Mathf.Clamp01(sun!.intensity * towardSun.y) : 0f;
        Vector3 eye = camera.transform.position;
        Vector4 waves = Vector4.zero;
        float wind = 0f;
        if (volume != null && volume.m_useGlobalWind && volume.m_waterSurface != null && env != null)
        {
            // WaterVolume writes the smoothed display clock to the top material. Do not
            // instantiate a material, or add a second crest to the physical eye depth.
            Material top = volume.m_waterSurface.sharedMaterial;
            if (top != null)
            {
                float time = top.GetFloat(WaterTimeId);
                float strength = Mathf.Clamp01(volume.Depth(eye));
                float large = 1f - (float)WorldGenerator.DeepNorthWaveFade(eye.x, eye.z);
                waves = new Vector4(time, volume.CalcWave(eye, strength, time, 1f, large), strength, large);
                wind = Mathf.Clamp01(env.GetWindIntensity()) * strength;
                if (_lastDriftFrame != Time.frameCount)
                {
                    // Integrate drift, not time * changing wind, so a turn cannot jump the texture.
                    Vector3 dir = env.GetWindDir();
                    _drift += new Vector2(dir.x, dir.z) * (wind * Time.deltaTime);
                    _lastDriftFrame = Time.frameCount;
                }
            }
        }
        Color haze = RenderSettings.fogColor;
        Color sunHaze = env != null ? env.GetSunFogColor() : haze;
        Color illumination = RenderSettings.ambientLight * 0.7f;
        if (lit) illumination += sun!.color * (0.36f * sunPower);
        illumination *= new Color(0.69f, 0.95f, 1f) * brightness;
        float path = 1f - Mathf.Exp(-depth * 0.095f);
        Color absorption = Color.Lerp(new Color(0.59f, 0.82f, 0.92f), new Color(0.35f, 0.62f, 0.74f), path);
        if (QualitySettings.activeColorSpace == ColorSpace.Linear)
        {
            haze = haze.linear;
            sunHaze = sunHaze.linear;
            illumination = illumination.linear;
            absorption = absorption.linear;
        }

        // The opaque scene is already fogged. Attenuate only the underside, not the scene again.
        float extinction = 0.01f + 0.55f * RenderSettings.fogDensity;
        float height = Mathf.Max(depth, camera.nearClipPlane * 1.05f);
        float scale = Mathf.Min(1f, camera.farClipPlane * 0.9f / 350f);
        _material!.SetVector(SurfaceId, new Vector4(height, extinction, wind, scale));
        _material.SetVector(WavesId, waves);
        _material.SetVector(DriftId, _drift);
        _material.SetVector(AbsorptionId, absorption);
        _material.SetVector(HazeId, haze * absorption);
        _material.SetVector(SunHazeId, sunHaze * absorption);
        _material.SetVector(LightId, illumination);
        _material.SetVector(SunId, new Vector4(towardSun.x, towardSun.y, towardSun.z, sunPower));

        PlayerDiveController? diver = PlayerDiveController.LocalInstance;
        if (diver != null && (diver.Player == null || diver.Player.IsTeleporting())) diver = null;
        // Reuse the deferred camera's existing textures. Never request a depth
        // prepass or light the bottom with the directional light used for the moon.
        float focus = 0f;
        if (diver != null && volume != null && env != null && sunPower > 0f &&
            EnvMan.IsDaylight() && !EnvMan.IsWet() && !diver.Player.InShelter() &&
            !Character.InInterior(eye) && camera.actualRenderingPath == RenderingPath.DeferredShading)
        {
            focus = brightness * sunPower * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.95f, wind)));
        }
        float now = Time.time;
        _material.SetVector(AmbientFxId, new Vector4(focus, now, brightness, depth - waves.y));
        UpdateBubbles(diver, now);
    }

    private static void UpdateBubbles(PlayerDiveController? diver, float now)
    {
        if (diver == null || !diver.IsHeadUnderwater())
        {
            ClearBubbles();
            return;
        }

        Player player = diver.Player;
        if (_submerged && (now < _nextBubbleTime || !diver.HasSwimInput() ||
            !diver.IsFastSwimEnabled() || !player.HaveStamina() ||
            player.GetVelocity().sqrMagnitude < 1f || diver.IsMovementSuppressedForCombat()))
            return;

        Vector3 origin = player.GetHeadPoint() + player.transform.forward * 0.13f;
        Bubbles[_nextBurst] = new Vector4(origin.x, origin.y, origin.z, now);
        _material!.SetVectorArray(BubblesId, Bubbles);
        _nextBurst = (_nextBurst + 1) % Bubbles.Length;
        _nextBubbleTime = now + 0.8f;
        _submerged = true;
    }

    private static void ClearBubbles()
    {
        if (!_submerged) return;
        _submerged = false;
        _nextBurst = 0;
        Array.Clear(Bubbles, 0, Bubbles.Length);
        if (_material != null) _material.SetVectorArray(BubblesId, Bubbles);
    }

    private static void Detach()
    {
        if (_attached != null)
        {
            _attached.RemoveCommandBuffer(DrawEvent, _draw);
            if (_restoreWater) _attached.cullingMask |= WaterMask;
        }
        _restoreWater = false;
        _attached = null;
    }

    internal static void ResetAll()
    {
        Detach();
        ClearBubbles();
        if (_unavailable) LegacyWaterSurface.ResetAll();
    }

    internal static void Release()
    {
        ResetAll();
        _draw?.Release();
        _draw = null;
        _material = null;
        _mesh = null;
        _drift = Vector2.zero;
        _lastDriftFrame = -1;
        if (_bundle != null) _bundle.Unload(true);
        _bundle = null;
    }
}
