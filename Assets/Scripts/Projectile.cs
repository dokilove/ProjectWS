// Assets/Scripts/Projectile.cs
using UnityEngine;
using System.Collections.Generic;

public class Projectile : MonoBehaviour
{
    [SerializeField] protected ProjectileData data;
    [SerializeField] protected LayerMask targetLayer;       // Inspector에서 Target 레이어를 지정해줘야 합니다.
    [SerializeField] protected LayerMask playerLayers;      // Layers that belong to the player (Unit or Vehicle)
    [SerializeField] protected LayerMask justDodgeLayer;    // Inspector에서 JustDodgeTrigger 레이어를 지정
    [SerializeField] protected LayerMask environmentLayers; // 지면 및 장애물 레이어 (Ground, Obstacle)

    protected Vector3 moveDirection;
    protected Vector3 horizontalVelocity; // 탄도학 역계산 수평 속도 벡터
    protected Vector3 currentVelocity;    // 곡사 시 실시간 속도 벡터
    protected float verticalVelocity;     // 곡사용 수직 속도
    private float descentTargetHeight;    // 직사 탄환이 내려갈 높이 (SetDescent)
    private float descentRemaining;       // 그 높이에 닿을 때까지 남은 수평 거리 (0이면 수평 비행)
    protected float currentLifespan;
    protected int shooterLayer;           // To ignore collision with the shooter
    protected Transform shooterTransform; // 발사자 루트/부모 트랜스폼 (자기 자신 및 자식 콜라이더 무시용)
    protected float _damage;              // 실제 데미지 값을 저장할 필드

    protected Collider _collider;         // 발사체 본체 콜라이더 (곡사 시 비활성화)
    private TrailRenderer _trail;         // 비행 꼬리 (ProjectileData.showTrail일 때 런타임에 추가)
    private static int _enemyAttackLayerMask = -1;
    private static int _defaultEnvLayerMask = -1;
    private static int _groundLayerMask = -1;
    private static int _obstacleLayerMask = -1;

    // 진영 판별용 레이어 인덱스 (이름으로 조회, 없으면 기존 번호로 대체)
    private static int _playerLayer = -1;
    private static int _dodgingPlayerLayer = -1;
    private static int _vehicleLayer = -1;
    private static int _enemyLayer = -1;
    private static bool _sideLayersCached = false;

    // 폭발 판정용 재사용 버퍼 (메인 스레드 전용)
    private static readonly Collider[] s_explosionHits = new Collider[64];
    private static readonly HashSet<int> s_processedRoots = new HashSet<int>();

    private static int LayerOrDefault(string layerName, int fallback)
    {
        int layer = LayerMask.NameToLayer(layerName);
        return layer >= 0 ? layer : fallback;
    }

    private static void CacheSideLayers()
    {
        if (_sideLayersCached) return;
        _playerLayer = LayerOrDefault("Player", 8);
        _dodgingPlayerLayer = LayerOrDefault("DodgingPlayer", 9);
        _enemyLayer = LayerOrDefault("Enemy", 10);
        _vehicleLayer = LayerOrDefault("Vehicle", 11);
        _sideLayersCached = true;
    }

    protected virtual void Awake()
    {
        _collider = GetComponent<Collider>();
        CacheSideLayers();

        if (_groundLayerMask == -1)
        {
            _groundLayerMask = LayerMask.GetMask("Ground");
            if (_groundLayerMask == 0)
            {
                _groundLayerMask = 1 << 12;
            }
        }

        if (_obstacleLayerMask == -1)
        {
            _obstacleLayerMask = LayerMask.GetMask("Obstacle");
            if (_obstacleLayerMask == 0)
            {
                _obstacleLayerMask = 1 << 13;
            }
        }

        if (_enemyAttackLayerMask == -1)
        {
            _enemyAttackLayerMask = LayerMask.GetMask("EnemyAttackLayer");
            if (_enemyAttackLayerMask == 0)
            {
                _enemyAttackLayerMask = 1 << 15;
            }
        }

        if (_defaultEnvLayerMask == -1)
        {
            _defaultEnvLayerMask = _groundLayerMask | _obstacleLayerMask;
            // Default 레이어(0)의 벽/오브젝트도 환경 충돌로 포함
            _defaultEnvLayerMask |= (1 << 0);
        }

        if (environmentLayers == 0)
        {
            environmentLayers = _defaultEnvLayerMask;
        }
    }

