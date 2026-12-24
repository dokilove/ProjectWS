using UnityEngine;

public enum EnemyAttackKind
{
    Ranged, // 발사체 사격
    Melee,  // 전방 부채꼴 휘두르기
    Charge, // 직선 돌진. 벽에 부딪히면 기절
    Roar    // 포효. 피해 없이 주변 하급 개체를 불러 모음 (EnemyData.roarHealthRatios에서 사용)
}

/// <summary>
/// 적 공격 하나의 거리와 단계별 시간 (준비 → 공격 → 회복).
/// </summary>
[CreateAssetMenu(fileName = "NewEnemyAttackData", menuName = "Data/Enemy Attack Data")]
public class EnemyAttackData : ScriptableObject
{
    public EnemyAttackKind kind = EnemyAttackKind.Ranged;

    [Header("Ranged (사격)")]
    [Tooltip("발사할 탄환 데이터 (피해와 탄속 포함)")]
    public ProjectileData projectileData;
    [Tooltip("한 번 공격할 때 연달아 쏘는 탄환 수")]
    [Min(1)] public int burstCount = 1;
    [Tooltip("연사 간격 (초)")]
    public float burstInterval = 0.12f;
    [Tooltip("탄 퍼짐 전체 각도 (도). 0이면 고정된 조준 방향으로 정확히 발사")]
    public float spreadAngle = 0f;

    [Header("Melee / Charge (근접·돌진 피해)")]
    public float meleeDamage = 12f;
    [Tooltip("차량에 주는 피해. 0이면 meleeDamage와 같음")]
    public float vehicleDamage = 0f;

    [Header("Melee (근접)")]
    [Tooltip("휘두르기 부채꼴 전체 각도 (도)")]
    [Range(10f, 360f)] public float meleeAngle = 90f;
    [Tooltip("휘두르며 전진하는 거리. 실제 판정과 바닥 예고의 반경은 maxRange + 이 값")]
    public float lungeDistance = 1.5f;

    [Header("Charge (돌진)")]
    public float chargeSpeed = 14f;
    [Tooltip("벽이나 차량에 부딪히지 않을 때 나아가는 거리")]
    public float chargeDistance = 22f;
    [Tooltip("벽에 부딪혔을 때 기절하는 시간 (초)")]
    public float wallGroggyTime = 2.5f;
    [Tooltip("대상이 이 거리보다 가까우면 돌진하지 않음")]
    public float minRange = 8f;
    [Tooltip("체력 비율이 이보다 낮으면 cooldown 대신 enragedCooldown을 사용 (0이면 사용 안 함)")]
    [Range(0f, 1f)] public float enragedHealthRatio = 0f;
    public float enragedCooldown = 5f;
    [Tooltip("체력 비율이 이보다 낮으면, 벽이나 차량에 부딪히지 않은 돌진 뒤에 한 번 더 돌진 (0이면 사용 안 함)")]
    [Range(0f, 1f)] public float repeatHealthRatio = 0f;
    [Tooltip("연속 돌진의 준비 시간 (초)")]
    public float repeatWindupTime = 0.6f;

    [Header("Roar (포효)")]
    [Tooltip("이 반경 안의 하급 개체를 불러 모음")]
    public float roarRadius = 25f;

    [Header("Range (수평 거리. 사격은 대상의 중심, 근접은 대상의 표면까지)")]
    [Tooltip("이 거리까지 다가온 뒤 멈춰서 공격 시작")]
    public float engageRange = 14f;
    [Tooltip("멈춘 뒤에는 타겟이 이 거리를 벗어날 때까지 계속 공격 (engageRange보다 커야 함)")]
    public float maxRange = 18f;

    [Header("Timing (초)")]
    [Tooltip("준비(예고) 시간. 피할 수 있도록 0.4초 이상 권장")]
    public float windupTime = 0.6f;
    [Tooltip("준비가 끝나기 이 시간 전에 조준 방향을 고정")]
    public float aimLockTime = 0.15f;
    [Tooltip("공격 후 움직이지 못하는 시간")]
    public float recoveryTime = 0.5f;
    [Tooltip("공격한 순간부터 다음 준비를 시작할 수 있을 때까지의 시간 (회복 시간 포함)")]
    public float cooldown = 3f;

    public bool IsMelee => kind == EnemyAttackKind.Melee;
    public bool IsCharge => kind == EnemyAttackKind.Charge;
    public float MeleeReach => maxRange + lungeDistance;
    public float VehicleDamage => vehicleDamage > 0f ? vehicleDamage : meleeDamage;

    private void OnValidate()
    {
        maxRange = Mathf.Max(maxRange, engageRange);
        aimLockTime = Mathf.Clamp(aimLockTime, 0f, windupTime);
    }
}
