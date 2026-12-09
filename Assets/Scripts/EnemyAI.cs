using UnityEngine;
using UnityEngine.AI; // Required for NavMeshAgent
using System.Collections; // Required for IEnumerator
using System.Collections.Generic;

public class EnemyAI : MonoBehaviour
{
    /// <summary>
    /// 적 AI 상태
    /// Idle  : 스포너 주변에서 대기/배회. 감지 반경 안에 들어온 대상을 찾음
    /// Chase : 타겟 추격 및 교전 (사거리 + 시야 확보 시 멈춰서 사격, 아니면 접근)
    /// Return: 타겟을 놓치거나 너무 멀리 끌려가면 스포너로 복귀
    /// </summary>
    public enum AIState { Idle, Chase, Return }

    [SerializeField] private EnemyData enemyData;
    [SerializeField] private WeaponData weaponData; // Add WeaponData
    [SerializeField] private Transform firePoint; // Where projectiles will spawn

    [Header("Targeting Settings")]
    [Tooltip("생존 중인 차량이 있을 때 유닛보다 차량을 우선 공격할지 여부")]
    [SerializeField] private bool prioritizeVehicle = true;

    [Tooltip("차량 우선이어도 유닛까지 거리가 (차량 거리 × 이 비율)보다 가까우면 유닛을 노림. 0이면 항상 차량 우선")]
    [Range(0f, 1f)]
    [SerializeField] private float unitPreferDistanceRatio = 0.5f;

    [Header("Detection (감지)")]
    [Tooltip("대기 중 차량/플레이어 유닛을 감지하는 수평 반경")]
    [SerializeField] private float detectionRange = 20f;

    [Tooltip("감지에 시야(장애물 없음)가 필요한지 여부. 켜면 벽 뒤의 대상은 감지하지 못함")]
    [SerializeField] private bool detectionRequiresLineOfSight = true;

    [Tooltip("정면 기준 시야각 (도). 이 각도 밖의 대상은 감지하지 못함 (360이면 전방위)")]
    [Range(10f, 360f)]
    [SerializeField] private float viewAngle = 140f;

    [Tooltip("이 거리 안이면 시야각과 상관없이 감지 (등 뒤로 바짝 다가온 경우). 장애물 시야 검사는 그대로 적용")]
    [SerializeField] private float closeAwarenessRange = 6f;

    [Tooltip("감지/피격 시 이 반경 안의 대기 중인 아군에게도 어그로를 전파 (0이면 전파 안 함)")]
    [SerializeField] private float alertAlliesRadius = 12f;

    [Header("Chase / Lose (추격·놓침)")]
    [Tooltip("타겟과의 수평 거리가 이보다 멀어지면 놓치고 스포너로 복귀")]
    [SerializeField] private float loseTargetRange = 40f;

    [Tooltip("스포너(집)에서 이 거리 이상 끌려가면 추격을 포기하고 복귀 (0이면 제한 없음)")]
    [SerializeField] private float leashRange = 60f;

    [Header("Idle / Guard (대기·배회)")]
    [Tooltip("대기 중 배회하는 스포너 기준 반경. 복귀 시 이 반경 안에 들어오면 대기로 전환")]
    [SerializeField] private float guardRadius = 10f;

    [Tooltip("배회 지점을 새로 고르는 간격 (초, 최소~최대 랜덤)")]
    [SerializeField] private Vector2 idleWanderInterval = new Vector2(3f, 7f);

    [Tooltip("대기/배회 중 이동 속도 배율")]
    [Range(0.1f, 1f)]
    [SerializeField] private float idleSpeedMultiplier = 0.4f;

    [Header("Squad (분대)")]
    [Tooltip("분대원이 리더 뒤에서 유지하는 대형 간격")]
    [SerializeField] private float squadSpacing = 2f;

    [Tooltip("리더와 이 거리 이상 벌어지면 분대원이 최고 속도로 따라붙음")]
    [SerializeField] private float squadCatchUpDistance = 6f;

