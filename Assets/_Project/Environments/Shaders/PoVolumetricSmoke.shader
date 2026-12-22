Shader "PoOlympic/URP/VolumetricSmoke"
{
    Properties
    {
        _SmokeColor ("Smoke Tint", Color) = (0.88, 0.91, 0.96, 0.45)
        _Softness ("Edge Softness", Range(0.5, 4.0)) = 2.0
        _CurlSpeed ("Curl Speed", Range(0.1, 3.0)) = 1.1
        _BacklightStrength ("Sun Backlight", Range(0.0, 2.0)) = 0.85
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Name "VolumetricSmoke"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; float3 viewDirWS : TEXCOORD1; };

            float _PoHeatHaze;

            CBUFFER_START(UnityPerMaterial)
                half4 _SmokeColor;
                half _Softness;
                half _CurlSpeed;
                half _BacklightStrength;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionCS = TransformWorldToHClip(posWS);
                OUT.uv = IN.uv;
                OUT.color = IN.color;
                OUT.viewDirWS = GetWorldSpaceNormalizeViewDir(posWS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float2 centered = IN.uv - 0.5;
                float t = _Time.y * (_CurlSpeed + _PoHeatHaze * 0.8);
                float curl = sin(centered.x * 9.0 + t) * cos(centered.y * 9.0 - t * 0.7) * (0.08 + _PoHeatHaze * 0.04);
                float dist = length(centered) + curl;
                half mask = saturate(pow(saturate(1.0 - dist * 2.0), _Softness));
                Light mainLight = GetMainLight();
                half scatter = pow(saturate(dot(-normalize(IN.viewDirWS), normalize(mainLight.direction))), 3.0h) * _BacklightStrength;
                half4 col = _SmokeColor * IN.color;
                col.rgb += mainLight.color * scatter * 0.45h;
                col.a *= mask;
                return col;
            }
            ENDHLSL
        }
    }
}