    /// <summary>
    /// 적의 위협 대응 계산에 이 탄환의 피해를 반영하는 비율. Init 이후에 무기가 지정합니다.
    /// </summary>
    public float ThreatMultiplier { get; set; } = 1f;

    // 오브젝트 풀에서 활성화될 때 호출될 함수 (targetPosition 및 shooter 지원)
    public virtual void Init(ProjectileData projectileData, Vector3 direction, int shooterGameObjectLayer, float overrideDamage, Vector3? targetPosition = null, Transform shooter = null)
    {
        data = projectileData;
        shooterLayer = shooterGameObjectLayer;
        shooterTransform = shooter;
        _damage = overrideDamage;
        descentRemaining = 0f;
        ThreatMultiplier = 1f; // 풀에서 재사용될 때 이전 무기의 값이 남지 않도록
        currentLifespan = data != null ? data.lifespan : 5f;

        // 발사자 콜라이더 무시는 IsShooter()가 트리거/레이캐스트 단계에서 처리합니다.
        // (이전의 매 발사 GetComponentsInChildren + Physics.IgnoreCollision은 할당이 발생하고,
        //  풀링된 발사체에 무시 상태가 해제되지 않은 채 누적되어 제거)

        if (environmentLayers == 0)
        {
            environmentLayers = _defaultEnvLayerMask;
        }

        // 곡사 궤적 초기화 (목표 지점 탄도학 역계산)
        if (data != null && data.isArcing)
        {
            // [곡사 특화] 비행 중 공중의 적/장애물 콜라이더에 스쳐서 조기 폭발하지 않도록 자체 충돌박스 비활성화
            if (_collider != null)
            {
                _collider.enabled = false;
            }

            // 탄도학 역계산 (예상 궤적 미리보기와 동일한 계산을 쓰도록 BallisticUtility로 분리)
            Vector3 destination = BallisticUtility.GetDestination(transform.position, direction, data, targetPosition, transform.forward);
            BallisticUtility.Solution solution = BallisticUtility.Solve(transform.position, destination, data, transform.forward);
            horizontalVelocity = solution.horizontalVelocity;
            moveDirection = solution.moveDirection;
            verticalVelocity = solution.verticalVelocity;

            currentVelocity = horizontalVelocity + Vector3.up * verticalVelocity;

            if (currentVelocity.sqrMagnitude > 0.01f)
            {
                transform.rotation = Quaternion.LookRotation(currentVelocity);
            }
        }
        else
        {
            // 일반 직사 탄환은 콜라이더 활성화
            if (_collider != null)
            {
                _collider.enabled = true;
            }

            moveDirection = direction.normalized;
            horizontalVelocity = moveDirection * (data != null ? data.speed : 10f);
            currentVelocity = horizontalVelocity;
        }

        SetupTrail();
    }

    /// <summary>
    /// 직사 탄환이 수평 거리 distance를 나아가는 동안 targetHeight까지 내려간 뒤 수평으로 날아가게 합니다. Init 이후에 호출하세요.
    /// 판정은 세로로 긴 콜라이더가 맡으므로 수평 경로는 바뀌지 않습니다.
    /// </summary>
    public void SetDescent(float targetHeight, float distance)
    {
        descentTargetHeight = targetHeight;
        descentRemaining = distance;
    }

    /// <summary>
    /// ProjectileData.showTrail 설정에 따라 비행 꼬리(TrailRenderer)를 준비합니다.
    /// 풀에서 재사용될 때 이전 비행의 꼬리가 새 발사 위치까지 이어져 그려지지 않도록 매번 Clear합니다.
    /// (Init 전에 발사 위치가 지정되어 있어야 함 — 모든 발사 경로가 위치 지정 후 Init을 호출)
    /// </summary>
    private void SetupTrail()
    {
        bool wantTrail = data != null && data.showTrail;

        if (!wantTrail)
        {
            if (_trail != null)
            {
                _trail.emitting = false;
                _trail.Clear();
                _trail.enabled = false;
            }
            return;
        }

        if (_trail == null)
        {
            _trail = GetComponent<TrailRenderer>();
            if (_trail == null)
            {
                _trail = gameObject.AddComponent<TrailRenderer>();
            }
            _trail.minVertexDistance = 0.1f;
            _trail.numCapVertices = 2;
            _trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _trail.receiveShadows = false;
            _trail.alignment = LineAlignment.View;
        }

        _trail.time = data.trailTime;
        _trail.startWidth = data.trailStartWidth;
        _trail.endWidth = data.trailEndWidth;
        _trail.startColor = data.trailStartColor;
        _trail.endColor = data.trailEndColor;

        Material material = data.trailMaterial != null ? data.trailMaterial : RuntimeMaterials.VertexColorUnlit;
        if (material != null && _trail.sharedMaterial != material)
        {
            _trail.sharedMaterial = material;
        }

        _trail.enabled = true;
        _trail.Clear();
        _trail.emitting = true;
    }

