// A monitor on the Hub's ceiling machines (art/hub/platform.py draws the content): the texture, light on black, added to
// what is behind it, with a scan line running down it and a faint flicker so it reads as projected rather than printed.
// Additive, so it needs no sorting and never darkens what is behind it.
Shader "zr/HoloScreen"
{
    Properties
    {
        _BaseMap ("Screen", 2D) = "black" {}
        _Intensity ("Intensity", Float) = 1.5
        _ScanSpeed ("Scan lines per second", Float) = 0.35
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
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

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half _Intensity;
                float _ScanSpeed;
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
                half3 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                float scan = frac(_Time.y * _ScanSpeed);
                half scanLine = exp(-pow((i.uv.y - (1 - scan)) / 0.01, 2)) * 0.5;
                half flicker = 0.93 + 0.07 * sin(_Time.y * 37 + i.uv.y * 9);
                // A faint navy fill, so the screen reads as lit glass and not only lines. It is linear: much more and
                // the whole monitor turns pale blue.
                half3 fill = half3(0.004, 0.012, 0.03);
                return half4((c * (1 + scanLine) + fill) * _Intensity * flicker, 1);
            }
            ENDHLSL
        }
    }
}
