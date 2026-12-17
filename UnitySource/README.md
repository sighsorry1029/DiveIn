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
  into one 128×128 RG8 mask with mipmaps. Source SHA-256 values:
  - R: `DustMoteParticle.png` (256×256), `2CE52110A5D078B5141738EA4E42BB2E2D115E2D63C9900B9D9E7930A7374441`.
  - G: `bubble01.png` (64×64), `CAFC496B440BE1A879A956602C7DDE6FDCE3F474F130C4CCBA43060D7B832FC2`.
  No game prefabs, materials, audio or scripts are imported. The source
  folder is not needed when building the DLL or playing.
- `BuildUnderwater.cs` generates a 256×256 repeating RG slope map with mipmaps,
  a 4,321-vertex radial mesh and the material using `Underwater.shader`.
  It also bakes a 256×256 single-channel light pattern from the first 32
  slope components by accumulating refracted rays on a periodic grid.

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
3. Depth-tested billboards in one procedural draw. A wrapping 18 m field
   holds 384 world-space motes; individual motes fade out before wrapping.
   One burst of seven bubbles rises on submersion. Fast swimming with
   movement and stamina can emit more every 0.8 s. Only three short
   bursts are retained. Leaving the underwater view clears their origins.

The vertex shader matches the ten terms of Valheim 1.0.32's
`WaterVolume.CalcWave`, including the two wind states during a change of
direction. It reads the vanilla water material's display clock and offsets
vertices relative to the wave at the camera, since the measured waterline
already includes that wave. Analytical slopes steer the light window and
reflection; two scrolling samples of the same texture add fine ripples.

This is a local visual approximation, not a change to buoyancy. It uses
the camera's depth and Deep North factors across the mesh. The inner 9 m
use the full spectrum except at the near clip plane. Short waves fade out
first, then long swells blend into the haze by 112 m at normal draw distance.
Water without global wind and missing volumes get no wave displacement.
If a trough exposes the camera while the swimmer's eyes are submerged,
the camera moves back toward the eyes along the original view segment.
Only the near-surface case needs additional water-level samples.

To exercise the installed game's local test runtime, initialize Valheim Test
Manager with `vtm.exe init <absolute project path>` once on a fresh checkout.
Then, in a separate PowerShell session at the project root:

```powershell
dotnet build DiveIn.sln -c Debug -p:DeployToGame=true
$env:DiveInUnderwaterProbe = '1'
.\GameTest\Run.ps1 -Mode Client -Dll (Resolve-Path .\bin\Debug\DiveIn.dll).Path
```

The opt-in probe is compiled into the offline test host only. Inspect
`GameTest/captures/<run id>` for horizon seams, clear/storm/night lighting,
shallow and deep dives and return to the surface. Check the matching
`logs/<run id>/Client/world.log` for three `GPU WAVE PASS` lines (clear,
storm and reversing wind), `DIVEIN SURFACE PASS` and `COMPLETE status=PASS`.
The probe brackets the rendered height at 12 mesh vertices at 2, 5 and 8 m
with an orthographic far plane 5 cm either side of the expected height.
The `TROUGH` line records exposure before camera correction in a 480-frame
storm sweep. A corrected exposure while the swimmer is submerged fails the run.
The CPU update sample excludes rendering and readback. The test camera and
capture targets are not part of the mod.

Inspect `shelf` (entry), `settled` (idle) and `down` (deep bottom) against
their `_baseline` captures. The latter disable just the new effects. Use
`PIXELS` for an isolated GPU check: the test host renders the two shader
passes against white and black to avoid post-processing jitter. Check
`BUBBLE PASS` for simulated horizontal and vertical movement and cooldown.
`LIGHT PASS` checks that a forward camera or missing volume disables
caustics and the normal deferred lighting recovers. This tests the material
parameters, not a complete forward-mode playthrough.

For an optional 8-second clip, set `$env:DiveInUnderwaterShelfEncoder` to
the absolute path of the local Valheim Test Manager's `tools/ffmpeg/ffmpeg.exe`
before starting the probe. The offline client simulates forward input and
Fast Swim, checks for movement and repeated bubbles and streams 192 frames
directly to `shelf.mp4`. Leave this variable unset for ordinary checks.

Optional: set `$env:DiveInUnderwaterMovie = '1'` in the same test session
before running the probe to record 12 seconds of the storm at 24 fps.
Encode the resulting `storm.mjpeg` using FFmpeg with `-f mjpeg -framerate 24`
before the input argument. Leave this variable unset for normal checks.

For an optional deferred-rendering diagnostic, `$env:DiveInUnderwaterInputs = '1'`
samples the existing resolved depth and G-buffer normals during the downward
shot. The two `INPUT` lines compare the normal view with SSAO, depth of field
and sun shafts disabled. Only the offline host copies these buffers.
