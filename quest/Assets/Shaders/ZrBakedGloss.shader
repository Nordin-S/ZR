// Baked surfaces that still look glossy: the lighting comes from a texture baked in Blender (Cycles), and a fresnel
// look-up into the environment's sky adds the reflection a bake can't hold, since it depends on where you stand. The
// cube is either the sky alone, at infinity, or a capture of the whole environment, corrected for parallax.
// Unlit otherwise: two extra texture samples over URP Unlit (docs/QUEST-BUDGET.md). The reflection is of a sky at
// infinity on a floor at your feet, so a sharp one slides against the floor as the head moves (no nearby geometry
// in it to anchor it); blurring it to a lower mip hides that and reads as polished rather than mirrored. The tint
// keeps a dark floor dark under a bright sky.
// A detail tile (art/hub/detail.py), projected in world space along the surface's main axis since the baked UVs are an
// atlas, bends the reflection and varies its strength: a perfect mirror is what makes a surface look rendered.
// Surface tiles (art/hub/materials.py, optional): the real materials art/hub/platform.py baked onto the surfaces,
// repeated again here at their real size for what a bake can't hold, the reflection. Each face carries its kind
// (vertex colour R floor, G panels, B trim) and UVs in metres (TEXCOORD1); the kind picks a slice of the arrays and
// its size. The bake already holds their colour, relief and own lights; to it goes the probe at the mip the tile's
// roughness calls for, through the tile's normal and weighted by fresnel, metallic and roughness (a mobile fit of the
// environment BRDF). Two extra samples.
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
        [Toggle(_SURFACES)] _UseSurfaces ("Surface tiles", Float) = 0
        _SurfaceColor ("Tiles: colour (RGB), roughness (A)", 2DArray) = "" {}
        _SurfaceData ("Tiles: normal (RG), metallic (B), own lights (A)", 2DArray) = "" {}
        _SurfaceSlice ("Tile for floor, panels, trim", Vector) = (0, 0, 0, 0)
        _SurfaceSize ("Tile size for floor, panels, trim (m)", Vector) = (1, 1, 1, 1)
        _SurfaceAlbedo ("Colour scale for floor, panels, trim (platform.py KINDS)", Vector) = (1, 1, 1, 1)
        _SurfaceRough ("Roughness scale for floor, panels, trim", Vector) = (1, 1, 1, 1)
        _SurfaceMetal ("Metallic scale for floor, panels, trim (platform.py KINDS)", Vector) = (1, 1, 1, 1)
        _SurfaceNormal ("Tile relief for floor, panels, trim", Vector) = (1, 1, 1, 1)
        _SurfaceSpecular ("Tile reflection strength", Range(0, 2)) = 1
        _RoughMin ("Tiles: roughness at least", Range(0, 1)) = 0
        _Grooves ("Tiles: turned grooves: period (m), bend (0 off), centre (world x, z)", Vector) = (0, 0, 0, 0)
        _GrooveTex ("Tiles: the grooves' profile by radius (made by ZrHubPlatformImport for _Grooves' period)", 2D) = "grey" {}
        _GrooveRange ("Tiles: the radius _GrooveTex spans (m; 0: worked out per pixel)", Float) = 0
        _Plain ("Tiles: a tile that is one colour all over, as constants (1) instead of sampled (0)", Float) = 0
        _PlainColor ("Tiles: that colour (linear) and roughness (A)", Color) = (0, 0, 0, 0)
        _PlainMetal ("Tiles: its metallic", Float) = 0
        _GlintAt ("Tiles: a light's glint, from (world)", Vector) = (0, 0, 0, 0)
        _GlintColor ("Tiles: the glint's colour and strength (0 off)", Color) = (0, 0, 0, 0)
        [Toggle(_REALTIME)] _Realtime ("Tiles lit by realtime lights (test)", Float) = 0
        _Ambient ("With realtime lights: baked light kept as fill", Float) = 1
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
            #pragma shader_feature_local _SURFACES
            #pragma shader_feature_local _REALTIME
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
            TEXTURECUBE(_Sky); SAMPLER(sampler_Sky);
            TEXTURE2D(_Detail); SAMPLER(sampler_Detail);
            TEXTURE2D_ARRAY(_SurfaceColor); SAMPLER(sampler_SurfaceColor);
            TEXTURE2D_ARRAY(_SurfaceData);
            TEXTURE2D(_GrooveTex); SAMPLER(sampler_GrooveTex);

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
                float4 _SurfaceSlice;
                float4 _SurfaceSize;
                half4 _SurfaceAlbedo;
                half4 _SurfaceRough;
                half4 _SurfaceMetal;
                half4 _SurfaceNormal;
                half _SurfaceSpecular;
                half _RoughMin;
                float4 _Grooves;
                float _GrooveRange;
                half _Plain;
                half4 _PlainColor;
                half _PlainMetal;
                half _Ambient;
                float4 _GlintAt;
                half4 _GlintColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uvSurface : TEXCOORD1;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
                float2 uvSurface : TEXCOORD3;
                half3 kind : TEXCOORD4;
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
                o.uvSurface = v.uvSurface;
                o.kind = v.color.rgb;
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

            half3 Reflected(float3 p, half3 view, half3 n, half mip)
            {
                float3 r = reflect(-view, n);
                if (_ProbeRadius > 0)
                    r = Parallax(p, r);
                return SAMPLE_TEXTURECUBE_LOD(_Sky, sampler_Sky, r, mip).rgb * _SkyTint.rgb;
            }

            // n already carries the detail tile's bend; the tile's own bends it further.
            half4 Tiled(Varyings i, half3 baked, half3 n, half3 view, half wear)
            {
                float3 face = normalize(i.normalWS);
                half4 c, s;
                // The core's rings' tile (Black Opaque Glass) is one colour all over with a flat normal: its two array
                // fetches and the tangent frame below cost ~1.8 ms looking down into the core (core-ab, 2026-11-08),
                // to arrive at constants.
                [branch] if (_Plain > 0)
                {
                    c = _PlainColor;
                    s = half4(0.5, 0.5, _PlainMetal, 0);
                }
                else
                {
                    float2 uv = i.uvSurface / dot(i.kind, _SurfaceSize.xyz);
                    float slice = dot(i.kind, _SurfaceSlice.xyz);
                    c = SAMPLE_TEXTURE2D_ARRAY(_SurfaceColor, sampler_SurfaceColor, uv, slice);
                    s = SAMPLE_TEXTURE2D_ARRAY(_SurfaceData, sampler_SurfaceColor, uv, slice);
                    // The tile's tangent frame from how its UVs change across the screen: exact for any face's
                    // mapping, mirrored by the FBX's axis change or not, with no tangents to export.
                    float3 dp1 = ddx(i.positionWS), dp2 = ddy(i.positionWS);
                    float2 duv1 = ddx(uv), duv2 = ddy(uv);
                    float3 p2 = cross(dp2, face), p1 = cross(face, dp1);
                    float3 st = p2 * duv1.x + p1 * duv2.x;
                    float3 sb = p2 * duv1.y + p1 * duv2.y;
                    float scale = rsqrt(max(max(dot(st, st), dot(sb, sb)), 1e-12));
                    half2 bend = (s.rg * 2 - 1) * dot(i.kind, _SurfaceNormal.xyz);
                    n = normalize(n + (st * bend.x + sb * bend.y) * scale);
                }
                // Fine grooves turned into the tops round the core's centre, two sizes, their depth changing from one
                // to the next, so a ring reads as several narrower ones (2026-11-04, the user's call). Each fades out
                // before it is too fine for the screen, where it would only shimmer. The profile by radius is a
                // texture, its mips doing the fading: worked out per pixel it cost ~1 ms looking down into the core
                // (core-ab, 2026-11-08).
                [branch] if (_Grooves.y > 0)
                {
                    float2 d = i.positionWS.xz - _Grooves.zw;
                    float r = length(d);
                    half2 outward = d / max(r, 1e-3);
                    half g;
                    [branch] if (_GrooveRange > 0)
                        g = (SAMPLE_TEXTURE2D(_GrooveTex, sampler_GrooveTex, float2(r / _GrooveRange, 0.5)).r * 2 - 1) * 1.6;
                    else
                    {
                        float p1 = r / _Grooves.x, p2 = p1 * 2.71;
                        g = sin(p1 * 6.2832) * (0.55 + 0.45 * sin(r * 17.3)) * saturate(1.5 - 2 * fwidth(p1))
                          + 0.6 * sin(p2 * 6.2832 + 1.3) * (0.5 + 0.5 * sin(r * 7.1 + 2)) * saturate(1.5 - 2 * fwidth(p2));
                    }
                    half top = saturate(face.y * 2 - 1);
                    n = normalize(n + half3(outward.x, 0, outward.y) * g * _Grooves.y * top);
                }

                half rough = max(saturate(c.a * dot(i.kind, _SurfaceRough.xyz)), _RoughMin);
                half metal = s.b * dot(i.kind, _SurfaceMetal.xyz);
                half nv = saturate(dot(n, view));
                half4 k = rough * half4(-1, -0.0275, -0.572, 0.022) + half4(1, 0.0425, 1.04, -0.04);
                half2 ab = half2(-1.04, 1.04) * (min(k.x * k.x, exp2(-9.28 * nv)) * k.x + k.y) + k.zw;
                half3 spec = lerp(half3(0.04, 0.04, 0.04), c.rgb * dot(i.kind, _SurfaceAlbedo.xyz), metal) * ab.x + ab.y;
                // URP's roughness-to-mip mapping (6 steps), for a cube convolved the way URP's probes are.
                half mip = rough * (1.7 - 0.7 * rough) * 6;
                half3 env = Reflected(i.positionWS, view, n, mip);
            #if _REALTIME
                // URP's direct BRDF (Lambert and its GGX fit) for the additional lights, over the baked light kept as
                // fill; the bake under it is the old light-only one (LIGHT_SCALE 0.25), hence the colour here.
                half3 albedo = c.rgb * dot(i.kind, _SurfaceAlbedo.xyz);
                half3 f0 = lerp(half3(0.04, 0.04, 0.04), albedo, metal);
                half r = max(rough * rough, 0.002);
                half r2 = r * r;
                half3 direct = 0, glints = 0;
                // URP's loop, so the editor's Forward+ (clustered lights) works as well as the Quest's Forward.
                InputData inputData = (InputData)0;
                inputData.positionWS = i.positionWS;
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                uint count = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(count)
                    Light l = GetAdditionalLight(lightIndex, i.positionWS);
                    half3 radiance = l.color * (l.distanceAttenuation * saturate(dot(n, l.direction)));
                    half3 h = SafeNormalize(l.direction + view);
                    half nh = saturate(dot(n, h));
                    half lh = saturate(dot(l.direction, h));
                    half d = nh * nh * (r2 - 1) + 1.00001;
                    direct += radiance;
                    glints += radiance * (r2 / (d * d * max(0.1, lh * lh) * (r * 4 + 2)));
                LIGHT_LOOP_END
                half3 diffuse = (baked * _Ambient + direct) * albedo * (1 - metal);
                return half4(diffuse + f0 * glints + env * spec * _SurfaceSpecular * wear, 1);
            #else
                half3 c0 = baked * _BaseColor.rgb + env * spec * _SurfaceSpecular * wear;
                // The highlight of one bright light near the surface (the orb over the core's rings), which the bake
                // can't hold because it moves with the eye and the probe doesn't see because the orb is left out of
                // it. Anisotropic GGX: the rings are turned, brushed round the orb, so the highlight is drawn out across
                // the brushing into a streak toward the eye, as the reference's are. Held under the light's colour, so
                // it stays gold where an 8-bit eye buffer would clip it to white.
                [branch] if (_GlintColor.a > 0)
                {
                    float3 toLight = _GlintAt.xyz - i.positionWS;
                    half3 l = normalize(toLight);
                    half3 h = normalize(l + view);
                    half3 along = normalize(cross(half3(0, 1, 0), i.positionWS - _GlintAt.xyz));
                    half3 across = cross(n, along);
                    const half ax = 0.06, ay = 0.4;
                    half th = dot(along, h) / ax, bh = dot(across, h) / ay, nh = dot(n, h);
                    half d = th * th + bh * bh + nh * nh;
                    half g = 1 / (PI * ax * ay * d * d);
                    half fall = 1 / (1 + dot(toLight, toLight));
                    c0 += _GlintColor.rgb * _GlintColor.a * saturate(g * 0.15 * fall * saturate(dot(n, l))) * wear;
                }
                return half4(c0, 1);
            #endif
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 baked = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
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
                half wear = lerp(1, d.b * 2, _DetailGloss);
            #if _SURFACES
                if (max(i.kind.r, max(i.kind.g, i.kind.b)) > 0.5)
                    return Tiled(i, baked, n, view, wear);
            #endif
                half f = lerp(_Facing, _Gloss, pow(1 - saturate(dot(n, view)), _Fresnel)) * wear;
                return half4(baked * _BaseColor.rgb + Reflected(i.positionWS, view, n, _Blur) * f, 1);
            }
            ENDHLSL
        }
    }
}
