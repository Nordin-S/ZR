// Skybox from an equirectangular (2:1) panorama, with the image's centre straight ahead (+Z), where panels open.
// Samples the top mip only: the longitude wraps from 1 to 0 at the back, and a mip chosen from that jump would draw
// a seam there; a skybox seen at this size never needs lower mips anyway.
Shader "zr/SkyPanorama"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Panorama (2:1)", 2D) = "grey" {}
        _Rotation ("Rotation (degrees, turns the image right)", Range(0, 360)) = 0
        _Exposure ("Exposure", Range(0, 2)) = 1
        _Tint ("Tint", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float _Rotation;
                half _Exposure;
                half4 _Tint;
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
                // Turning the direction left turns the image right.
                float s, c;
                sincos(radians(-_Rotation), s, c);
                float3 d = v.positionOS.xyz;
                o.direction = float3(c * d.x + s * d.z, d.y, -s * d.x + c * d.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 d = normalize(i.direction);
                // Longitude 0 (+Z) at the image's horizontal centre, +X to its right; latitude up from the middle.
                float2 uv = float2(atan2(d.x, d.z) / (2 * PI) + 0.5, asin(clamp(d.y, -1, 1)) / PI + 0.5);
                half3 c = SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).rgb;
                return half4(c * _Tint.rgb * _Exposure, 1);
            }
            ENDHLSL
        }
    }
}
