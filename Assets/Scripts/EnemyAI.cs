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
    /// Rout  : 지휘하던 알파가 죽어 잠시 멈췄다가 흩어져 도망감. 그동안 공격하거나 어그로가 끌리지 않음
    /// </summary>
    public enum AIState { Idle, Chase, Return, Rout }

    /// <summary>
    /// 교전(Chase) 중 공격 단계
    /// Windup  : 멈춰서 예고. 끝나기 직전에 조준 방향을 고정. 경직되면 취소
    /// Active  : 연사 또는 휘두르기. 경직되면 남은 연사 취소
    /// Recovery: 공격(또는 취소) 후 이동/공격 불가
    /// </summary>
    public enum AttackPhase { None, Windup, Active, Recovery }

    [SerializeField] private EnemyData enemyData;
    [SerializeField] private Transform firePoint; // Where projectiles will spawn

    [Header("Performance")]
    [Tooltip("타겟 재선정 및 경로 재계산 간격 (초). 낮을수록 반응이 빠르지만 부하가 큼")]
    [SerializeField] private float repathInterval = 0.2f;

    [Tooltip("시야를 가리는 레이어 (0이면 Obstacle 레이어)")]
    [SerializeField] private LayerMask lineOfSightBlockers;

    // 활성 적 목록 (어그로 전파용)
    private static readonly List<EnemyAI> s_activeEnemies = new List<EnemyAI>();
    public static IReadOnlyList<EnemyAI> ActiveEnemies => s_activeEnemies;
    private static readonly List<EnemyAI> s_alphas = new List<EnemyAI>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_activeEnemies.Clear();
        s_alphas.Clear();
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
    private EnemyAI commander;        // 지휘 중인 알파 (없으면 null)
    private int roarsDone;
    private Vector3 routDirection;
    private float routFleeStartTime;
    private float routEndTime;

    private NavMeshAgent agent;
    private Animator animator;
    private AttackPhase attackPhase = AttackPhase.None;
    private float attackPhaseTimer;   // 현재 단계의 남은 시간
    private float windupDuration;
    private float nextAttackTime;     // 모든 공격에 공통 (추격 시작 직후의 분산용)
    private float[] attackReadyTimes; // 공격별 재사용 시각
    private int attackIndex;          // 현재(마지막) 공격
    private bool isAimLocked;
    private Vector3 lockedAimDirection;
    private int burstShotsLeft;
    private float lungeRemaining;     // 휘두르며 더 전진할 거리
    private bool unitWasInSwing;      // 조준 고정 후 플레이어가 휘두르기 범위 안에 있었는지 (저스트 회피 판정용)
    private float nextSlotCheckTime;
    private Transform targetColliderOwner;
    private Collider targetCollider;  // 타겟 표면까지의 거리 계산용
    private EnemyAttackTelegraph[] telegraphs; // 공격별 예고. 처음 쓸 때 생성
    private EnemyAttackTelegraph telegraph;    // 현재 공격의 예고
    private EnemyCharge charge;                // 돌진 공격이 있을 때만 생성
    private bool isRepeatCharge;               // 연속 돌진의 두 번째인지
    private EnemyHealth health;
    private bool isGroggy;
    private float nextRamGroggyTime;
    private EnemyGroggyIndicator groggyIndicator;
    private const float LungeDuration = 0.12f;
    private static readonly Color RoarColor = new Color(0.62f, 0.25f, 0.9f, 0.9f);
    private float stunTimer = 0f;

    // 위협 대응: 최근 받은 피해 기록과 현재 노리는 공격자
    private struct DamageRecord { public Transform attacker; public float damage; public float time; }
    private readonly List<DamageRecord> recentDamage = new List<DamageRecord>();
    private Transform threat;
    private float threatEndTime;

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
    /// 이 적을 지휘 중인 알파 (없으면 null)
    /// </summary>
    public EnemyAI Commander => commander;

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
    /// 기절 상태인지 여부 (벽 충돌, 차량 들이받기). 슈퍼아머인 적도 걸리며 받는 피해가 늘어남
    /// </summary>
    public bool IsGroggy => isGroggy;

    public float DamageTakenMultiplier => isGroggy ? enemyData.groggyDamageMultiplier : 1f;

    private EnemyAttackData CurrentAttack => enemyData.attacks[attackIndex];

    /// <summary>
    /// 현재 밀려나는 중인지 여부
    /// </summary>
    public bool IsBeingPushed => pushCoroutine != null;

    /// <summary>
    /// 경직/넉백을 받을 수 있는지 여부 (false = 슈퍼아머)
    /// </summary>
    public bool CanBeStunned => enemyData == null || enemyData.canBeStunned;

    /// <summary>
    /// 현재 공격 단계
    /// </summary>
    public AttackPhase CurrentAttackPhase => attackPhase;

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
        if (enemyData == null)
        {
            Debug.LogWarning($"EnemyAI: '{name}'에 EnemyData가 없어 기본값을 사용합니다.", this);
            enemyData = ScriptableObject.CreateInstance<EnemyData>();
        }
        if (agent != null) agent.speed = enemyData.moveSpeed;
        baseSpeed = agent != null ? agent.speed : 3.5f;

        health = GetComponent<EnemyHealth>();
        attackReadyTimes = new float[enemyData.attacks.Length];
        telegraphs = new EnemyAttackTelegraph[enemyData.attacks.Length];
        foreach (EnemyAttackData attack in enemyData.attacks)
        {
            if (attack != null && attack.IsCharge && charge == null) charge = new EnemyCharge(this, agent, lineOfSightBlockers);
        }
    }

    private void OnEnable()
    {
        if (!s_activeEnemies.Contains(this)) s_activeEnemies.Add(this);
        if (enemyData.isAlpha && !s_alphas.Contains(this)) s_alphas.Add(this);
        roarsDone = 0;

        fallbackHome = transform.position;
        System.Array.Clear(attackReadyTimes, 0, attackReadyTimes.Length);
        nextRamGroggyTime = 0f;
        // 생성 직후 모두 같은 프레임에 배회를 시작하지 않도록 분산
        nextWanderTime = Time.time + Random.Range(0.5f, Mathf.Max(0.5f, enemyData.idleWanderInterval.y));
        EnterState(AIState.Idle);
    }

    private void OnDisable()
    {
        s_activeEnemies.Remove(this);
        s_alphas.Remove(this);
        commander = null;
        CancelAttack();
        JoinSquad(null); // 죽거나 풀로 돌아가면 분대에서 빠짐 (남은 인원 중 다음 순서가 리더)

        // 비활성화 시 코루틴은 자동으로 중단되므로 상태 플래그도 함께 정리 (풀 재사용 대비)
        pushCoroutine = null;
        cachedTarget = null; // 풀에서 재사용될 때 즉시 타겟을 다시 선정하도록
        state = AIState.Idle;
        isHoldingPosition = false;
        ignoreDetectionUntilHome = false;
        cachedLineOfSight = false;
        ClearThreat();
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

        StartStun(duration);
        InterruptAttack();
    }

    /// <summary>
    /// 기절시킵니다. 경직 면역과 상관없이 걸리고, 공격은 회복 단계 없이 취소됩니다.
    /// </summary>
    private void StartGroggy(float duration)
    {
        if (duration <= 0f) return;

        if (attackPhase == AttackPhase.Windup) StartCooldown(); // 준비만 하다 끊긴 공격도 바로 다시 쓰지 못하게
        CancelAttack();
        StartStun(duration);

        isGroggy = true;
        if (groggyIndicator == null)
        {
            Vector3 size = transform.lossyScale;
            groggyIndicator = EnemyGroggyIndicator.Create(transform, size.y * 0.5f + 0.8f, Mathf.Max(size.x, size.z) * 0.4f);
        }
        groggyIndicator.gameObject.SetActive(true);
    }

    /// <summary>
    /// 차량이 들이받았을 때 호출됩니다. 충분히 빠르면 기절합니다.
    /// </summary>
    public void NotifyRammed(float speed)
    {
        if (!isActiveAndEnabled || isDormant || enemyData.ramGroggyTime <= 0f) return;
        if (speed < enemyData.ramGroggyMinSpeed || Time.time < nextRamGroggyTime || isGroggy) return;

        nextRamGroggyTime = Time.time + enemyData.ramGroggyCooldown;
        StartGroggy(enemyData.ramGroggyTime);
    }

    private void StartStun(float duration)
    {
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
        if (!CanBeStunned) return; // 슈퍼아머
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
        isGroggy = false;
        if (groggyIndicator != null) groggyIndicator.gameObject.SetActive(false);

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
            if (enemyData.prioritizeVehicle)
            {
                // 거리 비율 비교 (제곱 거리이므로 비율도 제곱)
                float ratioSqr = enemyData.unitPreferDistanceRatio * enemyData.unitPreferDistanceRatio;
                return unitSqr < vehicleSqr * ratioSqr ? unit : vehicle.transform;
            }
            return unitSqr <= vehicleSqr ? unit : vehicle.transform;
        }
        if (vehicle != null) return vehicle.transform;
        if (unit != null) return unit;

        // 그 밖의 플레이어 조종 대상 (Vehicle 컴포넌트가 아닌 IVehicle 등)
        Transform player = PlayerPawnManager.ActivePlayerTransform;
        if (IsTargetValid(player))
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
        bool close = enemyData.closeAwarenessRange > 0f && horizontalSqrDistance <= enemyData.closeAwarenessRange * enemyData.closeAwarenessRange;
        if (!close && enemyData.viewAngle < 360f)
        {
            Vector3 dir = target.position - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f && Vector3.Angle(transform.forward, dir) > enemyData.viewAngle * 0.5f)
            {
                return false;
            }
        }

        return !enemyData.detectionRequiresLineOfSight || HasLineOfSight(target, true);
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
    /// 피격 시 호출됩니다. 위협적인 피해면 공격자를 노리고,
    /// 대기/복귀 중이면 즉시 추격을 시작하며 주변 아군에게 전파합니다.
    /// </summary>
    public void NotifyDamaged(Transform attacker, float damage)
    {
        if (isDormant || !isActiveAndEnabled || state == AIState.Rout) return;
        RecordDamage(attacker, damage);
        if (state == AIState.Chase && IsTargetValid(cachedTarget)) return; // 타겟 전환은 TickChase에서 처리

        Transform target = SelectChaseTarget(Mathf.Infinity);
        if (target != null)
        {
            Aggro(target, true);
        }
    }

    /// <summary>
    /// 공격자별로 최근 피해를 합산해, 기준을 넘으면 그 공격자를 위협 대상으로 삼습니다.
    /// </summary>
    private void RecordDamage(Transform attacker, float damage)
    {
        if (attacker == null || damage <= 0f || enemyData.threatDamageRatio <= 0f) return;

        float oldest = Time.time - enemyData.threatWindow;
        for (int i = recentDamage.Count - 1; i >= 0; i--)
        {
            if (recentDamage[i].time < oldest) recentDamage.RemoveAt(i);
        }
        recentDamage.Add(new DamageRecord { attacker = attacker, damage = damage, time = Time.time });

        float total = RecentDamageFrom(attacker);
        if (total < enemyData.maxHealth * enemyData.threatDamageRatio) return;

        // 이미 다른 대상에게 돌아섰다면 더 큰 피해를 준 쪽만 노림 (차량과 유닛 사이를 오락가락하지 않도록)
        if (attacker != threat && HasThreat(Mathf.Infinity) && total <= RecentDamageFrom(threat)) return;

        if (attacker != threat) nextRepathTime = 0f; // 다음 갱신을 기다리지 않고 바로 돌아섬
        threat = attacker;
        threatEndTime = Time.time + enemyData.threatDuration;
    }

    private float RecentDamageFrom(Transform attacker)
    {
        float total = 0f;
        for (int i = 0; i < recentDamage.Count; i++)
        {
            if (recentDamage[i].attacker == attacker) total += recentDamage[i].damage;
        }
        return total;
    }

    private bool HasThreat(float maxRange)
    {
        return Time.time < threatEndTime && IsTargetValid(threat)
            && HorizontalSqrDistance(transform.position, threat.position) <= maxRange * maxRange;
    }

    private void ClearThreat()
    {
        threat = null;
        recentDamage.Clear();
    }

    /// <summary>
    /// 추격 대상: 위협적인 피해를 준 공격자 → 지휘하는 알파의 타겟 → 일반 규칙 순으로 고릅니다.
    /// </summary>
    private Transform SelectChaseTarget(float maxRange)
    {
        if (HasThreat(maxRange)) return threat;
        if (HasCommandTarget(maxRange)) return commander.cachedTarget;
        return SelectTarget(maxRange);
    }

    // ───────────── 알파의 지휘 ─────────────

    private bool HasCommandTarget(float maxRange)
    {
        return commander != null && commander.state == AIState.Chase && IsTargetValid(commander.cachedTarget)
            && HorizontalSqrDistance(transform.position, commander.cachedTarget.position) <= maxRange * maxRange;
    }

    /// <summary>
    /// 지휘 반경 안의 가장 가까운 알파를 찾고, 알파가 교전 중이면 함께 싸웁니다.
    /// </summary>
    private void UpdateCommand()
    {
        if (enemyData.isAlpha) return;

        commander = FindCommander();
        bool canJoin = state == AIState.Idle || (state == AIState.Return && !ignoreDetectionUntilHome);
        if (!canJoin) return;

        float loseRange = enemyData.loseTargetRange > 0f ? enemyData.loseTargetRange : Mathf.Infinity;
        if (HasCommandTarget(loseRange)) Aggro(commander.cachedTarget, false);
    }

    private EnemyAI FindCommander()
    {
        EnemyAI nearest = null;
        float nearestSqr = float.PositiveInfinity;
        for (int i = 0; i < s_alphas.Count; i++)
        {
            EnemyAI alpha = s_alphas[i];
            if (alpha == null || alpha.isDormant) continue;
            float distSqr = HorizontalSqrDistance(transform.position, alpha.transform.position);
            float radius = alpha.enemyData.commandRadius;
            if (distSqr > radius * radius || distSqr >= nearestSqr) continue;
            nearest = alpha;
            nearestSqr = distSqr;
        }
        return nearest;
    }

    /// <summary>
    /// 체력이 정해진 비율 아래로 내려갔으면 포효를 시작합니다.
    /// </summary>
    private bool TryBeginRoar()
    {
        float[] ratios = enemyData.roarHealthRatios;
        if (ratios == null || roarsDone >= ratios.Length || health == null || health.HealthRatio >= ratios[roarsDone]) return false;

        int index = System.Array.FindIndex(enemyData.attacks, a => a != null && a.kind == EnemyAttackKind.Roar);
        if (index < 0) return false;

        attackIndex = index;
        BeginWindup(enemyData.attacks[index].windupTime);
        return true;
    }

    private void Roar(EnemyAttackData attack)
    {
        // 한 번에 여러 기준을 지나쳤으면 한 번만 포효 (준비 중 기절하면 세지 않으므로 다시 시도)
        while (roarsDone < enemyData.roarHealthRatios.Length && health.HealthRatio < enemyData.roarHealthRatios[roarsDone]) roarsDone++;

        DodgeRingEffect.Play(GroundPosition, RoarColor, 1f, attack.roarRadius, 0.8f, 0.35f);
        float radiusSqr = attack.roarRadius * attack.roarRadius;
        for (int i = s_activeEnemies.Count - 1; i >= 0; i--)
        {
            EnemyAI other = s_activeEnemies[i];
            if (other == null || other == this || other.enemyData.isAlpha || other.state == AIState.Chase) continue;
            if (HorizontalSqrDistance(transform.position, other.transform.position) > radiusSqr) continue;
            other.Aggro(cachedTarget, false);
        }
    }

    /// <summary>
    /// 체력이 다해 죽을 때 호출됩니다. (비활성화 직전)
    /// 알파가 죽으면 지휘받던 하급 개체들이 흩어집니다.
    /// </summary>
    public void NotifyDeath()
    {
        if (!enemyData.isAlpha) return;

        for (int i = s_activeEnemies.Count - 1; i >= 0; i--)
        {
            EnemyAI other = s_activeEnemies[i];
            if (other != null && other != this && !other.isDormant && other.commander == this) other.StartRout(transform.position);
        }
    }

    private void StartRout(Vector3 origin)
    {
        routDirection = transform.position - origin;
        routDirection.y = 0f;
        if (routDirection.sqrMagnitude < 0.01f) routDirection = transform.forward;
        routDirection = Quaternion.AngleAxis(Random.Range(-35f, 35f), Vector3.up) * routDirection.normalized;

        routFleeStartTime = Time.time + enemyData.routFreezeTime;
        routEndTime = routFleeStartTime + enemyData.routFleeTime;
        commander = null;
        EnterState(AIState.Rout);
        if (AgentReady())
        {
            agent.ResetPath();
            agent.velocity = Vector3.zero;
        }
    }

    private void TickRout()
    {
        if (Time.time >= routEndTime)
        {
            EnterState(AIState.Return);
            return;
        }
        if (Time.time < routFleeStartTime) return;
        if (agent.hasPath && agent.remainingDistance > 1f) return;

        // 막힌 방향이면 좌우로 조금씩 돌려 가며 갈 수 있는 곳을 찾음
        for (int i = 0; i < 7; i++)
        {
            float turn = (i % 2 == 0 ? 1f : -1f) * ((i + 1) / 2) * 30f;
            Vector3 dir = Quaternion.AngleAxis(turn, Vector3.up) * routDirection;
            if (NavMesh.Raycast(transform.position, transform.position + dir * 6f, out NavMeshHit hit, agent.areaMask) && hit.distance < 3f) continue;
            routDirection = dir;
            agent.SetDestination(hit.hit ? hit.position : transform.position + dir * 6f);
            return;
        }
        routDirection = -routDirection;
    }

    /// <summary>
    /// 지정한 타겟으로 추격을 시작합니다. propagate가 true면 주변 대기 중인 아군에게도 전파합니다.
    /// </summary>
    public void Aggro(Transform target, bool propagate)
    {
        if (target == null || isDormant || state == AIState.Rout) return;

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

            if (enemyData.alertAlliesRadius > 0f)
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
        float radiusSqr = enemyData.alertAlliesRadius * enemyData.alertAlliesRadius;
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
        CancelAttack();
        isHoldingPosition = false;
        nextRepathTime = 0f; // 다음 프레임에 바로 갱신

        if (agent != null)
        {
            float multiplier = newState == AIState.Idle ? enemyData.idleSpeedMultiplier
                : newState == AIState.Rout ? enemyData.routSpeedMultiplier : 1f;
            agent.speed = baseSpeed * multiplier;
        }

        if (newState == AIState.Chase)
        {
            // 함께 어그로가 끌린 적들이 같은 순간에 사격하지 않도록 첫 공격 시점을 분산
            nextAttackTime = Mathf.Max(nextAttackTime, Time.time + Random.Range(0.2f, 0.6f));
        }
        else
        {
            cachedTarget = null;
            cachedLineOfSight = false;
            ClearThreat();
        }

        if (newState == AIState.Idle)
        {
            nextWanderTime = Mathf.Min(nextWanderTime, Time.time + Random.Range(enemyData.idleWanderInterval.x, enemyData.idleWanderInterval.y));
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
            CancelAttack();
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
        if (tick)
        {
            nextRepathTime = Time.time + repathInterval;
            if (state != AIState.Rout) UpdateCommand();
        }

        switch (state)
        {
            case AIState.Idle:
                if (tick) TickIdle();
                break;
            case AIState.Return:
                if (tick) TickReturn();
                break;
            case AIState.Rout:
                if (tick) TickRout();
                break;
            case AIState.Chase:
                // 공격 단계 중에는 이동/타겟 재선정을 하지 않음
                if (attackPhase != AttackPhase.None)
                {
                    UpdateAttackPhase();
                    break;
                }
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
            nextWanderTime = Time.time + Random.Range(enemyData.idleWanderInterval.x, enemyData.idleWanderInterval.y);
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
        bool arrived = HorizontalSqrDistance(transform.position, home) <= enemyData.guardRadius * enemyData.guardRadius;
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
        if (enemyData.leashRange > 0f && HorizontalSqrDistance(transform.position, HomePosition) > enemyData.leashRange * enemyData.leashRange)
        {
            ignoreDetectionUntilHome = true; // 집에 도착(Idle)할 때까지 근접 감지 무시 (추격↔복귀 반복 방지). 피격 시에는 다시 추격
            EnterState(AIState.Return);
            return;
        }

        // 놓침 범위 안에서 타겟 재선정 (위협 대응, 차량↔유닛 전환 포함)
        float loseRange = enemyData.loseTargetRange > 0f ? enemyData.loseTargetRange : Mathf.Infinity;
        Transform target = SelectChaseTarget(loseRange);
        if (target == null)
        {
            EnterState(AIState.Return);
            return;
        }
        cachedTarget = target;

        float distSqr = HorizontalSqrDistance(transform.position, target.position);
        bool inEngageRange = IsInAnyAttackRange(target);

        // 시야 검사는 사거리 안일 때만 (레이캐스트 부하 감소)
        cachedLineOfSight = inEngageRange && HasLineOfSight(target);

        if (enemyData.combatMovement == EnemyCombatMovement.Advance)
        {
            if (cachedLineOfSight && SurfaceDistance(target) <= enemyData.advanceStopDistance)
            {
                if (agent.hasPath) agent.ResetPath();
            }
            else
            {
                agent.SetDestination(target.position);
            }
            return;
        }

        if (enemyData.combatMovement == EnemyCombatMovement.Surround)
        {
            MoveToSurround(target);
            return;
        }

        // 알파의 지휘를 받는 분대: 리더는 엄호조(아래 일반 교전 = 멈춰서 사격), 나머지는 측면 추격조(양옆으로 파고들다가 사격할 때만 멈춤)
        // 지휘가 없으면 각자 단순하게 다가가 사격
        if (commander != null && IsSquadFollower)
        {
            isHoldingPosition = false;
            MoveToFlank(target);
            return;
        }

        if (inEngageRange && cachedLineOfSight)
        {
            // 교전: 멈춰서 사격. 너무 가까우면 뒤로 물러나 거리 유지
            isHoldingPosition = true;
            if (enemyData.keepAwayDistance > 0f && distSqr < enemyData.keepAwayDistance * enemyData.keepAwayDistance)
            {
                Vector3 away = transform.position - target.position;
                away.y = 0f;
                if (away.sqrMagnitude < 0.001f) away = -transform.forward;
                float dist = Mathf.Sqrt(distSqr);
                Vector3 desired = transform.position + away.normalized * (enemyData.keepAwayDistance - dist + 1f);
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
    /// 공격을 시작할 수 있는 거리인지 (교전 거리까지 다가온 뒤에는 최대 사거리까지 허용해 경계에서 깜빡이지 않게 함)
    /// </summary>
    private bool IsInAttackRange(EnemyAttackData attack, Transform target)
    {
        if (attack.kind == EnemyAttackKind.Roar) return false; // 거리와 상관없이 TryBeginRoar에서만 사용
        float range = isHoldingPosition ? attack.maxRange : attack.engageRange;
        if (attack.IsMelee) return SurfaceDistance(target) <= range;
        float distSqr = HorizontalSqrDistance(transform.position, target.position);
        if (attack.IsCharge && distSqr < attack.minRange * attack.minRange) return false;
        return distSqr <= range * range;
    }

    private bool IsInAnyAttackRange(Transform target)
    {
        foreach (EnemyAttackData attack in enemyData.attacks)
        {
            if (attack != null && IsInAttackRange(attack, target)) return true;
        }
        return false;
    }

    /// <summary>
    /// 재사용 시간이 끝났고 거리가 맞는 첫 번째 공격. 없으면 -1
    /// </summary>
    private int ChooseAttack(Transform target)
    {
        for (int i = 0; i < enemyData.attacks.Length; i++)
        {
            EnemyAttackData attack = enemyData.attacks[i];
            if (attack != null && Time.time >= attackReadyTimes[i] && IsInAttackRange(attack, target)) return i;
        }
        return -1;
    }

    private void StartCooldown()
    {
        EnemyAttackData attack = CurrentAttack;
        bool enraged = health != null && health.HealthRatio < attack.enragedHealthRatio;
        attackReadyTimes[attackIndex] = Time.time + (enraged ? attack.enragedCooldown : attack.cooldown);
    }

    /// <summary>
    /// 자신의 중심에서 타겟 콜라이더 표면까지의 수평 거리 (차량처럼 큰 대상은 중심까지의 거리로는 닿지 못함)
    /// </summary>
    private float SurfaceDistance(Transform target)
    {
        if (targetColliderOwner != target)
        {
            targetColliderOwner = target;
            targetCollider = target.GetComponent<Collider>();
        }
        return Mathf.Sqrt(HorizontalSqrDistance(transform.position, ClosestSurfacePoint(target, targetCollider)));
    }

    private Vector3 ClosestSurfacePoint(Transform target, Collider col)
    {
        return col != null && col.enabled ? col.ClosestPoint(transform.position) : target.position;
    }

    /// <summary>
    /// 타겟을 동시에 공격 중인 적이 제한보다 적은지 여부
    /// </summary>
    private bool HasFreeAttackSlot(Transform target, EnemyAttackData attack)
    {
        if (EnemyManager.Instance == null || enemyData.isAlpha) return true;

        bool melee = attack.IsMelee;
        int limit = EnemyManager.Instance.GetAttackerLimit(target.TryGetComponent(out Vehicle _), melee);
        int count = 0;
        for (int i = 0; i < s_activeEnemies.Count; i++)
        {
            EnemyAI other = s_activeEnemies[i];
            if (other == null || other == this || other.cachedTarget != target || other.enemyData.isAlpha) continue;
            if (other.attackPhase != AttackPhase.Windup && other.attackPhase != AttackPhase.Active) continue;
            if (other.CurrentAttack.IsMelee == melee && ++count >= limit) return false;
        }
        return true;
    }

    /// <summary>
    /// 추격 중 매 프레임: 타겟을 바라보고, 사거리 + 시야가 확보되면 공격 준비를 시작합니다.
    /// </summary>
    private void UpdateCombat()
    {
        Transform target = cachedTarget;
        if (target == null) return;

        Vector3 targetDirection = target.position - transform.position;
        targetDirection.y = 0f;
        FaceDirection(targetDirection);

        // 밀려나는 중에는 새 공격을 시작하지 않음
        if (Time.time >= nextAttackTime && TryBeginRoar()) return;
        if (!cachedLineOfSight || IsBeingPushed || Time.time < nextAttackTime || Time.time < nextSlotCheckTime) return;

        int index = ChooseAttack(target);
        if (index < 0) return;

        EnemyAttackData attack = enemyData.attacks[index];
        if (HasFreeAttackSlot(target, attack) && (!attack.IsCharge || charge.IsPathClear(target)))
        {
            attackIndex = index;
            isRepeatCharge = false;
            BeginWindup(attack.windupTime);
        }
        else
        {
            nextSlotCheckTime = Time.time + Random.Range(0.1f, 0.3f);
        }
    }

    private void FaceDirection(Vector3 direction)
    {
        if (direction.sqrMagnitude <= 0.001f) return;
        Quaternion targetRotation = Quaternion.LookRotation(direction.normalized);
        transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, Time.deltaTime * 5f); // Smooth rotation
    }

    // ───────────── 공격 단계 (준비 → 공격 → 회복) ─────────────

    private void BeginWindup(float duration)
    {
        attackPhase = AttackPhase.Windup;
        attackPhaseTimer = windupDuration = duration;
        isAimLocked = false;
        unitWasInSwing = false;

        // 준비/회복 동안 제자리에 정지 (isStopped는 경직/밀려나기가 관리하므로 경로만 비움)
        agent.ResetPath();
        agent.velocity = Vector3.zero;

        telegraph = telegraphs[attackIndex];
        if (telegraph == null)
        {
            EnemyAttackData attack = CurrentAttack;
            if (attack.IsCharge) telegraph = EnemyChargeTelegraph.Create(charge.Width);
            else if (attack.IsMelee) telegraph = EnemySwingTelegraph.Create(attack.MeleeReach, attack.meleeAngle);
            else if (attack.kind == EnemyAttackKind.Ranged && firePoint != null) telegraph = EnemyMuzzleTelegraph.Create(firePoint);
            telegraphs[attackIndex] = telegraph;
        }
        if (telegraph != null)
        {
            telegraph.SetAim(GroundPosition, transform.forward);
            telegraph.Show();
        }
    }

    private void UpdateAttackPhase()
    {
        attackPhaseTimer -= Time.deltaTime;

        if (attackPhase == AttackPhase.Recovery)
        {
            if (attackPhaseTimer <= 0f)
            {
                attackPhase = AttackPhase.None;
                nextRepathTime = 0f; // 다음 공격 전에 타겟부터 다시 고름 (공격 단계 중에 바뀐 위협 대상 반영)
            }
            return;
        }

        EnemyAttackData attack = CurrentAttack;

        if (attackPhase == AttackPhase.Active)
        {
            UpdateActive(attack);
            return;
        }

        if (!isAimLocked)
        {
            // 조준 고정 전에 타겟이 사라지면 (사망, 차량 탑승 등) 공격을 취소하고 타겟을 다시 고름
            if (!IsTargetValid(cachedTarget))
            {
                CancelAttack();
                nextRepathTime = 0f;
                return;
            }

            Vector3 origin = attack.kind == EnemyAttackKind.Ranged && firePoint != null ? firePoint.position : transform.position;
            lockedAimDirection = cachedTarget.position - origin;
            lockedAimDirection.y = 0f;
            if (lockedAimDirection.sqrMagnitude < 0.001f) lockedAimDirection = transform.forward;
            lockedAimDirection.Normalize();

            isAimLocked = attackPhaseTimer <= attack.aimLockTime;
        }

        FaceDirection(lockedAimDirection);
        if (telegraph != null)
        {
            if (telegraph is EnemyChargeTelegraph lane)
            {
                lane.Length = charge.DistanceToWall(lockedAimDirection, attack.chargeDistance) + transform.lossyScale.z * 0.5f;
            }
            telegraph.SetAim(GroundPosition, lockedAimDirection);
            telegraph.SetProgress(1f - attackPhaseTimer / Mathf.Max(0.01f, windupDuration), isAimLocked);
        }

        if (attack.IsMelee && isAimLocked && !unitWasInSwing)
        {
            Unit unit = PlayerPawnManager.ActiveUnit;
            unitWasInSwing = unit != null && IsInSwing(unit.transform);
        }

        if (attackPhaseTimer <= 0f)
        {
            StartCooldown();
            attackPhase = AttackPhase.Active;
            if (attack.kind == EnemyAttackKind.Roar)
            {
                Roar(attack);
                BeginRecovery();
            }
            else if (attack.IsCharge)
            {
                charge.Begin(attack, lockedAimDirection);
            }
            else if (attack.IsMelee)
            {
                Swing(attack);
                attackPhaseTimer = LungeDuration;
            }
            else
            {
                burstShotsLeft = Mathf.Max(1, attack.burstCount);
                attackPhaseTimer = 0f;
                UpdateActive(attack);
            }
        }
    }

    private void UpdateActive(EnemyAttackData attack)
    {
        if (attack.IsCharge)
        {
            UpdateCharge(attack);
            return;
        }

        FaceDirection(lockedAimDirection);

        if (attack.IsMelee)
        {
            float step = Mathf.Min(lungeRemaining, attack.lungeDistance / LungeDuration * Time.deltaTime);
            if (step > 0f)
            {
                lungeRemaining -= step;
                agent.Move(lockedAimDirection * step);
            }
            if (attackPhaseTimer <= 0f) BeginRecovery();
            return;
        }

        if (attackPhaseTimer > 0f) return;

        // 연사 방향은 첫 발에 고정 (옆으로 움직이면 피할 수 있도록), 퍼짐만 매번 다르게
        float spread = Random.Range(-0.5f, 0.5f) * attack.spreadAngle;
        FireProjectile(attack.projectileData, Quaternion.AngleAxis(spread, Vector3.up) * lockedAimDirection);
        burstShotsLeft--;
        attackPhaseTimer = attack.burstInterval;
        if (burstShotsLeft <= 0) BeginRecovery();
    }

    private void UpdateCharge(EnemyAttackData attack)
    {
        EnemyCharge.Result result = charge.Tick(Time.deltaTime);
        if (result == EnemyCharge.Result.Running) return;

        if (result == EnemyCharge.Result.HitWall)
        {
            Vector3 impact = transform.position + lockedAimDirection * (transform.lossyScale.z * 0.5f);
            MiasmaWake.AddRam(impact); // 부딪힌 자리의 검은 안개를 밀어냄
            if (EffectPoolManager.Instance != null)
            {
                EffectPoolManager.Instance.GetPooledObject("hit01", impact, Quaternion.identity);
            }
            StartGroggy(attack.wallGroggyTime);
            return;
        }

        // 체력이 낮으면 빗나간 돌진에 이어 한 번 더 돌진
        if (result == EnemyCharge.Result.Finished && !isRepeatCharge && health != null
            && health.HealthRatio < attack.repeatHealthRatio && IsTargetValid(cachedTarget) && charge.IsPathClear(cachedTarget))
        {
            isRepeatCharge = true;
            BeginWindup(attack.repeatWindupTime);
            return;
        }
        BeginRecovery();
    }

    /// <summary>
    /// 휘두르기 판정. 바닥 예고와 같은 부채꼴 안의 플레이어 유닛과 타겟 차량에 피해를 줍니다.
    /// (JustDodgeTrigger는 발사체가 아닌 콜라이더를 꺼버리므로 트리거 대신 거리/각도로 판정)
    /// </summary>
    private void Swing(EnemyAttackData attack)
    {
        // 대상을 뚫고 지나가지 않을 만큼만 전진
        lungeRemaining = Mathf.Clamp(SurfaceDistance(cachedTarget) - agent.radius, 0f, attack.lungeDistance);

        Unit unit = PlayerPawnManager.ActiveUnit;
        if (unit != null && unit.gameObject.activeInHierarchy && !unit.IsDead)
        {
            if (IsInSwing(unit.transform))
            {
                unit.TakeDamage(attack.meleeDamage); // 저스트 회피/무적은 Unit이 처리
            }
            else if (unitWasInSwing && unit.IsJustDodgeWindowActive)
            {
                // 회피가 빨라 판정 순간에는 이미 범위를 벗어난 경우도 저스트 회피로 인정
                unit.ActivateJustDodgeEffects();
            }
        }

        if (cachedTarget != null && cachedTarget.TryGetComponent(out Vehicle vehicle) && IsInSwing(cachedTarget))
        {
            vehicle.TakeDamage(attack.VehicleDamage);
        }
    }

    private bool IsInSwing(Transform target)
    {
        EnemyAttackData attack = CurrentAttack;
        Vector3 delta = ClosestSurfacePoint(target, target.GetComponent<Collider>()) - transform.position;
        delta.y = 0f;
        float distance = delta.magnitude;
        if (distance > attack.MeleeReach) return false;
        return distance < 0.1f || Vector3.Angle(lockedAimDirection, delta) <= attack.meleeAngle * 0.5f;
    }

    private Vector3 GroundPosition => transform.position + Vector3.down * (agent.baseOffset * transform.lossyScale.y);

    private void BeginRecovery()
    {
        attackPhase = AttackPhase.Recovery;
        attackPhaseTimer = CurrentAttack.recoveryTime;
        if (telegraph != null) telegraph.Hide();
    }

    /// <summary>
    /// 준비/공격 중이면 취소하고 회복 단계로 넘깁니다. (경직)
    /// </summary>
    private void InterruptAttack()
    {
        if (attackPhase == AttackPhase.Windup || attackPhase == AttackPhase.Active) BeginRecovery();
    }

    /// <summary>
    /// 공격 단계를 즉시 끝냅니다. (상태 전환, 휴면, 비활성화)
    /// </summary>
    private void CancelAttack()
    {
        attackPhase = AttackPhase.None;
        if (telegraph != null) telegraph.Hide();
    }

    private void OnDestroy()
    {
        if (telegraphs != null)
        {
            foreach (EnemyAttackTelegraph t in telegraphs)
            {
                if (t != null) Destroy(t.gameObject);
            }
        }
        if (groggyIndicator != null) Destroy(groggyIndicator.gameObject);
    }

    /// <summary>
    /// 감지 반경 안에서 대상을 찾으면 추격을 시작합니다.
    /// </summary>
    private bool TryDetect()
    {
        if (enemyData.detectionRange <= 0f) return false;

        Transform target = SelectTarget(enemyData.detectionRange, true);
        if (target == null) return false;

        Aggro(target, true);
        return true;
    }

    /// <summary>
    /// 측면 추격조: 엄호조(리더)→타겟 축을 기준으로 좌/우로 벌어진 지점을 향해 이동합니다.
    /// 사거리 + 시야가 확보되면 UpdateCombat에서 멈춰 서서 공격합니다.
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
        Vector3 flankDir = Quaternion.AngleAxis(enemyData.flankAngle * side, Vector3.up) * axis;
        Vector3 desired = targetPos + flankDir * enemyData.flankDistance;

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

    /// <summary>
    /// 공격할 차례면 대상에게 달려들고, 아니면 대상 주위에서 간격을 두고 기다립니다.
    /// 분대원은 리더 기준 좌우로 벌어져 대상을 에워쌉니다.
    /// </summary>
    private void MoveToSurround(Transform target)
    {
        Vector3 targetPos = target.position;
        Vector3 fromTarget = transform.position - targetPos;
        fromTarget.y = 0f;
        float bodyRadius = Mathf.Max(0f, fromTarget.magnitude - SurfaceDistance(target));

        Vector3 direction = fromTarget;
        if (IsSquadFollower)
        {
            direction = squad.Leader.transform.position - targetPos;
            direction.y = 0f;
            float side = squad.IndexOf(this) % 2 == 1 ? -1f : 1f;
            direction = Quaternion.AngleAxis(110f * side, Vector3.up) * direction;
        }
        if (direction.sqrMagnitude < 0.01f) direction = -target.forward;

        // 자기 방향에 자리 잡은 뒤 차례가 되면 달려듦 (한쪽에 몰리지 않도록 방향부터 맞춤)
        // 달려드는 시간을 고려해 재사용 시간이 끝나기 조금 전부터 접근
        bool onOwnSide = Vector3.Angle(direction, fromTarget) <= 45f;
        if (onOwnSide && Time.time >= Mathf.Max(nextAttackTime, attackReadyTimes[attackIndex]) - 0.3f && HasFreeAttackSlot(target, CurrentAttack))
        {
            agent.SetDestination(targetPos);
            return;
        }

        Vector3 desired = targetPos + direction.normalized * (bodyRadius + enemyData.surroundDistance);
        if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 2f, agent.areaMask))
        {
            agent.SetDestination(hit.position);
        }
    }

    private void FollowLeader(EnemyAI leader)
    {
        int followerIndex = squad.IndexOf(this) - 1;
        Transform lt = leader.transform;
        Vector3 slot = lt.position + lt.rotation * EnemySquad.GetFormationOffset(followerIndex, enemyData.squadSpacing);

        float distSqr = HorizontalSqrDistance(transform.position, slot);
        // 멀리 떨어지면 최고 속도로 따라붙고, 대형 근처에서는 리더보다 살짝 빠르게
        agent.speed = distSqr > enemyData.squadCatchUpDistance * enemyData.squadCatchUpDistance
            ? baseSpeed
            : Mathf.Min(baseSpeed, baseSpeed * enemyData.idleSpeedMultiplier * 1.25f);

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
            Vector2 offset = Random.insideUnitCircle * enemyData.guardRadius;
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
        if (!enemyData.requireLineOfSight && !force) return true;

        Vector3 origin = firePoint != null ? firePoint.position : transform.position + Vector3.up;
        // 타겟 피벗(발밑)이 아닌 몸통 높이를 향해 검사 — 총구와 같은 높이로 맞춤
        Vector3 targetPoint = target.position;
        targetPoint.y = origin.y;

        Vector3 delta = targetPoint - origin;
        float distance = delta.magnitude;
        if (distance < 0.01f) return true;

        return !Physics.Raycast(origin, delta / distance, distance, lineOfSightBlockers, QueryTriggerInteraction.Ignore);
    }

    private void FireProjectile(ProjectileData projectileData, Vector3 direction)
    {
        if (firePoint == null || projectileData == null || projectileData.projectilePrefab == null)
        {
            Debug.LogWarning($"EnemyAI: '{name}'의 firePoint 또는 공격 데이터의 발사체가 비어 있습니다.", this);
            return;
        }

        // 풀에서 발사체를 가져와 재사용 (매 발사마다 Instantiate 시 비활성 오브젝트가 무한히 누적됨)
        GameObject projectileGO = ProjectilePool.Get(projectileData.projectilePrefab, firePoint.position, Quaternion.LookRotation(direction));
        if (projectileGO == null) return;

        Projectile projectile = projectileGO.GetComponent<Projectile>();
        if (projectile != null)
        {
            projectile.Init(projectileData, direction, gameObject.layer, projectileData.damage, null, transform.root);
        }

        projectileGO.SetActive(true);
    }

#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        if (enemyData == null) return;

        if (enemyData.detectionRange > 0f)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(transform.position, enemyData.detectionRange);
        }
        foreach (EnemyAttackData attack in enemyData.attacks)
        {
            if (attack == null) continue;
            Gizmos.color = Color.red;
            Gizmos.DrawWireSphere(transform.position, attack.maxRange);
        }

        Vector3 home = Application.isPlaying ? HomePosition : transform.position;
        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(home, enemyData.guardRadius);
        if (enemyData.leashRange > 0f)
        {
            Gizmos.color = new Color(1f, 0.5f, 0f);
            Gizmos.DrawWireSphere(home, enemyData.leashRange);
        }
    }
#endif
}
