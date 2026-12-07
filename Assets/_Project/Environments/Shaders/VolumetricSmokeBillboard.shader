// Item #13 — Bounded-Instruction Volumetric / Soft-Depth Particle Smoke & Stadium Haze (URP 17.6).
// Budget: 1 Forward Transparent pass, 1 depth texture tap (soft particle intersection fade), 2-octave procedural curl
// erosion (~44 ALU ops). Zero raymarch loops so frame times stay strictly bounded on WebGL2 and Android.
Shader "PoOlympic/VolumetricSmokeBillboard"
{
    Properties
    {
        _BaseColor("Smoke Shadow Colour", Color) = (0.58, 0.62, 0.70, 0.65)
        _LitColor("Smoke Lit Colour", Color) = (0.96, 0.94, 0.90, 0.85)
        _SoftDepth("Soft Particle Depth (m)", Range(0.05, 4.0)) = 0.85
        _NoiseScale("Curl Erosion Scale", Range(0.5, 8.0)) = 2.6
        _DriftSpeed("Upward Drift Speed", Range(0, 3.0)) = 0.65
        _EdgeSoftness("Silhouette Softness", Range(0.5, 4.0)) = 1.8
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+5" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "VolumetricSmoke"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _LitColor;
                half _SoftDepth;
                half _NoiseScale;
                half _DriftSpeed;
                half _EdgeSoftness;
            CBUFFER_END

            float _PoSmokeDensity;

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                float eyeDepth : TEXCOORD2;
                float fog : TEXCOORD3;
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1, 0));
                float c = Hash21(i + float2(0, 1));
                float d = Hash21(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(posWS);
                o.color = v.color;
                o.uv = v.uv;
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.eyeDepth = -TransformWorldToView(posWS).z;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 centered = i.uv * 2.0 - 1.0;
                float radial = saturate(1.0 - dot(centered, centered));
                radial = pow(radial, _EdgeSoftness);

                // Bounded 2-octave procedural fBm cloud billow
                float2 nuv = i.uv * _NoiseScale - float2(0.0, _Time.y * _DriftSpeed);
                float n = ValueNoise(nuv) * 0.65 + ValueNoise(nuv * 2.13 + float2(3.1, -1.7)) * 0.35;
                float density = saturate(radial * smoothstep(0.18, 0.85, n) * max(0.35, _PoSmokeDensity));

                // Soft depth-fade against stadium geometry (single depth sample)
                float2 suv = i.screenPos.xy / max(i.screenPos.w, 1e-4);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float softFade = saturate((sceneEye - i.eyeDepth) / max(_SoftDepth, 0.01));

                // Top-down stadium key-light volumetric scattering approximation
                float topLit = saturate(i.uv.y * 0.75 + n * 0.35);
                half3 col = lerp(_BaseColor.rgb, _LitColor.rgb, topLit) * i.color.rgb;
                col = MixFog(col, i.fog);

                half alpha = density * softFade * _BaseColor.a * i.color.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
