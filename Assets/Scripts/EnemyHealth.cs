// Assets/Scripts/EnemyHealth.cs
using UnityEngine;

public class EnemyHealth : MonoBehaviour
{
    [SerializeField] private EnemyData enemyData;
    [Tooltip("EnemyData의 크기 설정을 인스펙터에서 개별적으로 덮어쓸지 여부")]
    [SerializeField] private bool overrideSize = false;
    [SerializeField] private EnemySize overriddenSize = EnemySize.M;

    public EnemySize Size => overrideSize ? overriddenSize : (enemyData != null ? enemyData.size : EnemySize.M);

    /// <summary>
    /// 남은 체력 비율 (0~1)
    /// </summary>
    public float HealthRatio => enemyData != null && enemyData.maxHealth > 0f ? Mathf.Clamp01(currentHealth / enemyData.maxHealth) : 1f;

    public string hitEffectPoolTag;
    private float currentHealth;
    private EnemyAI _enemyAI;
    private EnemyHitFeedback _hitFeedback;

    private void Awake()
    {
        _enemyAI = GetComponent<EnemyAI>();
        if (_enemyAI == null)
        {
            _enemyAI = GetComponentInParent<EnemyAI>();
        }

        // 피격 연출: 프리팹에 직접 붙여 값을 조절할 수 있고, 없으면 기본값으로 자동 추가
        _hitFeedback = GetComponent<EnemyHitFeedback>();
        if (_hitFeedback == null)
        {
            _hitFeedback = gameObject.AddComponent<EnemyHitFeedback>();
        }
    }

    private void OnEnable()
    {
        if (enemyData != null)
        {
            currentHealth = enemyData.maxHealth;
        }
        
        // Register with the manager when the enemy becomes active
        if (EnemyManager.Instance != null)
        {
            EnemyManager.Instance.RegisterEnemy(gameObject);
        }
    }

    /// <param name="hitDirection">타격 방향 (공격자 → 적). 피격 스파크/넉백 연출에 사용, 0이면 방향 없음</param>
    /// <param name="attacker">공격한 유닛/차량의 루트 (적이 공격자에게 돌아서는 위협 대응에 사용). 알 수 없으면 null</param>
    /// <param name="threatMultiplier">위협 대응 계산에 이 피해를 반영하는 비율 (WeaponData.threatMultiplier)</param>
    public void TakeDamage(float damage, float hitStunDuration = 0f, Vector3 hitDirection = default, Transform attacker = null, float threatMultiplier = 1f)
    {
        if (!gameObject.activeInHierarchy) return; // 같은 프레임에 이미 죽어 비활성화된 경우 중복 처리 방지

        float threatDamage = damage * threatMultiplier; // 기절 중 추가 피해는 위협 계산에 넣지 않음
        if (_enemyAI != null) damage *= _enemyAI.DamageTakenMultiplier;
        currentHealth -= damage;
        CombatLog.Log($"{gameObject.name} took {damage} damage. Current health: {currentHealth}");

        // 직렬화된 string은 null이 아니라 ""이므로 IsNullOrEmpty로 검사 (빈 태그면 이펙트 생략)
        if (!string.IsNullOrEmpty(hitEffectPoolTag) && EffectPoolManager.Instance != null)
        {
            EffectPoolManager.Instance.GetPooledObject(hitEffectPoolTag, transform.position, Quaternion.identity);
        }

        if (DamageIndicatorManager.Instance != null)
        {
            DamageIndicatorManager.Instance.ShowDamage(transform.position, (int)damage);
        }

        bool isLethal = currentHealth <= 0;

        if (!isLethal && _enemyAI != null && hitStunDuration > 0f)
        {
            _enemyAI.ApplyStun(hitStunDuration);
        }

        // 피격 즉시 어그로 (대기/복귀 중이던 적이 맞으면 추격 시작 + 주변 아군 전파)
        if (!isLethal && _enemyAI != null)
        {
            _enemyAI.NotifyDamaged(attacker, threatDamage);
        }

        // 경직 적용 후 재생 (넉백이 경직 해제 타이밍과 맞물리도록)
        if (_hitFeedback != null)
        {
            _hitFeedback.Play(hitDirection, isLethal);
        }

        if (isLethal)
        {
            Die();
        }
    }

    /// <summary>
    /// 차량 등에 의해 깔아뭉개져 즉사 처리될 때 호출됩니다.
    /// </summary>
    public void Crush()
    {
        float lethalDamage = Mathf.Max(currentHealth, 9999f);
        TakeDamage(lethalDamage);
    }

    private void Die()
    {
        CombatLog.Log($"{gameObject.name} has died.");
        // 여기에 죽음 애니메이션, 아이템 드랍 등의 로직 추가
        if (_enemyAI != null) _enemyAI.NotifyDeath();
        gameObject.SetActive(false); // 이 코드가 OnDisable을 호출하여 EnemyManager에서 등록 해제합니다.
    }

    private void OnDisable()
    {
        // 오브젝트가 비활성화될 때 (풀로 돌아가거나, 죽거나) EnemyManager에서 등록을 해제합니다.
        if (EnemyManager.Instance != null)
        {
            EnemyManager.Instance.DeregisterEnemy(gameObject);
        }
    }
}
