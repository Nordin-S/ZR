// The wrist hub's dust (ZrHandMenu): specks hanging in the air round the hub, drifting slowly, seen only while the
// light funnel from the wrist device takes them in, as dust in a spotlight's beam (the user's call, 2026-11-06,
// after the concept's embers): the funnel moves through them, they don't move with it. Varied in size and
// brightness, a few far brighter than the rest; sharp points, brighter near the lens.
//
// One mesh of quads, each placed in the vertex shader, so they cost one draw and nothing per speck on the CPU. Each
// speck lives EPOCHS x EPOCH_SECONDS (ZrHandMenu's Epochs, EpochSeconds), fading in and out, at a random place in
// the funnel as it was when the speck was born; the script keeps the funnel of each of the last EPOCHS epochs
// (_Frames: foot, axis, top x and z), and a speck's slot is its epoch modulo EPOCHS. So nearly every speck starts
// in the light (a lattice fixed in the world filling a box round the funnel had 8% of them in it, and took 24k
// triangles), and stays where it was born as the funnel moves on. Whether one is in the light now: its place in
// the funnel's current frame (_Inv* take a point from the foot to (along the axis, across x, across z), 1 at the
// top's centre and ellipse). Specks out of the light collapse to a point off screen and cost no pixels. A quad's
// corners carry their corner in uv, the speck's slot and a seed in uv2, more seeds in uv3 (twinkle rate, size,
// brightness, drift).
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

            #define EPOCHS 8
            #define EPOCH_SECONDS 0.5
            // How far up the funnel specks are born (dust shows little higher, where the funnel fades), and how far
            // out past its walls, so a funnel moving a little still finds dust.
            #define REACH 0.85
            #define SPREAD 1.15

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _Color2;
                float _Size;
                // World space: the funnel now, its foot and frame; the epoch now and how far through it.
                float4 _Foot;
                float4 _Inv0;
                float4 _Inv1;
                float4 _Inv2;
                float _Epoch;
                float _Phase;
            CBUFFER_END
            float4 _Frames[EPOCHS * 4];

            // Hash without sine, which loses its randomness on large arguments on mobile GPUs (Dave Hoskins).
            float3 Hash33(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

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
                float slot = v.seedA.x;
                // Epochs since this speck was born, and its life so far (0-1).
                float k = fmod(_Epoch - slot + EPOCHS * 4096, EPOCHS);
                float born = _Epoch - k;
                float age = (k + _Phase) / EPOCHS;
                float secs = (k + _Phase) * EPOCH_SECONDS;
                int f = (int)slot * 4;
                float3 foot = _Frames[f].xyz, axis = _Frames[f + 1].xyz, x = _Frames[f + 2].xyz, z = _Frames[f + 3].xyz;
                // A new place each life, evenly through the funnel's volume.
                float3 r = Hash33(float3(born, v.seedA.y * 977, v.seedB.w * 613));
                float h = REACH * pow(r.x, 1.0 / 3);
                float across = sqrt(r.y) * SPREAD * h;
                float angle = r.z * 6.2832;
                float3 p = foot + axis * h + (x * cos(angle) + z * sin(angle)) * across;
                // Drifting a few mm a second its own way, wandering a little as air would carry it.
                float3 drift = (Hash33(float3(v.seedB.w * 733, born, 5.3)) - 0.5) * 0.008;
                p += drift * secs + sin(secs * (0.3 + 0.4 * r) + r * 31) * 0.003;

                float3 q = p - _Foot.xyz;
                float a = dot(_Inv0.xyz, q);
                float out_ = length(float2(dot(_Inv1.xyz, q), dot(_Inv2.xyz, q))) / max(a, 1e-3);
                // In the light: inside the funnel, fading at its walls and toward its top as the funnel does,
                // brighter near the lens; fading in and out over its life.
                half lit = step(0, a) * smoothstep(0, 0.04, a) * (1 - smoothstep(0.7, 1, out_)) * (1 - smoothstep(0.45, 1, a));
                lit *= lerp(1.6, 0.5, saturate(a)) * saturate(sin(age * 3.1416) * 1.6);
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
                half turn = 0.5 + 0.5 * sin(_Time.y * (1.2 + 4 * v.seedB.x) + v.seedA.y * 50);
                half twinkle = 0.35 + 0.65 * turn * turn;
                half bright = 0.3 + 6 * pow(v.seedB.z, 12);
                half3 light = lerp(_Color.rgb, _Color2.rgb, saturate(a * 1.2 + (v.seedB.z - 0.5) * 0.4));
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
