// The tracked hands (ZrInput): dark, with a cyan rim where the surface turns away from the eye, the Hub's lit-edge
// look at an Unlit material's cost (spec: Hands and Wrist Hub, Rendering). Drawn in the scene, so in front of the
// underlay panels wherever the hand is nearer. _Fade (per hand, from its tracking confidence) fades it out rather
// than letting a lost hand flicker; alpha is coverage over the premultiplied eye buffer, as the panel glass's is.
Shader "zr/Hand"
{
    Properties
    {
        _Body ("Body", Color) = (0.012, 0.018, 0.026, 1)
        _Rim ("Rim", Color) = (0.15, 0.85, 1.0, 1)
        _RimPower ("Rim power", Range(1, 8)) = 3
        _Fade ("Fade", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            // Depth, so fingers in front hide the ones behind; only while fading do hidden ones show through a little.
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Body;
                half4 _Rim;
                half _RimPower;
                half _Fade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float3 viewWS : TEXCOORD1;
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
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half facing = saturate(dot(normalize(i.normalWS), normalize(i.viewWS)));
                half rim = pow(1 - facing, _RimPower);
                return half4(_Body.rgb + _Rim.rgb * rim, _Fade);
            }
            ENDHLSL
        }
    }
}
