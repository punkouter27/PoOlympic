// Item #11 — Physically Plausible Fresnel Glass & Screen-Space Chromatic Refraction (URP 17.6).
// Budget: 1 Forward Transparent pass, 3 opaque-color taps (R/G/B dispersion), ~38 ALU ops, SRP Batcher compatible.
// Uses _CameraOpaqueTexture (enabled on PC_RPAsset via m_RequireOpaqueTexture: 1) for crisp TrenchCrawl glass roofs
// and stadium broadcast booths.
Shader "PoOlympic/TrenchGlassRefract"
{
    Properties
    {
        _Tint("Glass Tint", Color) = (0.86, 0.95, 1.0, 0.24)
        _RimColor("Fresnel Rim", Color) = (0.78, 0.94, 1.0, 0.85)
        _RefractStrength("Refraction Strength", Range(0, 0.08)) = 0.022
        _ChromaticSplit("Chromatic Dispersion", Range(0, 0.015)) = 0.003
        _FresnelPower("Fresnel Power", Range(1, 8)) = 4.2
        _SpecPower("Specular Sharpness", Range(8, 128)) = 64
        _SpecIntensity("Specular Intensity", Range(0, 2)) = 0.85
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "GlassRefract"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half4 _RimColor;
                half _RefractStrength;
                half _ChromaticSplit;
                half _FresnelPower;
                half _SpecPower;
                half _SpecIntensity;
            CBUFFER_END

            float _PoRainLevel;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
                float fog : TEXCOORD3;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 N = normalize(i.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(i.positionWS));
                float ndotv = saturate(dot(N, V));

                // Schlick Fresnel (dielectric glass F0 = 0.04)
                float fresnel = 0.04 + 0.96 * pow(1.0 - ndotv, _FresnelPower);

                // Subtle procedural rain micro-distortion when Weather.Wet is active
                float2 screenUV = i.screenPos.xy / max(i.screenPos.w, 1e-4);
                float ripple = sin(i.positionWS.x * 24.0 + _Time.y * 5.0) * cos(i.positionWS.z * 24.0 - _Time.y * 4.2) * (0.004 * saturate(_PoRainLevel));
                float3 viewN = TransformWorldToViewDir(N, true);
                float2 offset = viewN.xy * _RefractStrength + ripple;

                // Bounded 3-tap chromatic dispersion refraction
                half r = SampleSceneColor(saturate(screenUV + offset * (1.0 + _ChromaticSplit * 40.0))).r;
                half g = SampleSceneColor(saturate(screenUV + offset)).g;
                half b = SampleSceneColor(saturate(screenUV + offset * (1.0 - _ChromaticSplit * 40.0))).b;
                half3 refracted = half3(r, g, b);

                // Overhead stadium floodlight specular highlight
                float3 L = normalize(float3(0.35, 0.90, 0.25));
                float3 H = normalize(L + V);
                half spec = pow(saturate(dot(N, H)), _SpecPower) * _SpecIntensity;

                half3 col = lerp(refracted * _Tint.rgb + refracted * 0.45, _RimColor.rgb, fresnel * _RimColor.a) + spec;
                col = MixFog(col, i.fog);
                half alpha = saturate(_Tint.a + fresnel * 0.68 + spec * 0.4);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
