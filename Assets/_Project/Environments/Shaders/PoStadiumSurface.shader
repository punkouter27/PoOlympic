// PoOlympic URP PBR surface shader covering 6 realistic arena materials (#11, #12, #13):
//   _SurfaceKind = 0: Mowed Turf       (alternating mowing stripes, grass blade micro-bump, velvet sheen, wear patches)
//   _SurfaceKind = 1: Rubber Track     (Mondo pebble micro-bump, chalk wear, weather roughness via _PoTrackRoughness)
//   _SurfaceKind = 2: Lacquered Wood   (oak grain planks, clear-coat specular sheen — Seesaw Bridge)
//   _SurfaceKind = 3: Brushed Steel    (anisotropic brushed grain, high metallic — capstans, fulcrum, posts)
//   _SurfaceKind = 4: Weathered Clay   (granular dohyo clay/sand micro-bump, ring-edge wear — Sumo Ring-Out)
//   _SurfaceKind = 5: Braided Rope     (spiral twisted cord bump & sheen — Tug-of-War ropes)
Shader "PoOlympic/URP/StadiumSurface"
{
    Properties
    {
        [MainTexture] _BaseMap("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        _SurfaceKind("Surface Kind (0=Turf 1=Track 2=Wood 3=Steel 4=Clay 5=Rope)", Float) = 0
        _Smoothness("Smoothness", Range(0, 1)) = 0.35
        _Metallic("Metallic", Range(0, 1)) = 0.0
        _StripeScale("Stripe / Grain Scale", Float) = 1.0
        _BumpStrength("Micro Bump Strength", Range(0, 1)) = 0.45
        _UseTexAlbedo("Multiply Base Map (0/1)", Float) = 1.0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                float _SurfaceKind;
                float _Smoothness;
                float _Metallic;
                float _StripeScale;
                float _BumpStrength;
                float _UseTexAlbedo;
            CBUFFER_END

            float _PoTrackRoughness;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float2 staticLightmapUV : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float fogCoord : TEXCOORD3;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 4);
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    float4 shadowCoord : TEXCOORD5;
                #endif
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.5);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs nrmInputs = GetVertexNormalInputs(IN.normalOS);
                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = nrmInputs.normalWS;
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.fogCoord = ComputeFogFactor(posInputs.positionCS.z);
                OUTPUT_LIGHTMAP_UV(IN.staticLightmapUV, unity_LightmapST, OUT.staticLightmapUV);
                OUTPUT_SH(OUT.normalWS, OUT.vertexSH);
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    OUT.shadowCoord = GetShadowCoord(posInputs);
                #endif
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float3 wp = IN.positionWS;
                half3 nWS = normalize(IN.normalWS);
                half3 viewDirWS = GetWorldSpaceNormalizeViewDir(wp);
                half ndv = saturate(dot(nWS, viewDirWS));

                half3 texCol = _UseTexAlbedo > 0.5 ? SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).rgb : half3(1, 1, 1);
                half3 albedo = texCol * _BaseColor.rgb;
                float smooth = _Smoothness;
                float metal = _Metallic;
                float ao = 1.0;
                float3 bump = float3(0, 0, 0);
                int kind = (int)round(_SurfaceKind);

                if (kind == 0) // Mowed Turf
                {
                    float stripe = smoothstep(0.45, 0.55, frac((wp.x + 0.2) * 0.22 * _StripeScale));
                    float patchN = Noise(wp.xz * 0.18);
                    float bladeX = Noise(wp.xz * 7.5);
                    float bladeZ = Noise(wp.xz * 7.5 + float2(11.3, 4.7));
                    half3 tint = lerp(half3(0.84, 0.94, 0.80), half3(1.12, 1.15, 0.95), stripe);
                    tint *= lerp(0.88, 1.08, patchN);
                    albedo *= tint;
                    // Grazing velvet grass sheen
                    albedo += half3(0.06, 0.08, 0.03) * pow(1.0h - ndv, 3.0h);
                    bump = float3((bladeX - 0.5) * _BumpStrength * 0.45, 0, (bladeZ - 0.5) * _BumpStrength * 0.45);
                    smooth = lerp(0.14, 0.26, stripe);
                    ao = lerp(0.86, 1.0, bladeX * 0.5 + 0.5);
                }
                else if (kind == 1) // Mondo Granular Rubber Track
                {
                    float crumb = Hash21(floor(wp.xz * 55.0));
                    float macro = Noise(wp.xz * 0.35);
                    float wear = smoothstep(0.55, 0.9, Noise(wp.xz * 1.4));
                    float rx = Hash21(floor(wp.xz * 55.0) + float2(7.0, 2.0)) - 0.5;
                    float rz = Hash21(floor(wp.xz * 55.0) + float2(1.0, 13.0)) - 0.5;
                    albedo *= lerp(0.90, 1.06, macro) * lerp(0.95, 1.04, crumb);
                    albedo = lerp(albedo, albedo * 1.08 + half3(0.03, 0.03, 0.03), wear * 0.22);
                    float wetSmooth = saturate(1.0 - max(0.08, _PoTrackRoughness));
                    // Rain creates glossy puddles on macro low spots
                    float puddle = smoothstep(0.60, 0.78, Noise(wp.xz * 0.16)) * smoothstep(0.45, 0.85, wetSmooth);
                    smooth = lerp(max(0.24, wetSmooth * 0.78), 0.94, puddle);
                    albedo = lerp(albedo, albedo * 0.72, puddle * 0.45);
                    bump = float3(rx, 0, rz) * _BumpStrength * 0.32 * (1.0 - puddle);
                }
                else if (kind == 2) // Lacquered Wood Plank (Seesaw)
                {
                    float plank = floor(wp.z * 6.0);
                    float seam = smoothstep(0.0, 0.06, abs(frac(wp.z * 6.0) - 0.5));
                    float grain = Noise(float2(wp.x * 1.8 + plank * 3.7, wp.z * 26.0));
                    float ring = sin(wp.z * 28.0 + grain * 5.0) * 0.5 + 0.5;
                    half3 wood = lerp(half3(0.56, 0.38, 0.20), half3(0.84, 0.62, 0.36), ring * 0.75 + grain * 0.25);
                    albedo = lerp(wood, albedo, 0.32) * lerp(0.76, 1.0, seam);
                    bump = float3(0, 0, (ring - 0.5) * _BumpStrength * 0.30);
                    smooth = 0.58;
                    ao = lerp(0.70, 1.0, seam);
                }
                else if (kind == 3) // Brushed Steel
                {
                    float brush = Noise(float2(wp.y * 52.0, (wp.x + wp.z) * 5.0));
                    float macro = Noise(wp.xz * 1.2 + wp.y);
                    albedo *= lerp(0.82, 1.18, brush * 0.65 + macro * 0.35);
                    metal = max(0.78, _Metallic);
                    smooth = lerp(0.52, 0.78, brush);
                    bump = float3((brush - 0.5) * 0.14, 0, (macro - 0.5) * 0.08);
                }
                else if (kind == 4) // Weathered Clay / Sand (Sumo Dohyo)
                {
                    float grain = Hash21(floor(wp.xz * 38.0));
                    float scuffed = Noise(wp.xz * 1.5);
                    float r = length(wp.xz);
                    float edgeWear = smoothstep(2.1, 3.1, r);
                    albedo *= lerp(0.88, 1.08, scuffed * 0.6 + grain * 0.4);
                    albedo = lerp(albedo, albedo * half3(0.84, 0.76, 0.68), edgeWear * 0.38);
                    bump = float3((grain - 0.5) * _BumpStrength * 0.35, 0, (scuffed - 0.5) * _BumpStrength * 0.25);
                    smooth = 0.14;
                }
                else // Braided Rope
                {
                    float twist = sin((wp.x + wp.z) * 42.0 + wp.y * 30.0) * 0.5 + 0.5;
                    albedo *= lerp(0.78, 1.18, twist);
                    bump = float3(0, (twist - 0.5) * 0.35, 0);
                    smooth = 0.22;
                }

                nWS = normalize(nWS + bump);

                InputData inputData = (InputData)0;
                inputData.positionWS = wp;
                inputData.normalWS = nWS;
                inputData.viewDirectionWS = viewDirWS;
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    inputData.shadowCoord = IN.shadowCoord;
                #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    inputData.shadowCoord = TransformWorldToShadowCoord(wp);
                #else
                    inputData.shadowCoord = float4(0, 0, 0, 0);
                #endif
                inputData.fogCoord = IN.fogCoord;
                inputData.bakedGI = SAMPLE_GI(IN.staticLightmapUV, IN.vertexSH, nWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(IN.positionCS);
                inputData.shadowMask = SAMPLE_SHADOWMASK(IN.staticLightmapUV);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = albedo;
                surfaceData.metallic = metal;
                surfaceData.specular = half3(0, 0, 0);
                surfaceData.smoothness = smooth;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.occlusion = ao;
                surfaceData.alpha = 1.0;

                half4 col = UniversalFragmentPBR(inputData, surfaceData);
                col.rgb = MixFog(col.rgb, inputData.fogCoord);
                return col;
            }
            ENDHLSL
        }

        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
        UsePass "Universal Render Pipeline/Lit/Meta"
    }
    FallBack "Universal Render Pipeline/Lit"
}
