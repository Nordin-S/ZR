// The core's soft lights (art/hub/platform.py: core): the light pool under the orb, fading out along its radius (u), and
// the glow round the chip, standing in for bloom, brightest where it faces the eye. Additive. The orb's glass is
// zr/Orb.
Shader "zr/Core"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.38, 0.05, 1)
        _Strength ("Strength", Float) = 1
        _Facing ("Glow toward the eye (power of n.v, 0 off)", Float) = 0
        _Radial ("Fade out along u (power, 0 off)", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            // Light only: no alpha, so over a panel's hole (zr/PanelHole) or passthrough it adds to what shows through.
            ColorMask RGB
            ZWrite Off
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Strength;
                half _Facing;
                half _Radial;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 viewWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.viewWS = GetWorldSpaceViewDir(positionWS);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half facing = saturate(abs(dot(normalize(i.normalWS), normalize(i.viewWS))));
                half3 light = _Color.rgb * _Strength;
                light *= _Facing > 0 ? pow(facing, _Facing) : 1;
                light *= _Radial > 0 ? pow(saturate(1 - i.uv.x), _Radial) : 1;
                return half4(light, 1);
            }
            ENDHLSL
        }
    }
}
