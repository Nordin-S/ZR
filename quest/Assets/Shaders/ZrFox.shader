// The pet fox as a light construct (spec, The pet; art/fox-concept.png): translucent facets running orange at the nose
// to violet at the tail's tip, their creases drawn as glowing lines with bright nodes where they meet, the silhouette
// brighter, glowing eyes, and a soft aura round the body. Unlit and additive, so it needs no sorting and adds to what
// is behind it; the glow is drawn here, as the Hub has no bloom. No textures: art/pets/fox.py export puts the
// triangle's barycentric corner in uv0 and, in uv1, where along the fox the vertex is (x) and which of the triangle's
// edges are creases and whether it is an eye (y, bits 1/2/4 for the edges opposite corners 0/1/2, 8 an eye).
// Normals are smooth, for the aura; the facets' flat ones are worked out per pixel. The defaults are the user's tuning
// in the Hub (2026-11-08).
Shader "zr/Fox"
{
    Properties
    {
        _Nose ("Colour at the nose", Color) = (1, 0.45, 0.12, 1)
        _Body ("Colour at the hips", Color) = (1, 0.3, 0.4, 1)
        _TailMid ("Colour along the tail", Color) = (0.95, 0.25, 0.78, 1)
        _Tip ("Colour at the tail's tip", Color) = (0.62, 0.3, 1, 1)
        _Fill ("Facets: glow", Range(0, 1)) = 0.497
        _Rim ("Silhouette: glow", Range(0, 2)) = 1
        _Line ("Edges: line width (pixels)", Range(0.5, 4)) = 0.65
        _Halo ("Edges: halo width (pixels)", Range(0.5, 12)) = 2.5
        _HaloGlow ("Edges: halo glow", Range(0, 1)) = 0.49
        _Hot ("Edges: their hot colour", Color) = (1, 0.86, 0.55, 1)
        _White ("Edges: share of the hot colour", Range(0, 1)) = 0.469
        _Node ("Nodes: glow", Range(0, 2)) = 1.33
        _Back ("Far side: share of the glow", Range(0, 1)) = 0.344
        _Eye ("Eyes: colour", Color) = (1, 0.95, 0.85, 1)
        _Aura ("Aura: reach (m)", Range(0, 0.1)) = 0.009
        _AuraGlow ("Aura: glow", Range(0, 1)) = 0.331
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _Nose, _Body, _TailMid, _Tip, _Hot, _Eye;
            half _Fill, _Rim, _Line, _Halo, _HaloGlow, _White, _Node, _Back, _Aura, _AuraGlow;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 bary : TEXCOORD0;
            float2 glow : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        half3 Ramp(half t)
        {
            half3 c = lerp(_Nose.rgb, _Body.rgb, saturate(t / 0.34));
            c = lerp(c, _TailMid.rgb, saturate((t - 0.34) / 0.3));
            return lerp(c, _Tip.rgb, saturate((t - 0.64) / 0.36));
        }
        ENDHLSL

        // The aura: the body grown out along its smooth normals, only its far side drawn, brightest straight through
        // the middle and fading to nothing at its outline, so it shows as a glow behind the body spilling past its
        // edge.
        Pass
        {
            Name "Aura"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half along : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 viewWS : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz) + o.normalWS * _Aura;
                o.positionCS = TransformWorldToHClip(positionWS);
                o.along = v.glow.x;
                o.viewWS = GetWorldSpaceViewDir(positionWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half through = saturate(-dot(normalize(i.normalWS), normalize(i.viewWS)));
                return half4(Ramp(i.along) * through * through * _AuraGlow, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Body"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 bary : TEXCOORD0;
                half4 flags : TEXCOORD1;  // 1 for each edge that glows, and for an eye; the same at all three corners
                half along : TEXCOORD2;
                float3 positionWS : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.bary = float3(v.bary, 1 - v.bary.x - v.bary.y);
                float m = round(v.glow.y);
                o.flags = half4(fmod(m, 2), fmod(floor(m / 2), 2), fmod(floor(m / 4), 2), floor(m / 8));
                o.along = v.glow.x;
                return o;
            }

            half4 frag(Varyings i, bool front : SV_IsFrontFace) : SV_Target
            {
                // Distance to each edge in pixels, through the barycentrics' screen derivatives; edges that aren't
                // creases far away.
                float3 w = max(fwidth(i.bary), 1e-6);
                float3 px = lerp(1e4, i.bary / w, i.flags.xyz);
                float edge = min(px.x, min(px.y, px.z));
                half stroke = saturate(_Line + 0.5 - edge);
                half halo = exp(-edge / _Halo) * _HaloGlow;
                // Bright where creases meet: the distance to the nearest corner, in pixels.
                float3 corner = (1 - i.bary) / w;
                half node = exp(-min(corner.x, min(corner.y, corner.z)) / 1.6) * _Node;
                // The facet brighter towards its creases, as if lit from its edges.
                float3 inside = lerp(1, i.bary * 3, i.flags.xyz);
                half near = 1 - saturate(min(inside.x, min(inside.y, inside.z)));
                half facet = _Fill * (0.35 + 0.65 * near * near);
                // The facet's own normal, flat, from how its position changes across the screen; only its angle to
                // the view matters, so not which way it faces.
                float3 n = normalize(cross(ddx(i.positionWS), ddy(i.positionWS)));
                half nv = abs(dot(n, normalize(GetWorldSpaceViewDir(i.positionWS))));
                half rim = _Rim * (1 - nv) * (1 - nv);

                half3 c = Ramp(i.along);
                half3 hot = lerp(c, _Hot.rgb, _White);
                half3 col = c * (facet + rim + halo) + hot * (stroke + node);
                // An eye glows all over, hottest in its middle.
                half middle = saturate(min(i.bary.x, min(i.bary.y, i.bary.z)) * 4);
                col = lerp(col, _Eye.rgb * (0.7 + 0.6 * middle), i.flags.w);
                return half4(col * (front ? 1 : _Back), 1);
            }
            ENDHLSL
        }
    }
}
