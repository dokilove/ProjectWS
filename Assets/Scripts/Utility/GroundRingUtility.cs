using UnityEngine;

/// <summary>
/// LineRenderer로 바닥에 평평하게 누운 원(반경 표시)을 그립니다.
///
/// 기존 방식의 문제:
/// - alignment = View: 띠가 카메라를 향해 세워져서, 비스듬한 카메라에서는 원의 앞/뒤/옆 두께가 달라 보이고 찌그러져 보임
/// - loop = true 인데 첫 점을 마지막에 한 번 더 넣음: 길이 0인 구간이 생겨 이음매가 꺾이거나 뾰족해짐
/// 해결:
/// - 라인 오브젝트를 X축 90도 눕히고 alignment = TransformZ → 띠가 항상 바닥면에 평평하게 놓임
/// - 중복 점 없이 loop로 닫고, 모서리 정점을 추가해 이음매를 매끄럽게
/// </summary>
public static class GroundRingUtility
{
    /// <param name="line">원을 그릴 LineRenderer (로컬 공간, 자식 오브젝트 권장)</param>
    /// <param name="radius">반지름</param>
    /// <param name="heightOffset">바닥에서 띄울 높이 (Z-fighting 방지)</param>
    /// <param name="segments">분할 수</param>
    public static void Draw(LineRenderer line, float radius, float heightOffset = 0.02f, int segments = 64)
    {
        if (line == null) return;

        // 로컬 XY 평면에 원을 그리고, 오브젝트를 X축 +90도 회전 → 월드 XZ 평면(바닥)에 놓임
        // TransformZ 정렬의 앞면은 로컬 -Z 쪽(쿼드와 동일)을 향하므로, +90도 회전 시 로컬 -Z = 월드 +Y(위, 카메라 쪽)
        // 로컬 Z → 월드 -Y 이므로 바닥에서 띄우려면 Z = -heightOffset
        line.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        line.useWorldSpace = false;
        line.alignment = LineAlignment.TransformZ;
        line.loop = true;
        line.numCornerVertices = 2;
        line.numCapVertices = 0;
        line.positionCount = segments;

        float step = Mathf.PI * 2f / segments;
        for (int i = 0; i < segments; i++)
        {
            float angle = step * i;
            line.SetPosition(i, new Vector3(Mathf.Sin(angle) * radius, Mathf.Cos(angle) * radius, -heightOffset));
        }
    }
}
