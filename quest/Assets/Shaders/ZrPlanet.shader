// The planet under the Hub (ZrSpace), after the user's call for a 3D one that turns (2026-11-03): its surface lit by
// the sun, the lattice of cyan lights on its night side (art/hub/sky.py: planet-maps), clouds drifting over both at
// their own speed and dimming the lights under them, and the air thickening toward its limb. Turning about its own
// axis is a shift of the maps' u, so the sphere itself never moves. Unlit otherwise: three samples.
Shader "zr/Planet"
{
    Properties
    {
        [NoScaleOffset] _Lights ("Lights", 2D) = "black" {}
        [NoScaleOffset] _Surface ("Surface (R land, G clouds)", 2D) = "black" {}
        _SunDir ("Toward the sun (world)", Vector) = (0.47, 0.06, 0.88, 0)
        _Sun ("Sunlight", Color) = (1.2, 1.12, 1.05, 1)
        _Ocean ("Ocean", Color) = (0.015, 0.04, 0.1, 1)
        _Land ("Land", Color) = (0.05, 0.06, 0.07, 1)
        _Cloud ("Clouds", Color) = (0.85, 0.88, 0.95, 1)
        _Air ("Air at the limb", Color) = (0.2, 0.45, 1, 1)
        _LightsStrength ("Lights", Range(0, 4)) = 2
        _Spin ("Turns per second", Float) = 0.0004
        _CloudSpin ("Cloud turns per second", Float) = 0.00055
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

            TEXTURE2D(_Lights); SAMPLER(sampler_Lights);
            TEXTURE2D(_Surface); SAMPLER(sampler_Surface);

            CBUFFER_START(UnityPerMaterial)
                float4 _SunDir;
                half4 _Sun;
                half4 _Ocean;
                half4 _Land;
                half4 _Cloud;
                half4 _Air;
                half _LightsStrength;
                float _Spin;
                float _CloudSpin;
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
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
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
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float t = _Time.y;
                float2 ground = float2(i.uv.x + frac(t * _Spin), i.uv.y);
                float2 sky = float2(i.uv.x + frac(t * _CloudSpin), i.uv.y);
                half land = SAMPLE_TEXTURE2D(_Surface, sampler_Surface, ground).r;
                half clouds = SAMPLE_TEXTURE2D(_Surface, sampler_Surface, sky).g;
                half3 lights = SAMPLE_TEXTURE2D(_Lights, sampler_Lights, ground).rgb;

                half3 n = normalize(i.normalWS);
                half ndl = dot(n, (half3)_SunDir.xyz);
                half day = saturate(ndl);
                half night = 1 - smoothstep(-0.12, 0.08, ndl);
                half3 c = lerp(_Ocean.rgb, _Land.rgb, land) * _Sun.rgb * day;
                c += lights * _LightsStrength * night * (1 - clouds * 0.75);
                c = lerp(c, _Cloud.rgb * (_Sun.rgb * day + 0.012), clouds * 0.9);
                half3 view = normalize(GetCameraPositionWS() - i.positionWS);
                half rim = 1 - saturate(dot(n, view));
                // Only right at the limb: the deck looks across the planet at a slant, so a wider band blued all of it.
                half limb = rim * rim;
                limb *= limb * limb;
                c += _Air.rgb * limb * (0.08 + smoothstep(-0.2, 0.3, ndl));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
