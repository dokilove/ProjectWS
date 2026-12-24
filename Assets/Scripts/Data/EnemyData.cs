using UnityEngine;

public enum EnemySize
{
    S, // 소형: 차량에 깔려 즉사 (차량 감속/반동 없음)
    M, // 중형: 기본 충돌/넉백/데미지 (기본 감속/반동)
    L  // 대형: 넉백 저항 (차량에 큰 감속 및 큰 반동 피해)
}

/// <summary>
/// 교전 중 공격하지 않을 때의 움직임
/// </summary>
public enum EnemyCombatMovement
{
    Hold,    // 사거리 안에서 멈춤 (소총형). 분대원은 측면으로 추격
    Advance, // advanceStopDistance까지 계속 접근 (SMG형)
    Surround // 공격 차례가 아니면 대상 주위를 둘러쌈 (슬라임)
}

[CreateAssetMenu(fileName = "NewEnemyData", menuName = "Data/Enemy Data")]
public class EnemyData : ScriptableObject
{
    [Header("Classification (분류)")]
    [Tooltip("적 크기 분류 (S: 소형 - 차량에 깔려 즉사, M: 중형 - 일반 박치기, L: 대형 - 넉백 저항 및 큰 반동)")]
    public EnemySize size = EnemySize.M;

    [Header("Stats (기본 스펙)")]
    [Tooltip("적의 최대 체력")]
    public float maxHealth = 100f;

    [Tooltip("적의 이동 속도 (NavMeshAgent 이동 속도)")]
    public float moveSpeed = 3.5f;

    [Header("Hit Stun Settings (피격 경직 설정)")]
    [Tooltip("경직 허용 여부 (체크 해제 시 슈퍼아머 상태가 되어 경직에 걸리지 않음)")]
    public bool canBeStunned = true;

    [Tooltip("경직 저항 계수 (1 = 100% 경직 시간 적용, 0.5 = 경직 시간 50% 단축, 0 = 경직 없음)")]
    [Range(0f, 1f)]
    public float stunResistance = 1.0f;

    [Header("Alpha (알파 개체)")]
    [Tooltip("알파 개체 여부. 알파의 공격은 동시 공격 제한에 포함하지 않음")]
    public bool isAlpha = false;

    [Tooltip("이 반경 안의 하급 개체를 지휘 (알파 전용). 지휘받는 개체는 알파의 타겟을 함께 노리고 분대 전술을 사용")]
    public float commandRadius = 25f;

    [Tooltip("체력 비율이 이 값들보다 낮아질 때마다 한 번씩 포효 (높은 값부터). 공격 목록에 Roar가 있어야 함")]
    public float[] roarHealthRatios = new float[0];

    [Tooltip("지휘하던 알파가 죽었을 때 멈춰 서는 시간 (초)")]
    public float routFreezeTime = 1.5f;

    [Tooltip("멈춘 뒤 흩어져 도망가는 시간 (초)")]
    public float routFleeTime = 5f;

    [Tooltip("도망갈 때의 이동 속도 배율")]
    public float routSpeedMultiplier = 1.5f;

    [Tooltip("기절 중 받는 피해 배율")]
    public float groggyDamageMultiplier = 1.5f;

    [Tooltip("차량이 전속력으로 들이받았을 때 기절하는 시간 (초). 0이면 기절하지 않음")]
    public float ramGroggyTime = 0f;

    [Tooltip("들이받기로 기절시키는 데 필요한 차량 속도 (m/s)")]
    public float ramGroggyMinSpeed = 9.5f;

    [Tooltip("들이받기로 다시 기절시킬 수 있을 때까지의 시간 (초)")]
    public float ramGroggyCooldown = 10f;

    [Header("Targeting Settings")]
    [Tooltip("생존 중인 차량이 있을 때 유닛보다 차량을 우선 공격할지 여부")]
    public bool prioritizeVehicle = true;

    [Tooltip("차량 우선이어도 유닛까지 거리가 (차량 거리 × 이 비율)보다 가까우면 유닛을 노림. 0이면 항상 차량 우선")]
    [Range(0f, 1f)]
    public float unitPreferDistanceRatio = 0.5f;