    [Tooltip("교전 시 측면 추격조(리더 외 분대원)가 파고드는 타겟 기준 거리")]
    [SerializeField] private float flankDistance = 8f;

    [Tooltip("측면 추격조가 엄호조(리더)→타겟 축에서 벌어지는 각도 (도). 90이면 정확히 옆, 작을수록 엄호조 쪽")]
    [Range(20f, 160f)]
    [SerializeField] private float flankAngle = 80f;

    [Header("Engagement (교전)")]
    [Tooltip("교전 시작 거리 = 사거리 × 이 비율. 사거리 경계에서 멈춤/이동이 깜빡이지 않도록 약간 안쪽에서 멈춤")]
    [Range(0.3f, 1f)]
    [SerializeField] private float engageRangeRatio = 0.85f;

    [Tooltip("타겟이 이 거리보다 가까우면 뒤로 물러나 거리를 유지 (0이면 물러나지 않음)")]
    [SerializeField] private float keepAwayDistance = 0f;

    [Header("Performance / Combat")]
    [Tooltip("타겟 재선정 및 경로 재계산 간격 (초). 낮을수록 반응이 빠르지만 부하가 큼")]
    [SerializeField] private float repathInterval = 0.2f;

    [Tooltip("사격 가능 최대 수평 거리 (0 이하이면 거리 제한 없음)")]
    [SerializeField] private float maxFireRange = 25f;

    [Tooltip("사격 전 총구→타겟 사이에 장애물이 있으면 쏘지 않음 (벽 뒤에서 쏘지 않고 다가오게)")]
    [SerializeField] private bool requireLineOfSight = true;

    [Tooltip("시야를 가리는 레이어 (0이면 Obstacle 레이어)")]
    [SerializeField] private LayerMask lineOfSightBlockers;

