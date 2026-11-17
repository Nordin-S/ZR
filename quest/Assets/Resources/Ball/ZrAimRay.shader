// The aiming ray (ZrBall): a thin beam from the right hand's ray toward the ball while the user aims at it (the user's
// ask, 2026-11-17: the glow alone made it hard to aim). One quad laid out here between _Start and _End (world) and
// turned to face the eye, as zr/Streak: UV x runs start (0) to end (1), y across (-1 to 1). A white-hot core in a soft
// glow of the ball's colour, beads of light running out along it; it fades in over _FadeIn metres from the hand and
// out over the last _FadeOut before the ball, so it neither starts in the hand nor stabs into the ball. Additive.
Shader "zr/AimRay"
{
    Properties
    {
        _Color ("Colour", Color) = (0.3, 0.9, 1, 1)
        _Start ("Start (world)", Vector) = (0, 0, 0, 0)
        _End ("End (world)", Vector) = (0, 0, 0, 1)
        _Width ("Width (m)", Float) = 0.012
        _FadeIn ("Fade in from the start (m)", Float) = 0.3
        _FadeOut ("Fade out before the end (m)", Float) = 0.35
        _Strength ("Strength", Range(0, 1)) = 0
        _Hot ("Core brightness (snapped)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            // Light only, as zr/Streak: over a panel's hole or passthrough it adds to what shows through.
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
                float4 _Start;
                float4 _End;
                float _Width;
                float _FadeIn;
                float _FadeOut;
                half _Strength;
                half _Hot;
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
                // x: metres from the start, y: across (-1 to 1), z: the beam's length.
                float3 at : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 along = _End.xyz - _Start.xyz;
                float3 p = _Start.xyz + along * v.uv.x;
                float3 side = normalize(cross(along, GetCameraPositionWS() - p));
                p += side * v.uv.y * _Width * 0.5;
                o.positionCS = TransformWorldToHClip(p);
                float len = max(1e-4, sqrt(dot(along, along)));
                o.at = float3(v.uv.x * len, v.uv.y, len);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float d = i.at.x, len = i.at.z;
                half y = i.at.y;
                // Across: a thin core in a wider glow, both soft-edged.
                half core = exp(-y * y * 40);
                half glow = exp(-y * y * 4);
                // Along: in from the hand, out before the ball, never longer than the beam allows.
                half fadeIn = min(_FadeIn, len * 0.4), fadeOut = min(_FadeOut, len * 0.4);
                half ramp = smoothstep(0, fadeIn, d) * smoothstep(0, fadeOut, len - d);
                // Beads every 0.45 m running out toward the ball at 2.2 m/s, soft so they read as light in the beam.
                half bead = frac(d / 0.45 - _Time.y * 2.2 / 0.45);
                bead = exp(-(bead - 0.5) * (bead - 0.5) * 60);
                half3 c = _Color.rgb * (glow * (0.35 + 0.45 * bead) + core * 0.9)
                        + core * lerp(0.25, 0.7, _Hot);
                return half4(c * ramp * _Strength, 1);
            }
            ENDHLSL
        }
    }
}
