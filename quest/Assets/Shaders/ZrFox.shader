// The pet fox (spec, The pet): the user's second Tripo fox (art/pets/fox.py) as a hologram, as iris is (zr/Avatar; the
// user's ask, 2026-11-14): its colour texture as light, so its fur glows faintly in its own orange to violet and you
// see through it as smoky glass; its network of lines (the user's mask) lit in the fur's own colour, hotter; a rim
// where it turns away; glints running out from its chest along the lines, each lighting the glass round it; fine
// scanlines, a scan band sweeping up, a slight flicker, and now and then a thin slice of it jumping aside in static.
// Not iris's orb, voice or rezzing: those are hers.
//
// Premultiplied as she is (Blend One OneMinusSrcAlpha): the glass covers what is behind by its alpha and the light
// adds. A depth pass first, so only the nearest surface is drawn and the far legs don't show through as a tangle of
// lines. Both sides drawn: its fur is 455 loose single-sided cards. After the panels' glass (Transparent+10).
//
// From art/pets/fox.py export: _Colour its texture; _Mask R its lines, A them blurred; uv1.x how far the vertex is from
// its chest (metres). _ZrPetFeet, its paws' height in the world, is ZrPet's.
// (Until 2026-11-14 this drew the first, faceted fox: barycentric edges, a ramp and an aura; then the second plainly.)
Shader "zr/Fox"
{
    Properties
    {
        _Colour ("Body (its texture)", 2D) = "black" {}
        _Mask ("Light (R lines, A their glow)", 2D) = "black" {}
        _Body ("Body: its own light", Range(0, 2)) = 0.55
        _Glass ("Glass: how much it covers", Range(0, 1)) = 0.35
        _DarkClear ("Glass: how much clearer its darker fur is", Range(0, 1)) = 0.85
        _DarkBelow ("Glass: brightness (linear) below which fur clears", Range(0.02, 1)) = 0.35
        _Tint ("Glass: colour", Color) = (0.02, 0.016, 0.02, 1)
        _Hot ("Light: its hot colour", Color) = (1, 0.88, 0.7, 1)
        _LineStrength ("Lines", Range(0, 4)) = 1.2
        _LineFrom ("Lines: the mask's level they start at", Range(0, 1)) = 0.45
        _LineHot ("Lines: share of the hot colour", Range(0, 1)) = 0.3
        _Rim ("Rim: glow", Range(0, 2)) = 0.5
        _RimCover ("Rim: how much more it covers", Range(0, 1)) = 0.35
        _RimPower ("Rim: tightness", Range(1, 8)) = 3
        _Glints ("Glints", Range(0, 8)) = 3
        _GlintLength ("Glints: length (m)", Range(0.005, 0.2)) = 0.05
        _GlintGlow ("Glints: glow round them", Range(0, 4)) = 1.2
        _Scanlines ("Scanlines", Range(0, 1)) = 0.25
        _ScanSpacing ("Scanlines: spacing (m)", Range(0.003, 0.05)) = 0.008
        _Sweep ("Scan band", Range(0, 1)) = 0.3
        _Flicker ("Flicker", Range(0, 1)) = 0.1
        _Glitch ("Interference: how often (0-1)", Range(0, 1)) = 0.08
        _GlitchShift ("Interference: how far a slice jumps (m)", Range(0, 0.1)) = 0.015
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" "IgnoreProjector" = "True" }
        Cull Off

        HLSLINCLUDE
        #pragma multi_compile_instancing
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_Colour); SAMPLER(sampler_Colour);
        TEXTURE2D(_Mask); SAMPLER(sampler_Mask);

        CBUFFER_START(UnityPerMaterial)
            float4 _Colour_ST;
            half4 _Tint, _Hot;
            half _Body, _Glass, _DarkClear, _DarkBelow, _LineStrength, _LineFrom, _LineHot, _Rim, _RimCover, _RimPower, _Glints, _GlintGlow;
            float _GlintLength, _Scanlines, _ScanSpacing, _Sweep, _Flicker, _Glitch, _GlitchShift;
        CBUFFER_END

        float _ZrPetFeet;

        // How tall it is (m), for where a slice jumps and the scan band's sweep.
        #define TOP 0.65

        float Hash(float x) { return frac(sin(x * 127.1 + 311.7) * 43758.5453); }
        float Hash2(float2 p) { return frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453); }
        float Noise(float x)
        {
            float i = floor(x), f = frac(x);
            return lerp(Hash(i), Hash(i + 1), f * f * (3 - 2 * f));
        }
        float Noise2(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3 - 2 * f);
            return lerp(lerp(Hash2(i), Hash2(i + float2(1, 0)), f.x), lerp(Hash2(i + float2(0, 1)), Hash2(i + 1), f.x), f.y);
        }

        // The interference at a height above the paws: 1 inside the slice that is jumping, and how far it jumps. A new
        // chance every quarter second (offset from iris's, so the two don't glitch together); it stutters while it lasts.
        float2 Glitch(float height)
        {
            float t = _Time.y + 0.13;
            float slot = floor(t * 4);
            float on = step(Hash(slot * 1.31 + 5), _Glitch) * step(0.4, Hash(floor(t * 30) + slot));
            float centre = 0.05 + (TOP - 0.1) * Hash(slot * 2.73 + 5);
            float half_ = 0.01 + 0.04 * Hash(slot * 5.17 + 5);
            float inside = on * step(abs(height - centre), half_);
            return float2(inside, (Hash(slot * 7.71 + 5) - 0.5) * 2 * _GlitchShift * inside);
        }

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float2 uv : TEXCOORD0;
            float2 heart : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
            half3 normalWS : TEXCOORD2;
            // x from the chest along the body (m), y the height above the paws (m), z inside a jumping slice.
            float3 body : TEXCOORD3;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings vert(Attributes v)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 p = TransformObjectToWorld(v.positionOS.xyz);
            float height = p.y - _ZrPetFeet;
            float2 g = Glitch(height);
            p += TransformObjectToWorldDir(float3(1, 0, 0)) * g.y;
            o.positionWS = p;
            o.positionCS = TransformWorldToHClip(p);
            o.uv = v.uv;
            o.normalWS = TransformObjectToWorldNormal(v.normalOS);
            o.body = float3(v.heart.x, height, g.x);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "Depth"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "Hologram"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings i, bool front : SV_IsFrontFace) : SV_Target
            {
                float t = _Time.y;
                half3 c = SAMPLE_TEXTURE2D(_Colour, sampler_Colour, i.uv).rgb;
                half4 m = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, i.uv);
                // A fur card's back faces the user as often as its front: its normal turned to them.
                half3 n = normalize(front ? i.normalWS : -i.normalWS);
                half3 view = normalize(GetWorldSpaceViewDir(i.positionWS));
                half rim = pow(1 - saturate(dot(n, view)), _RimPower);
                // The fur's own hue at full brightness, for its lines and rim: orange at the head to violet at the tail.
                half3 hue = c / max(max(c.r, max(c.g, c.b)), 0.05);

                // Glints: four runs of light out from the chest, each fading in and out on its own clock; where a run
                // has got to varies a little across the body, so each line has its own.
                float phase = Noise2(i.uv * 6) * 0.25;
                half glint = 0;
                for (int k = 0; k < 4; k++)
                {
                    float at = frac(Hash(k * 7.1) + phase + t * (0.15 + 0.08 * Hash(k * 3.3))) * 0.85;
                    float life = sin(saturate(frac(t * (0.09 + 0.05 * Hash(k + 0.5)) + Hash(k * 1.9))) * PI);
                    glint += exp(-abs(i.body.x - at) / _GlintLength) * life;
                }
                half lines = smoothstep(_LineFrom, 1, m.r);
                half3 lineColour = lerp(hue, _Hot.rgb, _LineHot);

                half3 light = c * _Body
                            + lineColour * lines * _LineStrength
                            + _Hot.rgb * glint * (lines * _Glints + m.a * _GlintGlow)
                            + hue * rim * _Rim;
                // Its darker fur clears towards nothing (the user's ask, 2026-11-14), so it reads as light with gaps,
                // not a dark shape; the rim still covers, so its outline holds.
                half bright = smoothstep(0, _DarkBelow, dot(c, half3(0.2126, 0.7152, 0.0722)));
                half cover = saturate(_Glass * lerp(1, bright, _DarkClear) + rim * _RimCover);

                // Scanlines, fading out where they'd be finer than a few pixels; a band sweeping up every few seconds.
                float s = i.body.y / _ScanSpacing;
                half fine = saturate(1 - fwidth(s) * 0.6);
                half scan = 1 - _Scanlines * fine * (0.5 + 0.5 * sin(s * 2 * PI - t * 3));
                half sweep = _Sweep * exp(-pow((i.body.y - (frac(t * 0.17) * (TOP + 0.3) - 0.15)) * 25, 2));
                light = light * scan + hue * sweep * 0.4;
                cover = cover * scan + sweep * 0.1;
                // Flicker, and now and then a dropout for a frame or two.
                half flicker = (1 - _Flicker * Noise(t * 7 + 3)) * (Hash(floor(t * 11) + 0.5) > 0.985 ? 0.5 : 1);
                // Inside a jumping slice: static, a cold shift and less glass.
                if (i.body.z > 0)
                {
                    half noise = Hash2(floor(i.uv * 900) + floor(t * 40));
                    light = light * 0.7 + half3(0.3, 0.75, 1) * noise * 0.35;
                    cover *= 0.6;
                }
                light *= flicker;
                return half4(_Tint.rgb * cover + light, cover);
            }
            ENDHLSL
        }
    }
}
