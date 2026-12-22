Shader "PoOlympic/URP/FaceExpression"
{
    Properties
    {
        _Smile ("Smile (-1 sad .. +1 happy)", Range(-1.0, 1.0)) = 0.0
        _Brow ("Brow Tilt (-1 angry .. +1 sad/raised)", Range(-1.0, 1.0)) = 0.0
        _EyeOpen ("Eye Open (0 blink .. 1 wide)", Range(0.0, 1.2)) = 1.0
        _MouthOpen ("Mouth Open (lip-sync)", Range(0.0, 1.0)) = 0.0
        _Blush ("Cheek Blush", Range(0.0, 1.0)) = 0.0
        _InkColor ("Feature Color", Color) = (0.08, 0.06, 0.07, 0.92)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+5" "RenderType"="Transparent" }
        Pass
        {
            Name "FaceExpression"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            CBUFFER_START(UnityPerMaterial)
                half _Smile;
                half _Brow;
                half _EyeOpen;
                half _MouthOpen;
                half _Blush;
                half4 _InkColor;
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
                float2 p = IN.uv - 0.5;
                float sideX = abs(p.x);

                // Eyes (left/right symmetrical SDF ellipses)
                float2 eye = float2(sideX - 0.16, p.y - 0.10);
                float eyeRy = max(0.014, 0.055 * _EyeOpen);
                float eyeDist = length(float2(eye.x / 0.058, eye.y / eyeRy));
                half eyes = smoothstep(1.12, 0.72, eyeDist);

                // Eyebrows (slant down inward for angry, up inward for sad)
                float browTilt = _Brow * 0.14;
                float browY = 0.21 + (sideX - 0.16) * (-browTilt);
                float browDist = max(abs(sideX - 0.16) - 0.075, abs(p.y - browY) - 0.016);
                half brows = smoothstep(0.018, 0.0, browDist);

                // Mouth arc (curved smile / frown + open oval for lip-sync)
                float mx = p.x / 0.18;
                float curveY = -0.14 + (mx * mx - 0.5) * (_Smile * 0.11);
                float halfH = 0.016 + _MouthOpen * 0.075;
                float mouthDist = max(abs(p.x) - 0.16, abs(p.y - curveY) - halfH);
                half mouth = smoothstep(0.02, 0.0, mouthDist);

                // Subtle cheek blush
                float2 cheek = float2(sideX - 0.24, p.y + 0.02);
                half blush = smoothstep(0.11, 0.02, length(cheek)) * _Blush * 0.45h;

                half ink = saturate(max(max(eyes, brows), mouth));
                half3 rgb = lerp(half3(1.0, 0.36, 0.36), _InkColor.rgb, ink);
                half alpha = saturate(max(ink * _InkColor.a, blush));
                return half4(rgb, alpha);
            }
            ENDHLSL
        }
    }
}
