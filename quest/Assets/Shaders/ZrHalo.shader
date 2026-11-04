// A soft glow standing in for bloom round a bright light (the Quest draws no post-processing; the user allowed glow
// geometry where the look needs it, 2026-11-03): a quad (Unity's built-in one) turned to face the eye in the vertex
// shader, about its object's origin, _Size metres across and _Size.y high, a gaussian of _Color, additive.
Shader "zr/Halo"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 0.6, 0.25, 1)
        _Strength ("Strength", Range(0, 4)) = 1
        _Size ("Width, height (m)", Vector) = (2, 0.6, 0, 0)
        _Core ("Hot core (share of the size)", Range(0, 1)) = 0.15
        _Pull ("Drawn this far nearer the eye (m), same size on screen", Float) = 0.8
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" }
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
                half _Strength;
                float4 _Size;
                half _Core;
                float _Pull;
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
                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                float3 toEye = normalize(GetCameraPositionWS() - centre);
                // Level: its width stays horizontal, like a flare along the platform, whichever way the head tilts.
                float3 right = normalize(cross(float3(0, 1, 0), toEye));
                float3 up = cross(toEye, right);
                float2 q = v.uv * 2 - 1;
                float3 p = centre + right * q.x * _Size.x * 0.5 + up * q.y * _Size.y * 0.5;
                // Pulled toward the eye and shrunk to match: it looks the same, but the surface it sits on no longer
                // cuts off its lower half.
                float3 eye = GetCameraPositionWS();
                float d = distance(eye, centre);
                p = eye + (p - eye) * saturate((d - _Pull) / d);
                o.positionCS = TransformWorldToHClip(p);
                o.uv = q;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half r2 = dot(i.uv, i.uv);
                half glow = exp(-r2 * 4) - exp(-4);
                half core = exp(-r2 / (_Core * _Core));
                return half4(_Color.rgb * _Strength * (max(glow, 0) + core), 1);
            }
            ENDHLSL
        }
    }
}
