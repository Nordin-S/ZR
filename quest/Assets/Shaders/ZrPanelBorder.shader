// Glowing border strip around a panel (ZrPanelFrame). Additive, so the soft falloff reads as glow without a
// bloom pass. uv.x: metres along the outline; uv.y: 0..1 across the strip; vertex alpha: corner flare weight.
Shader "zr/PanelBorder"
{
    Properties
    {
        _Color ("Colour", Color) = (0.1, 0.8, 1, 1)
        _Intensity ("Intensity", Float) = 0.6
        _Core ("Bright line width (fraction of strip)", Range(0.01, 1)) = 0.15
        _Dash ("Dashed (0 solid .. 1 dashed)", Range(0, 1)) = 0
        _DashPeriod ("Dash period (m)", Float) = 0.03
        _DashSpeed ("Dash speed (m/s)", Float) = 0.05
        _Flare ("Corner flare", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+1" "IgnoreProjector" = "True" }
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
                half _Intensity;
                half _Core;
                half _Dash;
                float _DashPeriod;
                float _DashSpeed;
                half _Flare;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half flare : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                o.flare = v.color.a;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // 0 on the line, 1 at the strip's edges.
                half across = abs(i.uv.y * 2 - 1);
                half core = 1 - smoothstep(_Core * 0.5, _Core, across);
                half halo = (1 - across) * (1 - across) * (1 - across) * 0.35;
                // Marching dashes: a square wave along the outline, moving with time.
                float phase = frac((i.uv.x - _Time.y * _DashSpeed) / _DashPeriod);
                half dash = lerp(1, step(phase, 0.55), _Dash);
                half energy = _Intensity * (1 + _Flare * i.flare);
                half3 c = _Color.rgb * energy * (core + halo);
                // Without HDR, intensity past 1 only clips; let it whiten the core instead.
                c += core * saturate(energy - 1) * 0.6;
                return half4(c * dash, 1);
            }
            ENDHLSL
        }
    }
}
