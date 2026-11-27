using UnityEngine;
using UnityEngine.AI; // Required for NavMeshAgent
using System.Collections; // Required for IEnumerator

public class EnemyAI : MonoBehaviour
{
    [SerializeField] private EnemyData enemyData;
    [SerializeField] private WeaponData weaponData; // Add WeaponData
    [SerializeField] private Transform firePoint; // Where projectiles will spawn

    [Header("Targeting Settings")]
    [Tooltip("생존 중인 차량이 있을 때 플레이어보다 차량을 우선 공격할지 여부")]
    [SerializeField] private bool prioritizeVehicle = true;

    [Tooltip("차량을 우선 공격할 최대 탐지 거리 (0 이하이면 맵 전역의 차량 대상)")]
    [SerializeField] private float vehicleDetectionRange = 0f;

    [Header("Performance / Combat")]
    [Tooltip("타겟 재선정 및 경로 재계산 간격 (초). 낮을수록 반응이 빠르지만 부하가 큼")]
    [SerializeField] private float repathInterval = 0.2f;

    [Tooltip("사격 가능 최대 수평 거리 (0 이하이면 거리 제한 없음)")]
    [SerializeField] private float maxFireRange = 25f;

    [Tooltip("사격 전 총구→타겟 사이에 장애물이 있으면 쏘지 않음 (벽 뒤에서 쏘지 않고 다가오게)")]
    [SerializeField] private bool requireLineOfSight = true;

    [Tooltip("시야를 가리는 레이어 (0이면 Obstacle 레이어)")]
    [SerializeField] private LayerMask lineOfSightBlockers;

    private Transform cachedTarget;
    private float nextRepathTime;

    private NavMeshAgent agent;
    private Animator animator;
    private float lastFireTime;
    private float stunTimer = 0f;
    private Coroutine pushCoroutine;

    /// <summary>
    /// 현재 경직 상태인지 여부
    /// </summary>
    public bool IsStunned => stunTimer > 0f;

    /// <summary>
    /// 현재 밀려나는 중인지 여부
    /// </summary>
    public bool IsBeingPushed => pushCoroutine != null;

    /// <summary>
    /// 경직/넉백을 받을 수 있는지 여부 (false = 슈퍼아머)
    /// </summary>
    public bool CanBeStunned => enemyData == null || enemyData.canBeStunned;

    /// <summary>
    /// 발사 간격(초). WeaponData.fireRate는 다른 무기와 동일하게 "초당 발사 수"로 해석합니다.
    /// </summary>
    private float FireInterval => (weaponData != null && weaponData.fireRate > 0f) ? 1f / weaponData.fireRate : float.MaxValue;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        animator = GetComponentInChildren<Animator>();

