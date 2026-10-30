// A holographic display with no content to read: a frame, rows of bars that slowly change length, and a scan line,
// all drawn from the UV in one additive pass. Additive, so it needs no sorting and never darkens what is behind it;
// it's kept small and few, since every pixel of it is overdraw (docs/QUEST-BUDGET.md).
Shader "zr/Holo"
{
    Properties
    {
        _Color ("Colour", Color) = (0.1, 0.6, 0.8, 1)
        _Rows ("Bar rows", Float) = 9
        _Seed ("Seed", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Rows;
                float _Seed;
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

            float hash(float n) { return frac(sin(n * 12.9898 + _Seed * 78.233) * 43758.5453); }

            // A line of `width` (in UV) at 0, antialiased over a pixel.
            float edge(float d, float width)
            {
                float w = fwidth(d);
                return 1 - smoothstep(width - w, width + w, abs(d));
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;
                float t = _Time.y;
                float frame = max(max(edge(uv.x, 0.004), edge(1 - uv.x, 0.004)), max(edge(uv.y, 0.006), edge(1 - uv.y, 0.006)));

                // Bars inside a margin: each row's length drifts between two random values over ~10 s.
                float2 inner = (uv - float2(0.08, 0.12)) / float2(0.84, 0.76);
                float bars = 0;
                if (all(inner > 0) && all(inner < 1))
                {
                    float row = floor(inner.y * _Rows);
                    float within = frac(inner.y * _Rows);
                    float phase = t * (0.05 + 0.1 * hash(row + 3)) + hash(row) * 6.28;
                    float len = lerp(0.15, 0.95, 0.5 + 0.5 * sin(phase));
                    bars = step(within, 0.45) * step(inner.x, len) * (0.35 + 0.4 * hash(row + 7));
                }

                float scan = edge(uv.y - frac(t * 0.12), 0.004) * 0.6;
                // Fades out toward the edges, so it reads as projected light rather than a pane.
                float2 c = abs(uv - 0.5) * 2;
                float fade = 1 - pow(max(c.x, c.y), 6) * 0.6;
                return half4(_Color.rgb * (frame + bars + scan + 0.04) * fade, 1);
            }
            ENDHLSL
        }
    }
}
