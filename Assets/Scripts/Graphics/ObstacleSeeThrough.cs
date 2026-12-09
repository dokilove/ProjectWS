using UnityEngine;

/// <summary>
/// 카메라와 플레이어(유닛 또는 탑승 차량) 사이의 장애물에 원형 구멍을 내어 비치게 합니다.
/// 장애물 머티리얼이 "ProjectWS/SeeThroughLit" 셰이더를 써야 적용됩니다. (Wall.mat)
/// 씬에 없으면 플레이 시작 시 자동으로 생성되며, 값을 조절하려면 씬의 아무 오브젝트에 직접 붙이면 됩니다.
/// </summary>
[DisallowMultipleComponent]
public class ObstacleSeeThrough : MonoBehaviour
{
    [Tooltip("구멍 반경 (m, 대상 위치 기준)")]
    [SerializeField] private float radius = 2.5f;

    [Tooltip("구멍 가장자리가 부드럽게 이어지는 폭 (m)")]
    [SerializeField] private float softness = 1.2f;

    [Tooltip("구멍 안 장애물의 최소 불투명도 (0이면 완전히 뚫림)")]
    [Range(0f, 1f)]
    [SerializeField] private float minOpacity = 0.2f;

    [Tooltip("대상보다 이만큼 이상 카메라 쪽에 있는 장애물만 비침 (대상 바로 옆 벽까지 뚫리지 않도록)")]
    [SerializeField] private float depthMargin = 0.5f;

    [Tooltip("대상 위치에 더하는 높이 (발밑이 아닌 몸통 기준)")]
    [SerializeField] private float targetHeightOffset = 1f;

    [Tooltip("도보 중일 때 근처의 차량도 함께 비춤")]
    [SerializeField] private bool includeNearbyVehicleOnFoot = true;

    [Tooltip("도보 중 차량을 비출 최대 거리 (m)")]
    [SerializeField] private float nearbyVehicleRange = 40f;

    private static readonly int Target0Id = Shader.PropertyToID("_SeeThroughTarget0");
    private static readonly int Target1Id = Shader.PropertyToID("_SeeThroughTarget1");
    private static readonly int ParamsId = Shader.PropertyToID("_SeeThroughParams");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (FindFirstObjectByType<ObstacleSeeThrough>() != null) return;
        var go = new GameObject("[ObstacleSeeThrough]");
        go.AddComponent<ObstacleSeeThrough>();
    }

    private void OnDisable()
    {
        Shader.SetGlobalVector(Target0Id, Vector4.zero);
        Shader.SetGlobalVector(Target1Id, Vector4.zero);
    }

    private void LateUpdate()
    {
        Shader.SetGlobalVector(ParamsId, new Vector4(radius, softness, minOpacity, depthMargin));

        Transform player = PlayerPawnManager.ActivePlayerTransform;
        Shader.SetGlobalVector(Target0Id, ToTarget(player));

        Transform vehicle = null;
        if (includeNearbyVehicleOnFoot && player != null && PlayerPawnManager.ActiveVehicle == null)
        {
            Vehicle v = Vehicle.GetClosestLivingVehicle(player.position, nearbyVehicleRange);
            if (v != null) vehicle = v.transform;
        }
        Shader.SetGlobalVector(Target1Id, ToTarget(vehicle));
    }

    private Vector4 ToTarget(Transform t)
    {
        if (t == null || !t.gameObject.activeInHierarchy) return Vector4.zero;
        Vector3 p = t.position + Vector3.up * targetHeightOffset;
        return new Vector4(p.x, p.y, p.z, 1f);
    }
}
