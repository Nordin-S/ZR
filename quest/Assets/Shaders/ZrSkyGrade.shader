// A cube skybox with a colour grade and a haze along the horizon, so a panorama can be pushed toward an environment's
// look without repainting it (and a new panorama gets the same grade). The grade splits by brightness: darks and
// mids cool toward a dusk blue, highlights keep their warmth, as the sun's glow at the horizon should.
Shader "zr/SkyGrade"
{
    Properties
    {
        [NoScaleOffset] _Tex ("Sky", Cube) = "grey" {}
        _Rotation ("Rotation (degrees)", Range(0, 360)) = 0
        _Exposure ("Exposure", Range(0, 4)) = 1
        _Saturation ("Saturation", Range(0, 2)) = 1
        _Shadows ("Darks and mids tint", Color) = (1, 1, 1, 1)
        _Highlights ("Highlights tint", Color) = (1, 1, 1, 1)
        _Split ("Brightness where highlights begin", Range(0, 1)) = 0.5
        _Haze ("Haze colour", Color) = (0.35, 0.45, 0.65, 1)
        _HazeAmount ("Haze at the horizon", Range(0, 1)) = 0
        _HazeWidth ("Haze height (sine of elevation)", Range(0.01, 1)) = 0.12
        _HazeBelow ("Haze below the horizon, relative", Range(0, 4)) = 2
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURECUBE(_Tex); SAMPLER(sampler_Tex);

            CBUFFER_START(UnityPerMaterial)
                float _Rotation;
                half _Exposure;
                half _Saturation;
                half4 _Shadows;
                half4 _Highlights;
                half _Split;
                half4 _Haze;
                half _HazeAmount;
                half _HazeWidth;
                half _HazeBelow;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float a = radians(_Rotation);
                float s = sin(a), c = cos(a);
                float3 p = v.positionOS.xyz;
                o.positionCS = TransformObjectToHClip(float3(c * p.x - s * p.z, p.y, s * p.x + c * p.z));
                o.dir = p;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 d = normalize(i.dir);
                half3 c = SAMPLE_TEXTURECUBE(_Tex, sampler_Tex, d).rgb * _Exposure;
                half l = dot(c, half3(0.2126, 0.7152, 0.0722));
                c = lerp(l.xxx, c, _Saturation);
                c *= lerp(_Shadows.rgb, _Highlights.rgb, smoothstep(_Split * 0.5, _Split * 1.5, l));
                half h = d.y < 0 ? -d.y / _HazeBelow : d.y;
                c = lerp(c, _Haze.rgb, _HazeAmount * exp(-h / _HazeWidth));
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
