// The wormhole over the Hub's ceiling (art/hub/platform.py: wormhole), after the user's reference: clouds of light
// swirling round a funnel and falling down its throat into black, specks of light drawn in after them. The funnel
// itself is never seen: at its mouth everything fades out into the stars, and deep in its throat to black, which
// covers the stars behind it, light gone in.
// Premultiplied alpha: the light adds, the darkness takes the sky away. UV: u round the funnel, v from its mouth (0)
// to its throat (1). The flow texture (art/hub/sky.py: wormhole) tiles both ways: R cloud, G its colour, B specks.
Shader "zr/Wormhole"
{
    Properties
    {
        _Flow ("Flow (R cloud, G colour, B specks)", 2D) = "black" {}
        _Cold ("Cold light", Color) = (0.35, 0.55, 1, 1)
        _Warm ("Warm light", Color) = (1, 0.55, 0.25, 1)
        _Ring ("Ring of light at the throat", Color) = (0.85, 0.8, 1, 1)
        _Around ("Repeats round the funnel (whole)", Float) = 2
        _Twist ("Twist down the funnel (turns)", Float) = 1.6
        _Spin ("Spin (turns per second)", Float) = 0.025
        _Fall ("Fall (repeats per second)", Float) = 0.12
        _Depth ("Repeats down the funnel (whole)", Float) = 3
        _Brightness ("Brightness", Range(0, 4)) = 1.4
        _Mouth ("Fade-in at the mouth (v)", Range(0.01, 0.5)) = 0.22
        _Throat ("Black from (v)", Range(0.5, 1)) = 0.86
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_Flow); SAMPLER(sampler_Flow);

            CBUFFER_START(UnityPerMaterial)
                float4 _Flow_ST;
                half4 _Cold;
                half4 _Warm;
                half4 _Ring;
                float _Around;
                float _Twist;
                float _Spin;
                float _Fall;
                float _Depth;
                half _Brightness;
                half _Mouth;
                half _Throat;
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
                float t = _Time.y;
                float v = i.uv.y;
                // Round and down a spiral: the deeper, the further round; both turn and fall with time. Whole repeats
                // round it, so the texture meets itself at the seam.
                float round_ = (i.uv.x + v * _Twist) * _Around + frac(t * _Spin) * _Around;
                float down = v * _Depth - frac(t * _Fall / _Depth) * _Depth;
                half4 a = SAMPLE_TEXTURE2D(_Flow, sampler_Flow, float2(round_, down));
                // A second, finer layer turning faster, so the swirl never reads as one texture sliding.
                half4 b = SAMPLE_TEXTURE2D(_Flow, sampler_Flow, float2(round_ * 2 + 0.37, down * 1.7 - frac(t * _Fall * 0.12) * 5));
                half cloud = a.r * (0.4 + 1.2 * b.r);
                half3 c = lerp(_Cold.rgb, _Warm.rgb, smoothstep(0.35, 0.75, a.g)) * cloud;
                c += _Ring.rgb * (a.b + b.b) * 0.8;
                // Brighter as it falls in, to a ring of light just before the dark.
                half depth = smoothstep(0, _Throat, v);
                half ring = exp(-pow((v - _Throat + 0.05) / 0.06, 2));
                c = c * (0.35 + 1.5 * depth * depth) + _Ring.rgb * ring * (0.4 + cloud);
                half fadeIn = smoothstep(0, _Mouth, v);
                half black = smoothstep(_Throat - 0.02, _Throat + 0.06, v);
                c *= fadeIn * (1 - black) * _Brightness;
                // Covers the sky more the deeper it goes, entirely in the throat.
                half alpha = fadeIn * saturate(0.15 + 0.6 * depth + cloud * 0.3 + black);
                return half4(c, alpha);
            }
            ENDHLSL
        }
    }
}
