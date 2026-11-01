// The Hub's centre glass: its tactical map shown at full brightness, with a radar sweep and a ring pulsing outward.
// No sky reflection: it is the brightest thing on the deck, and a reflected sunset washed it out. Opaque, and it
// marks the stencil like the rest of the floor (zr/Glow's reflections draw on it).
// uv: 0..1 across the glass's circumradius, centre at 0.5.
Shader "zr/HoloMap"
{
    Properties
    {
        _BaseMap ("Map", 2D) = "black" {}
        _Brightness ("Brightness", Float) = 1.4
        _Color ("Sweep and pulse colour", Color) = (0.25, 0.85, 1, 1)
        _SweepSpeed ("Sweep turns per second", Float) = 0.08
        _PulseSpeed ("Pulses per second", Float) = 0.25
        [IntRange] _StencilRef ("Stencil (1 = reflecting floor)", Range(0, 255)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry+10" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Stencil { Ref [_StencilRef] Comp Always Pass Replace }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half _Brightness;
                half4 _Color;
                float _SweepSpeed;
                float _PulseSpeed;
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

            half4 frag(Varyings i) : SV_Target
            {
                half3 map = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _Brightness;
                float2 p = (i.uv - 0.5) * 2;
                float r = length(p);
                // Matches the map's outermost ring; the sweep and pulse stay inside it.
                float inside = 1 - smoothstep(0.66, 0.70, r);
                float turn = frac(atan2(p.y, p.x) / 6.2832 - _Time.y * _SweepSpeed);
                half sweep = pow(turn, 10) * 0.35 + smoothstep(0.995, 1, turn) * 0.6;
                float ring = frac(_Time.y * _PulseSpeed) * 0.7;
                half pulse = exp(-pow((r - ring) / 0.01, 2)) * (1 - ring / 0.7) * 0.8;
                return half4(map + _Color.rgb * (sweep + pulse) * inside, 1);
            }
            ENDHLSL
        }
    }
}
