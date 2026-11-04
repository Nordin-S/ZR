// A skybox of three colours: zenith overhead, horizon, ground below. Cheap on purpose: it covers every pixel nothing
// else does, every frame (docs/QUEST-BUDGET.md).
Shader "zr/SkyGradient"
{
    Properties
    {
        _Zenith ("Zenith", Color) = (0.03, 0.03, 0.06, 1)
        _Horizon ("Horizon", Color) = (0.15, 0.17, 0.27, 1)
        _Ground ("Ground", Color) = (0.02, 0.02, 0.04, 1)
        _Falloff ("Falloff", Range(0.5, 8)) = 2.5
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Background" "Queue" = "Background" "PreviewType" = "Skybox" }
        Pass
        {
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Zenith;
                half4 _Horizon;
                half4 _Ground;
                half _Falloff;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.direction = v.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half y = normalize(i.direction).y;
                half3 c = y >= 0
                    ? lerp(_Horizon.rgb, _Zenith.rgb, pow(y, 1 / _Falloff))
                    // Below the horizon it stays the horizon colour for a while: the floor's far edge sits there
                    // (ZrFloorGrid fades to this colour), so the two meet without a seam.
                    : lerp(_Horizon.rgb, _Ground.rgb, saturate((-y - 0.15) * 4));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
