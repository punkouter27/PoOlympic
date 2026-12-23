// Animated HDR emissive LED stadium ribbon shader (#15) — scrolls subtle gold/cyan/crimson broadcast chevrons
// with LED pixel grid lines to light up the background stands and trigger selective Bloom.
Shader "PoOlympic/URP/LedRibbon"
{
    Properties
    {
        _ColorA("Primary Glow", Color) = (0.98, 0.72, 0.16, 1.0)
        _ColorB("Accent Glow", Color) = (0.06, 0.12, 0.24, 1.0)
        _Speed("Scroll Speed", Float) = 0.45
        _Intensity("HDR Intensity", Range(0.5, 6.0)) = 1.85
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma target 2.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _ColorA;
                half4 _ColorB;
                float _Speed;
                float _Intensity;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float fogCoord : TEXCOORD1;
            };

            Varyings Vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs pi = GetVertexPositionInputs(IN.positionOS.xyz);
                OUT.positionCS = pi.positionCS;
                OUT.uv = IN.uv;
                OUT.fogCoord = ComputeFogFactor(pi.positionCS.z);
                return OUT;
            }

            half4 Frag(Varyings IN) : SV_Target
            {
                float t = _Time.y * _Speed;
                float chev = frac(IN.uv.x * 14.0 - t + abs(IN.uv.y - 0.5) * 0.9);
                float band = smoothstep(0.18, 0.26, chev) * (1.0 - smoothstep(0.68, 0.76, chev));
                float pulse = 0.85 + 0.15 * sin(_Time.y * 3.0 + IN.uv.x * 18.0);
                // Subtle LED matrix grid
                float grid = (0.78 + 0.22 * step(0.18, frac(IN.uv.x * 160.0)))
                           * (0.78 + 0.22 * step(0.22, frac(IN.uv.y * 14.0)));
                half3 glow = lerp(_ColorB.rgb, _ColorA.rgb, band) * _Intensity * pulse * grid;
                glow = MixFog(glow, IN.fogCoord);
                return half4(glow, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Unlit"
}
