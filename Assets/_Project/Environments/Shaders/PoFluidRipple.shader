Shader "PoOlympic/URP/FluidRipple"
{
    Properties
    {
        _ShallowColor ("Shallow Water", Color) = (0.14, 0.58, 0.85, 0.65)
        _FoamColor ("Ripple Foam", Color) = (0.88, 0.96, 1.0, 1.0)
        _RippleTex ("Heightfield Ripple Texture", 2D) = "gray" {}
        _RippleStrength ("Ripple Strength", Range(0.0, 2.0)) = 0.85
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "FluidRipple"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 viewDirWS : TEXCOORD1; };

            TEXTURE2D(_RippleTex);
            SAMPLER(sampler_RippleTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _FoamColor;
                half _RippleStrength;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.uv = IN.uv;
                OUT.viewDirWS = GetWorldSpaceNormalizeViewDir(posWS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half h = SAMPLE_TEXTURE2D(_RippleTex, sampler_RippleTex, IN.uv).b;
                half wave = abs(h - 0.5h) * 2.0h * _RippleStrength;
                half3 col = lerp(_ShallowColor.rgb, _FoamColor.rgb, saturate(wave * 1.4h));
                half alpha = saturate(_ShallowColor.a + wave * 0.35h);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
