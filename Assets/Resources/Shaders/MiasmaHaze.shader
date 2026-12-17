// 스폰 토템 주변에 낮게 깔려 흐르는 검은 안개층. MiasmaHaze.cs가 플레이어 주변에 큰 평면 하나로 그립니다.
// 평면은 안개층의 윗면이고, 픽셀마다 시선을 따라 지면(또는 물체)까지 몇 걸음 나아가며 두께를 쌓습니다.
// 그래서 표면이 뭉글뭉글 솟아 보이고, 안개에 잠긴 물체는 아랫부분부터 부드럽게 가려집니다.
// 모든 토템의 기여를 한 번에 합산하므로 토템 수와 상관없이 드로우콜 1개입니다.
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #define MIASMA_MAX_SOURCES 32
            #define MIASMA_MAX_CLEAR 32
            #define MIASMA_STEPS 6

            // 전역 값 (MiasmaHaze.cs가 설정)
            float4 _MiasmaSources[MIASMA_MAX_SOURCES]; // xyz = 토템 위치, w = 세기(0~1, 파괴 시 페이드)
            float _MiasmaSourceCount;
            float4 _MiasmaHazeParams;                   // x = 반경(m), y = 최대 불투명도, z = 감쇠 지수, w = 덩어리 세기
            float4 _MiasmaHazeColor;                    // 그늘진 골의 색
            float4 _MiasmaHazeHighlight;                // 빛을 받는 윗면의 색
            float4 _MiasmaHazeParams2;                  // x = 농도 배율, y = 지면 높이, z = 안개층 두께(m), w = 흐른 시간
            float4 _MiasmaClearZones[MIASMA_MAX_CLEAR]; // xyz = 파괴된 토템 위치, w = 갠 반경(m)
            float _MiasmaClearCount;
            TEXTURE2D(_MiasmaNoiseTex);
            SAMPLER(sampler_MiasmaNoiseTex);

            // 안개를 밀어낸 흔적 (MiasmaWake.cs)
            TEXTURE2D(_MiasmaWakeTex);
            SAMPLER(sampler_MiasmaWakeTex);
            float4 _MiasmaWakeRect;                     // xy = 중심(월드 xz), z = 한 변(m, 0이면 흔적 없음)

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

            float2 SampleNoise(float2 uv)
            {
                return SAMPLE_TEXTURE2D_LOD(_MiasmaNoiseTex, sampler_MiasmaNoiseTex, uv, 0).rg;
            }

            // 안개 표면의 높이 (0~1). 서로 다른 방향으로 흐르는 두 무늬를 겹쳐 덩어리가 천천히 뒤엉키며 변함
            float FogSurface(float2 xz, float2 warp, float time)
            {
                float cloud = SampleNoise(xz * 0.017 + warp + time * float2(0.010, 0.004)).r;
                float billow = SampleNoise(xz * 0.034 + warp * 1.6 + time * float2(-0.006, 0.011)).g;
                return saturate((cloud - 0.5) * 2.4 + 0.5) * 0.7 + billow * 0.35; // 큰 구름이 빈틈을, 작은 덩어리가 표면 굴곡을 만듦
            }

            // R = 안개 양의 변화(-1 = 걷힘, + = 쌓임), GB = 무늬가 흘러간 거리(m). 맵 경계에서는 부드럽게 사라짐
            float4 SampleWake(float2 xz)
            {
                if (_MiasmaWakeRect.z <= 0.0) return 0;
                float2 local = (xz - _MiasmaWakeRect.xy) / _MiasmaWakeRect.z;
                float2 edge = smoothstep(0.5, 0.44, abs(local));
                return SAMPLE_TEXTURE2D_LOD(_MiasmaWakeTex, sampler_MiasmaWakeTex, local + 0.5, 0) * (edge.x * edge.y);
            }

            float SourceDensity(float2 xz)
            {
                int count = (int)_MiasmaSourceCount;
                float radius = max(_MiasmaHazeParams.x, 0.001);
                float density = 0.0;

                [loop]
                for (int k = 0; k < MIASMA_MAX_SOURCES; k++)
                {
                    if (k >= count) break;
                    float4 s = _MiasmaSources[k];
                    float f = saturate(1.0 - distance(xz, s.xz) / radius);
                    density += s.w * pow(f, _MiasmaHazeParams.z);
                }
                return density;
            }

            // 파괴된 토템 주변은 이웃 토템의 안개까지 걷어냄 (0 = 완전히 갬, 1 = 그대로)
            float ClearFactor(float2 xz)
            {
                int count = (int)_MiasmaClearCount;
                if (count == 0) return 1.0;
                float wobble = (SampleNoise(xz * 0.012).r - 0.5) * 0.5; // 경계가 반듯한 원으로 보이지 않도록
                float factor = 1.0;

                [loop]
                for (int k = 0; k < MIASMA_MAX_CLEAR; k++)
                {
                    if (k >= count) break;
                    float4 zone = _MiasmaClearZones[k];
                    factor *= smoothstep(0.5, 1.0, distance(xz, zone.xz) / max(zone.w, 0.01) + wobble);
                }
                return factor;
            }

            half4 HazeFrag(Varyings input) : SV_Target
            {
                // 지수 포화: 토템 근처는 자욱하게 꽉 차고, 멀어질수록 부드럽게 옅어짐 (여러 토템이 겹쳐도 최대치를 넘지 않음)
                float thickness = 1.0 - exp(-SourceDensity(input.positionWS.xz) * max(_MiasmaHazeParams2.x, 0.01));
                thickness *= ClearFactor(input.positionWS.xz);
                if (thickness < 0.004) return 0;

                float groundY = _MiasmaHazeParams2.y;
                float height = max(_MiasmaHazeParams2.z, 0.05);
                float time = _MiasmaHazeParams2.w;

                // 안개층 윗면에서 시선을 따라 지면 또는 그 앞의 물체까지의 거리
                float3 start = input.positionWS;
                float3 dir = -GetWorldSpaceNormalizeViewDir(start);
                float toGround = (start.y - groundY) / max(-dir.y, 0.05);
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawDepth = SampleSceneDepth(screenUV);
                #if !UNITY_REVERSED_Z
                    rawDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
                #endif
                float3 scenePos = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                float toScene = max(dot(scenePos - start, dir), 0.0);
                float rayLength = min(toGround, toScene);

                float stepLength = rayLength / MIASMA_STEPS;
                float jitter = InterleavedGradientNoise(input.positionCS.xy, 0); // 층이 띠처럼 보이지 않도록

                float2 warp = (SampleNoise(start.xz * 0.009 + time * 0.003) - 0.5) * 0.22;
                float clump = _MiasmaHazeParams.w;

                float transmittance = 1.0;
                float light = 0.0;

                [unroll]
                for (int i = 0; i < MIASMA_STEPS; i++)
                {
                    float3 p = start + dir * ((i + jitter) * stepLength);
                    float h = saturate((p.y - groundY) / height);

                    // 옅은 곳은 표면이 낮아져 덩어리 사이로 지면이 드러남
                    // 흘러간 만큼 무늬를 옮겨, 덩어리가 흐름에 쓸리고 소용돌이에 말리는 것처럼 보이게 함
                    float4 wake = SampleWake(p.xz);
                    float2 fogXZ = p.xz - wake.gb;
                    float noise = FogSurface(fogXZ, warp, time);
                    float surface = lerp(0.75, noise * 1.7 + 0.05, clump) * lerp(0.35, 1.0, thickness);
                    // 걷힌 자리는 낮추고(두꺼운 덩어리일수록 버팀) 가장자리는 쌓아 올림
                    float removed = saturate(-wake.r);
                    float piled = saturate(wake.r);
                    float cleared = saturate(removed * 1.6 - noise * 0.6 * (1.0 - removed));
                    surface = surface * (1.0 - cleared) + piled * 0.5;
                    float density = smoothstep(0.1, 0.6, surface - h * 0.9) * (1.0 - cleared);

                    // 1m당 흡수량
                    float absorb = 1.0 - exp(-density * thickness * stepLength * 3.0);

                    // 화면 위쪽(+x, +z)에서 빛이 온다고 보고, 그쪽 표면이 더 높으면 그늘
                    float toward = FogSurface(fogXZ + float2(1.1, 1.1), warp, time);
                    float lit = saturate(0.45 + (noise - toward) * 4.0 + (h - 0.35) * 0.5 + piled * 0.25);

                    light += transmittance * absorb * lit;
                    transmittance *= 1.0 - absorb;
                }

                float opacity = 1.0 - transmittance;
                float3 color = lerp(_MiasmaHazeColor.rgb, _MiasmaHazeHighlight.rgb, light / max(opacity, 0.001));
                return half4(color, saturate(opacity * _MiasmaHazeParams.y));
            }
            ENDHLSL
        }
    }
}
