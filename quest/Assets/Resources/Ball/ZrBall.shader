// The ball (ZrBall): a hologram the size of a tennis ball, light only. Three uses, one per material (_Mode):
// 0 the ball, Unity's sphere: a grid of meridians and parallels on its own (object) space, so it shows the ball
//   spin as it rolls, a bright rim, a hot core seen through it, its far side fainter through the near;
// 1 its light on the floor under it, a flat quad: a soft round spot, smaller and brighter the nearer the ball;
// 2 a glow round it, a quad turned to face the eye here (as zr/Halo), so it still shows a few metres off, where the
//   ball itself is a few pixels.
// _Glow brightens all three (held, in flight). _Rez below 1, it is only there below that share of its height, a bright
// line along the edge, and the glow flares: dissolving top down as it falls from 1, rebuilt bottom up as it rises.
// Additive, as zr/Halo and zr/Streak.
Shader "zr/Ball"
{
    Properties
    {
        _Color ("Colour", Color) = (0.3, 0.9, 1, 1)
        _Strength ("Strength", Range(0, 4)) = 1
        _Glow ("Glow", Range(0, 1)) = 0
        _Mode ("Mode (0 ball, 1 floor spot, 2 halo)", Float) = 0
        _Size ("Halo's width (m)", Float) = 0.2
        _Rez ("Built", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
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
                half _Strength;
                half _Glow;
                float _Mode;
                float _Size;
                half _Rez;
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
                float3 normalOS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 viewWS : TEXCOORD2;
                float2 uv : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p;
                if (_Mode > 1.5)
                {
                    // Facing the eye about the object's origin; the quad's corners are at +-0.5.
                    float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                    float3 toEye = normalize(GetCameraPositionWS() - centre);
                    float3 right = normalize(cross(float3(0, 1, 0), toEye));
                    float3 up = cross(toEye, right);
                    p = centre + (right * v.positionOS.x + up * v.positionOS.y) * _Size;
                }
                else
                    p = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(p);
                o.normalOS = v.normalOS;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.viewWS = GetWorldSpaceViewDir(p);
                o.uv = v.uv;
                return o;
            }

            // A thin line where x crosses a whole number, a pixel or two wide at any distance.
            half Lines(float x)
            {
                float d = abs(frac(x + 0.5) - 0.5);
                return 1 - smoothstep(0, max(fwidth(x), 1e-4) * 1.5, d);
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 c;
                half flash = sin(PI * _Rez);
                if (_Mode > 1.5)
                {
                    float2 q = i.uv * 2 - 1;
                    half r2 = dot(q, q);
                    c = _Color.rgb * (exp(-r2 * 9) * 0.35 + exp(-r2 * 40) * 0.25) * (1 + 1.5 * _Glow) * (_Rez + 2 * flash);
                }
                else if (_Mode > 0.5)
                {
                    float2 q = i.uv * 2 - 1;
                    c = _Color.rgb * exp(-dot(q, q) * 6) * (1 + _Glow) * _Rez;
                }
                else
                {
                    float3 n = normalize(i.normalOS);
                    half3 nw = normalize(i.normalWS);
                    half3 view = normalize(i.viewWS);
                    half facing = dot(nw, view);
                    bool near = facing > 0;
                    facing = abs(facing);
                    // Six meridians, five parallels.
                    float lon = atan2(n.z, n.x) / (2 * PI) * 6;
                    float lat = asin(clamp(n.y, -1, 1)) / PI * 6;
                    half grid = max(Lines(lon), Lines(lat));
                    half rim = pow(1 - facing, 3);
                    half core = pow(facing, 12);
                    // A slow shimmer down the ball, as a hologram's scan.
                    half scan = 0.85 + 0.15 * sin(n.y * 9 - _Time.y * 4);
                    c = _Color.rgb * (grid * 1.4 * scan + rim * 0.9 + core * 0.2 + 0.03);
                    c *= near ? 1 : 0.35;
                    c += grid * rim * 0.3 * near;
                    c *= 1 + 0.5 * _Glow;
                    // Built up to _Rez of its height (in the world, as it lies), the edge bright.
                    half h = nw.y * 0.5 + 0.5;
                    c *= h <= _Rez ? 1 : 0;
                    c += _Color.rgb * exp(-abs(h - _Rez) * 40) * 2 * step(0.01, flash);
                }
                return half4(c * _Strength, 1);
            }
            ENDHLSL
        }
    }
}
