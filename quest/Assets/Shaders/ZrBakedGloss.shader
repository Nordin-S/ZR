// Baked surfaces that still look glossy: the lighting comes from a texture baked in Blender (Cycles), and a fresnel
// look-up into the environment's sky adds the reflection a bake can't hold, since it depends on where you stand.
// Unlit otherwise: one extra texture sample over URP Unlit (docs/QUEST-BUDGET.md). The reflection is of a sky at
// infinity on a floor at your feet, so a sharp one slides against the floor as the head moves (no nearby geometry
// in it to anchor it); blurring it to a lower mip hides that and reads as polished rather than mirrored. The tint
// keeps a dark floor dark under a bright sky. A floor's material sets the stencil to 1 and draws at Geometry+10, after
// whatever stands on it, so zr/Glow's mirrored strips show only where the floor is in view.
Shader "zr/BakedGloss"
{
    Properties
    {
        _BaseMap ("Baked", 2D) = "white" {}
        _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _Sky ("Reflected sky", Cube) = "black" {}
        _Gloss ("Reflection at grazing angles", Range(0, 1)) = 0.35
        _Facing ("Reflection looking straight on", Range(0, 1)) = 0.03
        _Fresnel ("Fresnel power", Range(1, 8)) = 4
        _Blur ("Reflection blur (sky mip)", Range(0, 8)) = 0
        _SkyTint ("Reflection tint", Color) = (1, 1, 1, 1)
        [IntRange] _StencilRef ("Stencil (1 = reflecting floor, see zr/Glow)", Range(0, 255)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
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
            TEXTURECUBE(_Sky); SAMPLER(sampler_Sky);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Gloss;
                half _Facing;
                half _Fresnel;
                half _Blur;
                half4 _SkyTint;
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
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 baked = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
                half3 n = normalize(i.normalWS);
                half3 view = normalize(GetCameraPositionWS() - i.positionWS);
                half f = lerp(_Facing, _Gloss, pow(1 - saturate(dot(n, view)), _Fresnel));
                half3 sky = SAMPLE_TEXTURECUBE_LOD(_Sky, sampler_Sky, reflect(-view, n), _Blur).rgb * _SkyTint.rgb;
                return half4(baked + sky * f, 1);
            }
            ENDHLSL
        }
    }
}
