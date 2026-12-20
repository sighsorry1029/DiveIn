# DiveIn underwater surface

The normal C# build embeds `divein_underwater` as `DiveIn.Underwater`. It does not
launch Unity or require a separate file in BepInEx. Commit the rebuilt bundle
with any changes to the shader or its generated assets.

## Rebuild the bundle

From the repository root run `.\UnitySource\Build.ps1` before building the DLL.
The script accepts `-Editor` (Unity.exe), `-Template` (Unity project root)
and `-Reference` (local Valheim asset export).
It creates or reuses the ignored `UnitySource/Project` workspace and replaces
the bundled file only after a successful Unity build. Close that project in
the editor first.

- Unity 6000.0.85f2, Windows x64, Direct3D 11 and Vulkan.
- Initial project settings: `%USERPROFILE%\Documents\vunity\ValheimTemplate`.
- Default source: `%USERPROFILE%\Documents\vunity\Valheim-1.0.32-b27032906`.
  Only two PNGs in `Assets/Texture2D` are read. Their alpha channels are packed
  into one 128×128 linear RGBA8 mask with mipmaps. Source SHA-256 values:
  - R: `DustMoteParticle.png` (256×256), `2CE52110A5D078B5141738EA4E42BB2E2D115E2D63C9900B9D9E7930A7374441`.
  - G: `bubble01.png` (64×64), `CAFC496B440BE1A879A956602C7DDE6FDCE3F474F130C4CCBA43060D7B832FC2`.
  - B/A: two deterministically scattered groups of softened bubble rings,
    baked from the same masks. All four channels share one texture lookup.
  No game prefabs, materials, audio or scripts are imported. The source
  folder is not needed when building the DLL or playing.
- `BuildUnderwater.cs` generates a 512×512 repeating two-channel slope map
  with 10 mip levels, a 4,321-vertex radial mesh and the material using
  `Underwater.shader`. The map sums 93 periodic components, tapering the
  shortest wavelengths. Only the first 32 feed the original 256×256
  single-channel light pattern on its own sampling grid.

## Runtime and checks

While diving, the game camera hides its Water layer and issues three draws
before transparent objects. The old surface rotation is only used if the
bundled effect cannot load. There is no extra camera, color copy, depth
prepass, runtime prefab lookup, particle GameObject or network object.

1. In-place absorption. In dry daylight on deferred cameras, also project
   the animated light pattern using the existing depth and normal buffers.
   Shallow, upward-facing opaque surfaces receive light, including rocks
   and swimmers. It fades by 17 m below mean water or 30 m from the camera.
   This is not a shadow or terrain-only mask. Forward rendering, night,
   wet weather and shelter keep the absorption without the extra lighting.
2. The underside of the water, with wave displacement and depth writes.
3. Depth-tested light shafts and particles share one procedural draw
   (20 ribbons and 579 particle slots). Particle colours are premultiplied
   so shafts can add light without dimming the background. One packed
   particle texture supplies the five particle effects:
   - 384 world-space motes fade out before wrapping across an 18 m field.
     Larger flakes sink and tumble; nearby motes swirl away from the swimmer.
   - Seven bubbles on entry, then 1–3 intermittently at rest or 2–4
     while swimming. The three most recent groups rise independently.
   - Eight short wake samples follow real Fast Swim motion, including
     vertical strokes. The toggle alone does not create a wake.
   - Six small clouds of sediment disperse above gentle, unpaved seabeds.
     Only the sediment uses a slope-map sample to soften its outline.
     A single short ray tests the first solid below a moving swimmer at
     most twice per second. A deck or rock blocks the terrain below it.
     The terrain check is a proxy, not an exact sand-material query.
   - Up to 80 small bubble or foam billboards in ten wind-driven patches.
     Two height samples, one at the patch and one downwind, favour steep
     waves and crests. The air plunges briefly and then rises within the
     top four metres. The layer follows the sea, not the swimmer.
     The effective wind (wind intensity × local wave depth factor) fades
     the layer in between 0.60 and 0.95. It fades out for cameras 9–16 m
     below mean water. No patch samples run in still water or at depth.

### Sun shafts

In dry daylight, the same refracted sun direction that projects caustics
defines the axis of each ribbon. Entry points drift with the water in a
36 m repeating field. Ribbons fade out before wrapping, and when the
camera approaches their axis. Only their width turns to face the eye.
Stretched samples from the existing slope map soften into coarser mip
levels below the surface. The surface depth test clips the tops; the
existing deferred depth texture softens contact with opaque geometry.
This approximates lit water, not volumetric shadows: a distant overhang
does not cast a simulated shadow along a shaft.

The renderer packs shaft intensity in `_Light.a`. It shares the caustic
weather, daylight, shelter and camera checks. It fades in from 0.5 to 3 m
below mean water and out from 13 to 28 m, and fades out as effective
wind rises from 0.32 to 0.60. Darkness reduces the available light;
Murkiness scales scattering up to its midpoint. Zero murkiness disables
shafts. There is no extra scene pass, ray marching or per-shaft CPU update.

