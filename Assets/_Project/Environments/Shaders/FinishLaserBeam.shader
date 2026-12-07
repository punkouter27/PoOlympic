// Item #15 — Photo-Finish Laser Curtain & Slalom Gate Hologram Shader (URP 17.6).
// Budget: 1 Forward Additive pass, 0 texture taps, ~24 ALU ops.
Shader "PoOlympic/FinishLaserBeam"
{
    Properties
    {
        [HDR] _LaserColor("Laser Colour", Color) = (1.0, 0.16, 0.22, 0.65)
        _ScanFreq("Scanline Frequency", Range(4, 60)) = 24
        _ScanSpeed("Scanline Speed", Range(0, 12)) = 4.5
        _PulseDepth("Pulse Depth", Range(0, 0.5)) = 0.25
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "LaserCurtain"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha One
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _LaserColor;
                half _ScanFreq;
                half _ScanSpeed;
                half _PulseDepth;
            CBUFFER_END

            float _PoTensionGlow;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float scan = 0.7 + 0.3 * sin(i.uv.y * _ScanFreq * 6.2831853 - _Time.y * _ScanSpeed);
                float edgeFade = smoothstep(0.0, 0.08, i.uv.y) * smoothstep(1.0, 0.85, i.uv.y);
                float boost = 1.0 + saturate(_PoTensionGlow) * 0.65 + sin(_Time.y * 9.0) * _PulseDepth * 0.3;
                half alpha = saturate(_LaserColor.a * scan * edgeFade * boost);
                return half4(_LaserColor.rgb * boost, alpha);
            }
            ENDHLSL
        }
    }
}
