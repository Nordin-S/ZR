// The Hub's orb (art/hub/platform.py: core, CoreGlass), after the user's reference (art/hub/reference/core.png): clear
// smoked glass, dark inside, its circuitry on the glass itself as one board centred on the chip (art/hub/orb.py) that
// faces whoever looks at it. The board is wrapped round the sphere from the eye's side (its texture's radius is the
// angle from there), so it curves round the glass to the silhouette as the reference's does; the eye is the headset's
// centre eye, followed slowly (ZrCoreMotion: _ZrEye), so both eyes see the same board and it turns to look at you.
// The far side shows the board again, turned 45 degrees and fainter, for depth. Pulses of light run out along the
// traces; the vias glint. Over it: a thin gold fresnel, the room reflected, a cool highlight from above, the glowing
// plate's light on its underside.
// Claude's presence (ZrOrbPresence): awake, the board brightens; at work, more so (and the pulses run faster, counted
// in ZrCoreMotion); the user near, a little more. Unsure (Claude waiting on the user), the board goes lopsided, its
// centre wandering, its pulses no longer round, and it rolls off true; settling, it rolls back. Back after the user was
// away, it is dimmer for a moment. Something failed, the board breaks into shards that fly out from the chip, some
// gone, and comes back together within a second. Claude found something, the far side's board turns into line with
// the near one, a sharp front of light runs out from the chip once and the board flares, for about two seconds.
// All 0 when unset, as in the editor: the asleep look, as approved in P8.
// Two passes, far side first (Cull Front), so the layers never depend on the mesh's order. Premultiplied: the light
// adds, _Smoke darkens what is behind at each side it crosses.
Shader "zr/Orb"
{
    Properties
    {
        _Circuit ("Circuit (R lines, G vias)", 2D) = "black" {}
        _Line ("Lines", Color) = (1, 0.6, 0.25, 1)
        _LineStrength ("Lines strength", Range(0, 4)) = 1
        _Via ("Vias", Color) = (1, 0.85, 0.6, 1)
        _ViaStrength ("Vias strength", Range(0, 4)) = 1.5
        _Back ("Far side's board", Range(0, 1)) = 0.35
        _Pulse ("Pulses out along the traces (per second; ZrCoreMotion counts them)", Float) = 0.25
        _Smoke ("Darkening at each side", Range(0, 1)) = 0.2
        _Rim ("Rim strength", Float) = 1.2
        _RimPower ("Rim power", Float) = 7
        _RimColor ("Rim colour", Color) = (1, 0.62, 0.28, 1)
        _Env ("Reflected room (cube)", Cube) = "black" {}
        _EnvStrength ("Reflection", Range(0, 4)) = 2
        _Warm ("Light from below", Color) = (1, 0.6, 0.25, 1)
        _WarmStrength ("Light from below strength", Range(0, 4)) = 1
        _Key ("Highlight from above", Color) = (0.75, 0.9, 1, 1)
        _KeyStrength ("Highlight strength", Range(0, 4)) = 1.2
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        HLSLINCLUDE
        #pragma multi_compile_instancing
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_Circuit); SAMPLER(sampler_Circuit);
        TEXTURECUBE(_Env); SAMPLER(sampler_Env);

        CBUFFER_START(UnityPerMaterial)
            float4 _Circuit_ST;
            half4 _Line;
            half _LineStrength;
            half4 _Via;
            half _ViaStrength;
            half _Back;
            float _Pulse;
            half _Smoke;
            half _Rim;
            half _RimPower;
            half4 _RimColor;
            half _EnvStrength;
            half4 _Warm;
            half _WarmStrength;
            half4 _Key;
            half _KeyStrength;
        CBUFFER_END
        // Where the board faces: the centre eye, followed slowly (w 1); unset (w 0), as in the editor, this camera.
        float4 _ZrEye;
        // The pulses' clock, counted by ZrCoreMotion so the tick ZrHubSound plays lands on them: the fraction of the
        // current pulse run (unset, as in the editor, 0: no pulse shows).
        float _ZrPulse;
        // Claude's presence, 0-1 each, eased (ZrOrbPresence): awake (a session there), at work (a little under 0 as it
        // settles), the user near, unsure, dimmed (the user back from away); the board's roll off true (radians).
        float _ZrAwake;
        float _ZrWork;
        float _ZrNear;
        float _ZrUnsure;
        float _ZrDim;
        float _ZrRoll;
        // A failure's moment, 1 at once and back to 0 within a second (ZrOrbPresence).
        float _ZrFracture;
        // A finding's moment (ZrOrbPresence): how aligned and bright, 0-1, and the rho its front has reached (0: none,
        // so unset is none).
        float _ZrAlign;
        float _ZrAlignFront;
        // iris's voice's loudness, eased (ZrAvatarVoice): the orb speaks for her while she is in it.
        float _ZrVoice;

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
            float3 normalWS : TEXCOORD1;
            float3 viewWS : TEXCOORD2;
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
            o.viewWS = GetWorldSpaceViewDir(o.positionWS);
            return o;
        }

        // The board at a point of the glass: its texture's centre toward the eye, its radius the angle from there
        // (an azimuthal projection, smooth through the centre); on the far side the angle from the far pole, turned.
        half3 Board(float3 p, bool far)
        {
            float3 centre = TransformObjectToWorld(float3(0, 0, 0));
            float3 eye = _ZrEye.w > 0 ? _ZrEye.xyz : GetCameraPositionWS();
            float3 e = normalize(eye - centre);
            float3 right = normalize(cross(float3(0, 1, 0), e));
            float3 up = cross(e, right);
            float t = _Time.y;
            // Unsure, the board's centre wanders off the eye, slowly and never in a loop that reads as a pattern.
            e = normalize(e + _ZrUnsure * 0.14 * (right * sin(t * 0.23) + up * sin(t * 0.31 + 1.3)));
            right = normalize(cross(float3(0, 1, 0), e));
            up = cross(e, right);
            float3 d = normalize(p - centre);
            float a = acos(clamp(dot(d, e), -1, 1));
            float2 q = float2(dot(d, right), dot(d, up));
            float sr, cr;
            sincos(_ZrRoll, sr, cr);
            q = float2(cr * q.x - sr * q.y, sr * q.x + cr * q.y);
            if (far)
            {
                a = PI - a;
                // Turned 45 degrees for depth; aligned on a finding.
                float sf, cf;
                sincos(PI * 0.25 * (1 - _ZrAlign), sf, cf);
                q = float2(cf * q.x - sf * q.y, sf * q.x + cf * q.y);
            }
            float rho = a / (PI * 0.5);
            // Unsure, lopsided: stretched on one side, pulled in on the other, the side turning slowly.
            float side = _ZrUnsure > 0 ? sin(atan2(q.y, q.x) + t * 0.4) : 0;
            rho *= 1 + 0.18 * _ZrUnsure * side;
            float2 uv = 0.5 + 0.5 * rho * q / max(length(q), 1e-5);
            // Broken: square shards, each carrying its piece of the board out from the chip and a little aside,
            // shrunk toward their middles so the dark shows between them, a few gone.
            half shard = 1;
            if (_ZrFracture > 0)
            {
                const float cells = 12;
                float2 cell = floor(uv * cells);
                float2 h = frac(sin(float2(dot(cell, float2(127.1, 311.7)), dot(cell, float2(269.5, 183.3)))) * 43758.5453);
                float2 local = frac(uv * cells) - 0.5;
                shard = (all(abs(local) < 0.5 - 0.3 * _ZrFracture) && h.x > 0.45 * _ZrFracture) ? 1 : 0;
                uv += ((uv - 0.5) * 0.3 + (h - 0.5) * 0.1) * _ZrFracture;
            }
            half2 c = SAMPLE_TEXTURE2D(_Circuit, sampler_Circuit, uv).rg * shard;
            // A pulse running out from the chip every few seconds, brightening the traces it passes; unsure, it runs
            // ahead on one side and lags on the other.
            float front = _ZrPulse * 1.4 - 0.2 + 0.12 * _ZrUnsure * side;
            half pulse = exp(-(rho - front) * (rho - front) / 0.004);
            half glint = (0.7 + 0.3 * sin(t * 3 + rho * 47 + q.x * 13)) * (1 + 2 * _ZrFracture);
            half found = _ZrAlignFront > 0 ? exp(-(rho - _ZrAlignFront) * (rho - _ZrAlignFront) / 0.0015) : 0;
            // Out, she speaks with her own heart; the dimmed orb barely follows.
            half voice = _ZrVoice * (1 - _ZrDim);
            half lines = 1 + 0.9 * _ZrAwake + 0.6 * _ZrWork + 0.5 * _ZrNear + 1.5 * _ZrAlign + 1.8 * voice;
            half vias = 1 + 0.8 * _ZrAwake + 0.3 * _ZrNear + _ZrAlign + 1.2 * voice;
            half3 board = _Line.rgb * _LineStrength * lines * c.r * (1 + 2.5 * pulse + 5 * found) + _Via.rgb * _ViaStrength * vias * c.g * glint;
            return board * (1 - 0.7 * _ZrDim);
        }
        ENDHLSL

        // The far side, seen through the near one.
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings i) : SV_Target
            {
                return half4(Board(i.positionWS, true) * _Back, _Smoke);
            }
            ENDHLSL
        }

        // The near side.
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                half3 view = normalize(i.viewWS);
                half facing = saturate(dot(n, view));
                half3 light = Board(i.positionWS, false);
                light += _RimColor.rgb * _Rim * pow(1 - facing, _RimPower);
                half fresnel = 0.04 + 0.96 * pow(1 - facing, 5);
                half3 r = reflect(-view, n);
                // The room reflected, more on the upper half, which looks up at the lit ceiling; the lower half sees
                // the dark floor and is left to the light from below.
                half upper = saturate(n.y + 0.3);
                light += SAMPLE_TEXTURECUBE_LOD(_Env, sampler_Env, r, 0).rgb * fresnel * _EnvStrength * upper;
                // A broad cool highlight where it mirrors the light overhead (the wormhole), as the reference's glass
                // shows at its top.
                half key = saturate(dot(r, normalize(float3(-0.35, 1, -0.25))));
                light += _Key.rgb * _KeyStrength * (pow(key, 24) * 1.5 + pow(key, 4) * fresnel);
                // Toward the bottom and the silhouette only: across the whole lower half it read as an orange haze.
                half below = saturate(-n.y);
                light += _Warm.rgb * _WarmStrength * below * below * below * pow(1 - facing, 1.5) * 1.5;
                return half4(light, saturate(_Smoke + fresnel * _EnvStrength * 0.5 * upper));
            }
            ENDHLSL
        }
    }
}
