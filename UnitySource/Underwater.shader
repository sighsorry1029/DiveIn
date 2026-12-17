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

                // World anchoring keeps waves still when orbiting the player. The two layers
                // have different wavelengths and travel at different angles and speeds.
                float2 fine = world.xz - _Drift * 0.32;
                o.uv.xy = (world.xz - _Drift * 0.56) * 0.043 + _Time.y * float2(0.004, 0.002);
                o.uv.zw = float2(fine.y, -fine.x) * 0.119 + _Time.y * float2(-0.009, 0.006);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float distanceToWater = max(length(i.offset), 0.001);
                float3 ray = i.offset / distanceToWater;
                half2 swell = tex2D(_Slopes, i.uv.xy).rg * 2 - 1;
                half2 ripple = tex2D(_Slopes, i.uv.zw).rg * 2 - 1;
                half2 slope = i.waveNormal + (swell + half2(-ripple.y, ripple.x) * 0.45) * (0.15 + 0.12 * _Surface.z);
                half3 normal = normalize(half3(slope.x, 1, slope.y));

                // Air is visible only inside the refracted cone (cos critical angle ~0.66).
                half incidence = dot(ray, normal);
                half window = smoothstep(0.61, 0.705, incidence);
                half3 sunRay = normalize(half3(_Sun.x * 0.75, sqrt(0.4375 + 0.5625 * _Sun.y * _Sun.y), _Sun.z * 0.75));
                half sun = saturate(dot(normalize(ray + half3(slope.x, 0, slope.y) * 0.65), sunRay));
                half gleam = pow(sun, 24) * _Sun.w;
                half facets = saturate(0.5 + (incidence - ray.y) * 3.0 + ripple.g * 0.3 + swell.x * 0.25);
                half3 reflected = _Haze.rgb * (0.32 + 0.62 * facets) + _Light.rgb * (0.02 + 0.28 * facets);
                half3 sky = _Light.rgb * (0.57 + 0.72 * facets + gleam * 0.6);
                half3 surface = lerp(reflected, sky, window);
                surface += _Light.rgb * gleam * (0.15 + 1.1 * facets);

                half3 haze = lerp(_Haze.rgb, _SunHaze.rgb, saturate(dot(ray, _Sun.xyz)));
                half travel = exp2(-distanceToWater * _Surface.y);
                // A nearby trough can be below eye level. Only fade grazing
                // angles into the horizon once we are beyond the close waves.
                travel *= lerp(1, smoothstep(0, 0.16, ray.y), smoothstep(6, 28, distanceToWater));
                travel *= 1 - smoothstep(100, 180, distanceToWater / _Surface.w);
                half transmit = 0.17 * window * travel;
                return half4(lerp(haze, surface, travel) - sky * transmit, 1 - transmit);
            }
            ENDCG
        }

        // The seabed and swimmer are opaque and normally still lit as if in air.
        // Multiply the existing target in place. Only daylight in deferred mode
        // reads the game's existing scene depth and world normals.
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
                UNITY_BRANCH if (_AmbientFx.x <= 0 || _AmbientFx.w >= 47) return _Absorption;
                float2 uv = i.position.xy / _ScreenParams.xy;
                float3 delta = i.ray * LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
                float depth = _AmbientFx.w - delta.y;
                float visibility = smoothstep(0, 0.6, depth) * (1 - smoothstep(3, 17, depth))
                                 * (1 - smoothstep(100, 900, dot(delta, delta)));
                UNITY_BRANCH if (visibility <= 0) return _Absorption;
                half3 normal = tex2D(_CameraGBufferTexture2, uv).rgb * 2 - 1;
                visibility *= smoothstep(0.25, 0.8, normal.y) * saturate(dot(normal, _Sun.xyz));

                // Project towards the refracted sun. The receiver stays anchored
                // to the world as the camera rolls, or rides up and down a swell.
                float2 p = _WorldSpaceCameraPos.xz + delta.xz
                         + depth * _Sun.xz * (0.75 * rsqrt(0.4375 + 0.5625 * _Sun.y * _Sun.y));
                float t = _AmbientFx.y;
                float2 warp = tex2Dbias(_Slopes, float4(p * 0.044 + t * float2(0.011, -0.016), 0, 3)).rg - 0.5;
                p -= _Drift * 0.22;
                half a = tex2D(_Caustics, p * 0.105 + warp * 0.090 + t * float2(0.017, 0.007)).r;
                half b = tex2D(_Caustics, float2(-p.y, p.x) * 0.149 - warp * 0.062 + t * float2(-0.009, 0.018)).r;
                half energy = (a + 0.56 * b + a * b) * visibility * _AmbientFx.x;
                return half4(_Absorption.rgb * (1 + half3(0.88, 1.18, 1.14) * energy), 1);
            }
            ENDCG
        }

        // Camera-only billboards. The surface pass already wrote its depth, so
        // particles behind a crest or opaque geometry cannot leak through it.
        Pass
        {
            Cull Off ZTest LEqual ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertParticle
            #pragma fragment particle
            #include "UnityCG.cginc"
            sampler2D _Particles;
            float4 _Bubbles[3];
            float4 _AmbientFx, _Surface, _Light, _Haze;
            float2 _Drift;

            struct Billboard
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                half2 alpha : TEXCOORD1;
            };

            Billboard vertParticle(uint vertex : SV_VertexID)
            {
                Billboard o;
                uint id = vertex / 6, corner = vertex % 6;
                o.uv = float2(corner == 1 || corner == 2 || corner == 4,
                              corner == 2 || corner == 4 || corner == 5);
                float3 r = frac((id + 4.7) * float3(0.1031, 0.1030, 0.0973));
                r += dot(r, r.yzx + 33.33);
                r = frac((r.xxy + r.yxx) * r.zyx);
                float time = _AmbientFx.y;
                float3 offset;
                float size;
                if (id < 384)
                {
                    // Wrap the field, not the camera: motes have parallax and
                    // fade to zero before they reappear on the opposite side.
                    float3 p = r * 18;
                    p.xz += _Drift * 0.08 + 0.18 * sin(p.zy * 2 + time * float2(0.51, 0.41));
                    p.y += time * (r.x - 0.46) * 0.09;
                    offset = frac((p - _WorldSpaceCameraPos) / 18 + 0.5) * 18 - 9;
                    float distance = length(offset);
                    size = 0.014 + r.z * 0.030;
                    o.alpha = half2((0.20 + 0.34 * r.y) * smoothstep(0.8, 2.1, distance)
                        * (1 - smoothstep(5.5, 8.9, distance)), 0);
                }
                else
                {
                    float4 source = _Bubbles[(id - 384) / 7];
                    // Vary each emission, not each frame. Keep sideways drift
                    // independent of size and buoyancy to avoid a diagonal row.
                    r = frac(r + source.w * float3(0.73, 0.31, 0.53));
                    float age = time - source.w - r.z * 0.22;
                    float lifetime = 1.25 + r.y * 0.85;
                    if (source.w <= 0 || age <= 0 || age >= lifetime)
                    {
                        o.position = float4(0, 0, 0, 1);
                        o.alpha = 0;
                        return o;
                    }
                    offset = source.xyz - _WorldSpaceCameraPos;
                    float2 spread = frac(r.yz * float2(6.17, 4.51) + r.zx * 3.17) - 0.5;
                    offset.xz += spread * (0.19 + 0.38 * age) + 0.05 * sin(r.yz * 18 + age * 5);
                    offset.y += age * (0.82 + r.x * 0.7);
                    size = (0.034 + 0.060 * r.x * r.x) * (1 + age * 0.14);
                    o.alpha = half2(0, smoothstep(0, 0.09, age) * (1 - smoothstep(0.6, 1, age / lifetime))
                        * smoothstep(0.8, 1.7, length(offset)));
                }
                o.alpha *= _AmbientFx.z * smoothstep(0, 0.35, _Surface.x - offset.y);
                float3 view = mul((float3x3)UNITY_MATRIX_V, offset);
                view.xy += (o.uv - 0.5) * size;
                o.position = mul(UNITY_MATRIX_P, float4(view, 1));
                return o;
            }

            half4 particle(Billboard i) : SV_Target
            {
                half2 mask = tex2D(_Particles, i.uv).rg;
                half glint = saturate(0.5 + i.uv.y - i.uv.x);
                half a = dot(mask, i.alpha * half2(1, 0.7 + 1.25 * glint));
                half3 color = _Haze.rgb + _Light.rgb * (0.85 + i.alpha.y * (0.55 + glint));
                return half4(color, saturate(a));
            }
            ENDCG
        }
    }
    Fallback Off
}
