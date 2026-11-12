// The avatar, iris's body (docs/avatar-feature, The body; art/avatar/Iris-front.jpg): dark smoked glass with thin lines
// of warm amber light, an orb in the chest with rings round it, eyes of light. Opaque, so no overdraw and no sorting
// against the panels' holes. Unlit like the rest of the Hub: the glass is a near-black base shaped by Tripo's normal
// map, the Hub's capture (HubReflection) reflected by fresnel and a cool highlight from above as the orb's glass has.
// The light comes from one mask (art/avatar/avatar.py: R the lines, G the orb and its rings, B the eyes): the lines a
// little hotter in a slow wave travelling up the body, each with a soft glow round it from a blurrier mip of the mask,
// as the Hub has no bloom; the orb and eyes looked up a little deeper along the view (parallax), so they sit behind
// the glass rather than on it, and spread a faint glow into the glass round them.
Shader "zr/Avatar"
{
    Properties
    {
        _Mask ("Light (R lines, G orb, B eyes)", 2D) = "black" {}
        _Normal ("Surface (normal map)", 2D) = "bump" {}
        _NormalScale ("Surface: strength", Range(0, 2)) = 1
        _Base ("Glass", Color) = (0.012, 0.014, 0.02, 1)
        _Env ("Reflected room (cube)", Cube) = "black" {}
        _EnvStrength ("Reflection", Range(0, 4)) = 1.5
        _EnvFloor ("Reflection looking straight on", Range(0, 0.3)) = 0.06
        _EnvBlur ("Reflection blur (mip)", Range(0, 6)) = 1
        _Key ("Highlight from above", Color) = (0.75, 0.9, 1, 1)
        _KeyStrength ("Highlight strength", Range(0, 4)) = 0.8
        _Amber ("Light", Color) = (1, 0.62, 0.28, 1)
        _Hot ("Light: its hot colour", Color) = (1, 0.88, 0.62, 1)
        _LineStrength ("Lines", Range(0, 4)) = 1.2
        _LineGlow ("Lines: glow round them", Range(0, 2)) = 0.35
        _GlowMip ("Lines: glow width (mip)", Range(0, 6)) = 2.5
        _Shimmer ("Lines: the wave's share", Range(0, 1)) = 0.25
        _ShimmerSpeed ("Lines: the wave's speed (m/s)", Float) = 0.35
        _OrbStrength ("Orb", Range(0, 6)) = 1.4
        _OrbGlow ("Orb and eyes: glow into the glass", Range(0, 2)) = 0.4
        _EyeStrength ("Eyes", Range(0, 6)) = 2
        _Depth ("Orb and eyes: depth behind the glass (UV)", Range(0, 0.03)) = 0.006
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

            TEXTURE2D(_Mask); SAMPLER(sampler_Mask);
            TEXTURE2D(_Normal); SAMPLER(sampler_Normal);
            TEXTURECUBE(_Env); SAMPLER(sampler_Env);

            CBUFFER_START(UnityPerMaterial)
                half4 _Base, _Key, _Amber, _Hot;
                half _NormalScale, _EnvStrength, _EnvFloor, _EnvBlur, _KeyStrength, _LineStrength, _LineGlow, _GlowMip;
                half _Shimmer, _ShimmerSpeed, _OrbStrength, _OrbGlow, _EyeStrength, _Depth;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
                half4 tangentWS : TEXCOORD3;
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
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.tangentWS = half4(TransformObjectToWorldDir(v.tangentOS.xyz), v.tangentOS.w * GetOddNegativeScale());
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n0 = normalize(i.normalWS);
                half3 t = normalize(i.tangentWS.xyz - n0 * dot(i.tangentWS.xyz, n0));
                half3 b = cross(n0, t) * i.tangentWS.w;
                half3 ts = UnpackNormalScale(SAMPLE_TEXTURE2D(_Normal, sampler_Normal, i.uv), _NormalScale);
                half3 n = normalize(t * ts.x + b * ts.y + n0 * ts.z);
                half3 view = normalize(GetWorldSpaceViewDir(i.positionWS));
                half facing = saturate(dot(n, view));

                // The glass: dark, a touch lighter facing up, the room in it by fresnel, the light overhead.
                half3 col = _Base.rgb * (0.7 + 0.3 * saturate(n.y));
                half fresnel = _EnvFloor + (1 - _EnvFloor) * pow(1 - facing, 5);
                half3 r = reflect(-view, n);
                col += SAMPLE_TEXTURECUBE_LOD(_Env, sampler_Env, r, _EnvBlur).rgb * fresnel * _EnvStrength;
                half key = saturate(dot(r, normalize(float3(-0.35, 1, -0.25))));
                col += _Key.rgb * _KeyStrength * (pow(key, 32) * 1.2 + pow(key, 4) * fresnel);

                // The lines on the glass, with the wave running up them.
                half4 m = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, i.uv);
                half4 glow = SAMPLE_TEXTURE2D_LOD(_Mask, sampler_Mask, i.uv, _GlowMip);
                half wave = 1 + _Shimmer * sin((i.positionWS.y - _Time.y * _ShimmerSpeed) * 9);
                col += _Amber.rgb * (m.r * _LineStrength + glow.r * _LineGlow) * wave;

                // The orb and eyes, deeper: the mask looked up where the view, carried on past the surface by _Depth,
                // lands (in the surface's own frame, whose x and y are the UVs' directions).
                half3 vts = half3(dot(view, t), dot(view, b), dot(view, n0));
                float2 deep = i.uv - vts.xy / max(vts.z, 0.35) * _Depth;
                half4 d = SAMPLE_TEXTURE2D(_Mask, sampler_Mask, deep);
                half4 dglow = SAMPLE_TEXTURE2D_LOD(_Mask, sampler_Mask, deep, _GlowMip + 2);
                col += lerp(_Amber.rgb, _Hot.rgb, d.g * d.g) * d.g * _OrbStrength + _Amber.rgb * dglow.g * _OrbGlow * 2;
                col += _Hot.rgb * d.b * _EyeStrength + _Amber.rgb * dglow.b * _OrbGlow * 2;
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
}