### Particles and waves

Only the local player's submerged head enables player emissions. The bounded
histories contain world positions, not child transforms. Surfacing,
teleporting or replacing the local player clears the emission history.

The vertex shader matches the ten terms of Valheim 1.0.32's
`WaterVolume.CalcWave`, including the two wind states during a change of
direction. It reads the vanilla water material's display clock and offsets
vertices relative to the wave at the camera, since the measured waterline
already includes that wave. Three samples of the same slope map drift at
different speeds. The two shorter bands favour the wind axis; the finest
fades at grazing angles and by 34 m. The combined normal steers the sky
gradient and sunlight through Snell's window. A filtered Fresnel approximation
blends in the reflected water colour outside it. The existing background
shows through without distortion; no scene texture or ray tracing is used.

This is a local visual approximation, not a change to buoyancy. It uses
the camera's depth and Deep North factors across the mesh. The inner 9 m
use the full spectrum except at the near clip plane. Short waves fade out
first, then long swells blend into the haze by 112 m at normal draw distance.
Water without global wind and missing volumes get no wave displacement.
If a trough exposes the camera while the swimmer's eyes are submerged,
the camera moves back toward the eyes along the original view segment.
Only the near-surface case needs extra water-level checks for camera clearance.

### Waterline

While surface swimming, keep vanilla's camera height limit. Use the water
material's display time to check the camera, the four near-plane corners
and the middle of the lower edge. Without tessellation, interpolate the
three displaced vertices of the local triangle on the vanilla 32×32 grid.
If the view would cut into a wave, first reduce the clip distance to the
game's near minimum, then lift the camera only by the remaining shortfall.
Existing contact or an overhead obstruction limits this motion.

In a trough the vanilla renderer can cull an entire tile based on its
undisplaced mesh. Allow 5 m of downward displacement in the local renderer
bounds of the camera's tile and neighbours. Without tessellation, align
the stock visual tiles to the 64 m zone edges: the 64.2 m overlap samples
different heights on either side and can leave a thin slit. A single
private grid is reused across those tiles. The original mesh, transform,
colliders and buoyancy are unchanged. Skip custom renderer bounds. Restore
the bounds and mesh references on zone changes or when leaving the surface
view unless another writer replaced them. No extra draw pass is added.

During a dive, if the eyes are still above water the camera has to descend
6 cm to enter the underwater view. Stay in it until the camera resurfaces.
Submerged eyes bypass this entry band.

### Underwater visibility

`Underwater Darkness` and `Underwater Murkiness` are independent server-synced
sliders in Player Diving (0–1, default 0.5). Zero disables depth dimming or
added water fog respectively; weather fog and the base underwater tint remain.
At the defaults, daylight above a 15% floor halves every 55 m. Water adds
`0.045 + 0.145 * depth / (depth + 80)` to the current weather density.
The floor applies to the multiplier, not to the final screen brightness.
Only optical depth is smoothed. The waterline, wave geometry, camera
clearance and seabed projection continue to use the current water level.
Both the regular fog and Valheim's directional sun fog are restored on exit
unless another writer has already changed them.

The water column uses world-space view elevation, not screen height.
Upward scatter peaks at 55 m at the defaults; looking down progressively
darkens distant water. The horizon and the nearest 5 m are unchanged.
The effect scales back at night and stops when either slider is zero.
The surface applies it to its distant haze. Deferred rendering also uses
the existing camera depth for distant opaque objects; Forward keeps the
surface effect only and does not request a depth texture.

To exercise the installed game's local test runtime, initialize Valheim Test
Manager with `vtm.exe init <absolute project path>` once on a fresh checkout.
Then, in a separate PowerShell session at the project root:

```powershell
dotnet build DiveIn.sln -c Debug -p:DeployToGame=true
$env:DiveInUnderwaterProbe = '1'
.\GameTest\Run.ps1 -Mode Client -Dll (Resolve-Path .\bin\Debug\DiveIn.dll).Path
```

The opt-in probe is compiled into the offline test host only. For a separate
waterline test, also set `$env:DiveInWaterline = '30'` before running the
client (the value sets the simulated frame rate). To repeat without
tessellation also set `$env:DiveInCoarseWater = '1'`. Neither setting is
saved. Unset both for the full underwater test.

The waterline sweep renders just the Water layer over
magenta at five zoom distances and two aspect ratios during ThunderStorm.
It checks the bottom 12 rows against the uncorrected pose, clip and tile
bounds in the same frame. The 16:9 pass also rotates the camera through
a full turn. Look for `gaps=0/900`, a nonzero `original` count and
`WATERLINE RESTORE PASS` on diving. The first lift above 10 cm also tests
a low obstacle and an already overlapping camera (`CAMERA BLOCKER PASS`).

