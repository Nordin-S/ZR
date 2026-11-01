// A shaft of light, such as the Hub's beam from the ceiling's emblem down to the map. Drawn on Unity's Quad mesh: the
// object's y axis is the shaft (the transform's y scale is its length), and the quad turns about that axis to face the
// viewer, so it looks round from every side. Additive, with pulses running along it.
Shader "zr/Beam"
{
    Properties
    {
        _Color ("Colour", Color) = (0.25, 0.85, 1, 1)
        _Width ("Width (m)", Float) = 0.6
        _Intensity ("Glow", Float) = 0.35
        _Core ("Bright core", Float) = 0.8
        _PulseSpeed ("Pulses per second", Float) = 0.4
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" "DisableBatching" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Width;
                half _Intensity;
                half _Core;
                float _PulseSpeed;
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
                float3 onAxis = TransformObjectToWorld(float3(0, v.positionOS.y, 0));
                float3 axis = normalize(TransformObjectToWorldDir(float3(0, 1, 0)));
                float3 side = normalize(cross(axis, GetCameraPositionWS() - onAxis));
                o.positionCS = TransformWorldToHClip(onAxis + side * v.positionOS.x * _Width);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float x = i.uv.x * 2 - 1;
                half across = exp(-x * x * 6) * _Intensity + exp(-x * x * 300) * _Core;
                // Faint at both ends, where it meets the map and the ceiling, so neither end shows a hard cut.
                half ends = smoothstep(0, 0.05, i.uv.y) * smoothstep(1, 0.9, i.uv.y);
                half pulse = 0.8 + 0.4 * pow(0.5 + 0.5 * sin((i.uv.y * 6 - _Time.y * _PulseSpeed) * 6.2832), 8);
                return half4(_Color.rgb * across * ends * pulse, 1);
            }
            ENDHLSL
        }
    }
}
