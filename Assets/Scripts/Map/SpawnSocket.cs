using UnityEngine;

/// <summary>
/// 청크 안에서 스포너(적 스폰 토템)를 놓을 수 있는 자리 표시.
/// Cube Chunk Generator가 장애물/통로를 피한 빈 자리에 자동으로 만들고,
/// Chunk Grid Placer의 "Place Spawners"가 규칙에 따라 이 중 일부를 골라 스포너를 배치합니다.
/// 런타임에는 아무 동작도 하지 않습니다.
/// </summary>
public class SpawnSocket : MonoBehaviour
{
    [Tooltip("이 자리 주변에 비어 있는 반경 (장애물과 겹치지 않음이 보장된 거리)")]
    public float clearRadius = 3f;

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        Gizmos.color = new Color(1f, 0.3f, 0.8f, 0.8f);
        Gizmos.DrawWireSphere(transform.position + Vector3.up * 0.1f, clearRadius);
        Gizmos.DrawLine(transform.position, transform.position + Vector3.up * 3f);
    }
#endif
}
