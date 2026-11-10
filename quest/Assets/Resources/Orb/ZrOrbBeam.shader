// The orb's gaze (ZrOrbPresence): while Claude reads the scene or the pet, a soft cone of light from the orb toward
// it (companions spec: a faked god-ray, not volumetric; the user's pick over a thread to each window). The light the
// eye's ray through each pixel gathers in the cone, from six samples along the stretch of it near the cone: soft
// light, densest on the axis and thinning as the cone widens, fading in from the orb's glass and out toward the far
// end, with faint bands drifting outward like dust. So it shows from the side as a soft column and seen down its
// length (Claude looking at the user) as a glow toward the eye. Shading by how squarely the surface faced the eye, or
// by the ray's nearest pass to the axis alone, showed it from the side only: nearly nothing head-on (2026-11-10).
// The inside faces only (ZrOrbPresence winds them facing in), so each pixel it covers is shaded once, through the
// open end too; the cone is drawn only while Claude looks.
// Additive, no alpha written. In Resources, so the build includes it without a scene referencing it.
Shader "zr/OrbBeam"
{
    Properties
    {
        _Color ("Light", Color) = (1, 0.62, 0.28, 1)
        _Strength ("Strength", Float) = 0.4
        _Near ("Radius at the orb (m; ZrOrbPresence's mesh)", Float) = 0.09
        _Far ("Radius at the far end (m)", Float) = 0.4
        _Level ("Level (ZrOrbPresence eases it in and out)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _Strength;
                half _Level;
                float _Near;
                float _Far;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 viewWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                // The axis: from the orb (xyz) and along it, its length the cone's (the object's z scale).
                float3 origin : TEXCOORD3;
                float3 axis : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(p);
                o.positionWS = p;
                o.viewWS = GetWorldSpaceViewDir(p);
                o.uv = v.uv;
                o.origin = TransformObjectToWorld(float3(0, 0, 0));
                o.axis = TransformObjectToWorld(float3(0, 0, 1)) - o.origin;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // The eye's ray through this pixel (from c along d) and the axis (from o along a, length L).
                float3 c = i.positionWS + i.viewWS;
                float3 d = normalize(-i.viewWS);
                float L = length(i.axis);
                float3 a = i.axis / L;
                float3 w = c - i.origin;
                float b = dot(d, a), dw = dot(d, w), aw = dot(a, w);
                // Where it passes nearest the axis, and the stretch round there it can be in the cone: two radii
                // either side across the axis, longer the more it runs along it, cut to the cone's length and to what
                // lies in front of the eye.
                float across = sqrt(max(1 - b * b, 0.0025));
                float tc = (b * aw - dw) / (across * across);
                float sc = aw + tc * b;
                float half_ = 2 * lerp(_Near, _Far, saturate(sc / L)) / across;
                float t0 = tc - half_, t1 = tc + half_;
                if (abs(b) > 1e-4)
                {
                    float ta = -aw / b, tb = (L - aw) / b;
                    t0 = max(t0, min(ta, tb));
                    t1 = min(t1, max(ta, tb));
                }
                t0 = max(t0, 0);
                float dt = max(t1 - t0, 0) / 6;
                half light = 0;
                [unroll]
                for (int k = 0; k < 6; k++)
                {
                    float3 q = w + (t0 + (k + 0.5) * dt) * d;
                    float s = dot(q, a);
                    float along = saturate(s / L);
                    float r = lerp(_Near, _Far, along);
                    float off2 = max(dot(q, q) - s * s, 0);
                    half fade = smoothstep(0, 0.1, along) * pow(1 - along, 1.6);
                    half bands = 0.8 + 0.2 * sin(along * 38 - _Time.y * 2.5);
                    // Thinner as it widens: the same light spread over more of it.
                    light += exp(-2.5 * off2 / (r * r)) / r * fade * bands * dt;
                }
                return half4(_Color.rgb * (_Strength * _Level * min(light, 2)), 0);
            }
            ENDHLSL
        }
    }
}