For the full underwater test, inspect
`GameTest/captures/<run id>` for horizon seams, clear/storm/night lighting,
shallow and deep dives and return to the surface. Check the matching
`logs/<run id>/Client/world.log` for three `GPU WAVE PASS` lines (clear,
storm and reversing wind), `DIVEIN SURFACE PASS` and `COMPLETE status=PASS`.
The probe brackets the rendered height at 12 mesh vertices at 2, 5 and 8 m
with an orthographic far plane 5 cm either side of the expected height.
The `TROUGH` line records exposure before camera correction in a 480-frame
storm sweep. No raw exposure, or any exposure after correction while the
swimmer is submerged, fails the run. `OPTICS storm` compares physical and
filtered depth variation. `FOG PASS` checks repeat updates, weather changes
and restoration when another writer has taken over.
Compare `near_up` and `storm_near_up` for highlights at the same heading.
`AERATION` compares patch origins with the local vanilla wave. Compare
`storm_up`, `storm_near_up`, `storm_shallow` with their `_baseline` shots
to see the contribution of the storm layer only.
The probe checks the slope, caustic and packed particle textures.
`STORM FADE PASS` checks the storm weight at 8, 12.5 and 17 m using a fixed
wave and wind state. `WINDOW PASS`
compares black and white backgrounds behind a flat surface at two angles to
verify transmission overhead and its absence at grazing angles.
The two CPU samples exclude rendering and readback. The first repeats
the camera update in one frame. The second advances the particle clock
at 60 Hz with simulated motion near the bottom, including the cost of
moving the test transform. Neither is a GPU or whole-frame benchmark.
The test camera and capture targets are not part of the mod.

Two additional opt-in checks use the same host and `DiveInUnderwaterProbe`:

- Run with `-Mode Pair` to verify the offline client takes both settings
  from the dedicated server. Look for `OPTICS SYNC PASS` on both sides.
- To test a deep ocean, set `$env:DiveInUnderwaterOcean` to an absolute path
  to a trusted local `CustomOceanTerrain.dll` before running `-Mode Client`.
  The test host loads that plugin in the isolated game only and sets basin
  depths to 150 m in memory. Compare `depth_*` along the slope, `open_*`
  at fixed horizontal coordinates, and the slider and point-light samples.
  The `open_*_baseline` shots disable only the vertical contrast.
  Unset the variable to return to the ordinary surface checks. Neither the
  mod nor its normal test run requires CustomOceanTerrain.

Inspect `shelf` (entry), `settled` (idle) and `down` (deep bottom) against
their `_baseline` captures. The latter disable just the new effects. Use
`PIXELS` for an isolated GPU check: the test host renders the two shader
passes against white and black to avoid post-processing jitter. Check
`PARTICLE PASS` for idle and moving bubbles, simulated horizontal and
vertical strokes, combat suppression and wake spacing. `SEABED PASS`
checks sampling distance and solid colliders over a real seabed. The probe
supplies an English locale in memory for the isolated offline host.
`LIGHT PASS` checks that a forward camera or missing volume disables
caustics and shafts, that deep water disables shafts, and that normal
deferred lighting recovers. This tests the material parameters, not a
complete forward-mode playthrough.

Compare `rays`, `level`, `up`, `shallow` and `deep` with their matching
`_baseline` images. Only shafts are disabled in those controls. The
`PIXELS rays` probe suppresses all particles and measures shaft coverage
against black. Its target has no surface depth attachment, so the count
is a diagnostic, not a measurement of screen coverage or GPU time.

For an optional 8-second clip, set `$env:DiveInUnderwaterShelfEncoder` to
the absolute path of the local Valheim Test Manager's `tools/ffmpeg/ffmpeg.exe`
before starting the probe. The offline client idles near the bottom, swims
normally and then with Fast Swim, coasts and looks up. It checks movement,
wake and sediment, saves `normal`, `wake` and `silt` and streams 192 frames
directly to `shelf.mp4`. Here the matching `_baseline` shots suppress only
sediment (`normal`, `silt`) or the wake (`wake`).
Leave this variable unset for ordinary checks.

Optional: set `$env:DiveInUnderwaterMovie` to `'1'` for the storm or
`'rays'` for a slow pan toward the sun (12 seconds at 24 fps). Both clips
run after the waterline sweep so they do not shift the tested waves.
Encode `storm.mjpeg` or `rays.mjpeg` using FFmpeg with `-f mjpeg -framerate 24`
before the input argument. Leave this variable unset for normal checks.

For an optional deferred-rendering diagnostic, `$env:DiveInUnderwaterInputs = '1'`
samples the existing resolved depth and G-buffer normals during the downward
shot. The two `INPUT` lines compare the normal view with SSAO, depth of field
and sun shafts disabled. Only the offline host copies these buffers.
