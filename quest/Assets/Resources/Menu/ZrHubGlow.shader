// The wrist hub's light (ZrHandMenu), after the concept (docs/wrist-menu-feature/wrist hub concept.png):
// the funnel from the wrist device up round the whole hub, the beam and flare at the device's lens, and the status
// gauges. Additive, and no alpha written (ColorMask RGB): over the premultiplied eye buffer its light adds over a
// panel behind rather than covering it (ARCHITECTURE, Panel rendering modes). No bloom (spec: Budget): the glow is
// in the pattern itself. The meshes carry u around (0-1) and v across a line or up the funnel. The funnel is lit
// like the cards (zr/HubCard): its rays vary in brightness along them and over time, with small bright dots
// travelling up them, fading in and out, rather than even lines (the user's call, 2026-11-06).
// In Resources, so the build includes it without a scene referencing it.
Shader "zr/HubGlow"
{
    Properties
    {
        _Color ("Light", Color) = (0.25, 0.9, 1, 1)
        _Color2 ("Light, second", Color) = (0.55, 0.35, 1, 1)
        _Mode ("0 line, 1 funnel, 3 flare", Float) = 0
        _Dashes ("Dashes around, 0 for solid", Float) = 0
        _DashSpeed ("Dashes moving, turns a second", Float) = 0
        _Fill ("Lit around, 0-1 (a gauge)", Range(0, 1)) = 1
        _Track ("Brightness past the fill", Range(0, 1)) = 0
        _Fade ("Fading along u (a beam)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _Color2;
                float _Mode;
                float _Dashes;
                float _DashSpeed;
                half _Fill;
                half _Track;
                half _Fade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            float Hash(float x) { return frac(sin(x * 127.1 + 311.7) * 43758.5453); }
            float Noise(float x)
            {
                float i = floor(x), f = frac(x);
                return lerp(Hash(i), Hash(i + 1), f * f * (3 - 2 * f));
            }

            // A thin line wherever x crosses a whole number, `width` of a period wide; never thinner than a pixel,
            // but dimmer as it would be, so far lines don't shimmer.
            half Lines(float x, half width)
            {
                float f = abs(frac(x + 0.5) - 0.5);
                float w = max(fwidth(x), 1e-4);
                float hw = max(width * 0.5, w);
                return saturate(1 - f / hw) * saturate(width * 0.5 / w);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float u = i.uv.x, v = i.uv.y;
                half a;
                half mix;
                if (_Mode > 2.5)
                {
                    // Flare: a hot centre and a wide soft glow.
                    half d = length(i.uv - 0.5) * 2;
                    a = pow(saturate(1 - d), 6) * 1.6 + pow(saturate(1 - d), 2) * 0.35;
                    mix = d * 0.6;
                }
                else if (_Mode > 0.5)
                {
                    // Funnel: radial lines up it and rings rising, bright at the lens and thinning as it spreads,
                    // a little fill so it reads as a volume of light; it takes in the whole hub and fades out at
                    // its top, with no rim (a rim read as a plane the hub stood on).
                    half low = pow(saturate(1 - v), 1.4);
                    float t = _Time.y;
                    float x = u * 36;
                    // Each ray its own (36 round, the last the first again).
                    float id = fmod(floor(x + 0.5), 36);
                    half wide = Lines(x, 0.1);
                    a = 0;
                    // Only near a ray: most of the funnel's pixels skip this.
                    if (wide > 0)
                    {
                        float hid = Hash(id);
                        half vary = 0.2 + 0.8 * Noise(v * 5 + hid * 40 + t * (0.1 + 0.15 * hid));
                        half dots = 0;
                        for (int k = 0; k < 2; k++)
                        {
                            float at = frac(t * (0.03 + 0.06 * Hash(id * 1.7 + k * 3.1)) + Hash(id * 2.3 + k * 5.7));
                            half life = sin(frac(t * (0.05 + 0.07 * Hash(id + k * 9.1)) + Hash(id * 4.1 + k)) * 3.1416);
                            dots += exp(-abs(v - at) / 0.007) * life * life;
                        }
                        a = Lines(x, 0.03) * (0.08 + 0.3 * low) * vary + wide * dots * 1.4;
                    }
                    // Rings rising, broken here and there.
                    a += Lines(v * 9 - t * 0.5, 0.05) * 0.18 * (0.3 + 0.7 * low) * Noise(u * 24 + t * 0.3);
                    // A faint fill so it reads as a volume of light, and a brighter band rising up it now and then.
                    a += (0.06 * low + 0.015) + 0.05 * low * exp(-pow((v - frac(t * 0.15)) * 10, 2));
                    a *= 1 - smoothstep(0.45, 1, v);
                    mix = v;
                }
                else
                {
                    // Line: soft across, brightest at its middle; dashed, or a gauge's fill, a beam fading along it.
                    a = 1 - abs(v * 2 - 1);
                    a *= a;
                    if (_Dashes > 0)
                        a *= step(0.45, frac(u * _Dashes - _Time.y * _DashSpeed * _Dashes));
                    a *= u <= _Fill ? 1 : _Track;
                    a *= lerp(1, pow(1 - u, 1.5), _Fade);
                    // A gauge from the first colour to the second along its fill; others two-toned along them.
                    mix = _Track > 0 ? u : 0.5 + 0.5 * sin(u * 6.2832);
                }
                half3 light = lerp(_Color.rgb, _Color2.rgb, saturate(mix));
                return half4(light * _Color.a * a, 0);
            }
            ENDHLSL
        }
    }
}
