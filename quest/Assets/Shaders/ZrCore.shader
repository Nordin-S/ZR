// The core's light (art/hub/platform.py: core), as Cycles renders it there: a shell of glowing circuitry, a smoked glass
// with a cool rim, a glow shell standing in for bloom, the light pool under the orb. One pass, premultiplied: it adds
// its own light and darkens what is behind it by _Smoke (0 for the additive shells), so the shells need no sorting
// against each other beyond their render queue (inner first). The circuit mask is box-projected in object space, as
// Blender's Image Texture does it, scaled by the shell's radius (set by the import from the mesh's bounds).
// The glass, after the user's reference (2026-11-03): clear, reflecting the room (the Hub's probe, by fresnel, which
// also hides what is behind it as much), and lit gold along its bottom by the light pool under it.
Shader "zr/Core"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.38, 0.05, 1)
        _Strength ("Strength", Float) = 1
        _Circuit ("Circuit mask (box-projected)", 2D) = "white" {}
        _Radius ("Shell radius (object units)", Float) = 1
        _Facing ("Glow toward the eye (power of n.v, 0 off)", Float) = 0
        _Radial ("Fade out along u (power, 0 off)", Float) = 0
        _Rim ("Rim strength", Float) = 0
        _RimPower ("Rim power", Float) = 6
        _RimColor ("Rim colour", Color) = (0.55, 0.85, 1, 1)
        _Smoke ("How much of what is behind it is hidden", Range(0, 1)) = 0
        _Env ("Reflected room (cube)", Cube) = "black" {}
        _EnvStrength ("Reflection", Range(0, 4)) = 0
        _Warm ("Light from below", Color) = (1, 0.6, 0.25, 1)
        _WarmStrength ("Light from below strength", Range(0, 4)) = 0
        _Key ("Highlight from above", Color) = (0.75, 0.9, 1, 1)
        _KeyStrength ("Highlight strength", Range(0, 4)) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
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
                float4 _Circuit_ST;
                float _Radius;
                half _Facing;
                half _Radial;
                half _Rim;
                half _RimPower;
                half4 _RimColor;
                half _Smoke;
                half _EnvStrength;
                half4 _Warm;
                half _WarmStrength;
                half4 _Key;
                half _KeyStrength;
            CBUFFER_END
            TEXTURE2D(_Circuit);
            SAMPLER(sampler_Circuit);
            TEXTURECUBE(_Env);
            SAMPLER(sampler_Env);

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
                float3 positionOS : TEXCOORD0;
                float3 normalOS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 viewWS : TEXCOORD3;
                float2 uv : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(positionWS);
                o.positionOS = v.positionOS.xyz;
                o.normalOS = v.normalOS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.viewWS = GetWorldSpaceViewDir(positionWS);
                o.uv = v.uv;
                return o;
            }

            // Blender's box projection: one sample per axis, weighted toward the face's main axis.
            half circuit(float3 p, float3 n)
            {
                float3 uvw = p / (2 * _Radius) + 0.5;
                float3 w = pow(abs(n), 4);
                w /= w.x + w.y + w.z;
                return SAMPLE_TEXTURE2D(_Circuit, sampler_Circuit, uvw.yz).r * w.x
                     + SAMPLE_TEXTURE2D(_Circuit, sampler_Circuit, uvw.xz).r * w.y
                     + SAMPLE_TEXTURE2D(_Circuit, sampler_Circuit, uvw.xy).r * w.z;
            }

            half4 frag(Varyings i, bool front : SV_IsFrontFace) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                half3 view = normalize(i.viewWS);
                half facing = saturate(abs(dot(n, view)));
                half3 light = _Color.rgb * _Strength * circuit(i.positionOS, normalize(i.normalOS));
                light *= _Facing > 0 ? pow(facing, _Facing) : 1;
                light *= _Radial > 0 ? pow(saturate(1 - i.uv.x), _Radial) : 1;
                half alpha = _Smoke;
                // The rim, reflection and light from below on the front only: from behind, through the glass, they
                // would haze the whole orb.
                if (front)
                {
                    light += _RimColor.rgb * _Rim * pow(1 - facing, _RimPower);
                    half fresnel = 0.04 + 0.96 * pow(1 - facing, 5);
                    half3 r = reflect(-view, n);
                    // The room reflected, more on its upper half, which looks up at the lit ceiling; the lower half
                    // sees the dark floor and is left to the light from below.
                    half upper = saturate(n.y + 0.3);
                    half3 env = SAMPLE_TEXTURECUBE_LOD(_Env, sampler_Env, r, 0).rgb;
                    light += env * fresnel * _EnvStrength * upper;
                    // A broad cool highlight where it mirrors the light overhead (the wormhole), as the reference's
                    // glass shows at its top.
                    half key = saturate(dot(r, normalize(float3(-0.35, 1, -0.25))));
                    light += _Key.rgb * _KeyStrength * (pow(key, 24) * 1.5 + pow(key, 4) * fresnel);
                    alpha = saturate(alpha + fresnel * _EnvStrength * 0.5 * upper);
                    half below = saturate(-n.y);
                    light += _Warm.rgb * _WarmStrength * below * below * (0.3 + 0.7 * pow(1 - facing, 2));
                }
                return half4(light, alpha);
            }
            ENDHLSL
        }
    }
}