    [Header("Threat Response (위협 대응)")]
    [Tooltip("한 대상에게 threatWindow초 안에 받은 피해가 (최대 체력 × 이 비율) 이상이면 그 대상을 우선 노림. 0이면 위협 대응을 하지 않음")]
    [Range(0f, 1f)]
    public float threatDamageRatio = 0.2f;

    [Tooltip("받은 피해를 합산하는 시간 (초)")]
    public float threatWindow = 3f;

    [Tooltip("공격한 대상을 계속 노리는 시간 (초). 그동안 위협적인 피해를 더 받으면 연장됨")]
    public float threatDuration = 5f;

    [Header("Detection (감지)")]
    [Tooltip("대기 중 차량/플레이어 유닛을 감지하는 수평 반경")]
    public float detectionRange = 20f;

    [Tooltip("감지에 시야(장애물 없음)가 필요한지 여부. 켜면 벽 뒤의 대상은 감지하지 못함")]
    public bool detectionRequiresLineOfSight = true;

    [Tooltip("정면 기준 시야각 (도). 이 각도 밖의 대상은 감지하지 못함 (360이면 전방위)")]
    [Range(10f, 360f)]
    public float viewAngle = 140f;

    [Tooltip("이 거리 안이면 시야각과 상관없이 감지 (등 뒤로 바짝 다가온 경우). 장애물 시야 검사는 그대로 적용")]
    public float closeAwarenessRange = 6f;

    [Tooltip("감지/피격 시 이 반경 안의 대기 중인 아군에게도 어그로를 전파 (0이면 전파 안 함)")]
    public float alertAlliesRadius = 12f;

    [Header("Chase / Lose (추격·놓침)")]
    [Tooltip("타겟과의 수평 거리가 이보다 멀어지면 놓치고 스포너로 복귀")]
    public float loseTargetRange = 40f;

    [Tooltip("스포너(집)에서 이 거리 이상 끌려가면 추격을 포기하고 복귀 (0이면 제한 없음)")]
    public float leashRange = 60f;

    [Header("Idle / Guard (대기·배회)")]
    [Tooltip("대기 중 배회하는 스포너 기준 반경. 복귀 시 이 반경 안에 들어오면 대기로 전환")]
    public float guardRadius = 10f;

    [Tooltip("배회 지점을 새로 고르는 간격 (초, 최소~최대 랜덤)")]
    public Vector2 idleWanderInterval = new Vector2(3f, 7f);

    [Tooltip("대기/배회 중 이동 속도 배율")]
    [Range(0.1f, 1f)]
    public float idleSpeedMultiplier = 0.4f;

    [Header("Squad (분대)")]
    [Tooltip("분대원이 리더 뒤에서 유지하는 대형 간격")]
    public float squadSpacing = 2f;

    [Tooltip("리더와 이 거리 이상 벌어지면 분대원이 최고 속도로 따라붙음")]
    public float squadCatchUpDistance = 6f;

    [Tooltip("교전 시 측면 추격조(리더 외 분대원)가 파고드는 타겟 기준 거리")]
    public float flankDistance = 8f;

    [Tooltip("측면 추격조가 엄호조(리더)→타겟 축에서 벌어지는 각도 (도). 90이면 정확히 옆, 작을수록 엄호조 쪽")]
    [Range(20f, 160f)]
    public float flankAngle = 80f;

    [Header("Engagement (교전)")]
    [Tooltip("이 적이 사용하는 공격 목록. 사용할 수 있는 첫 번째 공격을 고름 (비어 있으면 공격하지 않고 접근만 함)")]
    public EnemyAttackData[] attacks = new EnemyAttackData[0];

    [Tooltip("공격하지 않을 때의 움직임")]
    public EnemyCombatMovement combatMovement = EnemyCombatMovement.Hold;

    [Tooltip("Advance: 대상 표면에서 이 거리까지 접근하면 멈춤")]
    public float advanceStopDistance = 3f;

    [Tooltip("Surround: 차례를 기다릴 때 대상 표면에서 유지하는 거리")]
    public float surroundDistance = 3.5f;

    [Tooltip("Hold: 타겟이 이 거리보다 가까우면 뒤로 물러나 거리를 유지 (0이면 물러나지 않음)")]
    public float keepAwayDistance = 0f;

    [Tooltip("공격 준비를 시작하려면 총구→타겟 사이에 장애물이 없어야 함 (벽 뒤에서 쏘지 않고 다가오게)")]
    public bool requireLineOfSight = true;
}
