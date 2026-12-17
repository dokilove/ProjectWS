// 검은 안개용 2D 유체 시뮬레이션 (Stable Fluids: 이류 → 힘 → 압력 투영). MiasmaWake.cs가 매 프레임 패스를 차례로 실행합니다.
// 속도 맵: RG = 속도(월드 xz, m/s)
// 안개 맵: R = 안개 양의 변화(-1 = 완전히 걷힘, 0 = 그대로, + = 쌓임), GB = 무늬가 흘러간 거리(월드 xz, m)
Shader "Hidden/ProjectWS/MiasmaWake"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
    }

    HLSLINCLUDE
    #include "UnityCG.cginc"

    #define WAKE_MAX_STAMPS 64

    sampler2D _MainTex;
    float4 _MainTex_TexelSize;
    sampler2D _VelocityTex;
    sampler2D _DivergenceTex;
    sampler2D _MiasmaNoiseTex;

    float4 _StampSegments[WAKE_MAX_STAMPS]; // xy = 시작, zw = 끝 (월드 xz)
    float4 _StampParams[WAKE_MAX_STAMPS];   // x = 반경, y = 걷어내는 세기, z = 가장자리에 쌓이는 양, w = 바깥으로 퍼지는 속도(m/s)
    float4 _StampMotion[WAKE_MAX_STAMPS];   // xy = 물체의 속도(m/s), z = 속도를 안개에 전하는 비율
    int _StampCount;
    float4 _MapRect;                        // xy = 맵 중심(월드 xz), z = 한 변(m), w = 텍셀 크기(m)
    float4 _Shift;                          // 지난 프레임 대비 맵 중심 이동량 (UV)
    float4 _FogRect;                        // 안개(자국) 맵의 _MapRect. 흐름을 계산하는 영역보다 넓음
    float4 _FogShift;
    float4 _Sim;                            // x = dt, y = 속도 유지율, z = 이번 걸음에 채워지는 안개 양, w = 무늬 회복 유지율
    float4 _Swirl;                          // x = 소용돌이 강화, y = 저절로 휘젓는 힘, z = 시간

    float4 SampleMap(sampler2D map, float2 uv)
    {
        // 맵 밖은 멈춰 있는 원래 안개
        float inside = all(uv >= 0.0) && all(uv <= 1.0) ? 1.0 : 0.0;
        return tex2Dlod(map, float4(uv, 0, 0)) * inside;
    }

    float2 WorldFromUV(float2 uv)
    {
        return _MapRect.xy + (uv - 0.5) * _MapRect.z;
    }

    // 선분 모양 도장에서의 방향과, 반경 대비 거리
    float2 StampAway(int i, float2 world, out float d)
    {
        float4 segment = _StampSegments[i];
        float2 ab = segment.zw - segment.xy;
        float along = saturate(dot(world - segment.xy, ab) / max(dot(ab, ab), 1e-4));
        float2 away = world - (segment.xy + ab * along);
        float dist = length(away);
        d = dist / _StampParams[i].x;
        return away / max(dist, 1e-3);
    }

    float Curl(float2 uv, float2 texel)
    {
        float right = SampleMap(_MainTex, uv + float2(texel.x, 0)).y;
        float left = SampleMap(_MainTex, uv - float2(texel.x, 0)).y;
        float top = SampleMap(_MainTex, uv + float2(0, texel.y)).x;
        float bottom = SampleMap(_MainTex, uv - float2(0, texel.y)).x;
        return (right - left - top + bottom) / (2.0 * _MapRect.w);
    }

    float NoisePotential(float2 p)
    {
        return tex2Dlod(_MiasmaNoiseTex, float4(p, 0, 0)).r;
    }
    ENDHLSL

    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off
        Blend Off

        // 0: 속도 이류 + 소용돌이 강화 + 물체와 폭발이 주는 힘
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag

            float4 Frag(v2f_img input) : SV_Target
            {
                float dt = _Sim.x;
                float2 texel = _MainTex_TexelSize.xy;
                float2 uv = input.uv + _Shift.xy;
                float2 world = WorldFromUV(input.uv);

                float2 here = SampleMap(_MainTex, uv).xy;
                float2 velocity = SampleMap(_MainTex, uv - here * dt / _MapRect.z).xy * _Sim.y;

                // 수치 계산에서 뭉개지는 작은 소용돌이를 되살림 (vorticity confinement)
                float curl = Curl(uv, texel);
                float2 slope = float2(
                    abs(Curl(uv + float2(texel.x, 0), texel)) - abs(Curl(uv - float2(texel.x, 0), texel)),
                    abs(Curl(uv + float2(0, texel.y), texel)) - abs(Curl(uv - float2(0, texel.y), texel)));
                slope /= length(slope) + 1e-3;
                velocity += _Swirl.x * _MapRect.w * float2(slope.y, -slope.x) * curl * dt;

                // 움직이는 곳을 불규칙하게 휘저어 흔적의 윤곽이 말려 들어가게 함 (curl noise)
                float2 p = world * 0.05 + _Swirl.z * float2(0.02, -0.013);
                const float e = 0.008;
                float2 stir = float2(
                    NoisePotential(p + float2(0, e)) - NoisePotential(p - float2(0, e)),
                    NoisePotential(p - float2(e, 0)) - NoisePotential(p + float2(e, 0))) / (2.0 * e);
                velocity += stir * _Swirl.y * saturate(length(velocity)) * dt;

                [loop]
                for (int i = 0; i < WAKE_MAX_STAMPS; i++)
                {
                    if (i >= _StampCount) break;
                    float d;
                    float2 dir = StampAway(i, world, d);

                    float carry = (1.0 - smoothstep(0.5, 1.3, d)) * _StampMotion[i].z;
                    velocity = lerp(velocity, _StampMotion[i].xy, carry);

                    // 안쪽은 거리에 비례, 바깥쪽은 거리에 반비례해 퍼지는 흐름
                    float spread = d < 1.0 ? d : 1.0 / d;
                    float reach = 1.0 - smoothstep(1.2, 2.4, d);
                    velocity += dir * spread * reach * max(_StampParams[i].w - max(dot(velocity, dir), 0.0), 0.0);
                }

                float speed = length(velocity);
                return float4(velocity * min(1.0, 30.0 / max(speed, 1e-3)), 0, 0);
            }
            ENDHLSL
        }

        // 1: 발산 (안개가 부당하게 모이거나 흩어지는 정도). 퍼져 나가는 폭발과 물체 안쪽은 의도된 발산이므로 뺌
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag

            float4 Frag(v2f_img input) : SV_Target
            {
                float2 texel = _MainTex_TexelSize.xy;
                float right = SampleMap(_MainTex, input.uv + float2(texel.x, 0)).x;
                float left = SampleMap(_MainTex, input.uv - float2(texel.x, 0)).x;
                float top = SampleMap(_MainTex, input.uv + float2(0, texel.y)).y;
                float bottom = SampleMap(_MainTex, input.uv - float2(0, texel.y)).y;
                float divergence = (right - left + top - bottom) / (2.0 * _MapRect.w);

                float2 world = WorldFromUV(input.uv);
                [loop]
                for (int i = 0; i < WAKE_MAX_STAMPS; i++)
                {
                    if (i >= _StampCount) break;
                    float d;
                    StampAway(i, world, d);
                    if (d < 1.0) divergence -= 2.0 * _StampParams[i].w / _StampParams[i].x;
                }
                return float4(divergence, 0, 0, 0);
            }
            ENDHLSL
        }

        // 2: 압력 (Jacobi 반복 한 번)
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag

            float4 Frag(v2f_img input) : SV_Target
            {
                float2 texel = _MainTex_TexelSize.xy;
                float sum = tex2Dlod(_MainTex, float4(input.uv + float2(texel.x, 0), 0, 0)).x
                          + tex2Dlod(_MainTex, float4(input.uv - float2(texel.x, 0), 0, 0)).x
                          + tex2Dlod(_MainTex, float4(input.uv + float2(0, texel.y), 0, 0)).x
                          + tex2Dlod(_MainTex, float4(input.uv - float2(0, texel.y), 0, 0)).x;
                float divergence = tex2Dlod(_DivergenceTex, float4(input.uv, 0, 0)).x;
                return float4((sum - _MapRect.w * _MapRect.w * divergence) * 0.25, 0, 0, 0);
            }
            ENDHLSL
        }

        // 3: 압력 기울기를 빼서 소용돌이만 남김 (_MainTex = 압력)
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag

            float4 Frag(v2f_img input) : SV_Target
            {
                float2 texel = _MainTex_TexelSize.xy;
                float right = tex2Dlod(_MainTex, float4(input.uv + float2(texel.x, 0), 0, 0)).x;
                float left = tex2Dlod(_MainTex, float4(input.uv - float2(texel.x, 0), 0, 0)).x;
                float top = tex2Dlod(_MainTex, float4(input.uv + float2(0, texel.y), 0, 0)).x;
                float bottom = tex2Dlod(_MainTex, float4(input.uv - float2(0, texel.y), 0, 0)).x;
                float2 velocity = tex2Dlod(_VelocityTex, float4(input.uv, 0, 0)).xy;
                return float4(velocity - float2(right - left, top - bottom) / (2.0 * _MapRect.w), 0, 0);
            }
            ENDHLSL
        }

        // 4: 안개를 속도에 실어 나르고, 물체가 지나간 자리를 걷어냄
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag

            float4 Frag(v2f_img input) : SV_Target
            {
                float dt = _Sim.x;
                float2 world = _FogRect.xy + (input.uv - 0.5) * _FogRect.z;

                // 흐름을 계산하는 영역 밖에서는 멈춘 채 서서히 메워지기만 함
                float2 local = (world - _MapRect.xy) / _MapRect.z;
                float2 inside = smoothstep(0.5, 0.42, abs(local));
                float2 velocity = tex2Dlod(_VelocityTex, float4(local + 0.5, 0, 0)).xy * (inside.x * inside.y);
                float4 fog = SampleMap(_MainTex, input.uv + _FogShift.xy - velocity * dt / _FogRect.z);

                fog.gb += velocity * dt;
                // 일정한 속도로 채워 자국이 한동안 또렷하게 남게 함 (지수 감쇠는 처음에 너무 빨리 메워짐)
                fog.r = sign(fog.r) * max(abs(fog.r) - _Sim.z, 0.0);
                fog.gb *= _Sim.w;

                [loop]
                for (int i = 0; i < WAKE_MAX_STAMPS; i++)
                {
                    if (i >= _StampCount) break;
                    float d;
                    StampAway(i, world, d);
                    float4 stamp = _StampParams[i];

                    // 아직 안개가 있는 가장자리에만 쌓음 (이미 걷힌 곳에 쌓으면 물체 뒤쪽에 난 길이 바로 메워짐)
                    float rim = smoothstep(0.8, 1.15, d) * (1.0 - smoothstep(1.15, 1.8, d));
                    rim *= saturate(1.0 + fog.r * 5.0);
                    fog.r += max(stamp.z - fog.r, 0.0) * rim * saturate(stamp.z * 4.0) * saturate(dt * 8.0);
                    fog.r = min(fog.r, lerp(1.0, -stamp.y, 1.0 - smoothstep(0.45, 1.05, d)));
                }
                return fog;
            }
            ENDHLSL
        }
    }
}
