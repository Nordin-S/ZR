// A streak of light across the sky (ZrSpace): a meteor burning up in the planet's air, or a shooting star. One quad,
// laid out here between _Tail and _Head (world) and turned to face the eye, so the script only moves two points:
// UV x runs tail (0) to head (1), y across (-1 to 1). Brightest at its head, its trail fading behind; additive.
Shader "zr/Streak"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.8, 0.55, 1)
        _Head ("Head (world)", Vector) = (0, 0, 0, 0)
        _Tail ("Tail (world)", Vector) = (0, 0, 0, 0)
        _Width ("Width at the head (m)", Float) = 1
        _Fade ("Brightness", Range(0, 1)) = 0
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
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _Head;
                float4 _Tail;
                float _Width;
                half _Fade;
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
                float3 p = lerp(_Tail.xyz, _Head.xyz, v.uv.x);
                float3 along = _Head.xyz - _Tail.xyz;
                float3 side = normalize(cross(along, GetCameraPositionWS() - p));
                p += side * v.uv.y * _Width * (0.35 + 0.65 * v.uv.x);
                o.positionCS = TransformWorldToHClip(p);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half across = exp(-i.uv.y * i.uv.y * 4);
                half trail = i.uv.x * i.uv.x;
                // A hot head at the front end, rounded off.
                half head = smoothstep(0.85, 0.97, i.uv.x) * (1 - smoothstep(0.97, 1, i.uv.x));
                half3 c = _Color.rgb * across * (trail * 0.8 + head * 1.5) + head * across * across * 0.5;
                return half4(c * _Fade, 1);
            }
            ENDHLSL
        }
    }
}
