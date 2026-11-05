// The VR keyboard's pads, keys and suggestion slots (ZrKeyboard): a rounded box on a quad, a disc when the radius is
// half its size. Drawn from a distance field so edges stay smooth at any scale, with an outline band for hover and
// state. In Resources, so the build includes it without a scene referencing it.
Shader "zr/KeyShape"
{
    Properties
    {
        _Fill ("Fill", Color) = (0.1, 0.3, 0.6, 0.45)
        _Outline ("Outline", Color) = (0.4, 0.7, 1, 0.9)
        _Size ("Size (m)", Vector) = (0.1, 0.1, 0, 0)
        _Radius ("Corner radius (m)", Float) = 0.05
        _OutlineWidth ("Outline width (m)", Float) = 0.003
        _Grid ("Grid spacing (m), 0 for none", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            // Alpha as coverage (premultiplied eye buffer, ZrEnvironment), so a panel behind shows through as it should.
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Fill;
                half4 _Outline;
                float4 _Size;
                float _Radius;
                float _OutlineWidth;
                float _Grid;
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
                float2 half_ = _Size.xy * 0.5;
                float2 p = (i.uv - 0.5) * _Size.xy;
                float2 q = abs(p) - half_ + _Radius;
                // Signed distance to the rounded box's edge, in metres: negative inside.
                float d = length(max(q, 0)) + min(max(q.x, q.y), 0) - _Radius;
                float aa = max(fwidth(d), 1e-5);
                half inside = saturate(0.5 - d / aa);
                half band = saturate(0.5 - (abs(d + _OutlineWidth * 0.5) - _OutlineWidth * 0.5) / aa);
                // A faint lift toward the top, so the pads read as glass rather than flat stickers.
                half lift = 0.08 * saturate(i.uv.y);
                // Edit mode's grid: lines one pixel wide at the grid spacing, in the outline colour.
                if (_Grid > 0)
                {
                    float2 g = abs(frac(p / _Grid + 0.5) - 0.5) * _Grid / max(fwidth(p), 1e-5);
                    band = max(band, saturate(1 - min(g.x, g.y)) * inside);
                    lift = 0;
                }
                half3 c = lerp(_Fill.rgb + lift, _Outline.rgb, band * _Outline.a);
                half a = max(_Fill.a * inside, band * _Outline.a);
                return half4(c, a);
            }
            ENDHLSL
        }
    }
}
