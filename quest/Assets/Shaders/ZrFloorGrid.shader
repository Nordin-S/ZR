// A floor of grid lines that fades into the horizon colour with distance, so its edge never shows. Opaque and
// unlit: one pass, no overdraw (docs/QUEST-BUDGET.md). Lines are antialiased from screen-space derivatives.
Shader "zr/FloorGrid"
{
    Properties
    {
        _Floor ("Floor", Color) = (0.02, 0.02, 0.04, 1)
        _Line ("Line", Color) = (0.25, 0.3, 0.45, 1)
        _Fade ("Fade to", Color) = (0.15, 0.17, 0.27, 1)
        _Cell ("Cell size (m)", Float) = 1
        _Width ("Line width (cells)", Range(0.001, 0.2)) = 0.02
        _Distance ("Fade distance (m)", Float) = 25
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

            CBUFFER_START(UnityPerMaterial)
                half4 _Floor;
                half4 _Line;
                half4 _Fade;
                float _Cell;
                half _Width;
                float _Distance;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 cell = i.positionWS.xz / _Cell;
                float2 w = fwidth(cell);
                float2 d = abs(frac(cell - 0.5) - 0.5);
                float2 line2 = 1 - smoothstep(_Width - w, _Width + w, d);
                half l = max(line2.x, line2.y);
                // Lines thinner than a pixel break up into crawling dots; they're gone before cells shrink to 5 px.
                l *= saturate(1 - max(w.x, w.y) * 5);
                half3 c = lerp(_Floor.rgb, _Line.rgb, l);
                float dist = length(i.positionWS.xz - GetCameraPositionWS().xz);
                return half4(lerp(c, _Fade.rgb, saturate(dist / _Distance)), 1);
            }
            ENDHLSL
        }
    }
}
