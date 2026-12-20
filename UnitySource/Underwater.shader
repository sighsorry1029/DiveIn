Shader "Hidden/DiveIn/Underwater"
{
    Properties
    {
        [NoScaleOffset] _Slopes ("Wave slopes", 2D) = "gray" {}
        [NoScaleOffset] _Caustics ("Light convergence", 2D) = "black" {}
        [NoScaleOffset] _Particles ("Mote and bubble opacity", 2D) = "black" {}
    }
    SubShader
    {
        CGINCLUDE
        float4 _WaterColumn; // upward scatter, downward loss, scene depth available, storm

        // Horizontal displacement toward the sun per metre below the surface.
        // Use the same refraction for shafts and their seabed projection.
        float2 sunSlope(float3 sun)
        {
            return sun.xz * (0.75 * rsqrt(0.4375 + 0.5625 * sun.y * sun.y));
        }

        // The horizon remains the reference colour. Use world elevation
        // rather than screen Y so the gradient stays put when looking up.
        half3 columnTint(float elevation, float distanceToEye)
        {
            half up = max(0, elevation) * _WaterColumn.x;
            half down = max(0, -elevation) * _WaterColumn.y;
            half weight = (1.7 - 0.7 * abs(elevation)) * smoothstep(5, 21, distanceToEye);
            return 1 + weight * (up * half3(0.48, 1.05, 1.02) - down * half3(0.72, 1.06, 1));
        }
        ENDCG

        Pass
        {
            // Draw only for the diving camera, after opaque fog but before weather and water.
            Cull Back ZTest LEqual ZWrite On
            Blend One OneMinusSrcAlpha
            ColorMask RGB

            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _Slopes;
            float4 _Surface;   // eye depth, extinction, wind strength, radial scale
            float4 _Waves;     // vanilla display time, height at eye XZ, depth factor, northern fade
            float2 _Drift;
            float4 _GlobalWind1, _GlobalWind2;  // supplied by EnvMan, as on Custom/Water
            float _GlobalWindAlpha;
            float4 _Haze;
            float4 _SunHaze;
            float4 _Sun;       // direction toward the light, intensity
            float4 _Light;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 offset : TEXCOORD0;
                float4 uv : TEXCOORD1;
                float2 waveNormal : TEXCOORD2;
                float2 fineUV : TEXCOORD3;
            };

            // WaterVolume.CreateWave, with the two horizontal components of the
            // unnormalized upward normal (-dh/dx, -dh/dz) evaluated analytically.
            float3 wave(float2 xz, float2 direction, float speed, float frequency, float sharpness)
            {
                float2 d = direction * rsqrt(max(dot(direction, direction), 1e-10));
                float2 across = float2(d.y, -d.x);
                float2 phase = (_Waves.x / 20.0 * speed) * float2(1, 0.123)
                    + float2(-dot(xz, d), dot(xz, across) * 0.13123) * frequency;
                float2 s, c, h, dh;
                sincos(phase, s, c);
                sincos(phase - sharpness * c, h, dh);
                h = 0.5 + h * 0.5;
                dh *= 0.5 * (1.0 + sharpness * s);
                float2 n = frequency * (d * (dh.x * h.y) - across * (0.13123 * dh.y * h.x));
                return float3(h.x * h.y - 0.2, n);
            }

            float3 sea(float2 xz, float radius)
            {
                if (_Waves.z <= 0 || radius >= 112) return 0;
                // Only the first direction follows the wind. Blend wave heights, not
                // directions: opposite winds must not cancel out during a transition.
                float a = _GlobalWind1.w * (1 - _GlobalWindAlpha);
                float b = _GlobalWind2.w * _GlobalWindAlpha;
                float3 swell = wave(xz, _GlobalWind1.xz, 10, 0.04, 0.5) * a;
                if (b > 0) swell += wave(xz, _GlobalWind2.xz, 10, 0.04, 0.5) * b;
                float3 fixedDir = 6 * wave(xz, float2(1.0312, 0.312), 14.123, 0.08, 0.5)
                                + 4 * wave(xz, float2(-0.123, 1.12), 22.312, 0.1, 0.5)
                                + 2 * wave(xz, float2(0.423, 0.124), 31.42, 0.2, 0.5);
                fixedDir += (1 - smoothstep(28, 54, radius))
                          * wave(xz, float2(0.123, -0.64), 35.42, 0.4, 0.5);
                float3 result = (8 * swell + fixedDir * (a + b)) * _Waves.w;
                if (radius < 20)
                {
                    float3 chop = 0.8 * _Waves.w * wave(xz, float2(-0.523, -0.64), 38.1223, 1.0, 0.7)
                                + 0.6 * wave(xz, float2(0.223, 0.74), 41.1223, 1.2, 0.8)
                                + 0.4 * wave(xz, float2(0.923, -0.24), 51.5123, 1.3, 0.9)
                                + 0.3 * wave(xz, float2(-0.323, 0.44), 54.2, 1.3, 0.9)
                                + 0.2 * wave(xz, float2(0.5312, -0.812), 56.123, 1.5, 0.9);
                    result += chop * ((1 - smoothstep(9, 20, radius)) * (a + b));
                }
                return result * _Waves.z;
            }

            Varyings vert(float4 vertex : POSITION)
            {
                Varyings o;
                o.offset = vertex.xyz * float3(_Surface.w, _Surface.x, _Surface.w);
                float3 world = _WorldSpaceCameraPos + o.offset;
                float radius = length(vertex.xz);
                float3 shape = sea(world.xz, radius);
                float fade = 1 - smoothstep(60, 112, radius);
                // Local depth already includes the camera's crest. Use only differences.
                // Keep the near plane covered even just below a steep breaking wave.
                float nearFade = smoothstep(_ProjectionParams.y, 2 * _ProjectionParams.y, radius * _Surface.w);
                o.offset.y += (shape.x - _Waves.y) * fade * nearFade;
                o.waveNormal = shape.yz * fade;
                world.y = _WorldSpaceCameraPos.y + o.offset.y;
                o.position = UnityWorldToClipPos(world);

                // Advect all bands with the integrated wind. Rotating the coordinates
                // with each wind change would slide the surface far from world zero.
                float2 crossWave = world.xz - _Drift * 0.32;
                float2 fine = world.xz - _Drift * 0.18;
                o.uv.xy = (world.xz - _Drift * 0.56) * 0.043 + _Time.y * float2(0.004, 0.002);
                o.uv.zw = float2(crossWave.y, -crossWave.x) * 0.107 + _Time.y * float2(-0.006, 0.004);
                o.fineUV = (fine * 0.8 + float2(fine.y, -fine.x) * 0.6) * 0.213
                         + _Time.y * float2(0.003, -0.005);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float distanceToWater = max(length(i.offset), 0.001);
                float3 ray = i.offset / distanceToWater;
                half wind = _Surface.z;
                half2 swell = tex2D(_Slopes, i.uv.xy).rg * 2 - 1;
                half2 ripple = tex2D(_Slopes, i.uv.zw).rg * 2 - 1;
                half2 fine = tex2D(_Slopes, i.fineUV).rg * 2 - 1;
                // Rotate the derivatives back to world XZ. Only the short ripples
                // favour the wind axis; blend both projections even on a 180° turn.
                fine = fine * 0.8 + half2(-fine.y, fine.x) * 0.6;
                half detail = (1 - smoothstep(6, 34, distanceToWater)) * saturate(ray.y * 3);
                half2 chop = half2(-ripple.y, ripple.x) + fine * (0.72 * detail);
                half2 along = lerp(_GlobalWind1.xz * dot(chop, _GlobalWind1.xz),
                                   _GlobalWind2.xz * dot(chop, _GlobalWind2.xz), _GlobalWindAlpha);
                half2 slope = i.waveNormal + swell * (0.14 + 0.08 * wind)
                            + chop * (0.065 + 0.04 * wind) + along * (0.09 * wind);
                half3 normal = normalize(half3(slope.x, 1, slope.y));

                // Snell's window, looking out from water. Filter its critical edge
                // over the pixel footprint so tiny facets don't flash on and off.
                const float eta = 4.0 / 3.0;
                float cosI = saturate(dot(ray, normal));
                float k = 1 - eta * eta * (1 - cosI * cosI);
                float edge = clamp(fwidth(k) * 0.65, 0.035 + wind * 0.045, 0.24);
                float cosT = sqrt(max(0, k));
                float3 air = eta * ray + (cosT - eta * cosI) * normal;
                // Schlick for the denser-to-rarer direction uses the outgoing cosine.
                half grazing = 1 - sqrt(max(k, edge * 0.25));
                half g2 = grazing * grazing;
                half window = smoothstep(-edge, edge, k) * 0.98 * (1 - g2 * g2 * grazing);

                // The underside reflects darker deep water or brighter horizon haze.
                // Keep some scattered light even on steep, back-facing storm facets.
                half horizon = saturate(1 + reflect(ray, normal).y);
                half facing = saturate(0.5 + 2.8 * (cosI - ray.y) + 0.22 * swell.x
                                     + 0.34 * dot(chop, _Sun.xz));
                half3 reflected = _Haze.rgb * (0.44 + 0.22 * horizon + 0.32 * facing)
                                + _Light.rgb * (0.055 + 0.27 * facing + 0.075 * wind);
                half3 sky = lerp(_SunHaze.rgb, _Light.rgb, 0.48 + 0.52 * saturate(air.y));
                sky *= 0.72 + 0.62 * facing;
                // Refracted sunlight breaks into highlights on individual ripples.
                float miss = 1 - saturate(dot(air, _Sun.xyz));
                float width = 0.003 + min(0.009, 0.5 * fwidth(miss));
                half sparkle = saturate(1 - miss / width);
                half glow = exp2(-miss * 20) * (0.24 + 0.66 * facing) + sparkle * sparkle * (0.006 / width);
                half3 surface = lerp(reflected, sky + _Light.rgb * (_Sun.w * glow), window);

                half3 haze = lerp(_Haze.rgb, _SunHaze.rgb, saturate(dot(ray, _Sun.xyz)));
                haze *= columnTint(ray.y, distanceToWater);
                half travel = exp2(-distanceToWater * _Surface.y);
                // A nearby trough can be below eye level. Only fade grazing
                // angles into the horizon once we are beyond the close waves.
                travel *= lerp(1, smoothstep(0, 0.16, ray.y), smoothstep(6, 28, distanceToWater));
                travel *= 1 - smoothstep(100, 180, distanceToWater / _Surface.w);
                // The existing scene contributes in place, without a color copy.
                // Suppress the undistorted sun disc behind the refracted highlight.
                half direct = smoothstep(0.986, 0.998, dot(ray, _Sun.xyz));
                half transmit = 0.24 * window * travel * (1 - direct * saturate(_Sun.w * 8));
                return half4(lerp(haze, surface, travel) - sky * transmit, 1 - transmit);
            }
            ENDCG
        }

        // The seabed and swimmer are opaque and normally still lit as if in air.
        // Multiply in place. Reuse deferred depth for distant water and
        // sample world normals only on potential caustic receivers.
        Pass
        {
            Cull Off ZTest Always ZWrite Off
            Blend DstColor Zero
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertAbsorb
            #pragma fragment absorb
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _CameraGBufferTexture2;
            sampler2D _Caustics, _Slopes;
            half4 _Absorption;
            float4 _AmbientFx; // daylight, time, visibility, depth below mean water
            float4 _Sun;
            float2 _Drift;

            struct FullScreen
            {
                float4 position : SV_POSITION;
                float3 ray : TEXCOORD0;
            };
            FullScreen vertAbsorb(uint id : SV_VertexID)
            {
                FullScreen o;
                o.position = float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
                float3 view = float3(o.position.xy / float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11), -1);
                o.ray = mul(view, (float3x3)UNITY_MATRIX_V);
                return o;
            }
            half4 absorb(FullScreen i) : SV_Target
            {
                // Beyond 17 m + the 30 m view radius no receiver can be lit.
                // The water column, unlike caustics, is still visible there.
                bool caustics = _AmbientFx.x > 0 && _AmbientFx.w < 47;
                UNITY_BRANCH if (_WaterColumn.z == 0 || (!caustics && _WaterColumn.y == 0))
                    return _Absorption;
                float2 uv = i.position.xy / _ScreenParams.xy;
                float3 delta = i.ray * LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
                float distanceToEye = max(length(delta), 0.001);
                half3 tint = _Absorption.rgb * columnTint(delta.y / distanceToEye, distanceToEye);
                UNITY_BRANCH if (!caustics) return half4(tint, 1);
                float depth = _AmbientFx.w - delta.y;
                float visibility = smoothstep(0, 0.6, depth) * (1 - smoothstep(3, 17, depth))
                                 * (1 - smoothstep(100, 900, dot(delta, delta)));
                UNITY_BRANCH if (visibility <= 0) return half4(tint, 1);
                half3 normal = tex2D(_CameraGBufferTexture2, uv).rgb * 2 - 1;
                visibility *= smoothstep(0.25, 0.8, normal.y) * saturate(dot(normal, _Sun.xyz));

                // Project towards the refracted sun. The receiver stays anchored
                // to the world as the camera rolls, or rides up and down a swell.
                float2 p = _WorldSpaceCameraPos.xz + delta.xz + depth * sunSlope(_Sun.xyz);
                float t = _AmbientFx.y;
                float2 warp = tex2Dbias(_Slopes, float4(p * 0.044 + t * float2(0.011, -0.016), 0, 3)).rg - 0.5;
                p -= _Drift * 0.22;
                half a = tex2D(_Caustics, p * 0.105 + warp * 0.090 + t * float2(0.017, 0.007)).r;
                half b = tex2D(_Caustics, float2(-p.y, p.x) * 0.149 - warp * 0.062 + t * float2(-0.009, 0.018)).r;
                half energy = (a + 0.56 * b + a * b) * visibility * _AmbientFx.x;
                return half4(tint * (1 + half3(0.88, 1.18, 1.14) * energy), 1);
            }
            ENDCG
        }

        // Camera-only billboards. The surface pass already wrote its depth, so
        // particles behind a crest or opaque geometry cannot leak through it.
        Pass
        {
            Cull Off ZTest LEqual ZWrite Off
            // Premultiplied particles; shafts add light without dimming the background.
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertParticle
            #pragma fragment particle
            #include "UnityCG.cginc"
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler2D _Particles, _Slopes;
            float4 _Bubbles[3], _BubbleCounts;
            float4 _Wake[8], _WakeFlow[8];
            float4 _Silt[6], _SiltFlow[6];
            float4 _Aeration[10];
            float4 _Swimmer;
            float4 _AmbientFx, _Surface, _Light, _Haze, _Sun; // _Light.a: shaft strength
            float2 _Drift;

            struct Billboard
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 alpha : TEXCOORD1; // mote, bubble, sediment, sparse (+) or dense (-) foam
            };

            Billboard vertParticle(uint vertex : SV_VertexID)
            {
                Billboard o = (Billboard)0;
                o.position.w = 1;
                uint id = vertex / 6, corner = vertex % 6;
                o.uv = float2(corner == 1 || corner == 2 || corner == 4,
                              corner == 2 || corner == 4 || corner == 5);
                float3 r = frac((id + 4.7) * float3(0.1031, 0.1030, 0.0973));
                r += dot(r, r.yzx + 33.33);
                r = frac((r.xxy + r.yxx) * r.zyx);
                float time = _AmbientFx.y;
                float3 offset;
                float size = 0;
                float2 quad = o.uv - 0.5;
                if (id < 384)
                {
                    // Wrap the field, not the camera: motes have parallax and
                    // fade to zero before they reappear on the opposite side.
                    float3 p = r * 18;
                    p.xz += _Drift * 0.08 + 0.18 * sin(p.zy * 2 + time * float2(0.51, 0.41));
                    // A few slower-tumbling flakes break up the fine dust.
                    float flake = step(0.87, r.z);
                    p.y += time * ((r.x - 0.46) * 0.09 - 0.075 * flake);
                    offset = frac((p - _WorldSpaceCameraPos) / 18 + 0.5) * 18 - 9;
                    float3 away = offset + (_WorldSpaceCameraPos - _Swimmer.xyz);
                    float push = _Swimmer.w * saturate(1 - dot(away, away) * 0.20);
                    offset += push * (away * 0.62 + float3(-away.z, 0.25, away.x) * 0.27);
                    float distance = length(offset);
                    float roll = r.x * 25 + time * (0.5 + r.y);
                    size = 0.014 + r.z * 0.029 + 0.022 * flake;
                    quad.y *= 1 - flake * (0.45 + 0.26 * sin(roll));
                    float2 axis = float2(cos(roll), sin(roll));
                    quad = axis * quad.x + float2(-axis.y, axis.x) * quad.y;
                    o.alpha.x = (0.20 + 0.32 * r.y + 0.15 * push) * smoothstep(0.8, 2.1, distance)
                        * (1 - smoothstep(5.5, 8.9, distance));
                }
                else if (id < 405)
                {
                    uint slot = (id - 384) / 7;
                    float4 source = _Bubbles[slot];
                    float count = _BubbleCounts[slot];
                    if (source.w <= 0 || (id - 384u) % 7u >= (uint)count) return o;
                    // Vary each breath, not each frame.
                    r = frac(r + source.w * float3(0.73, 0.31, 0.53));
                    float age = time - source.w - r.z * 0.22;
                    float lifetime = 1.25 + r.y * 0.85;
                    if (age <= 0 || age >= lifetime) return o;
                    offset = source.xyz - _WorldSpaceCameraPos;
                    float2 spread = frac(r.yz * float2(6.17, 4.51) + r.zx * 3.17) - 0.5;
                    offset.xz += spread * (0.19 + 0.38 * age) + 0.05 * sin(r.yz * 18 + age * 5);
                    offset.y += age * (0.82 + r.x * 0.7);
                    size = (0.034 + 0.060 * r.x * r.x) * (1 + age * 0.14) * (count > 4 ? 1 : 0.81);
                    o.alpha.y = smoothstep(0, 0.09, age) * (1 - smoothstep(0.6, 1, age / lifetime))
                        * smoothstep(0.8, 1.7, length(offset));
                }
                else if (id < 469)
                {
                    // Paired shoulder vortices. Stretch wisps along the
                    // projected stroke; microbubbles break away and rise.
                    uint slot = (id - 405) / 8;
                    float4 source = _Wake[slot];
                    float age = time - source.w;
                    if (source.w <= 0 || age < 0 || age >= 0.66) return o;
                    float4 flow = _WakeFlow[slot];
                    r = frac(r + source.w * float3(0.49, 0.27, 0.61));
                    float3 side = abs(flow.y) > 0.98 ? float3(1, 0, 0) : normalize(float3(-flow.z, 0, flow.x));
                    side *= (id % 2) ? 1 : -1;
                    float3 radial = cross(flow.xyz, side);
                    float spin = r.y * 5 + age * 4;
                    offset = source.xyz - _WorldSpaceCameraPos;
                    offset -= flow.xyz * (0.18 + 0.42 * r.z + age * 0.54);
                    offset += side * (0.36 + age * 0.48 + 0.16 * cos(spin));
                    offset += radial * (0.24 * sin(spin));
                    offset.y += age * age * 0.55;
                    float fade = smoothstep(0, 0.06, age) * (1 - smoothstep(0.10, 0.66, age))
                        * smoothstep(1.65, 2.85, length(offset)) * (0.58 + flow.w * 0.42);
                    if (id % 4 < 2)
                    {
                        // Project the tangent at the sample, not at screen
                        // centre. A chase camera sees the stroke nearly end-on.
                        float3 tangent = flow.xyz - side * 0.19 - radial * (0.14 * sin(spin));
                        float2 across = mul((float3x3)UNITY_MATRIX_V, cross(tangent, offset)).xy;
                        across *= rsqrt(max(dot(across, across), 0.00001));
                        quad = float2(-across.y, across.x) * quad.x * (0.26 + 0.46 * r.x)
                             + across * quad.y * (0.041 + 0.054 * r.z + age * 0.05);
                        size = 1;
                        o.alpha.x = fade * 0.25;
                    }
                    else
                    {
                        size = 0.025 + 0.036 * r.y;
                        o.alpha.y = fade * 0.92;
                    }
                }
                else if (id < 499)
                {
                    uint slot = (id - 469) / 5;
                    float4 source = _Silt[slot];
                    float age = time - source.w;
                    if (source.w <= 0 || age < 0 || age >= 3) return o;
                    float4 flow = _SiltFlow[slot];
                    r = frac(r + source.w * float3(0.57, 0.33, 0.82));
                    offset = source.xyz - _WorldSpaceCameraPos;
                    offset.xz += (r.xy - 0.5) * (0.56 + 0.50 * age) - flow.xz * (0.07 + 0.21 * age);
                    offset.y += 0.13 + (0.40 + 0.57 * r.z) * flow.w * age * (1 - age / 3);
                    size = (0.74 + r.x * 0.60 + 0.66 * age) * (0.58 + flow.w * 0.42);
                    quad.y *= 0.68 + 0.24 * r.z;
                    o.alpha.z = 0.38 * flow.w * smoothstep(0, 0.26, age)
                        * (1 - smoothstep(0.36, 2.2 + r.y * 0.8, age)) * smoothstep(1, 2.5, length(offset));
                }
                else if (id < 579)
                {
                    if (_WaterColumn.w <= 0) return o;
                    float4 patch = _Aeration[(id - 499) / 8];
                    if (patch.w <= 0) return o;
                    // Air is briefly driven down by the breaking crest, then
                    // spreads and rises. Most bubbles stay in the top metre.
                    float phase = frac(r.z + time * (0.39 + 0.24 * r.x));
                    float plunge = smoothstep(0, 0.23, phase) * (1 - smoothstep(0.23, 1, phase));
                    float depth = 0.12 + (0.48 + 3.1 * r.y * r.y * r.y) * plunge;
                    float2 lateral = frac(r.xz * 5.17 + r.zy * 3.61) - 0.5;
                    offset = patch.xyz;
                    offset.xz += lateral * (0.9 + 1.7 * phase) + 0.075 * sin(phase * 13 + r.zx * 6);
                    offset.y -= depth;
                    float fade = smoothstep(0, 0.13, phase) * (1 - smoothstep(0.7, 1, phase));
                    fade *= _WaterColumn.w * patch.w * (1 - smoothstep(0.5, 3.75, depth))
                        * smoothstep(1.0, 2.2, length(offset));
                    if (id % 4 == 0)
                    {
                        size = 0.038 + 0.050 * r.x;
                        o.alpha.y = fade;
                    }
                    else
                    {
                        float roll = r.x * 9 + phase * (2 * r.z - 1);
                        float2 axis = float2(cos(roll), sin(roll));
                        quad = axis * quad.x + float2(-axis.y, axis.x) * quad.y;
                        size = 0.37 + r.z * 0.45 + phase * 0.28;
                        o.alpha.w = fade * (id % 4 == 1 ? -0.76 : 0.85);
                    }
                }
                else
                {
                    if (_Light.a <= 0) return o;
                    // Wrap world-space entry points outside the visible radius.
                    // Only the ribbon's width faces the eye; its axis follows the sun.
                    float2 p = (id - 579) * float2(27.1756, 20.5142) + _Drift * 0.22;
                    p += 0.46 * sin(time * float2(0.41, 0.32) + r.xy * 15);
                    p = frac((p - _WorldSpaceCameraPos.xz) / 36 + 0.5) * 36 - 18;
                    float3 entry = float3(p.x, _AmbientFx.w, p.y);
                    float2 slope = sunSlope(_Sun.xyz);
                    float3 axis = float3(slope.x, 1, slope.y);
                    float3 side = cross(axis, entry);
                    float d2 = dot(side, side);
                    float lineDistance2 = d2 / dot(axis, axis);
                    float fade = smoothstep(12, 42, lineDistance2) * (1 - smoothstep(169, 324, dot(p, p)));
                    if (fade <= 0) return o;
                    // Looking into the refracted light reveals more suspended dust.
                    fade *= 0.62 + 0.58 * saturate(dot(axis, entry) * rsqrt(dot(axis, axis) * dot(entry, entry)));
                    float v = o.uv.y;
                    float spread = 0.84 + 0.62 * v;
                    float width = (1.7 + 2.7 * r.x * r.x) * spread;
                    offset = entry - axis * (v * (15 + 8 * r.y) - 1.0);
                    offset += side * (rsqrt(d2) * quad.x * width);
                    float3 view = mul((float3x3)UNITY_MATRIX_V, offset);
                    o.position = mul(UNITY_MATRIX_P, float4(view, 1));
                    // Interpolate distance across the trapezoid and the width separately
                    // so the streaks do not kink at the diagonal between its triangles.
                    o.uv.x = quad.x * 2 * spread;
                    o.alpha = half4(_Light.a * fade * (0.48 + 0.52 * r.z), r.y, -spread, -view.z);
                    return o;
                }
                // Storm groups have their own local crest, often higher than
                // the camera's. The surface depth test clips the actual crest.
                if (id < 499) o.alpha *= smoothstep(0, 0.35, _Surface.x - offset.y);
                o.alpha *= _AmbientFx.z;
                float3 view = mul((float3x3)UNITY_MATRIX_V, offset);
                view.xy += quad * size;
                o.position = mul(UNITY_MATRIX_P, float4(view, 1));
                return o;
            }

            half4 particle(Billboard i) : SV_Target
            {
                UNITY_BRANCH if (i.alpha.z < 0)
                {
                    // Feather the intersection with opaque geometry. Use the same
                    // deferred depth as absorption; the surface clips by ZTest.
                    float2 screen = i.position.xy / _ScreenParams.xy;
                    float scene = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, screen));
                    half fade = saturate((scene - i.alpha.w) * 0.75) * (1 - smoothstep(12, 24, i.alpha.w));
                    half v = i.uv.y;
                    fade *= smoothstep(0, 0.11, v) * (1 - smoothstep(0.07, 1, v));

                    // Stretch low-frequency ripples along the sun to break a broad
                    // shaft into soft moving strands without marching through the scene.
                    half x = i.uv.x / -i.alpha.z;
                    float2 uv = float2(x * 0.42, v * 0.032) + i.alpha.y + _AmbientFx.y * float2(0.005, -0.012);
                    // Fine filaments merge into a diffuse glow farther below the waves.
                    half2 bands = tex2Dlod(_Slopes, float4(uv, 0, 2.8 + 2.8 * v)).rg - 0.5;
                    half edge = saturate(1 - x * x);
                    half energy = i.alpha.x * fade * edge * edge * saturate(0.44 + 2.7 * bands.x + 1.3 * bands.y);
                    return half4(_Light.rgb * (0.225 * energy), 0);
                }
                half4 mask = tex2D(_Particles, i.uv);
                half glint = saturate(0.5 + i.uv.y - i.uv.x);
                half a = dot(mask.rg, i.alpha.xy * half2(1, 0.7 + 1.25 * glint));
                a += dot(mask.ba, max(half2(i.alpha.w, -i.alpha.w), 0));
                half3 color = _Haze.rgb + _Light.rgb * (0.85 + i.alpha.y * (0.55 + glint) + abs(i.alpha.w));
                if (i.alpha.z > 0)
                {
                    // Break up the cloud edges with the existing slope map.
                    float2 uv = i.uv * 0.16 + _AmbientFx.y * float2(0.012, -0.019);
                    half2 curl = tex2Dlod(_Slopes, float4(uv, 0, 1.5)).rg - 0.5;
                    half2 p = i.uv - 0.5 + curl * 0.23;
                    half edge = saturate(1 - dot(p, p) * 4);
                    a = i.alpha.z * edge * edge * saturate(0.54 + 0.36 * mask.r + curl.x * 1.45);
                    color = _Haze.rgb * 0.41 + _Light.rgb * half3(0.87, 0.38, 0.11);
                }
                a = saturate(a);
                return half4(color * a, a);
            }
            ENDCG
        }
    }
    Fallback Off
}