    protected virtual void OnDisable()
    {
        // 착탄/수명 종료 등 어떤 경로로 비활성화되든 트레일을 잔상으로 남겨 잠깐 보였다가 사라지게
        // (씬 언로드 중에는 생성하지 않음)
        if (_trail != null && _trail.enabled && _trail.positionCount > 0 && gameObject.scene.isLoaded)
        {
            TrailAfterimage.Spawn(_trail, transform.position);
            _trail.Clear();
        }
    }

    protected virtual void Update()
    {
        // 수명이 다하면 비활성화
        currentLifespan -= Time.deltaTime;
        if (currentLifespan <= 0)
        {
            OnLifespanExpired();
            return;
        }

        Vector3 previousPosition = transform.position;
        Move(Time.deltaTime);

        // 플레이어와 차량의 발사체는 지나간 자리의 검은 안개를 가름
        if (gameObject.activeInHierarchy && IsPlayerSide())
        {
            MiasmaWake.AddTrail(previousPosition, transform.position);
        }
    }

    protected virtual void OnLifespanExpired()
    {
        // 폭발 탄환이 지면에 닿지 못하고 수명이 다했을 때도 폭발 처리 가능 (선택적)
        if (data != null && data.isExplosive)
        {
            Explode(transform.position);
            return;
        }

        gameObject.SetActive(false);
    }

    protected virtual void Move(float deltaTime)
    {
        if (data != null && data.isArcing)
        {
            // 중력 가속도 적용 (Physics.gravity.y * gravityMultiplier)
            float gravity = BallisticUtility.GetGravity(data);

            // 등가속도 해석해로 이번 프레임 이동량 계산 (Δy = v0·dt + ½·g·dt²)
            // → 프레임레이트와 무관하게 예상 궤적(BallisticUtility.Solution.Evaluate)과 정확히 같은 경로를 비행
            float startVerticalVelocity = verticalVelocity;
            Vector3 step = horizontalVelocity * deltaTime + Vector3.up * (startVerticalVelocity * deltaTime + 0.5f * gravity * deltaTime * deltaTime);
            verticalVelocity += gravity * deltaTime;

            // 역계산된 수평 속도와 중력 가속도가 적용된 수직 속도로 실시간 이동 벡터 갱신
            currentVelocity = horizontalVelocity + Vector3.up * verticalVelocity;

            float moveDistance = step.magnitude;
            Vector3 flightDir = step.sqrMagnitude > 0.000001f ? step.normalized : moveDirection;

            // [곡사 특화] 공중의 적/발사체 충돌은 건너뛰고, 지면(Ground) 및 장애물(Obstacle) 착탄만 감지
            float checkDist = moveDistance + 0.15f;
            if (Physics.Raycast(transform.position, flightDir, out RaycastHit envHit, checkDist, environmentLayers, QueryTriggerInteraction.Ignore))
            {
                if (!IsShooter(envHit.collider))
                {
                    Explode(envHit.point);
                    return;
                }
            }

            // 하강 중 지면 관통 방지를 위한 직하방 레이캐스트 보강
            if (verticalVelocity < 0f)
            {
                float downCheckDist = Mathf.Abs(verticalVelocity * deltaTime) + 0.2f;
                if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit downHit, downCheckDist, environmentLayers, QueryTriggerInteraction.Ignore))
                {
                    if (!IsShooter(downHit.collider))
                    {
                        Explode(downHit.point);
                        return;
                    }
                }
            }

            transform.position += step;

