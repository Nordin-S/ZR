// The Hub's force field between the pillars (art/hub/platform.py: field), after the user's reference of a hangar's
// hex shield (art/hub/reference/shield.png): all its energy at its edges. Where it meets the pillars and the eave it
// is a white-hot line in a violet glow, its cells there filled solid and bright, with arcs of electricity crawling
// along the edge; inward the honeycomb thins to faint lines, and in the middle it is nearly gone, space showing
// through. Additive, so it needs no sorting and only ever brightens what is behind it. Lines and arcs are
// anti-aliased by their own screen size and never drawn thinner than a pixel and a half (fainter instead), so at the
// far side of the deck they don't shimmer.
// UV0: the field's plane in metres (along the side, height); UV1: metres to its left and right ends.
// Hit by the ball (ZrBall: _ZrFieldHit, where and how long ago), a ring of light runs out through the cells from the
// point and the cells there flare, gone within a second and a half.
Shader "zr/ForceField"
{
    Properties
    {
        _Deep ("Lines in the middle", Color) = (0.1, 0.3, 0.9, 1)
        _Bright ("Lines and cells near the edges", Color) = (0.45, 0.75, 1, 1)
        _Hot ("Edge line and arcs", Color) = (0.85, 0.92, 1, 1)
        _Violet ("Edge glow", Color) = (0.55, 0.32, 1, 1)
        _Cell ("Cell size (m)", Float) = 0.22
        _Line ("Line width (of a cell)", Range(0.005, 0.2)) = 0.04
        _Middle ("Lines in the middle", Range(0, 1)) = 0.12
        _Reach ("How far in the energy reaches (m)", Float) = 0.9
        _Fill ("Cells filled at the edges", Range(0, 1)) = 0.55
        _Edge ("Edge line", Range(0, 8)) = 3
        _Glow ("Edge glow", Range(0, 4)) = 0.9
        _Arcs ("Arcs", Range(0, 4)) = 1.6
        _Wave ("Rising wave", Range(0, 1)) = 0.25
        _Flares ("Cells that flare now and then (share of them)", Range(0, 1)) = 0.2
        _Vibration ("Cell edges vibrating", Range(0, 1)) = 0.5
        _Bottom ("Bottom edge height", Float) = -0.9
        _Top ("Top edge height", Float) = 6
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            // Light only: no alpha, so over a panel's hole (zr/PanelHole) or passthrough it adds to what shows through.
            ColorMask RGB
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Deep;
                half4 _Bright;
                half4 _Hot;
                half4 _Violet;
                float _Cell;
                half _Line;
                half _Middle;
                float _Reach;
                half _Fill;
                half _Edge;
                half _Glow;
                half _Arcs;
                half _Wave;
                half _Flares;
                half _Vibration;
                float _Bottom;
                float _Top;
            CBUFFER_END
            // The ball's last hit: where (xyz) and seconds since (w); unset, 0, so set it far off when there is none.
            float4 _ZrFieldHit;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float2 ends : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 ends : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = v.uv;
                o.ends = v.ends;
                return o;
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Hash1(float x)
            {
                return frac(sin(x * 91.3458) * 47453.5453);
            }

            float Noise(float2 p)
            {
                float2 i = floor(p), f = frac(p);
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + 1), f.x), f.y);
            }

            float Noise1(float x)
            {
                float i = floor(x), f = frac(x);
                return lerp(Hash1(i), Hash1(i + 1), f * f * (3 - 2 * f));
            }

            // A honeycomb of cells one unit across their flats: the distance to the cell's edge (0 on it, 0.5 at its
            // centre) and the cell's id.
            float3 Hex(float2 p)
            {
                const float2 s = float2(1, 1.7320508);
                float4 c = floor(float4(p, p - float2(0.5, 1)) / s.xyxy) + 0.5;
                float4 h = float4(p - c.xy * s, p - (c.zw + 0.5) * s);
                float4 r = dot(h.xy, h.xy) < dot(h.zw, h.zw) ? float4(h.xy, c.xy) : float4(h.zw, c.zw + 0.5);
                float2 a = abs(r.xy);
                return float3(0.5 - max(dot(a, s * 0.5), a.x), r.zw);
            }

            // An arc along an edge: a jagged line `d` metres in from it at most half a metre, wandering with `along`,
            // redrawn some fifteen times a second and only there for some of those.
            half Arc(float along, float d, float seed, float t)
            {
                float jump = floor(t * (13 + seed * 4));
                half on = step(0.4, Hash1(seed * 7.1 + jump * 0.37));
                float n = Noise1(along * 2.2 + seed * 17 + jump * 3.1) * 0.7 + Noise1(along * 9 + seed * 5 - jump * 1.9) * 0.3;
                float from = 0.02 + n * n * 0.5;
                float w = max(0.008, fwidth(d) * 1.5);
                return on * exp(-abs(d - from) / w) * (0.008 / w);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float t = _Time.y;
                float left = i.ends.x, right = i.ends.y, top = _Top - i.uv.y, bottom = i.uv.y - _Bottom;
                float edge = max(min(min(left, right), min(top, bottom)), 0);
                half near = exp(-edge / _Reach);

                // The honeycomb shaken: its sample point wobbled by a noise changing some ten times a second, a
                // little more near the edges, so the cells' edges tremble without the cells moving.
                float2 q = i.uv / _Cell;
                float2 shake = float2(Noise(q * 1.3 + t * 9), Noise(q * 1.3 + 17.1 - t * 8)) - 0.5;
                q += shake * _Vibration * 0.1 * (0.5 + 0.5 * near);
                float3 h = Hex(q);
                float e = h.x;
                float rnd = Hash(h.yz);
                // The line: at least a pixel and a half wide on screen, its brightness spread over the extra width.
                float aa = fwidth(e);
                float w = max(_Line, aa * 1.5);
                half stroke = (1 - smoothstep(w - aa, w + aa, e)) * (_Line / w);
                // A faint band of light rising through it now and then, and a cell flaring here and there.
                half wave = pow(0.5 + 0.5 * sin(i.uv.y * 0.6 + i.uv.x * 0.12 - t * 0.9), 12) * _Wave;
                half flare = saturate((sin(t * 0.6 * (0.5 + rnd) + rnd * 100) - 0.97) * 30) * 0.6
                    * step(Hash(h.yz + 0.5), _Flares);
                half strength = lerp(_Middle + wave, 1.6, near);
                half3 c = lerp(_Deep.rgb, _Bright.rgb, near) * stroke * (strength + flare);
                // Toward the edges the cells fill, each a little differently, until they're a solid wall of light.
                half inside = smoothstep(0, 0.12, e);
                c += _Bright.rgb * inside * (near * near * _Fill * (0.55 + 0.45 * rnd) + flare * 0.15);

                // The ball's hit: a ring out through the cells at 1.2 m/s, and the cells round the point flaring.
                float age = _ZrFieldHit.w;
                [branch] if (age > 0 && age < 1.5)
                {
                    float d = distance(i.positionWS, _ZrFieldHit.xyz);
                    half ring = exp(-(d - age * 1.2) * (d - age * 1.2) / 0.006) * (1 - age / 1.5);
                    half spot = exp(-d / 0.15) * exp(-age * 5);
                    c += _Bright.rgb * (stroke * 4 + inside * 0.6) * ring + _Hot.rgb * (stroke + inside) * spot * 1.5;
                }

                // The edge itself, white-hot, in its violet glow.
                c += _Hot.rgb * exp(-edge / 0.035) * _Edge + _Violet.rgb * exp(-edge / 0.3) * _Glow;
                // Arcs along the nearest side and along the top, two each.
                [branch] if (edge < 0.7)
                {
                    float side = min(left, right);
                    float s = left < right ? 1 : 2;
                    half arcs = Arc(i.uv.y, side, s, t) + Arc(i.uv.y, side, s + 2, t) + Arc(i.uv.x, top, 5, t)
                        + Arc(i.uv.x, top, 6, t);
                    c += _Hot.rgb * arcs * _Arcs;
                }
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
