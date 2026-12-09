// 스폰 토템 주변 원거리 검은 안개 (지면에 깔리는 옅은 기색). MiasmaHaze.cs가 플레이어 아래에 큰 평면 하나로 그립니다.
// 모든 토템의 기여를 한 번에 합산하므로 토템 수와 상관없이 드로우콜 1개, 움직이지 않는 정적 안개입니다.
// Resources 폴더에 두어 빌드에 포함되고 Shader.Find로 찾을 수 있습니다.
Shader "ProjectWS/MiasmaHaze"
{
    Properties { }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-50"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "Haze"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex HazeVert
            #pragma fragment HazeFrag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #define MIASMA_MAX_SOURCES 32

            // 전역 값 (MiasmaHaze.cs가 설정)
            float4 _MiasmaSources[MIASMA_MAX_SOURCES]; // xyz = 토템 위치, w = 세기(0~1, 파괴 시 페이드)
            float _MiasmaSourceCount;
            float4 _MiasmaHazeParams;                   // x = 반경(m), y = 최대 불투명도, z = 감쇠 지수, w = 얼룩 세기
            float4 _MiasmaHazeColor;
            float4 _MiasmaHazeParams2;                  // x = 농도 배율 (클수록 넓은 범위가 짙게 포화)

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings HazeVert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            float HazeHash(float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            float HazeValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = HazeHash(i);
                float b = HazeHash(i + float2(1, 0));
                float c = HazeHash(i + float2(0, 1));
                float d = HazeHash(i + float2(1, 1));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            half4 HazeFrag(Varyings input) : SV_Target
            {
                int count = (int)_MiasmaSourceCount;
                float radius = max(_MiasmaHazeParams.x, 0.001);
                float density = 0.0;

                [loop]
                for (int k = 0; k < MIASMA_MAX_SOURCES; k++)
                {
                    if (k >= count) break;
                    float4 s = _MiasmaSources[k];
                    float d = distance(input.positionWS.xz, s.xz);
                    float f = saturate(1.0 - d / radius);
                    density += s.w * pow(f, _MiasmaHazeParams.z);
                }

                // 고정된 얼룩 무늬 (움직이지 않음): 균일한 막이 아니라 안개처럼 보이도록
                float blotch = HazeValueNoise(input.positionWS.xz * 0.05) * 0.65 + HazeValueNoise(input.positionWS.xz * 0.17) * 0.35;
                float noise = lerp(1.0, blotch * 0.8 + 0.6, _MiasmaHazeParams.w);

                // 지수 포화: 토템 근처는 자욱하게 꽉 차고, 멀어질수록 부드럽게 옅어짐 (여러 토템이 겹쳐도 최대치를 넘지 않음)
                float thickness = 1.0 - exp(-density * max(_MiasmaHazeParams2.x, 0.01));
                float alpha = _MiasmaHazeParams.y * thickness * noise;
                return half4(_MiasmaHazeColor.rgb, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
