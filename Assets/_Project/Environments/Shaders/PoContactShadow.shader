Shader "PoOlympic/URP/ContactShadow"
{
    Properties
    {
        _ShadowColor ("Shadow Color", Color) = (0.04, 0.03, 0.05, 1.0)
        _Opacity ("Opacity", Range(0.0, 1.0)) = 0.45
        _Softness ("Edge Softness", Range(0.5, 4.0)) = 2.0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" }
        Pass
        {
            Name "ContactShadow"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            CBUFFER_START(UnityPerMaterial)
                half4 _ShadowColor;
                half _Opacity;
                half _Softness;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float d = length(IN.uv - 0.5) * 2.0;
                half mask = pow(saturate(1.0 - d), _Softness);
                return half4(_ShadowColor.rgb, mask * _Opacity);
            }
            ENDHLSL
        }
    }
}
