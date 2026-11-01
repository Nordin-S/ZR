// Soft light around an environment's glowing strips, and the same strips mirrored in a glossy floor. Additive, so
// it reads as glow without a bloom pass (none on the Quest) and needs no sorting.
// uv.x: 0 at the tip of a rounded end, 1 along the strip's length; uv.y: 0..1 across.
//
// As a floor reflection, the mesh is the strips mirrored below the floor. It can't depth-test against a floor it is
// under, so it draws where the floor is the nearest thing instead: the floor's material marks the stencil (drawn
// after the other opaques, so whatever stands on it has already won the depth test there). It fades with depth below
// the floor, as a polished floor blurs and dims what is farther from it.
Shader "zr/Glow"
{
    Properties
    {
        _Color ("Colour", Color) = (0.25, 0.85, 1, 1)
        _Intensity ("Intensity", Float) = 0.5
        _Falloff ("Halo falloff", Float) = 4
        _Core ("Bright line", Float) = 0
        _CoreFalloff ("Bright line falloff", Float) = 80
        _Fade ("Fade per metre below the floor", Float) = 0
        _Fresnel ("Brighter at grazing angles", Range(0, 1)) = 0
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("Depth test", Float) = 4
        [IntRange] _StencilRef ("Stencil value to draw on", Range(0, 255)) = 0
        [Enum(UnityEngine.Rendering.CompareFunction)] _StencilComp ("Stencil test", Float) = 8
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-50" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            ZTest [_ZTest]
            Cull Off
            Stencil { Ref [_StencilRef] Comp [_StencilComp] }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Intensity;
                half _Falloff;
                half _Core;
                half _CoreFalloff;
                half _Fade;
                half _Fresnel;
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
                float3 positionWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 d = float2(1 - i.uv.x, i.uv.y * 2 - 1);
                float r2 = dot(d, d);
                half glow = exp(-r2 * _Falloff) + _Core * exp(-r2 * _CoreFalloff);
                glow *= exp(min(i.positionWS.y, 0) * _Fade);
                half3 view = normalize(i.positionWS - GetCameraPositionWS());
                glow *= lerp(1, 0.3 + 0.7 * (1 - abs(view.y)), _Fresnel);
                return half4(_Color.rgb * _Intensity * glow, 1);
            }
            ENDHLSL
        }
    }
}
