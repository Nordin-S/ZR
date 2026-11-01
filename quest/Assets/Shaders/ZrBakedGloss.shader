// Baked surfaces that still look glossy: the lighting comes from a texture baked in Blender (Cycles), and a fresnel
// look-up into the environment's sky adds the reflection a bake can't hold, since it depends on where you stand. The
// cube is either the sky alone, at infinity, or a capture of the whole environment, corrected for parallax.
// Unlit otherwise: two extra texture samples over URP Unlit (docs/QUEST-BUDGET.md). The reflection is of a sky at
// infinity on a floor at your feet, so a sharp one slides against the floor as the head moves (no nearby geometry
// in it to anchor it); blurring it to a lower mip hides that and reads as polished rather than mirrored. The tint
// keeps a dark floor dark under a bright sky.
// A detail tile (art/hub/detail.py), projected in world space along the surface's main axis since the baked UVs are an
// atlas, bends the reflection and varies its strength: a perfect mirror is what makes a surface look rendered.
Shader "zr/BakedGloss"
{
    Properties
    {
        _BaseMap ("Baked", 2D) = "white" {}
        _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _Sky ("Reflected sky", Cube) = "black" {}
        _Gloss ("Reflection at grazing angles", Range(0, 1)) = 0.35
        _Facing ("Reflection looking straight on", Range(0, 1)) = 0.03
        _Fresnel ("Fresnel power", Range(1, 8)) = 4
        _Blur ("Reflection blur (sky mip)", Range(0, 8)) = 0
        _SkyTint ("Reflection tint", Color) = (1, 1, 1, 1)
        _ProbeRadius ("Room radius (0: the cube is a sky at infinity)", Float) = 0
        _ProbeCenter ("Where the cube was captured (world)", Vector) = (0, 1.5, 0, 0)
        _ProbeFloor ("Room floor height (world)", Float) = 0
        _ProbeCeiling ("Room ceiling height (world)", Float) = 7.4
        _Detail ("Detail (RG normal, B reflection strength / 2)", 2D) = "grey" {}
        _DetailScale ("Detail tile size (m)", Float) = 4
        _DetailNormal ("Detail bumpiness", Range(0, 4)) = 0
        _DetailGloss ("Detail reflection variation", Range(0, 1)) = 0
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

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURECUBE(_Sky); SAMPLER(sampler_Sky);
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Gloss;
                half _Facing;
                half _Fresnel;
                half _Blur;
                half4 _SkyTint;
                float _ProbeRadius;
                float4 _ProbeCenter;
                float _ProbeFloor;
                float _ProbeCeiling;
                float _DetailScale;
                half _DetailNormal;
                half _DetailGloss;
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
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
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
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            // A cube captured inside a room shows the room from its capture point, not from here: follow the
            // reflected ray to the room's walls (a vertical cylinder) or its floor or ceiling, and look up the cube
            // toward that point instead, so reflections stay put as the viewer moves.
            float3 Parallax(float3 p, float3 r)
            {
                float2 o = p.xz - _ProbeCenter.xz;
                float a = dot(r.xz, r.xz);
                float b = dot(o, r.xz);
                float c = dot(o, o) - _ProbeRadius * _ProbeRadius;
                float t = a > 1e-5 ? (-b + sqrt(max(b * b - a * c, 0))) / a : 1e5;
                float plane = r.y > 0 ? _ProbeCeiling : _ProbeFloor;
                if (abs(r.y) > 1e-5)
                    t = min(t, max((plane - p.y) / r.y, 0));
                return p + r * t - _ProbeCenter.xyz;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 baked = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
                half3 n = normalize(i.normalWS);
                half3 a = abs(n);
                float2 duv;
                half3 t, b;
                if (a.y > max(a.x, a.z))
                {
                    duv = i.positionWS.xz; t = half3(1, 0, 0); b = half3(0, 0, 1);
                }
                else if (a.x > a.z)
                {
                    duv = i.positionWS.zy; t = half3(0, 0, 1); b = half3(0, 1, 0);
                }
                else
                {
                    duv = i.positionWS.xy; t = half3(1, 0, 0); b = half3(0, 1, 0);
                }
                half3 d = SAMPLE_TEXTURE2D(_Detail, sampler_Detail, duv / _DetailScale).rgb;
                half2 bend = (d.xy * 2 - 1) * _DetailNormal;
                n = normalize(n + t * bend.x + b * bend.y);
                half3 view = normalize(GetCameraPositionWS() - i.positionWS);
                half f = lerp(_Facing, _Gloss, pow(1 - saturate(dot(n, view)), _Fresnel)) * lerp(1, d.b * 2, _DetailGloss);
                float3 r = reflect(-view, n);
                if (_ProbeRadius > 0)
                    r = Parallax(i.positionWS, r);
                half3 sky = SAMPLE_TEXTURECUBE_LOD(_Sky, sampler_Sky, r, _Blur).rgb * _SkyTint.rgb;
                return half4(baked + sky * f, 1);
            }
            ENDHLSL
        }
    }
}
