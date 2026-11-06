// The wrist device (ZrWristDevice, art/wrist-device/device.py): flat materials, no textures, lit live since it moves
// with the hand and the environments' light is baked. The environment's reflection probe through fresnel gives the
// gloss, the ambient its fill, and a key light from just above the eyes keeps the shape readable in a dark Hub: the
// chamfers catch it, which is what makes the model read as machined. Emission for the glow lines.
// In Resources, so the build includes it without a scene referencing it.
Shader "zr/Device"
{
    Properties
    {
        _BaseColor ("Colour", Color) = (0.01, 0.012, 0.016, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Roughness ("Roughness", Range(0, 1)) = 0.2
        [HDR] _Emission ("Emission", Color) = (0, 0, 0, 0)
        _Key ("Key light from above the eyes", Range(0, 2)) = 0.6
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Metallic;
                half _Roughness;
                half4 _Emission;
                half _Key;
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
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                half3 v = normalize(GetWorldSpaceViewDir(i.positionWS));
                half nv = saturate(dot(n, v));
                half3 f0 = lerp(half3(0.04, 0.04, 0.04), _BaseColor.rgb, _Metallic);
                // Schlick's fresnel with roughness: rough surfaces reflect less at grazing angles.
                half3 f = f0 + (max(1 - _Roughness, f0) - f0) * pow(1 - nv, 5);
                half3 env = GlossyEnvironmentReflection(reflect(-v, n), _Roughness, 1);

                half3 l = normalize(v + half3(0, 0.8, 0));
                half3 h = normalize(l + v);
                half shine = exp2(10 * (1 - _Roughness) + 1);
                half3 key = _Key * (saturate(dot(n, l)) * _BaseColor.rgb * (1 - _Metallic)
                    + f * pow(saturate(dot(n, h)), shine) * (shine + 2) / 8);

                half3 diffuse = _BaseColor.rgb * (1 - _Metallic) * SampleSH(n);
                return half4(diffuse + env * f + key + _Emission.rgb, 1);
            }
            ENDHLSL
        }
    }
}