        if (lineOfSightBlockers.value == 0)
        {
            int obstacle = LayerMask.GetMask("Obstacle");
            lineOfSightBlockers = obstacle != 0 ? obstacle : (1 << 13);
        }
        if (enemyData != null)
        {
            agent.speed = enemyData.moveSpeed;
        }
        if (weaponData != null)
        {
            lastFireTime = -FireInterval; // Allow immediate firing
        }
    }

    private void OnDisable()
    {
        // 비활성화 시 코루틴은 자동으로 중단되므로 상태 플래그도 함께 정리 (풀 재사용 대비)
        pushCoroutine = null;
        cachedTarget = null; // 풀에서 재사용될 때 즉시 타겟을 다시 선정하도록
        if (stunTimer > 0f)
        {
            ResetStun();
        }

        // 휴면 상태로 비활성화(사망/풀 반환)되면 컴포넌트를 되살려 둠 (재사용 시 에이전트가 꺼진 채 남지 않도록)
        if (isDormant)
        {
            isDormant = false;
            if (agent != null) agent.enabled = true;
            if (animator != null) animator.enabled = true;
        }
        OwnerSpawner = null;
        activationRange = 0f;
    }

    /// <summary>
    /// 대상에게 피격 경직(Hit Stun)을 부여합니다.
    /// </summary>
    public void ApplyStun(float duration)
    {
        if (enemyData != null)
        {
            if (!enemyData.canBeStunned) return; // 슈퍼아머 상태
            duration *= enemyData.stunResistance;
        }

        if (duration <= 0f) return;

        // 경직 시작 시 에이전트 정지 및 애니메이션 일시정지
        if (stunTimer <= 0f)
        {
            if (agent != null && agent.isOnNavMesh && agent.isActiveAndEnabled)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            if (animator != null)
            {
                animator.speed = 0f;
            }
        }

        // 경직 지속시간 갱신 (남은 시간과 새 경직 시간 중 더 큰 값으로 유지)
        stunTimer = Mathf.Max(stunTimer, duration);

        // 경직 종료 즉시 기습 사격 방지를 위한 쿨타임 미세 지연 (최소 0.2초 여유)
        if (weaponData != null && Time.time >= lastFireTime + FireInterval)
        {
            lastFireTime = Time.time - FireInterval + 0.2f;
        }
    }

    /// <summary>
    /// 대상에게 진행 방향으로 넉백을 적용합니다.
    /// </summary>
    public void ApplyKnockback(Vector3 direction, float distance)
    {
        if (enemyData != null && !enemyData.canBeStunned) return; // 슈퍼아머 상태 시 무시

        if (agent != null && agent.isOnNavMesh && agent.isActiveAndEnabled && distance > 0f)
        {
            Vector3 pushOffset = direction.normalized * distance;
            agent.Move(pushOffset);
        }
    }

    /// <summary>
    /// 지정한 시간 동안 부드럽게 밀어냅니다. (플레이어 회피 밀치기 등)
    /// 코루틴을 적 자신에서 실행하므로, 밀친 쪽이 도중에 비활성화되어도 적이 멈춘 채로 남지 않습니다.
    /// </summary>
    public void ApplySmoothPush(Vector3 pushVector, float duration)
    {
        if (agent == null || !agent.isActiveAndEnabled || !agent.isOnNavMesh) return;

        if (pushCoroutine != null)
        {
            StopCoroutine(pushCoroutine);
        }
        pushCoroutine = StartCoroutine(SmoothPushRoutine(pushVector, duration));
    }

    private IEnumerator SmoothPushRoutine(Vector3 pushVector, float duration)
    {
        Vector3 startPosition = transform.position;
        Vector3 targetPosition = startPosition + pushVector;
        float elapsedTime = 0f;
        agent.isStopped = true;

        while (elapsedTime < duration)
        {
            if (!agent.isActiveAndEnabled || !agent.isOnNavMesh) break;
            Vector3 currentTargetPosition = Vector3.Lerp(startPosition, targetPosition, elapsedTime / duration);
            agent.Move(currentTargetPosition - transform.position);
            elapsedTime += Time.deltaTime;
            yield return null;
        }

        pushCoroutine = null;
        RestoreAgentMovement();
    }

    /// <summary>
    /// 경직과 밀려나기가 모두 끝났을 때만 이동을 재개합니다.
    /// </summary>
    private void RestoreAgentMovement()
    {
        if (stunTimer > 0f || pushCoroutine != null) return;

        if (agent != null && agent.isOnNavMesh && agent.isActiveAndEnabled)
        {
            agent.isStopped = false;
        }
    }

    private void ResetStun()
    {
        stunTimer = 0f;

        if (animator != null)
        {
            animator.speed = 1f;
        }

        RestoreAgentMovement();
    }

    /// <summary>
    /// 적의 현재 공격 대상을 결정합니다. (차량 우선 순위 적용)
    /// </summary>
    public Transform DetermineTarget()
    {
        if (prioritizeVehicle)
        {
            float maxRange = vehicleDetectionRange > 0f ? vehicleDetectionRange : Mathf.Infinity;
            Vehicle closestVehicle = Vehicle.GetClosestLivingVehicle(transform.position, maxRange);
            if (closestVehicle != null)
            {
                return closestVehicle.transform;
            }
        }

        // 차량이 없거나 파괴되었거나 범위 밖인 경우 플레이어를 타겟팅
        return PlayerPawnManager.ActivePlayerTransform;
    }

    // ───────────── 휴면 (플레이어 활성 반경 밖에서는 활동 정지) ─────────────

    /// <summary>
    /// 이 적을 생성한 스포너 (스포너별 유지 수 계산용). 풀 재사용 시 새 스포너로 갱신됩니다.
    /// </summary>
    public EnemySpawner OwnerSpawner { get; private set; }

    /// <summary>
    /// 현재 휴면 상태인지 (이동/조준/사격/애니메이션 정지)
    /// </summary>
    public bool IsDormant => isDormant;

    private float activationRange;      // 0 이하면 항상 활동
    private bool isDormant;
    private float nextDormancyCheckTime;
    private const float DormancyCheckInterval = 0.5f;
    private const float DormancyHysteresis = 10f; // 경계에서 깜빡이지 않도록 잠들 때는 이만큼 더 멀어져야 함

    /// <summary>
    /// 스포너가 적을 활성화하기 직전에 호출합니다.
    /// </summary>
    public void AssignSpawner(EnemySpawner owner, float range)
    {
        OwnerSpawner = owner;
        activationRange = range;
        nextDormancyCheckTime = 0f; // 활성화 직후 첫 프레임에 바로 판정
    }

    /// <summary>
    /// 플레이어와의 거리로 휴면 여부를 갱신합니다. 휴면 중이면 true.
    /// </summary>
    private bool UpdateDormancy()
    {
        if (activationRange <= 0f)
        {
            if (isDormant) SetDormant(false);
            return false;
        }

        if (Time.time < nextDormancyCheckTime) return isDormant;
        nextDormancyCheckTime = Time.time + DormancyCheckInterval;

        Transform player = PlayerPawnManager.ActivePlayerTransform;
        bool shouldSleep;
        if (player == null)
        {
            shouldSleep = true;
        }
        else
        {
            Vector3 delta = player.position - transform.position;
            delta.y = 0f;
            float range = isDormant ? activationRange : activationRange + DormancyHysteresis;
            shouldSleep = delta.sqrMagnitude > range * range;
        }

        if (shouldSleep != isDormant) SetDormant(shouldSleep);
        return isDormant;
    }

    private void SetDormant(bool dormant)
    {
        isDormant = dormant;

        if (agent != null)
        {
            if (dormant)
            {
                if (agent.isActiveAndEnabled && agent.isOnNavMesh)
                {
                    agent.velocity = Vector3.zero;
                    agent.ResetPath();
                }
                agent.enabled = false; // 회피/경로 계산 비용 제거
            }
            else
            {
                agent.enabled = true;
            }
        }

        if (animator != null)
        {
            animator.enabled = !dormant;
        }

        if (dormant)
        {
            if (pushCoroutine != null)
            {
                StopCoroutine(pushCoroutine);
                pushCoroutine = null;
            }
            cachedTarget = null;
        }
        else
        {
            nextRepathTime = 0f; // 깨어나면 바로 타겟/경로 갱신
            RestoreAgentMovement();
        }
    }

    void Update()
    {
        // 0. 휴면: 플레이어가 멀리 있으면 아무것도 하지 않음
        if (UpdateDormancy()) return;

        // 1. 피격 경직 처리: 경직 중에는 이동, 조준, 사격 중단
        if (stunTimer > 0f)
        {
            stunTimer -= Time.deltaTime;
            if (stunTimer <= 0f)
            {
                ResetStun();
            }
            return;
        }

        // 타겟 선정 및 경로 재계산은 repathInterval마다만 수행 (적 수 × 매 프레임 SetDestination 부하 감소)
        bool shouldRepath = false;
        if (Time.time >= nextRepathTime || cachedTarget == null || !cachedTarget.gameObject.activeInHierarchy)
        {
            cachedTarget = DetermineTarget();
            nextRepathTime = Time.time + repathInterval;
            shouldRepath = true;
        }
        Transform target = cachedTarget;

        // Add checks here to ensure the agent is active, enabled, and on NavMesh
        if (target != null && agent != null && agent.isOnNavMesh && agent.isActiveAndEnabled)
        {
            // 풀 재사용 등으로 정지 상태가 남아 있으면 복구 (경직/밀려나기 중이 아닐 때만 여기 도달)
            if (agent.isStopped && pushCoroutine == null)
            {
                agent.isStopped = false;
            }

            if (shouldRepath)
            {
                agent.SetDestination(target.position);
            }

            // Aim at the target (수평 회전 유지)
            Vector3 targetDirection = target.position - transform.position;
            targetDirection.y = 0f;
            if (targetDirection.sqrMagnitude > 0.001f)
            {
                Quaternion targetRotation = Quaternion.LookRotation(targetDirection.normalized);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, Time.deltaTime * 5f); // Smooth rotation
            }

            // Fire if target is in range and cooldown is ready
            bool inFireRange = maxFireRange <= 0f || targetDirection.sqrMagnitude <= maxFireRange * maxFireRange;
            if (inFireRange && weaponData != null && firePoint != null && Time.time >= lastFireTime + FireInterval)
            {
                if (HasLineOfSight(target))
                {
                    FireProjectile();
                    lastFireTime = Time.time;
                }
                else
                {
                    // 가려져 있으면 0.25초 뒤 다시 검사 (매 프레임 레이캐스트 방지)
                    lastFireTime = Time.time - FireInterval + 0.25f;
                }
            }
        }
    }

    /// <summary>
    /// 총구에서 타겟까지 장애물에 가려지지 않았는지 검사 (사격 가능한 순간에만 호출되므로 부하 적음)
    /// </summary>
    private bool HasLineOfSight(Transform target)
    {
        if (!requireLineOfSight) return true;

        Vector3 origin = firePoint.position;
        // 타겟 피벗(발밑)이 아닌 몸통 높이를 향해 검사 — 총구와 같은 높이로 맞춤
        Vector3 targetPoint = target.position;
        targetPoint.y = origin.y;

        Vector3 delta = targetPoint - origin;
        float distance = delta.magnitude;
        if (distance < 0.01f) return true;

        return !Physics.Raycast(origin, delta / distance, distance, lineOfSightBlockers, QueryTriggerInteraction.Ignore);
    }

    private void FireProjectile()
    {
        if (weaponData.projectileData == null || weaponData.projectileData.projectilePrefab == null)
        {
            Debug.LogWarning("Enemy WeaponData or ProjectileData is missing a prefab!");
            return;
        }

        // 풀에서 발사체를 가져와 재사용 (매 발사마다 Instantiate 시 비활성 오브젝트가 무한히 누적됨)
        GameObject projectileGO = ProjectilePool.Get(weaponData.projectileData.projectilePrefab, firePoint.position, firePoint.rotation);
        if (projectileGO == null) return;

        Projectile projectile = projectileGO.GetComponent<Projectile>();
        if (projectile != null)
        {
            projectile.Init(weaponData.projectileData, firePoint.forward, gameObject.layer, weaponData.projectileData.damage, null, transform.root); // Pass projectileData, forward direction, enemy's layer, damage, and shooter root
        }

        projectileGO.SetActive(true);
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        if (prioritizeVehicle && vehicleDetectionRange > 0f)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(transform.position, vehicleDetectionRange);
        }
    }
#endif
}