    // 활성 적 목록 (어그로 전파용)
    private static readonly List<EnemyAI> s_activeEnemies = new List<EnemyAI>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_activeEnemies.Clear();
    }

    private AIState state = AIState.Idle;
    private Transform cachedTarget;
    private float nextRepathTime;
    private bool cachedLineOfSight;   // 마지막 repath 시점의 시야 판정 (사격 판정에 사용)
    private bool isHoldingPosition;   // 교전 중 정지 상태 (거리 히스테리시스용)
    private bool ignoreDetectionUntilHome; // 리쉬로 복귀 중이면 집에 도착할 때까지 근접 감지 무시
    private float nextWanderTime;
    private Vector3 fallbackHome;     // 스포너가 없을 때 사용할 집 위치 (활성화 위치)
    private float baseSpeed;
    private EnemySquad squad;

    private NavMeshAgent agent;
    private Animator animator;
    private float lastFireTime;
    private float stunTimer = 0f;
    private Coroutine pushCoroutine;

    /// <summary>
    /// 현재 AI 상태
    /// </summary>
    public AIState State => state;

    /// <summary>
    /// 소속 분대 (없으면 null)
    /// </summary>
    public EnemySquad Squad => squad;

    /// <summary>
    /// 분대에 속해 있고 리더가 아닌지 여부
    /// </summary>
    private bool IsSquadFollower
    {
        get
        {
            if (squad == null) return false;
            EnemyAI leader = squad.Leader;
            return leader != null && leader != this;
        }
    }

    /// <summary>
    /// 현재 추격 중인 타겟 (없으면 null)
    /// </summary>
    public Transform CurrentTarget => cachedTarget;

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

    /// <summary>
    /// 대기/복귀 기준 위치 (소속 스포너, 없으면 활성화된 위치)
    /// </summary>
    private Vector3 HomePosition => OwnerSpawner != null ? OwnerSpawner.transform.position : fallbackHome;

    void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        animator = GetComponentInChildren<Animator>();

        // 장애물에 가려졌을 때의 실루엣 표시 (프리팹에 직접 붙여 값을 조절할 수 있고, 없으면 기본값으로 자동 추가)
        if (GetComponent<EnemySilhouette>() == null)
        {
            gameObject.AddComponent<EnemySilhouette>();
        }

        if (lineOfSightBlockers.value == 0)
        {
            int obstacle = LayerMask.GetMask("Obstacle");
            lineOfSightBlockers = obstacle != 0 ? obstacle : (1 << 13);
        }
        if (enemyData != null && agent != null)
        {
            agent.speed = enemyData.moveSpeed;
        }
        baseSpeed = agent != null ? agent.speed : 3.5f;
        if (weaponData != null)
        {
            lastFireTime = -FireInterval; // Allow immediate firing
        }
    }

    private void OnEnable()
    {
        if (!s_activeEnemies.Contains(this)) s_activeEnemies.Add(this);

        fallbackHome = transform.position;
        // 생성 직후 모두 같은 프레임에 배회를 시작하지 않도록 분산
        nextWanderTime = Time.time + Random.Range(0.5f, Mathf.Max(0.5f, idleWanderInterval.y));
        EnterState(AIState.Idle);
    }

    private void OnDisable()
    {
        s_activeEnemies.Remove(this);
        JoinSquad(null); // 죽거나 풀로 돌아가면 분대에서 빠짐 (남은 인원 중 다음 순서가 리더)

        // 비활성화 시 코루틴은 자동으로 중단되므로 상태 플래그도 함께 정리 (풀 재사용 대비)
        pushCoroutine = null;
        cachedTarget = null; // 풀에서 재사용될 때 즉시 타겟을 다시 선정하도록
        state = AIState.Idle;
        isHoldingPosition = false;
        ignoreDetectionUntilHome = false;
        cachedLineOfSight = false;
        if (agent != null) agent.speed = baseSpeed;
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

    // ───────────── 타겟 선정 ─────────────

    /// <summary>
    /// 거리 제한 없이 가장 적절한 공격 대상을 반환합니다. (차량 우선, 유닛이 훨씬 가까우면 유닛)
    /// </summary>
    public Transform DetermineTarget()
    {
        return SelectTarget(Mathf.Infinity);
    }

    /// <summary>
    /// maxRange(수평 거리) 안에서 공격 대상을 고릅니다. 없으면 null.
    /// </summary>
    private Transform SelectTarget(float maxRange, bool requireVisible = false)
    {
        Vector3 pos = transform.position;
        float maxSqr = float.IsInfinity(maxRange) ? float.PositiveInfinity : maxRange * maxRange;

        Vehicle vehicle = Vehicle.GetClosestLivingVehicle(pos, maxRange);
        float vehicleSqr = vehicle != null ? HorizontalSqrDistance(pos, vehicle.transform.position) : float.PositiveInfinity;
        if (vehicleSqr > maxSqr || (vehicle != null && requireVisible && !CanSee(vehicle.transform, vehicleSqr)))
        {
            vehicle = null;
            vehicleSqr = float.PositiveInfinity;
        }

        // 플레이어 유닛 (차량 탑승 중이면 유닛은 비활성화되어 있으므로 제외됨)
        Transform unit = null;
        float unitSqr = float.PositiveInfinity;
        Unit activeUnit = PlayerPawnManager.ActiveUnit;
        if (activeUnit != null && activeUnit.gameObject.activeInHierarchy && !activeUnit.IsDead)
        {
            float d = HorizontalSqrDistance(pos, activeUnit.transform.position);
            if (d <= maxSqr && (!requireVisible || CanSee(activeUnit.transform, d)))
            {
                unit = activeUnit.transform;
                unitSqr = d;
            }
        }

        if (vehicle != null && unit != null)
        {
            if (prioritizeVehicle)
            {
                // 거리 비율 비교 (제곱 거리이므로 비율도 제곱)
                float ratioSqr = unitPreferDistanceRatio * unitPreferDistanceRatio;
                return unitSqr < vehicleSqr * ratioSqr ? unit : vehicle.transform;
            }
            return unitSqr <= vehicleSqr ? unit : vehicle.transform;
        }
        if (vehicle != null) return vehicle.transform;
        if (unit != null) return unit;

        // 그 밖의 플레이어 조종 대상 (Vehicle 컴포넌트가 아닌 IVehicle 등)
        Transform player = PlayerPawnManager.ActivePlayerTransform;
        if (player != null && player.gameObject.activeInHierarchy)
        {
            float d = HorizontalSqrDistance(pos, player.position);
            if (d <= maxSqr && (!requireVisible || CanSee(player, d)))
            {
                return player;
            }
        }
        return null;
    }

    /// <summary>
    /// 감지용 시야 판정: 시야각(가까우면 무시) + 장애물 가림 검사
    /// </summary>
    private bool CanSee(Transform target, float horizontalSqrDistance)
    {
        bool close = closeAwarenessRange > 0f && horizontalSqrDistance <= closeAwarenessRange * closeAwarenessRange;
        if (!close && viewAngle < 360f)
        {
            Vector3 dir = target.position - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f && Vector3.Angle(transform.forward, dir) > viewAngle * 0.5f)
            {
                return false;
            }
        }

        return !detectionRequiresLineOfSight || HasLineOfSight(target, true);
    }

    private static float HorizontalSqrDistance(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }

    private static bool IsTargetValid(Transform target)
    {
        if (target == null || !target.gameObject.activeInHierarchy) return false;
        if (target.TryGetComponent(out Vehicle v) && v.IsDead) return false;
        if (target.TryGetComponent(out Unit u) && u.IsDead) return false;
        return true;
    }

    // ───────────── 어그로 (피격/전파) ─────────────

    /// <summary>
    /// 피격 시 호출됩니다. 대기/복귀 중이면 즉시 가장 적절한 대상으로 추격을 시작하고 주변 아군에게 전파합니다.
    /// </summary>
    public void NotifyDamaged()
    {
        if (isDormant || !isActiveAndEnabled) return;
        if (state == AIState.Chase && IsTargetValid(cachedTarget)) return;

        // 공격자를 알 수 없으므로 거리 제한 없이 가장 적절한 대상을 노림
        Transform target = SelectTarget(Mathf.Infinity);
        if (target != null)
        {
            Aggro(target, true);
        }
    }

    /// <summary>
    /// 지정한 타겟으로 추격을 시작합니다. propagate가 true면 주변 대기 중인 아군에게도 전파합니다.
    /// </summary>
    public void Aggro(Transform target, bool propagate)
    {
        if (target == null || isDormant) return;

        cachedTarget = target;
        ignoreDetectionUntilHome = false;
        EnterState(AIState.Chase);

        if (propagate)
        {
            // 분대원은 거리와 상관없이 함께 교전
            if (squad != null)
            {
                IReadOnlyList<EnemyAI> members = squad.Members;
                for (int i = 0; i < members.Count; i++)
                {
                    EnemyAI m = members[i];
                    if (m != null && m != this && !m.isDormant && m.state != AIState.Chase)
                    {
                        m.Aggro(target, false);
                    }
                }
            }

            if (alertAlliesRadius > 0f)
            {
                AlertAllies(target);
            }
        }
    }

    /// <summary>
    /// 분대에 합류합니다 (null이면 탈퇴). 스포너가 활성화 직전에 호출합니다.
    /// </summary>
    public void JoinSquad(EnemySquad newSquad)
    {
        if (squad == newSquad) return;
        squad?.Remove(this);
        squad = newSquad;
        squad?.Add(this);
    }

    private void AlertAllies(Transform target)
    {
        Vector3 pos = transform.position;
        float radiusSqr = alertAlliesRadius * alertAlliesRadius;
        for (int i = s_activeEnemies.Count - 1; i >= 0; i--)
        {
            EnemyAI ally = s_activeEnemies[i];
            if (ally == null) { s_activeEnemies.RemoveAt(i); continue; }
            if (ally == this || ally.isDormant || ally.state == AIState.Chase) continue;
            if (HorizontalSqrDistance(pos, ally.transform.position) > radiusSqr) continue;

            ally.Aggro(target, false); // 연쇄 전파는 하지 않음
        }
    }

    // ───────────── 상태 전환 ─────────────

    private void EnterState(AIState newState)
    {
        state = newState;
        isHoldingPosition = false;
        nextRepathTime = 0f; // 다음 프레임에 바로 갱신

        if (agent != null)
        {
            agent.speed = newState == AIState.Idle ? baseSpeed * idleSpeedMultiplier : baseSpeed;
        }

        if (newState != AIState.Chase)
        {
            cachedTarget = null;
            cachedLineOfSight = false;
        }

        if (newState == AIState.Idle)
        {
            nextWanderTime = Mathf.Min(nextWanderTime, Time.time + Random.Range(idleWanderInterval.x, idleWanderInterval.y));
            ignoreDetectionUntilHome = false;
        }
        else if (newState == AIState.Return)
        {
            if (AgentReady()) agent.SetDestination(HomePosition);
        }
    }

    private bool AgentReady()
    {
        return agent != null && agent.isActiveAndEnabled && agent.isOnNavMesh;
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
            // 추격 중 잠들었다면 깨어날 때 스포너로 돌아가도록
            state = state == AIState.Idle ? AIState.Idle : AIState.Return;
            isHoldingPosition = false;
        }
        else
        {
            RestoreAgentMovement();
            EnterState(state); // 속도/경로를 현재 상태에 맞게 복구 (복귀 경로 재설정 포함)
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

        if (!AgentReady()) return;

        // 풀 재사용 등으로 정지 상태가 남아 있으면 복구 (경직/밀려나기 중이 아닐 때만 여기 도달)
        if (agent.isStopped && pushCoroutine == null)
        {
            agent.isStopped = false;
        }

        // 상태 판단과 경로 재계산은 repathInterval마다만 수행 (적 수 × 매 프레임 SetDestination 부하 감소)
        bool tick = Time.time >= nextRepathTime;
        if (tick) nextRepathTime = Time.time + repathInterval;

        switch (state)
        {
            case AIState.Idle:
                if (tick) TickIdle();
                break;
            case AIState.Return:
                if (tick) TickReturn();
                break;
            case AIState.Chase:
                // 타겟이 사라지면 다음 틱을 기다리지 않고 즉시 재판단
                if (tick || cachedTarget == null || !cachedTarget.gameObject.activeInHierarchy) TickChase();
                if (state == AIState.Chase) UpdateCombat();
                break;
        }
    }

    // ───────────── 상태별 처리 ─────────────

    private void TickIdle()
    {
        if (TryDetect()) return;

        // 분대원: 리더를 대형으로 따라다님 (리더만 배회)
        if (IsSquadFollower)
        {
            FollowLeader(squad.Leader);
            return;
        }

        // 배회: 일정 간격으로 스포너 주변 랜덤 지점으로 천천히 이동
        if (Time.time >= nextWanderTime)
        {
            nextWanderTime = Time.time + Random.Range(idleWanderInterval.x, idleWanderInterval.y);
            if (TryGetWanderPoint(out Vector3 point))
            {
                agent.SetDestination(point);
            }
        }
    }

    private void TickReturn()
    {
        if (!ignoreDetectionUntilHome && TryDetect()) return;

        // 분대원은 리더가 교전 중이 아니면 리더에게 합류 (리더와 함께 복귀/배회)
        if (IsSquadFollower && squad.Leader.state != AIState.Chase)
        {
            EnterState(AIState.Idle);
            return;
        }

        Vector3 home = HomePosition;
        bool arrived = HorizontalSqrDistance(transform.position, home) <= guardRadius * guardRadius;
        // 경로 끝에 도달했거나(스포너 콜라이더 때문에 부분 경로) 경로가 없으면 그 자리에서 대기로 전환
        bool pathDone = !agent.pathPending && (!agent.hasPath || agent.pathStatus == NavMeshPathStatus.PathInvalid);

        if (arrived || pathDone)
        {
            agent.ResetPath();
            EnterState(AIState.Idle);
        }
    }

    private void TickChase()
    {
        // 리쉬: 집에서 너무 멀어지면 추격 포기
        if (leashRange > 0f && HorizontalSqrDistance(transform.position, HomePosition) > leashRange * leashRange)
        {
            ignoreDetectionUntilHome = true; // 집에 도착(Idle)할 때까지 근접 감지 무시 (추격↔복귀 반복 방지). 피격 시에는 다시 추격
            EnterState(AIState.Return);
            return;
        }

        // 놓침 범위 안에서 타겟 재선정 (차량↔유닛 전환 포함)
        float loseRange = loseTargetRange > 0f ? loseTargetRange : Mathf.Infinity;
        Transform target = SelectTarget(loseRange);
        if (target == null)
        {
            EnterState(AIState.Return);
            return;
        }
        cachedTarget = target;

        float distSqr = HorizontalSqrDistance(transform.position, target.position);
        bool hasFireRange = maxFireRange > 0f;
        float engageRange = hasFireRange ? maxFireRange * (isHoldingPosition ? 1f : engageRangeRatio) : Mathf.Infinity;
        bool inEngageRange = !hasFireRange || distSqr <= engageRange * engageRange;
        bool inFireRange = !hasFireRange || distSqr <= maxFireRange * maxFireRange;

        // 시야 검사는 사거리 안일 때만 (레이캐스트 부하 감소)
        cachedLineOfSight = inFireRange && HasLineOfSight(target);

        // 분대 교전: 리더는 엄호조(아래 일반 교전 = 멈춰서 사격), 나머지는 측면 추격조(멈추지 않고 양옆으로 파고들며 사격)
        if (IsSquadFollower)
        {
            isHoldingPosition = false;
            MoveToFlank(target);
            return;
        }

        if (inEngageRange && cachedLineOfSight)
        {
            // 교전: 멈춰서 사격. 너무 가까우면 뒤로 물러나 거리 유지
            isHoldingPosition = true;
            if (keepAwayDistance > 0f && distSqr < keepAwayDistance * keepAwayDistance)
            {
                Vector3 away = transform.position - target.position;
                away.y = 0f;
                if (away.sqrMagnitude < 0.001f) away = -transform.forward;
                float dist = Mathf.Sqrt(distSqr);
                Vector3 desired = transform.position + away.normalized * (keepAwayDistance - dist + 1f);
                if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 2f, agent.areaMask))
                {
                    agent.SetDestination(hit.position);
                }
            }
            else if (agent.hasPath)
            {
                agent.ResetPath();
            }
        }
        else
        {
            // 사거리 밖이거나 시야가 막혀 있으면 접근
            isHoldingPosition = false;
            agent.SetDestination(target.position);
        }
    }

    /// <summary>
    /// 추격 중 매 프레임: 타겟을 바라보고, 사거리 + 시야가 확보되면 사격합니다.
    /// </summary>
    private void UpdateCombat()
    {
        Transform target = cachedTarget;
        if (target == null) return;

        // Aim at the target (수평 회전 유지)
        Vector3 targetDirection = target.position - transform.position;
        targetDirection.y = 0f;
        if (targetDirection.sqrMagnitude > 0.001f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(targetDirection.normalized);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, Time.deltaTime * 5f); // Smooth rotation
        }

        // Fire if target is in range, visible and cooldown is ready
        bool inFireRange = maxFireRange <= 0f || targetDirection.sqrMagnitude <= maxFireRange * maxFireRange;
        if (inFireRange && cachedLineOfSight && weaponData != null && firePoint != null && Time.time >= lastFireTime + FireInterval)
        {
            FireProjectile();
            lastFireTime = Time.time;
        }
    }

    /// <summary>
    /// 감지 반경 안에서 대상을 찾으면 추격을 시작합니다.
    /// </summary>
    private bool TryDetect()
    {
        if (detectionRange <= 0f) return false;

        Transform target = SelectTarget(detectionRange, true);
        if (target == null) return false;

        Aggro(target, true);
        return true;
    }

    /// <summary>
    /// 측면 추격조: 엄호조(리더)→타겟 축을 기준으로 좌/우로 벌어진 지점을 향해 이동합니다.
    /// 사격은 UpdateCombat에서 이동 중에도 사거리 + 시야가 확보되면 계속합니다.
    /// </summary>
    private void MoveToFlank(Transform target)
    {
        EnemyAI leader = squad.Leader;
        Vector3 targetPos = target.position;

        // 기준 축: 타겟 → 엄호조 방향 (엄호조가 없으면 타겟 → 자신)
        Vector3 axis = (leader != null ? leader.transform.position : transform.position) - targetPos;
        axis.y = 0f;
        if (axis.sqrMagnitude < 0.01f) axis = transform.position - targetPos;
        axis.y = 0f;
        if (axis.sqrMagnitude < 0.01f) axis = -target.forward;
        axis.Normalize();

        // 분대원 순서로 좌/우 결정 (0번 왼쪽, 1번 오른쪽, 이후 반복)
        int followerIndex = Mathf.Max(0, squad.IndexOf(this) - 1);
        float side = (followerIndex % 2 == 0) ? -1f : 1f;
        Vector3 flankDir = Quaternion.AngleAxis(flankAngle * side, Vector3.up) * axis;
        Vector3 desired = targetPos + flankDir * flankDistance;

        if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 3f, agent.areaMask))
        {
            agent.SetDestination(hit.position);
        }
        else
        {
            // 측면 지점이 막혀 있으면 타겟으로 직접 접근
            agent.SetDestination(targetPos);
        }
    }

    private void FollowLeader(EnemyAI leader)
    {
        int followerIndex = squad.IndexOf(this) - 1;
        Transform lt = leader.transform;
        Vector3 slot = lt.position + lt.rotation * EnemySquad.GetFormationOffset(followerIndex, squadSpacing);

        float distSqr = HorizontalSqrDistance(transform.position, slot);
        // 멀리 떨어지면 최고 속도로 따라붙고, 대형 근처에서는 리더보다 살짝 빠르게
        agent.speed = distSqr > squadCatchUpDistance * squadCatchUpDistance
            ? baseSpeed
            : Mathf.Min(baseSpeed, baseSpeed * idleSpeedMultiplier * 1.25f);

        if (distSqr > 1f)
        {
            if (NavMesh.SamplePosition(slot, out NavMeshHit hit, 2f, agent.areaMask))
            {
                agent.SetDestination(hit.position);
            }
        }
        else if (agent.hasPath && distSqr < 0.25f)
        {
            agent.ResetPath();
        }
    }

    private bool TryGetWanderPoint(out Vector3 point)
    {
        Vector3 home = HomePosition;
        for (int i = 0; i < 3; i++)
        {
            Vector2 offset = Random.insideUnitCircle * guardRadius;
            Vector3 candidate = home + new Vector3(offset.x, 0f, offset.y);
            if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2f, agent.areaMask))
            {
                point = hit.position;
                return true;
            }
        }
        point = default;
        return false;
    }

    /// <summary>
    /// 총구(또는 몸통 높이)에서 타겟까지 장애물에 가려지지 않았는지 검사
    /// </summary>
    private bool HasLineOfSight(Transform target, bool force = false)
    {
        if (!requireLineOfSight && !force) return true;

        Vector3 origin = firePoint != null ? firePoint.position : transform.position + Vector3.up;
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
        if (detectionRange > 0f)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(transform.position, detectionRange);
        }
        if (maxFireRange > 0f)
        {
            Gizmos.color = Color.red;
            Gizmos.DrawWireSphere(transform.position, maxFireRange);
        }

        Vector3 home = Application.isPlaying ? HomePosition : transform.position;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(home, guardRadius);
        if (leashRange > 0f)
        {
            Gizmos.color = new Color(1f, 0.5f, 0f);
            Gizmos.DrawWireSphere(home, leashRange);
        }
    }
#endif
}
