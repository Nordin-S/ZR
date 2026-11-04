// The planet's air (ZrSpace): a shell a little larger than the planet, glowing in a band along its limb, faint blue
// on the night side, bright where the sun lights it and amber where you look through it toward the sun. Additive:
// outside the limb it lays the glow over the stars. Front faces only.
Shader "zr/Atmosphere"
{
    Properties
    {
        _SunDir ("Toward the sun (world)", Vector) = (0.47, 0.06, 0.88, 0)
        _Blue ("Air", Color) = (0.2, 0.5, 1, 1)
        _Amber ("Toward the sun", Color) = (1, 0.5, 0.15, 1)
        _Night ("On the night side", Range(0, 1)) = 0.25
        _Day ("On the day side", Range(0, 4)) = 1.8
        _Edge ("Where the planet's limb is (facing)", Range(0.01, 1)) = 0.26
        _Power ("Falloff inward", Range(1, 12)) = 5
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent-10" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            // Light only: no alpha, so over a panel's hole (zr/PanelHole) or passthrough it adds to what shows through.
            ColorMask RGB
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _SunDir;
                half4 _Blue;
                half4 _Amber;
                half _Night;
                half _Day;
                half _Edge;
                half _Power;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                half3 view = normalize(GetCameraPositionWS() - i.positionWS);
                half3 sun = normalize((half3)_SunDir.xyz);
                half f = saturate(dot(n, view));
                // Nothing at the shell's own edge, most at the planet's limb, fading in over its disc.
                half glow = smoothstep(0, _Edge, f) * pow(1 - f, _Power);
                half lit = smoothstep(-0.35, 0.45, dot(n, sun));
                half toward = pow(saturate(dot(-view, sun)), 4);
                half3 c = lerp(_Blue.rgb, _Amber.rgb, toward * lit) * glow * (_Night + lit * _Day);
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
