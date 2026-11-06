// The wrist hub's dust (ZrHandMenu): specks hanging in the air round the hub, drifting slowly, seen only while the
// light funnel from the wrist device takes them in, as dust in a spotlight's beam (the user's call, 2026-11-06,
// after the concept's embers): the funnel moves through them, they don't move with it. Varied in size and
// brightness, a few far brighter than the rest; sharp points, brighter near the lens.
//
// One mesh of quads, each placed in the vertex shader, so they cost one draw and nothing per speck on the CPU. The
// specks repeat on a lattice fixed in the world, of the span of a box the script keeps round the funnel (_Box,
// _Span); each is drawn at its copy inside the box, so they stay where they are as the box follows the funnel and
// only wrap at its walls, outside the light. Whether one is in the light: its place in the funnel's frame (_Inv*
// take a point from the foot to (along the axis, across x, across z), 1 at the top's centre and ellipse). Specks
// out of the light collapse to a point off screen and cost no pixels. A quad's corners carry their corner in uv,
// the speck's seeds in uv2 (x, y) and uv3 (twinkle rate, size, brightness, z).
// Additive, no alpha written, like zr/HubGlow. In Resources, so the build includes it without a scene referencing it.
Shader "zr/HubEmbers"
{
    Properties
    {
        _Color ("Light", Color) = (0.25, 0.9, 1, 1)
        _Color2 ("Light, second", Color) = (0.55, 0.35, 1, 1)
        _Size ("Largest size (m)", Float) = 0.004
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
                float _Size;
                // World space: the funnel's foot; the box round it and the lattice's span; the funnel's frame.
                float4 _Foot;
                float4 _Box;
                float4 _Span;
                float4 _Inv0;
                float4 _Inv1;
                float4 _Inv2;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float2 seedA : TEXCOORD1;
                float4 seedB : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 light : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 seed = float3(v.seedA.x, v.seedA.y, v.seedB.w);
                float t = _Time.y;
                // Drifting a few mm a second its own way, wandering a little as air would carry it.
                float3 drift = (frac(seed.yzx * 13.7 + seed.zxy * 5.3) - 0.5) * 0.008;
                float3 p = seed * _Span.xyz + drift * t + sin(t * (0.15 + 0.3 * seed.zxy) + seed * 31) * 0.005;
                p = _Box.xyz + (frac((p - _Box.xyz) / _Span.xyz + 0.5) - 0.5) * _Span.xyz;

                float3 q = p - _Foot.xyz;
                float h = dot(_Inv0.xyz, q);
                float r = length(float2(dot(_Inv1.xyz, q), dot(_Inv2.xyz, q))) / max(h, 1e-3);
                // In the light: inside the funnel, fading at its walls and toward its top as the funnel does,
                // brighter near the lens.
                half lit = step(0, h) * smoothstep(0, 0.04, h) * (1 - smoothstep(0.7, 1, r)) * (1 - smoothstep(0.45, 1, h));
                lit *= lerp(1.6, 0.5, saturate(h));
                o.uv = v.uv;
                o.light = 0;
                if (lit < 0.004)
                {
                    o.positionCS = float4(2, 2, 2, 1);
                    return o;
                }
                float3 view = TransformWorldToView(p);
                float size = _Size * (0.25 + 0.75 * v.seedB.y * v.seedB.y * v.seedB.y);
                view.xy += (v.uv - 0.5) * size;
                o.positionCS = TransformWViewToHClip(view);
                // Glinting as it turns; most dim, a few far brighter, those nearly white.
                half turn = 0.5 + 0.5 * sin(t * (1.2 + 4 * v.seedB.x) + seed.x * 50);
                half twinkle = 0.35 + 0.65 * turn * turn;
                half bright = 0.3 + 6 * pow(v.seedB.z, 12);
                half3 light = lerp(_Color.rgb, _Color2.rgb, saturate(h * 1.2 + (v.seedB.z - 0.5) * 0.4));
                light = lerp(light, 1, saturate(bright - 1) * 0.25);
                o.light = light * _Color.a * lit * twinkle * bright;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half d = length(i.uv - 0.5) * 2;
                // A sharp point, a faint glow round it.
                half a = smoothstep(0.55, 0.15, d) + 0.2 * pow(saturate(1 - d), 3);
                return half4(i.light * a, 0);
            }
            ENDHLSL
        }
    }
}
