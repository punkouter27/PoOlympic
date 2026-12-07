// Item #14 — Athletic Fresnel Rim, Sweat Sheen & Biomechanical Strain Shader (URP 17.6).
// Budget: 1 Forward pass, 0 texture taps, ~26 ALU ops, GPU-instancing & SRP Batcher compatible.
Shader "PoOlympic/AthleteRimFatigue"
{
    Properties
    {
        _BaseColor("Base Albedo", Color) = (0.85, 0.85, 0.88, 1)
        _RimColor("Broadcast Rim Colour", Color) = (0.48, 0.86, 1.0, 1)
        _StrainColor("Thermal Strain Tint", Color) = (1.0, 0.35, 0.18, 1)
        _RimPower("Rim Falloff", Range(1, 8)) = 3.2
        _RimStrength("Rim Intensity", Range(0, 2)) = 0.55
        _Fatigue("Fatigue Sweat Sheen", Range(0, 1)) = 0
        _Strain("Joint Thermal Strain", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "AthleteRim"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(half4, _BaseColor)
                UNITY_DEFINE_INSTANCED_PROP(half, _Fatigue)
                UNITY_DEFINE_INSTANCED_PROP(half, _Strain)
            UNITY_INSTANCING_BUFFER_END(Props)

            CBUFFER_START(UnityPerMaterial)
                half4 _RimColor;
                half4 _StrainColor;
                half _RimPower;
                half _RimStrength;
            CBUFFER_END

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
                float fog : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                half4 baseCol = UNITY_ACCESS_INSTANCED_PROP(Props, _BaseColor);
                half fat = saturate(UNITY_ACCESS_INSTANCED_PROP(Props, _Fatigue));
                half strain = saturate(UNITY_ACCESS_INSTANCED_PROP(Props, _Strain));

                float3 N = normalize(i.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(i.positionWS));
                float3 L = normalize(float3(0.3, 0.88, 0.35));
                half ndotl = saturate(dot(N, L)) * 0.72 + 0.28;

                // Sweat micro-specular scales up smoothly with biomechanical fatigue
                float3 H = normalize(L + V);
                half sweatSpec = pow(saturate(dot(N, H)), lerp(18.0, 72.0, fat)) * (0.12 + 0.55 * fat);

                // Silhouette broadcast rim (shifts warm under high joint strain)
                half rim = pow(1.0 - saturate(dot(N, V)), _RimPower) * _RimStrength;
                half3 rimTint = lerp(_RimColor.rgb, _StrainColor.rgb, strain);

                half3 col = baseCol.rgb * ndotl + rimTint * rim + sweatSpec;
                col = MixFog(col, i.fog);
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
