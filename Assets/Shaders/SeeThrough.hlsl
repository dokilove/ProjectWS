#ifndef PROJECTWS_SEE_THROUGH_INCLUDED
#define PROJECTWS_SEE_THROUGH_INCLUDED

// 장애물 투시: 카메라와 대상(플레이어 등) 사이에 있는 장애물 픽셀을 대상 주변 원형으로 디더링해 비춥니다.
// 전역 값은 ObstacleSeeThrough.cs가 매 프레임 설정합니다. (SRP Batcher 호환을 위해 머티리얼 CBUFFER 밖의 전역 변수)
//   _SeeThroughTarget0/1 : xyz = 대상 월드 위치, w = 1이면 사용
//   _SeeThroughParams    : x = 반경(m, 대상 깊이 평면 기준), y = 가장자리 부드러움(m), z = 구멍 안 최소 불투명도(0~1), w = 깊이 여유(m)
float4 _SeeThroughTarget0;
float4 _SeeThroughTarget1;
float4 _SeeThroughParams;

// 0~1 사이의 불투명도를 반환 (1 = 그대로 그림)
float SeeThroughOpacity(float3 fragVS, float4 target)
{
    if (target.w < 0.5) return 1.0;

    float3 targetVS = TransformWorldToView(target.xyz);
    float fragDepth = -fragVS.z;
    float targetDepth = -targetVS.z;

    // 대상보다 뒤(또는 거의 같은 깊이)에 있는 면은 가리지 않으므로 그대로
    if (fragDepth >= targetDepth - _SeeThroughParams.w) return 1.0;

    // 프래그먼트를 대상 깊이 평면으로 투영해 화면상 거리(m)를 비교 (원근이면 깊이 비율로 확대)
    float2 projected = (unity_OrthoParams.w > 0.5) ? fragVS.xy : fragVS.xy * (targetDepth / max(fragDepth, 1e-4));
    float dist = length(projected - targetVS.xy);

    float t = saturate((dist - _SeeThroughParams.x) / max(_SeeThroughParams.y, 1e-4)); // 0 = 구멍 안, 1 = 바깥
    return lerp(_SeeThroughParams.z, 1.0, t);
}

void SeeThroughClip(float4 positionCS)
{
    if (_SeeThroughTarget0.w < 0.5 && _SeeThroughTarget1.w < 0.5) return;

    float2 uv = GetNormalizedScreenSpaceUV(positionCS);
    float3 positionWS = ComputeWorldSpacePosition(uv, positionCS.z, UNITY_MATRIX_I_VP);
    float3 fragVS = TransformWorldToView(positionWS);

    float opacity = min(SeeThroughOpacity(fragVS, _SeeThroughTarget0), SeeThroughOpacity(fragVS, _SeeThroughTarget1));
    if (opacity >= 0.999) return;

    // 4x4 Bayer 디더 (반투명 정렬 없이 불투명 패스에서 비침 효과)
    static const float kBayer[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
    uint2 p = (uint2)positionCS.xy & 3;
    float threshold = (kBayer[p.y * 4 + p.x] + 0.5) / 16.0;
    clip(opacity - threshold);
}

#endif
