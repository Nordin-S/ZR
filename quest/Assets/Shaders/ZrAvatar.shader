// The avatar, iris's body (docs/avatar-feature, The body; art/avatar/Iris-front.jpg), as a hologram (the user's call,
// 2026-11-13): Tripo's colour texture as light, so its amber lines, orb and eyes shine and its grey body is faint,
// smoky glass you see through; a brighter rim where the body turns away; fine scanlines, a scan band sweeping up and
// a slight flicker; glints running out from the heart along the lines, each lighting the glass round it, as the
// wrist hub's cards have along their edges (zr/HubCard); and now and then interference: a thin slice of the body jumps aside and breaks into static.
//
// Premultiplied as the cards (Blend One OneMinusSrcAlpha, the eye buffer's own blending): the glass covers what is
// behind by its alpha while the light comes with alpha 0 and adds, so over a panel it lights the window instead of
// hiding it. A depth pass first, so only the nearest surface is drawn and the far arm or the back of the head don't
// show through as a tangle of lines; after the panels' glass and borders (Transparent+10), so that depth doesn't cut
// them out behind it. Behind a panel it fails the depth test against the panel's hole, as everything does.
//
// Rezzing out of the core and back (ZrAvatar: _Rez, per renderer, 0 gone to 1 whole): she builds up from the feet,
// a bright edge where she is being drawn, and dissolves down the same way.
//
// The orb's presence in her (avatar spec, The design; slice 5), as the orb's own (ZrOrbPresence): her heart beats on
// the orb's pulse (_Heart, a phase ZrAvatar keeps on ZrCoreMotion's clock: faster working, uneven unsure, held when
// interrupted) and her glints run on a clock that runs faster while she works (_GlintClock); unsure, her lines waver;
// an error, they break into pieces and her body jumps in slices for a moment; a finding, a front of light runs out
// from her heart along every line and they flare; away, she is dimmer; looking, her eyes brighter; speaking, her heart
// swells with her voice and lights her lines near it (_ZrVoice, ZrAvatarVoice).
//
// From art/avatar/avatar.py: _Colour Tripo's colour texture; _Mask where the light runs (R lines, G orb and rings,
// B eyes, A the lines' glow); uv1.x how far the vertex is from the heart along the body (metres).
Shader "zr/Avatar"
{
    Properties
    {
        _Colour ("Body (Tripo's colour)", 2D) = "black" {}
        _Mask ("Light (R lines, G orb, B eyes)", 2D) = "black" {}
        _Body ("Body: its own light", Range(0, 2)) = 0.35
        _Glass ("Glass: how much it covers", Range(0, 1)) = 0.3
        _Tint ("Glass: colour", Color) = (0.02, 0.018, 0.016, 1)
        _Amber ("Light", Color) = (1, 0.62, 0.28, 1)
        _Hot ("Light: its hot colour", Color) = (1, 0.88, 0.62, 1)
        _LineStrength ("Lines", Range(0, 4)) = 1.1
        _OrbStrength ("Orb", Range(0, 6)) = 1.6
        _EyeStrength ("Eyes", Range(0, 6)) = 2
        _Rim ("Rim: glow", Range(0, 2)) = 0.45
        _RimCover ("Rim: how much more it covers", Range(0, 1)) = 0.35
        _RimPower ("Rim: tightness", Range(1, 8)) = 3
        _Glints ("Glints", Range(0, 8)) = 4
        _GlintLength ("Glints: length (m)", Range(0.005, 0.2)) = 0.08
        _GlintGlow ("Glints: glow round them", Range(0, 4)) = 1.5
        _Scanlines ("Scanlines", Range(0, 1)) = 0.25
        _ScanSpacing ("Scanlines: spacing (m)", Range(0.003, 0.05)) = 0.012
        _Sweep ("Scan band", Range(0, 1)) = 0.3
        _Flicker ("Flicker", Range(0, 1)) = 0.12
        _Glitch ("Interference: how often (0-1)", Range(0, 1)) = 0.12
        _GlitchShift ("Interference: how far a slice jumps (m)", Range(0, 0.1)) = 0.025
        _Rez ("Rez: how much of her is drawn (ZrAvatar sets it)", Range(0, 1)) = 1
        _Feet ("Her feet's height in the world (ZrAvatar sets it)", Float) = 0
        _Heart ("Her heartbeat's phase, radians (ZrAvatar)", Float) = 0
        _GlintClock ("Her glints' clock, s (ZrAvatar)", Float) = 0
        _Away ("Dimmed, the user back from away (ZrAvatar)", Range(0, 1)) = 0
        _Looking ("Claude looking (ZrAvatar)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent+10" "IgnoreProjector" = "True" }

        HLSLINCLUDE
        #pragma multi_compile_instancing
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_Colour); SAMPLER(sampler_Colour);
        TEXTURE2D(_Mask); SAMPLER(sampler_Mask);

        CBUFFER_START(UnityPerMaterial)
            float4 _Colour_ST;
            half4 _Tint, _Amber, _Hot;
            half _Body, _Glass, _LineStrength, _OrbStrength, _EyeStrength, _Rim, _RimCover, _RimPower, _Glints, _GlintGlow;
            float _GlintLength, _Scanlines, _ScanSpacing, _Sweep, _Flicker, _Glitch, _GlitchShift, _Rez, _Feet;
            float _Heart, _GlintClock, _Away, _Looking;
        CBUFFER_END

        // The orb's moments (ZrOrbPresence's globals; 0 when unset, as in the editor and ZrLook's references).
        float _ZrAwake, _ZrWork, _ZrUnsure, _ZrFracture, _ZrAlign, _ZrAlignFront;
        // Her voice's loudness, eased (ZrAvatarVoice): 0 silent, ~1 at full voice.
        float _ZrVoice;

        // How high she is drawn, metres above the feet: past her head when whole, so nothing is cut; and the edge's
        // light just below it.
        #define REZ_TOP 1.85
        float RezAt() { return _Rez * (REZ_TOP + 0.1) - 0.05; }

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

        // The interference at a height above the feet: 1 inside the slice that is jumping, and how far it jumps. A
        // new chance every quarter second; while it lasts it stutters on and off.
        float2 Glitch(float height)
        {
            float t = _Time.y;
            float slot = floor(t * 4);
            float on = step(Hash(slot * 1.31), _Glitch) * step(0.4, Hash(floor(t * 30) + slot));
            float centre = 0.1 + 1.6 * Hash(slot * 2.73);
            float half_ = 0.02 + 0.08 * Hash(slot * 5.17);
            float inside = on * step(abs(height - centre), half_);
            return float2(inside, (Hash(slot * 7.71) - 0.5) * 2 * _GlitchShift * inside);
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
            // x from the heart along the body (m), y the height above the feet (m), z inside a jumping slice.
            float3 body : TEXCOORD3;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings vert(Attributes v)
        {
            Varyings o;
            UNITY_SETUP_INSTANCE_ID(v);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            float3 p = TransformObjectToWorld(v.positionOS.xyz);
            // From her feet: a skinned renderer's matrix is its root bone's, at the hips, so the feet come from ZrAvatar.
            float height = p.y - _Feet;
            float2 g = Glitch(height);
            // Broken (an error): every few centimetres a slice of her jumps its own way, and settles as it reforms.
            float slice = floor(height * 25) + floor(_Time.y * 20) * 7.3;
            float broken = _ZrFracture * step(0.45, Hash(slice));
            g = float2(max(g.x, broken), g.y + broken * (Hash(slice * 1.7) - 0.5) * 0.06);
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
            half4 frag(Varyings i) : SV_Target
            {
                clip(RezAt() - i.body.y);
                return 0;
            }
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

            half4 frag(Varyings i) : SV_Target
            {
                float t = _Time.y;
                float rez = RezAt() - i.body.y;
                clip(rez);
                half3 c = SAMPLE_TEXTURE2D(_Colour, sampler_Colour, i.uv).rgb;
                half4 m = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, i.uv);
                half3 n = normalize(i.normalWS);
                half3 view = normalize(GetWorldSpaceViewDir(i.positionWS));
                half rim = pow(1 - saturate(abs(dot(n, view))), _RimPower);

                // Glints: four runs of light out from the heart, each fading in and out on its own clock; where a run
                // has got to varies a little across the body (by the texture's place), so each line has its own. Each
                // lights the glass round its line too, from the lines blurred (the mask's A; the user wanted them more
                // pronounced, 2026-11-13).
                float phase = Noise2(i.uv * 6) * 0.35;
                float gt = _GlintClock;
                half glint = 0;
                for (int k = 0; k < 4; k++)
                {
                    float at = frac(Hash(k * 7.1) + phase + gt * (0.12 + 0.06 * Hash(k * 3.3))) * 1.6;
                    float life = sin(saturate(frac(gt * (0.07 + 0.04 * Hash(k + 0.5)) + Hash(k * 1.9))) * PI);
                    glint += exp(-abs(i.body.x - at) / _GlintLength) * life;
                }
                half near = m.a;
                // The orb's heartbeat, on its clock: a strong beat (at 0.3 it went unseen on the headset, 2026-11-14),
                // her heart brighter awake and brighter still at work.
                half beat = (1 + 0.9 * pow(0.5 + 0.5 * sin(_Heart), 6)) * (0.6 + 0.4 * _ZrAwake + 0.5 * _ZrWork);
                // Unsure, her lines waver along her; a finding cuts it, flares them and runs a front out from the heart
                // (the orb's front crosses its board, 0 to 1.2, as hers runs 0 to 1.6 m out); broken, they go in pieces.
                half lineAt = m.r * (1 - 0.45 * _ZrUnsure * (1 - _ZrAlign) * Noise(i.body.x * 9 - t * 1.3))
                            * (1 + 1.2 * _ZrAlign)
                            * (1 - _ZrFracture * step(Hash2(floor(i.uv * 60) + floor(t * 20)), 0.6));
                half front = _ZrAlignFront > 0 ? exp(-abs(i.body.x - _ZrAlignFront * 1.35) / 0.05) * 3 : 0;
                // Speaking, her heart swells with her voice and its light runs a little way out along her lines.
                half voice = _ZrVoice * exp(-i.body.x / 0.35);

                half3 light = c * _Body
                            + _Amber.rgb * lineAt * _LineStrength
                            + _Hot.rgb * glint * (lineAt * _Glints + near * _GlintGlow)
                            + _Hot.rgb * front * (m.r + near * 0.5)
                            + _Hot.rgb * voice * (lineAt * 1.5 + near * 0.6)
                            + lerp(_Amber.rgb, _Hot.rgb, m.g * m.g) * m.g * _OrbStrength * beat * (1 + 0.5 * _ZrAlign + 1.6 * _ZrVoice)
                            + _Hot.rgb * m.b * _EyeStrength * (1 + _Looking)
                            + _Amber.rgb * rim * _Rim;
                half cover = saturate(_Glass + rim * _RimCover);

                // Scanlines, fading out where they'd be finer than a few pixels; a band sweeping up every few seconds.
                float s = i.body.y / _ScanSpacing;
                half fine = saturate(1 - fwidth(s) * 0.6);
                half lines = 1 - _Scanlines * fine * (0.5 + 0.5 * sin(s * 2 * PI - t * 3));
                half sweep = _Sweep * exp(-pow((i.body.y - (frac(t * 0.13) * 2.2 - 0.25)) * 10, 2));
                light = light * lines + _Amber.rgb * sweep * 0.4;
                cover = cover * lines + sweep * 0.1;
                // Flicker, and now and then a dropout for a frame or two.
                half flicker = (1 - _Flicker * Noise(t * 7)) * (Hash(floor(t * 11)) > 0.985 ? 0.5 : 1);
                // Inside a jumping slice: static, a cold shift and less glass.
                if (i.body.z > 0)
                {
                    half noise = Hash2(floor(i.uv * 900) + floor(t * 40));
                    light = light * 0.7 + half3(0.3, 0.75, 1) * noise * 0.35;
                    cover *= 0.6;
                }
                light *= flicker * (1 - 0.5 * _Away);
                // Being drawn: a hot edge, fading a few centimetres down.
                half edge = _Rez < 1 ? exp(-rez / 0.03) : 0;
                light += _Hot.rgb * edge * 2;
                cover = saturate(cover + edge * 0.3);
                return half4(_Tint.rgb * cover + light, cover);
            }
            ENDHLSL
        }
    }
}