            // 낙하 진행 방향으로 탄두 회전 정렬
            if (currentVelocity.sqrMagnitude > 0.01f)
            {
                transform.rotation = Quaternion.LookRotation(currentVelocity);
            }
        }
        else
        {
            // 고속 이동 시 발사체 간 터널링(통과 현상) 방지를 위한 전방 충돌 검사
            float moveDistance = (data != null ? data.speed : 10f) * deltaTime;
            CheckProjectileCollision(moveDistance, moveDirection);

            if (!gameObject.activeInHierarchy) return;

            // 전방 타겟 및 환경 충돌 검사 (고속 이동 시 차량/플레이어 터널링 방지)
            // 직사 탄환은 지면(Ground) 위를 비행하므로 지면 레이어를 레이캐스트 검사 마스크에서 제외
            int straightEnvMask = environmentLayers & ~_groundLayerMask;
            int hitMask = targetLayer | playerLayers | straightEnvMask;
            if (Physics.Raycast(transform.position, moveDirection, out RaycastHit hit, moveDistance, hitMask, QueryTriggerInteraction.Ignore))
            {
                if (!IsShooter(hit.collider))
                {
                    HandleImpact(hit.collider, hit.point);
                    return;
                }
            }

            Vector3 position = transform.position + moveDirection * moveDistance;
            if (descentRemaining > 0f)
            {
                position.y = Mathf.Lerp(position.y, descentTargetHeight, moveDistance / descentRemaining);
                descentRemaining -= moveDistance;
            }
            transform.position = position;
        }
    }

    /// <summary>
    /// 대상 콜라이더가 발사자 본인(차량/플레이어 등 최상위 루트 및 모든 자식 콜라이더)이거나 발사자 레이어인지 판별합니다.
    /// </summary>
    protected virtual bool IsShooter(Collider col)
    {
        if (col == null) return false;

        if (shooterTransform != null)
        {
            if (col.transform == shooterTransform || col.transform.IsChildOf(shooterTransform) || col.transform.root == shooterTransform.root)
            {
                return true;
            }
        }

        if (col.gameObject.layer == shooterLayer)
        {
            return true;
        }

        return false;
    }

    protected virtual void CheckProjectileCollision(float moveDistance, Vector3 checkDirection)
    {
        if (!gameObject.activeInHierarchy) return;

        // 플레이어/차량 발사체는 적 발사체 레이어를, 적 발사체는 플레이어/차량 발사체 레이어를 탐색
        int targetMask = IsPlayerSide() ? _enemyAttackLayerMask : (1 << 0);

        if (Physics.SphereCast(transform.position, 0.3f, checkDirection, out RaycastHit hit, moveDistance, targetMask, QueryTriggerInteraction.Collide))
        {
            if (hit.collider.gameObject == gameObject) return;

            Projectile otherProjectile = hit.collider.GetComponentInParent<Projectile>();
            if (otherProjectile != null && IsOpposingProjectile(otherProjectile))
            {
                CollideWithProjectile(otherProjectile);
            }
        }
    }

    protected virtual void OnTriggerEnter(Collider other)
    {
        if (!gameObject.activeInHierarchy || !other.gameObject.activeInHierarchy)
        {
            return;
        }

        // 자기 자신(발사자 본체 및 모든 자식 콜라이더)과의 충돌은 무시
        if (IsShooter(other))
        {
            return;
        }

        // 직사 탄환은 높이 100m의 Y축 콜라이더로 XZ 평면을 비행하므로 바닥 지면(Ground)과의 트리거 충돌은 완전히 무시
        bool isArcing = data != null && data.isArcing;
        if (!isArcing && ((1 << other.gameObject.layer) & _groundLayerMask) != 0)
        {
            return;
        }

        // 1. 발사체끼리의 충돌 검사 (적대적 발사체와 충돌 시 상호 파괴)
        Projectile otherProjectile = other.GetComponentInParent<Projectile>();
        if (otherProjectile != null)
        {
            if (IsOpposingProjectile(otherProjectile))
            {
                CollideWithProjectile(otherProjectile);
            }
            return;
        }

        // 2. 저스트 회피 영역에 닿았는지 먼저 확인
        if (((1 << other.gameObject.layer) & justDodgeLayer) != 0)
        {
            OnGraze();
            return; // 저스트 회피 성공 시, 아래의 일반 피격 로직은 실행하지 않음
        }

        // 3. 충돌 지점 계산
        Vector3 hitPoint = other.ClosestPoint(transform.position);

        // 4. 일반 피격 대상 또는 환경 충돌 처리
        HandleImpact(other, hitPoint);
    }

    /// <summary>
    /// 충돌 발생 시 단일 타격, 범위 폭발, 또는 벽/환경 착탄 소멸을 처리합니다.
    /// </summary>
    protected virtual void HandleImpact(Collider other, Vector3 hitPoint)
    {
        if (!gameObject.activeInHierarchy || IsShooter(other)) return;

        // 직사 탄환은 지면(Ground) 충돌로 소멸되지 않도록 2중 방어
        bool isArcing = data != null && data.isArcing;
        if (!isArcing && ((1 << other.gameObject.layer) & _groundLayerMask) != 0)
        {
            return;
        }

        bool isTarget = ((1 << other.gameObject.layer) & targetLayer) != 0 || ((1 << other.gameObject.layer) & playerLayers) != 0;

        // 1. 폭발형 탄환인 경우: 타겟이든 벽/바닥(환경)이든 부딪히면 무조건 즉시 폭발
        if (data != null && data.isExplosive)
        {
            Explode(hitPoint);
            return;
        }

        // 2. 일반 단일 타격 대상인 경우: 데미지 적용 후 피격 이펙트 및 소멸
        if (isTarget)
        {
            ApplyDamageToTarget(other, hitPoint);
            SpawnHitEffect(hitPoint, Quaternion.LookRotation(other.transform.position - transform.position));
            gameObject.SetActive(false);
            return;
        }

        // 3. 타겟이 아닌 물체(벽, 바닥, 장애물 등 환경)에 부딪힌 경우:
        //    피격 이펙트 생성 후 즉시 소멸 (벽에 박힌 채 남아있는 현상 방지)
        Vector3 hitNormal = (transform.position - hitPoint).normalized;
        if (hitNormal.sqrMagnitude < 0.001f)
        {
            hitNormal = -moveDirection;
        }
        SpawnHitEffect(hitPoint, Quaternion.LookRotation(hitNormal));
        gameObject.SetActive(false);
    }

    /// <summary>
    /// 폭발 중심점을 기준으로 반경 내 모든 적대적 대상에게 피해와 넉백, 경직을 전달합니다.
    /// </summary>
    public virtual void Explode(Vector3 explosionCenter)
    {
        if (!gameObject.activeInHierarchy) return;

        // 1. 폭발 이펙트 생성
        GameObject effectPrefab = (data != null && data.explosionEffectPrefab != null)
            ? data.explosionEffectPrefab
            : (data != null ? data.hitEffectPrefab : null);

        if (effectPrefab != null)
        {
            Instantiate(effectPrefab, explosionCenter, Quaternion.identity);
        }

        // 2. 반경 내 피해 대상 판정
        float radius = data != null ? data.explosionRadius : 3.5f;
        MiasmaWake.AddBlast(explosionCenter, radius); // 주변 검은 안개를 밀어냄
        int damageMask = targetLayer | playerLayers;
        int hitCount = Physics.OverlapSphereNonAlloc(explosionCenter, radius, s_explosionHits, damageMask, QueryTriggerInteraction.Collide);

        HashSet<int> processedRoots = s_processedRoots;
        processedRoots.Clear();

        for (int i = 0; i < hitCount; i++)
        {
            Collider col = s_explosionHits[i];
            if (col == null || !col.gameObject.activeInHierarchy) continue;
            if (IsShooter(col)) continue;

            // 콜라이더가 여러 개 붙어있는 단일 대상의 중복 피격 방지
            Transform rootTransform = col.transform.root;
            int rootId = rootTransform != null ? rootTransform.gameObject.GetInstanceID() : col.gameObject.GetInstanceID();
            if (processedRoots.Contains(rootId)) continue;
            processedRoots.Add(rootId);

            Vector3 targetHitPoint = col.ClosestPoint(explosionCenter);
            ApplyDamageToTarget(col, targetHitPoint, isExplosion: true, explosionCenter: explosionCenter);
        }

        // 발사체 비활성화
        gameObject.SetActive(false);
    }

    /// <summary>
    /// 개별 대상에 데미지, 경직, 넉백을 전달합니다.
    /// </summary>
    protected virtual void ApplyDamageToTarget(Collider other, Vector3 hitPoint, bool isExplosion = false, Vector3 explosionCenter = default)
    {
        Unit unit = other.GetComponentInParent<Unit>();
        if (unit != null)
        {
            if (unit.IsInvincible)
            {
                return;
            }
            unit.TakeDamage(_damage);
            return;
        }

        Vehicle vehicle = other.GetComponentInParent<Vehicle>();
        if (vehicle != null)
        {
            vehicle.TakeDamage(_damage);
            return;
        }

        EnemyHealth enemyHealth = other.GetComponentInParent<EnemyHealth>();
        if (enemyHealth != null)
        {
            float stunDuration = data != null ? data.hitStunDuration : 0.1f;
            Vector3 hitDirection = isExplosion ? other.transform.position - explosionCenter : moveDirection;
            enemyHealth.TakeDamage(_damage, stunDuration, hitDirection, shooterTransform, ThreatMultiplier);

            // 폭발 시 넉백 적용
            if (isExplosion && data != null && data.explosionKnockback > 0f)
            {
                EnemyAI enemyAI = other.GetComponentInParent<EnemyAI>();
                if (enemyAI != null)
                {
                    Vector3 knockbackDir = other.transform.position - explosionCenter;
                    knockbackDir.y = 0f;
                    if (knockbackDir.sqrMagnitude < 0.001f)
                    {
                        knockbackDir = moveDirection;
                    }
                    enemyAI.ApplyKnockback(knockbackDir.normalized, data.explosionKnockback);
                }
            }
            return;
        }

        EnemySpawner spawner = other.GetComponentInParent<EnemySpawner>();
        if (spawner != null)
        {
            spawner.TakeDamage(_damage);
        }
    }

    protected virtual void SpawnHitEffect(Vector3 position, Quaternion rotation)
    {
        if (data != null && data.hitEffectPrefab != null)
        {
            Instantiate(data.hitEffectPrefab, position, rotation);
        }
    }

    // [NEW] 저스트 회피 트리거에 스쳤을 때 호출될 함수
    public virtual void OnGraze()
    {
        CombatLog.Log("Projectile grazed! Deactivating.");
        gameObject.SetActive(false); // 오브젝트 풀링 사용 시 비활성화
    }

    /// <summary>
    /// 플레이어의 근접 공격에 의해 발사체가 파괴/소멸될 때 호출됩니다.
    /// </summary>
    public virtual void DestroyByMelee(string effectTag = null)
    {
        // 피격/소멸 이펙트 재생 (EffectPoolManager 우선, 미등록 시 hitEffectPrefab 생성)
        if (!string.IsNullOrEmpty(effectTag) && EffectPoolManager.Instance != null)
        {
            EffectPoolManager.Instance.GetPooledObject(effectTag, transform.position, Quaternion.identity);
        }
        else if (data != null && data.hitEffectPrefab != null)
        {
            Instantiate(data.hitEffectPrefab, transform.position, Quaternion.identity);
        }

        // 발사체 비활성화
        gameObject.SetActive(false);
    }

    /// <summary>
    /// 이 발사체가 플레이어 또는 아군(차량 등) 측에서 발사된 것인지 여부
    /// </summary>
    public bool IsPlayerSide()
    {
        // shooterLayer가 Player, DodgingPlayer, Vehicle이거나 targetLayer에 Enemy가 포함된 경우
        CacheSideLayers();
        return shooterLayer == _playerLayer || shooterLayer == _dodgingPlayerLayer || shooterLayer == _vehicleLayer ||
               ((1 << _enemyLayer) & targetLayer) != 0;
    }

    /// <summary>
    /// 상대 발사체가 적대적인 진영의 발사체인지 판별 (아군 발사체끼리는 충돌 무시)
    /// </summary>
    public bool IsOpposingProjectile(Projectile other)
    {
        if (other == null) return false;
        return this.IsPlayerSide() != other.IsPlayerSide();
    }

    /// <summary>
    /// 적대적 발사체와 정면 충돌하여 서로 상쇄/소멸할 때 호출
    /// </summary>
    public virtual void CollideWithProjectile(Projectile other)
    {
        if (!gameObject.activeInHierarchy) return;

        Vector3 impactPoint = transform.position;
        if (other != null && other.gameObject.activeInHierarchy)
        {
            impactPoint = (transform.position + other.transform.position) * 0.5f;
            other.gameObject.SetActive(false);
        }

        SpawnCollisionEffect(impactPoint);
        gameObject.SetActive(false);
    }

    protected virtual void SpawnCollisionEffect(Vector3 position)
    {
        if (EffectPoolManager.Instance != null)
        {
            EffectPoolManager.Instance.GetPooledObject("hit02", position, Quaternion.identity);
        }
        else if (data != null && data.hitEffectPrefab != null)
        {
            Instantiate(data.hitEffectPrefab, position, Quaternion.identity);
        }
    }
}
