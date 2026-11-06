// The wrist hub's cards and buttons (ZrHandMenu): holographic glass after the concept (docs/wrist-menu-feature/
// wrist hub concept.png). Tinted glass lighter toward the top; an edge lit from the first colour to the
// second, its brightness varying along it, with glints travelling along it that fade in and out here and there
// (each card its own, by _Seed); a scan band sweeping down; a selected button's glowing fill. No uniform halo: the
// concept's edges vary, and a halo reaching the quad's edge showed it as a square (the user's call, 2026-11-06).
// A rounded box (a disc when the radius is half its size) from a distance field, on a quad a little larger than
// the card, for the glints' glare.
//
// Premultiplied (Blend One OneMinusSrcAlpha, the eye buffer's own blending, ZrEnvironment): the glass covers what
// is behind by its alpha, while the light comes with alpha 0, so it adds over a panel behind rather than covering
// it. One pass for both, and no bloom (spec: Budget): the cost is a few sines and hashes a pixel.
// In Resources, so the build includes it without a scene referencing it.
Shader "zr/HubCard"
{
    Properties
    {
        _Color ("Light", Color) = (0.25, 0.9, 1, 1)
        _Color2 ("Light, second", Color) = (0.55, 0.35, 1, 1)
        _Tint ("Glass", Color) = (0.05, 0.05, 0.08, 0.8)
        _Size ("Card (m)", Vector) = (0.1, 0.1, 0, 0)
        _Quad ("Quad (m)", Vector) = (0.11, 0.11, 0, 0)
        _Radius ("Corner radius (m)", Float) = 0.006
        _Edge ("Edge", Range(0, 2)) = 1
        _Glints ("Glints", Range(0, 2)) = 1
        _Seed ("Seed, per card", Float) = 0
        _Select ("Selected fill", Range(0, 1)) = 0
        _Header ("Header mark", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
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
                half4 _Tint;
                float4 _Size;
                float4 _Quad;
                float _Radius;
                half _Edge;
                half _Glints;
                float _Seed;
                half _Select;
                half _Header;
            CBUFFER_END

            // Metres: the lit edge's width, the glare round a glint, the inner rim's reach.
            #define EDGE 0.0007
            #define GLARE 0.0016
            #define RIM 0.0025

            float Hash(float x) { return frac(sin(x * 127.1 + 311.7) * 43758.5453); }
            // Smooth 1D value noise.
            float Noise(float x)
            {
                float i = floor(x), f = frac(x);
                return lerp(Hash(i), Hash(i + 1), f * f * (3 - 2 * f));
            }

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

            half4 frag(Varyings i) : SV_Target
            {
                float2 p = (i.uv - 0.5) * _Quad.xy;
                float2 half_ = _Size.xy * 0.5;
                float2 q = abs(p) - half_ + _Radius;
                // Signed distance to the card's edge, metres: negative inside.
                float d = length(max(q, 0)) + min(max(q.x, q.y), 0) - _Radius;
                float aa = max(fwidth(d), 1e-5);
                half inside = saturate(0.5 - d / aa);
                // Across the card, 0 left to 1 right, and 0 bottom to 1 top.
                float2 t = saturate(p / _Size.xy + 0.5);

                half3 light = lerp(_Color.rgb, _Color2.rgb, saturate(t.x * 0.8 + (1 - t.y) * 0.3));
                // Round the edge, 0-1, by angle with the card's aspect taken out, so it runs evenly along a long
                // card; in units of about 2 cm of edge, for the noise.
                float around = atan2(p.y / _Size.y, p.x / _Size.x) / 6.2832 + 0.5;
                float along = around * (_Size.x + _Size.y) * 2 / 0.02;
                float seed = _Seed * 17.3;
                // The edge's brightness, varying along it and slowly over time.
                half vary = 0.25 + 0.75 * Noise(along * 0.8 + seed + _Time.y * 0.15) * Noise(along * 0.23 - _Time.y * 0.07 + seed * 2);
                // Glints: a few bright spots travelling along the edge, each fading in and out on its own clock.
                half glint = 0;
                for (int k = 0; k < 3; k++)
                {
                    float phase = Hash(seed + k * 7.1);
                    float speed = (0.02 + 0.03 * Hash(seed + k * 3.3)) * (k == 1 ? -1 : 1);
                    float at = frac(phase + _Time.y * speed);
                    float gap = abs(frac(around - at + 0.5) - 0.5) * (_Size.x + _Size.y) * 2;
                    float life = sin(saturate(frac(_Time.y * (0.08 + 0.05 * Hash(seed + k)) + phase)) * 3.1416);
                    glint += exp(-gap / 0.008) * life * life;
                }
                half lit = saturate(1 - abs(d) / max(EDGE, aa));
                half edge = lit * (vary + glint * 3) * _Edge;
                // The glare round a glint, tight to the edge, inside and out.
                half glare = exp(-abs(d) / GLARE) * glint * 1.1 * _Glints;
                half rim = inside * exp(d / RIM) * 0.18 * vary * _Edge;
                // A soft band sweeping down the card every few seconds, as a hologram refreshing.
                half scan = inside * 0.12 * exp(-pow((t.y - (1 - frac(_Time.y * 0.12))) * 9, 2));
                // A short bright mark along the top edge, right of centre, on a card's header.
                half mark = _Header * inside * step(0.58, t.x) * step(t.x, 0.9) * saturate(1 - abs(p.y - (half_.y - 0.004)) / 0.0006);
                half select = _Select * inside * (0.45 + 0.35 * (1 - t.x));

                // Glass: the tint lifted toward the light near the top.
                half a = _Tint.a * inside;
                half3 glass = lerp(_Tint.rgb, light, 0.08 + 0.1 * t.y) * a;
                half3 glow = light * (edge + glare + rim + scan + mark + select);
                return half4(glass + glow, a);
            }
            ENDHLSL
        }
    }
}
