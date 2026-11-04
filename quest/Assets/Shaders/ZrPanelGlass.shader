// Smoked glass behind a panel's frame (ZrPanelFrame). Unlit: the scene has no reflections worth sampling, so the
// glass look comes from a top-lit sheen and an edge tint in the panel's state colour.
// uv.x: 0 at the centre, 1 at the outline; uv.y: 0 at the bottom, 1 at the top.
Shader "zr/PanelGlass"
{
    Properties
    {
        _Tint ("Tint", Color) = (0.02, 0.04, 0.06, 1)
        _Opacity ("Opacity", Range(0, 1)) = 0.55
        _Edge ("Edge tint", Color) = (0.03, 0.2, 0.25, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            // Alpha as coverage (premultiplied eye buffer, ZrEnvironment), so a farther panel shows through it as it should.
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half _Opacity;
                half4 _Edge;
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
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half sheen = 0.06 * i.uv.y * i.uv.y;
                half edge = pow(saturate(i.uv.x), 6);
                half3 c = _Tint.rgb + sheen + _Edge.rgb * edge;
                return half4(c, _Opacity);
            }
            ENDHLSL
        }
    }
}
