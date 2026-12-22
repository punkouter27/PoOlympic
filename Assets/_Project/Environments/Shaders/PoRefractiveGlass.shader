Shader "PoOlympic/URP/RefractiveGlass"
{
    Properties
    {
        _BaseColor ("Glass Tint", Color) = (0.72, 0.90, 1.0, 0.35)
        _FresnelColor ("Fresnel Rim", Color) = (0.95, 0.98, 1.0, 1.0)
        _FresnelPower ("Fresnel Power", Range(1.0, 8.0)) = 3.5
        _IorOffset ("Refraction Offset", Range(0.0, 0.05)) = 0.015
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "ForwardGlass"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 viewDirWS : TEXCOORD1; };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _FresnelColor;
                half _FresnelPower;
                half _IorOffset;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.viewDirWS = GetWorldSpaceNormalizeViewDir(posWS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half ndotv = saturate(dot(normalize(IN.normalWS), normalize(IN.viewDirWS)));
                half fresnel = pow(1.0h - ndotv, _FresnelPower);
                half3 col = lerp(_BaseColor.rgb, _FresnelColor.rgb, fresnel);
                half alpha = saturate(_BaseColor.a + fresnel * 0.55h);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
