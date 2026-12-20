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
    private static readonly int ColumnId = Shader.PropertyToID("_WaterColumn");
    private static readonly int AerationId = Shader.PropertyToID("_Aeration");
    private static readonly int BubblesId = Shader.PropertyToID("_Bubbles");
    private static readonly int BubbleCountsId = Shader.PropertyToID("_BubbleCounts");
    private static readonly int WakeId = Shader.PropertyToID("_Wake");
    private static readonly int WakeFlowId = Shader.PropertyToID("_WakeFlow");
    private static readonly int SiltId = Shader.PropertyToID("_Silt");
    private static readonly int SiltFlowId = Shader.PropertyToID("_SiltFlow");
    private static readonly int SwimmerId = Shader.PropertyToID("_Swimmer");
    private static readonly int BottomMask = LayerMask.GetMask("terrain", "Default", "Default_small", "static_solid", "piece");
    // Match the fixed ranges in vertParticle. Only player emissions need
    // histories; the final light ribbons have no per-instance CPU state.
    private const int Breaths = 3, Strokes = 8, Clouds = 6;
    private const int FoamPatches = 10;
    private const int ShaftCount = 20;
    private const int ParticleCount = 384 + Breaths * 7 + Strokes * 8 + Clouds * 5 + FoamPatches * 8 + ShaftCount;
    private static readonly Vector4[] Aeration = new Vector4[FoamPatches];
    private static readonly Vector4[] Bubbles = new Vector4[Breaths];
    private static readonly Vector4[] Wake = new Vector4[Strokes], WakeFlow = new Vector4[Strokes];
    private static readonly Vector4[] Silt = new Vector4[Clouds], SiltFlow = new Vector4[Clouds];
    private static readonly System.Random BubbleRandom = new();
    private static Player? _swimmer;
    private static Vector4 _bubbleCounts;
    private static int _nextBurst, _nextStroke, _nextCloud;
    private static float _nextBubbleTime, _nextBottomCheck, _lastUpdate, _disturbance;
    private static Vector3 _lastPosition;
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
        _draw.DrawProcedural(Matrix4x4.identity, _material, 2, MeshTopology.Triangles, ParticleCount * 6);
    }

    // The top mesh uses the smoothed material clock, not the physics clock
    // used for buoyancy. Read the same wave on either side of the waterline.
    internal static bool TryGetDisplayWave(WaterVolume? volume, Vector3 point, out Vector4 waves)
    {
        waves = Vector4.zero;
        if (volume == null || !volume.m_useGlobalWind || volume.m_waterSurface == null) return false;
        Material top = volume.m_waterSurface.sharedMaterial;
        if (top == null) return false;

        float time = top.GetFloat(WaterTimeId);
        float strength = Mathf.Clamp01(volume.Depth(point));
        float large = 1f - (float)WorldGenerator.DeepNorthWaveFade(point.x, point.z);
        waves = new Vector4(time, volume.CalcWave(point, strength, time, 1f, large), strength, large);
        return true;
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
        Vector3 windDir = Vector3.zero;
        if (env != null && TryGetDisplayWave(volume, eye, out waves))
        {
            wind = Mathf.Clamp01(env.GetWindIntensity()) * waves.z;
            windDir = env.GetWindDir();
            if (_lastDriftFrame != Time.frameCount)
            {
                // Integrate drift, not time * changing wind, so a turn cannot jump the texture.
                _drift += new Vector2(windDir.x, windDir.z) * (wind * Time.deltaTime);
                _lastDriftFrame = Time.frameCount;
            }
        }
        Color haze = RenderSettings.fogColor;
        Color sunHaze = UnderwaterVisualState.SunFog;
        Color illumination = RenderSettings.ambientLight * 0.7f;
        if (lit) illumination += sun!.color * (0.36f * sunPower);
        illumination *= new Color(0.69f, 0.95f, 1f);
        // Red fades first. Use the same light curve for the colour shift so
        // Darkness = 0 keeps the shallow tint, even when the fog is also off.
        // Preserve local lights instead of multiplying the whole scene by daylight.
        Color absorption = new Color(
            0.24f + 0.35f * brightness * brightness * brightness,
            0.48f + 0.34f * brightness,
            0.70f + 0.22f * Mathf.Sqrt(brightness));
        if (QualitySettings.activeColorSpace == ColorSpace.Linear)
        {
            haze = haze.linear;
            sunHaze = sunHaze.linear;
            illumination = illumination.linear;
            absorption = absorption.linear;
        }
        illumination *= brightness;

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
        _material.SetVector(SunId, new Vector4(towardSun.x, towardSun.y, towardSun.z, sunPower));

        PlayerDiveController? diver = PlayerDiveController.LocalInstance;
        if (diver != null && (diver.Player == null || diver.Player.IsTeleporting())) diver = null;
        // Reuse the deferred camera's existing textures. Never request a depth
        // prepass or light the bottom with the directional light used for the moon.
        bool deferred = camera.actualRenderingPath == RenderingPath.DeferredShading;
        float focus = 0f;
        if (diver != null && volume != null && env != null && sunPower > 0f &&
            EnvMan.IsDaylight() && !EnvMan.IsWet() && !diver.Player.InShelter() &&
            !Character.InInterior(eye) && deferred)
        {
            focus = brightness * sunPower * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.95f, wind)));
        }
        float now = Time.time;
        float meanDepth = depth - waves.y;
        _material.SetVector(AmbientFxId, new Vector4(focus, now, brightness, meanDepth));
        // The moon also drives m_dirLight. Fade through dawn/dusk rather
        // than treating a high moon as daylight.
        float day = env == null ? 0f : Mathf.SmoothStep(0f, 1f,
            Mathf.InverseLerp(0.31f, 0.19f, Mathf.Abs(env.GetDayFraction() - 0.5f)));
        float murkiness = ServerSyncModTemplatePlugin._underwaterMurkiness.Value;
        var (up, down) = UnderwaterVisualState.DirectionalLight(brightness, murkiness, day);
        // Alpha is unused by the surface. Share the caustic light gate, then
        // fade the suspended light near the waterline, in rough seas and at depth.
        illumination.a = focus * day * Mathf.Clamp01(2f * murkiness)
            * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.5f, 3f, meanDepth))
            * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(28f, 13f, meanDepth))
            * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.6f, 0.32f, wind));
        _material.SetVector(LightId, illumination);
        float storm = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.6f, 0.95f, wind))
            * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(9f, 16f, meanDepth)));
        _material.SetVector(ColumnId, new Vector4(up, down, deferred ? 1f : 0f, storm));
        if (storm > 0f && volume != null)
            UpdateAeration(volume, eye, meanDepth, waves, windDir);
        UpdateParticles(diver, now);
    }

    // Ten wind-advected groups in world space. Sample the same wave clock,
    // depth factor and northern fade as the surface, not the player's Y.
    private static void UpdateAeration(WaterVolume volume, Vector3 eye, float meanDepth, Vector4 waves, Vector3 windDir)
    {
        for (int i = 0; i < FoamPatches; i++)
        {
            // Two incommensurate steps distribute the patches without rows.
            float x = Mathf.Repeat(i * 12.078f + _drift.x * 0.7f - eye.x, 16f) - 8f;
            float z = Mathf.Repeat(i * 9.117f + _drift.y * 0.7f - eye.z, 16f) - 8f;
            float r2 = x * x + z * z;
            if (r2 >= 64f)
            {
                Aeration[i] = Vector4.zero;
                continue;
            }

            Vector3 p = eye + new Vector3(x, 0f, z);
            float crest = volume.CalcWave(p, waves.z, waves.x, 1f, waves.w);
            float ahead = volume.CalcWave(p + windDir, waves.z, waves.x, 1f, waves.w);
            float breaking = Mathf.Clamp01(0.45f + 0.13f * crest + 0.52f * Mathf.Abs(crest - ahead));
            float fade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(36f, 64f, r2));
            Aeration[i] = new Vector4(x, meanDepth + crest, z, breaking * fade);
        }
        _material!.SetVectorArray(AerationId, Aeration);
    }

    private static void UpdateParticles(PlayerDiveController? diver, float now)
    {
        if (diver == null || !diver.IsHeadUnderwater())
        {
            ClearParticles();
            return;
        }

        Player player = diver.Player;
        Vector3 feet = player.transform.position;
        if (!ReferenceEquals(_swimmer, player) || now < _lastUpdate || (feet - _lastPosition).sqrMagnitude > 36f)
            ClearParticles();
        bool entry = ReferenceEquals(_swimmer, null);
        if (!entry && now == _lastUpdate) return;
        float dt = entry ? 0f : now - _lastUpdate;
        _swimmer = player;
        _lastPosition = feet;
        _lastUpdate = now;

        Vector3 velocity = player.GetVelocity();
        float speed = velocity.magnitude;
        bool swimming = speed >= 0.45f && diver.HasSwimInput() && !diver.IsMovementSuppressedForCombat();
        Vector3 head = player.GetHeadPoint();
        Vector3 center = Vector3.Lerp(feet, head, 0.63f);
        _disturbance = Mathf.MoveTowards(_disturbance, swimming ? Mathf.Clamp01(speed / 4f) : 0f, dt * 3f);
        _material!.SetVector(SwimmerId, new Vector4(center.x, center.y, center.z, _disturbance));

        // One entry puff, then intermittent small groups even at rest.
        // Local randomness must not advance the game's random sequence.
        if (entry || now >= _nextBubbleTime)
        {
            Vector3 origin = head + player.transform.forward * 0.13f;
            Bubbles[_nextBurst] = new Vector4(origin.x, origin.y, origin.z, now);
            _bubbleCounts[_nextBurst] = entry ? 7 : BubbleRandom.Next(1, 4) + (swimming ? 1 : 0);
            _material.SetVectorArray(BubblesId, Bubbles);
            _material.SetVector(BubbleCountsId, _bubbleCounts);
            _nextBurst = (_nextBurst + 1) % Breaths;
            float jitter = (float)BubbleRandom.NextDouble();
            _nextBubbleTime = now + (swimming ? 0.85f + jitter * 0.8f : 1.55f + jitter * 1.35f);
        }

        if (!swimming) return;
        // Distance spacing at ordinary speeds, with a hard rate cap.
        // Query encumbrance and stamina only when a sample is due.
        Vector4 last = Wake[(_nextStroke + Strokes - 1) % Strokes];
        bool stroke = last.w == 0f || (now - last.w >= 0.1f && (center - (Vector3)last).sqrMagnitude >= 0.16f);
        if (!stroke && now < _nextBottomCheck) return;
        bool fast = speed >= 1f && diver.IsFastSwimEnabled() && player.HaveStamina();
        Vector3 direction = velocity / speed;
        if (fast && stroke)
        {
            Wake[_nextStroke] = new Vector4(center.x, center.y, center.z, now);
            WakeFlow[_nextStroke] = new Vector4(direction.x, direction.y, direction.z, Mathf.Clamp01(speed / 5f));
            _material.SetVectorArray(WakeId, Wake);
            _material.SetVectorArray(WakeFlowId, WakeFlow);
            _nextStroke = (_nextStroke + 1) % Strokes;
        }

        if (now < _nextBottomCheck) return;
        _nextBottomCheck = now + (fast ? 0.52f : 0.78f);
        if (!TryGetSeabed(feet, out Vector3 bottom)) return;
        float strength = (fast ? 1f : 0.58f) * Mathf.Clamp01((1.45f - (feet.y - bottom.y)) / 1.1f);
        Silt[_nextCloud] = new Vector4(bottom.x, bottom.y, bottom.z, now);
        SiltFlow[_nextCloud] = new Vector4(direction.x, 0f, direction.z, strength);
        _material.SetVectorArray(SiltId, Silt);
        _material.SetVectorArray(SiltFlowId, SiltFlow);
        _nextCloud = (_nextCloud + 1) % Clouds;
    }

    private static bool TryGetSeabed(Vector3 feet, out Vector3 bottom)
    {
        // Test the nearest solid, not just terrain through a floor or boulder.
        bottom = default;
        if (!Physics.Raycast(feet + Vector3.up * 0.35f, Vector3.down, out var hit, 1.8f,
                BottomMask, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.86f ||
            !hit.collider.TryGetComponent<Heightmap>(out var ground)) return false;

        // Vanilla uses GenericGround for ocean terrain. Match IsCleared's
        // half-texel offset; the blue paint channel denotes stone paving.
        Texture2D paint = ground.GetPaintMask();
        if (paint == null || !paint.isReadable) return false;
        Vector3 point = hit.point;
        if (ground.GetGroundMaterial(hit.normal, point) is not (FootStep.GroundMaterial.GenericGround
                or FootStep.GroundMaterial.Mud or FootStep.GroundMaterial.Grass) ||
            ground.GetPaintMask(point - new Vector3(0.5f, 0f, 0.5f)).b > 0.5f) return false;
        bottom = point;
        return true;
    }

    private static void ClearParticles()
    {
        if (ReferenceEquals(_swimmer, null)) return;
        _swimmer = null;
        _nextBurst = _nextStroke = _nextCloud = 0;
        _nextBottomCheck = _disturbance = 0f;
        _bubbleCounts = Vector4.zero;
        Array.Clear(Bubbles, 0, Breaths);
        Array.Clear(Wake, 0, Strokes);
        Array.Clear(Silt, 0, Clouds);
        if (_material == null) return;
        _material.SetVector(SwimmerId, Vector4.zero);
        _material.SetVector(BubbleCountsId, _bubbleCounts);
        _material.SetVectorArray(BubblesId, Bubbles);
        _material.SetVectorArray(WakeId, Wake);
        _material.SetVectorArray(SiltId, Silt);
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
        ClearParticles();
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
